using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Services;
using Metia.Configuration;
using Metia.Discord;
using Metia.Templates;

namespace Metia.Services;

/// <summary>
/// Subscribes to Shoko Server lifecycle and matching events and drains queued notifications sequentially.
/// </summary>
public sealed class EventSubscriberService : BackgroundService
{
    private const int ChannelCapacity = 256;
    private const string ManualLinkProviderName = "User";
    private static readonly TimeSpan RecentImportWindow = TimeSpan.FromMinutes(10);

    private readonly IVideoService _videoService;
    private readonly IVideoReleaseService _videoReleaseService;
    private readonly IMetadataService _metadataService;
    private readonly IImageManager? _imageManager;
    private readonly ConfigurationProvider<MetiaConfiguration> _configurationProvider;
    private readonly NotificationTemplateProvider _templateProvider;
    private readonly TokenMapBuilder _tokenMapBuilder;
    private readonly DiscordWebhookClient _discordWebhookClient;
    private readonly ILogger<EventSubscriberService> _logger;
    private readonly Channel<NotificationEnvelope> _channel;
    private readonly NotificationBatcher<EpisodeBatchItem> _episodeBatcher;
    private readonly NotificationBatcher<FileEventBatchItem> _fileBatcher;
    private readonly RecentEventDeduplicator _recentMatchedVideos;
    private readonly RecentEventDeduplicator _recentDetectedFiles;
    private readonly TimeProvider _timeProvider;
    private int _droppedNotifications;

    /// <summary>
    /// Initializes a new instance of the <see cref="EventSubscriberService"/> class.
    /// </summary>
    /// <param name="videoService">Shoko video file service.</param>
    /// <param name="videoReleaseService">Shoko video release matching service.</param>
    /// <param name="metadataService">Shoko metadata service.</param>
    /// <param name="configurationProvider">Shoko configuration provider for <see cref="MetiaConfiguration"/>.</param>
    /// <param name="templateProvider">Provider for active declarative notification templates.</param>
    /// <param name="tokenMapBuilder">Token extractor for rich notification templates.</param>
    /// <param name="discordWebhookClient">Discord webhook delivery client.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="imageManager">Optional Shoko image manager used to resolve public remote artwork URLs.</param>
    /// <param name="timeProvider">Optional time provider for batching timers (defaults to <see cref="TimeProvider.System"/>).</param>
    public EventSubscriberService(
        IVideoService videoService,
        IVideoReleaseService videoReleaseService,
        IMetadataService metadataService,
        ConfigurationProvider<MetiaConfiguration> configurationProvider,
        NotificationTemplateProvider templateProvider,
        TokenMapBuilder tokenMapBuilder,
        DiscordWebhookClient discordWebhookClient,
        ILogger<EventSubscriberService> logger,
        IImageManager? imageManager = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(videoService);
        ArgumentNullException.ThrowIfNull(videoReleaseService);
        ArgumentNullException.ThrowIfNull(metadataService);
        ArgumentNullException.ThrowIfNull(configurationProvider);
        ArgumentNullException.ThrowIfNull(templateProvider);
        ArgumentNullException.ThrowIfNull(tokenMapBuilder);
        ArgumentNullException.ThrowIfNull(discordWebhookClient);
        ArgumentNullException.ThrowIfNull(logger);

        _videoService = videoService;
        _videoReleaseService = videoReleaseService;
        _metadataService = metadataService;
        _imageManager = imageManager;
        _configurationProvider = configurationProvider;
        _templateProvider = templateProvider;
        _tokenMapBuilder = tokenMapBuilder;
        _discordWebhookClient = discordWebhookClient;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _channel = Channel.CreateBounded<NotificationEnvelope>(
            new BoundedChannelOptions(ChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
        _episodeBatcher = new NotificationBatcher<EpisodeBatchItem>(
            Queue,
            FormatBatchedEnvelope,
            _timeProvider,
            logger);
        _fileBatcher = new NotificationBatcher<FileEventBatchItem>(
            Queue,
            items => DiscordEmbedFormatter.FormatVideoFilesBatched(
                items[0].EventName,
                items,
                _configurationProvider.Load().InstanceName),
            _timeProvider,
            logger);
        _recentMatchedVideos = new RecentEventDeduplicator(_timeProvider, RecentImportWindow, StringComparer.Ordinal);
        _recentDetectedFiles = new RecentEventDeduplicator(
            _timeProvider,
            RecentImportWindow,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // Attach handlers without touching the database; StartAsync runs before DB open in Shoko v6.
        _videoReleaseService.ReleaseSaved += OnReleaseSaved;
        _videoReleaseService.SearchCompleted += OnSearchCompleted;
        _videoService.VideoFileDetected += OnVideoFileDetected;
        _videoService.VideoFileHashed += OnVideoFileHashed;
        _videoService.VideoFileRelocated += OnVideoFileRelocated;
        _videoService.VideoFileDeleted += OnVideoFileDeleted;
        _metadataService.SeriesAdded += OnSeriesAdded;
        _videoReleaseService.ReleaseDeleted += OnReleaseDeleted;
        _metadataService.SeriesRemoved += OnSeriesRemoved;

        _logger.LogInformation("Metia notification service started with nine event subscriptions.");
        return base.StartAsync(cancellationToken);
    }

    /// <inheritdoc />
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _videoReleaseService.ReleaseSaved -= OnReleaseSaved;
        _videoReleaseService.SearchCompleted -= OnSearchCompleted;
        _videoService.VideoFileDetected -= OnVideoFileDetected;
        _videoService.VideoFileHashed -= OnVideoFileHashed;
        _videoService.VideoFileRelocated -= OnVideoFileRelocated;
        _videoService.VideoFileDeleted -= OnVideoFileDeleted;
        _metadataService.SeriesAdded -= OnSeriesAdded;
        _videoReleaseService.ReleaseDeleted -= OnReleaseDeleted;
        _metadataService.SeriesRemoved -= OnSeriesRemoved;

        _episodeBatcher.FlushAll();
        _fileBatcher.FlushAll();
        _episodeBatcher.Dispose();
        _fileBatcher.Dispose();
        _channel.Writer.TryComplete();

        if (ExecuteTask is not null)
            await Task.WhenAny(ExecuteTask, Task.Delay(TimeSpan.FromSeconds(5), cancellationToken)).ConfigureAwait(false);

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _episodeBatcher.Dispose();
        _fileBatcher.Dispose();
        base.Dispose();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var envelope in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    if (await _discordWebhookClient.SendNotificationAsync(envelope, stoppingToken).ConfigureAwait(false))
                        _logger.LogInformation("Metia delivered {Kind} operation={Operation} subject={Subject}",
                            envelope.Trace.Kind, envelope.Trace.Operation, envelope.Trace.Subject);
                    else
                        _logger.LogError("Metia delivery failed {Kind} operation={Operation}", envelope.Trace.Kind, envelope.Trace.Operation);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError("Metia delivery failed operation={Operation} error={Error}", envelope.Trace.Operation, ex.GetType().Name);
                }

                if (_channel.Reader.Count == 0)
                    ReportDroppedNotifications();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }

        ReportDroppedNotifications();
    }

    // Automatic matches are announced from SearchCompleted, which Shoko raises after its duplicate auto-delete step.
    // shortcut: a release posted through the API under a provider's name gets no card; check GetAvailableProviders if users report it.
    private void OnReleaseSaved(object? sender, VideoReleaseSavedEventArgs e) =>
        HandleMatched(
            nameof(IVideoReleaseService.ReleaseSaved),
            e,
            // Shoko's rule (StoredReleaseInfo.HasProviderName): the Web UI saves edited links as e.g. "AniDB+User".
            args => args.ReleaseInfo?.ProviderName?.Split('+').Contains(ManualLinkProviderName) is true);

    private void HandleMatched(
        string eventName,
        VideoReleaseSavedEventArgs e,
        Func<VideoReleaseSavedEventArgs, bool>? shouldHandle = null,
        bool deduplicateByVideo = false)
    {
        var operation = Guid.NewGuid();
        try
        {
            var trace = Receive(eventName, e, operation);
            if (!TryLoadEnabledConfig(
                    trace, e,
                    c => c.ReleaseSaved,
                    out var config,
                    shouldHandle))
            {
                return;
            }

            if (!IsRecentImport(e.Video))
            {
                Filter(trace, "outside import window");
                return;
            }

            if (deduplicateByVideo
                && ResolveVideoDedupKey(e.Video) is { } videoDedupKey
                && !_recentMatchedVideos.TryMarkSeen(videoDedupKey))
            {
                Filter(trace, "duplicate");
                return;
            }

            var tokens = _tokenMapBuilder.BuildForReleaseSaved(e, config.ShokoWebUiBaseUrl);
            var singleEnvelope = DiscordEmbedFormatter.FormatReleaseSaved(
                e,
                _templateProvider.GetTemplates(),
                tokens,
                config.InstanceName,
                _imageManager) with { Trace = trace };

            var series = e.Video?.Series?.FirstOrDefault();
            if (config.Batching is { Enabled: true } batchSettings
                && series is { LocalID: > 0 }
                && series.Type != AnimeType.Movie)
            {
                var episodes = e.Video?.Episodes?
                    .Where(ep => ep is not null)
                    .Select(ep => (ep.Type, ep.EpisodeNumber))
                    .ToArray() ?? [];

                var fileSizeBytes = TokenMapBuilder.ResolveFileSize(TokenMapBuilder.ResolvePrimaryFile(e.Video), e.Video);

                tokens.TryGetValue("release.group", out var releaseGroup);
                tokens.TryGetValue("media.quality", out var quality);

                var item = new EpisodeBatchItem(
                    series.LocalID,
                    episodes,
                    fileSizeBytes,
                    releaseGroup,
                    quality,
                    tokens,
                    series.PrimaryImage,
                    series.BackdropImage,
                    singleEnvelope,
                    e.Video?.LocalID ?? 0);

                _episodeBatcher.Add(item, batchSettings);
                return;
            }

            Queue(singleEnvelope);
        }
        catch (Exception ex)
        {
            _logger.LogError("Metia handling {EventName} failed operation={Operation} error={Error}", eventName, operation, ex.GetType().Name);
        }
    }

    // Shoko keeps the old import date only when it re-saves the same release, so an older date means a refresh, not a new match.
    private bool IsRecentImport(IVideo? video) =>
        video?.ImportedAt is not { } importedAt
        || importedAt >= _timeProvider.GetUtcNow().UtcDateTime - RecentImportWindow;

    private NotificationEnvelope FormatBatchedEnvelope(IReadOnlyList<EpisodeBatchItem> items)
    {
        var config = _configurationProvider.Load();
        var templates = _templateProvider.GetTemplates();
        var tokens = _tokenMapBuilder.BuildForEpisodesBatched(items, config.ShokoWebUiBaseUrl);
        var first = items[0];
        return DiscordEmbedFormatter.FormatEpisodesBatched(
            templates,
            tokens,
            config.InstanceName,
            first.PosterImage,
            first.BackdropImage,
            _imageManager);
    }

    private void OnSearchCompleted(object? sender, VideoReleaseSearchCompletedEventArgs e)
    {
        if (e is not null && e.IsSuccessful && e.IsSaved)
        {
            HandleMatched(
                nameof(IVideoReleaseService.SearchCompleted),
                new VideoReleaseSavedEventArgs { Video = e.Video, ReleaseInfo = e.ReleaseInfo },
                deduplicateByVideo: true);
            return;
        }

        TryEnqueue(
            nameof(IVideoReleaseService.SearchCompleted),
            e,
            c => c.MappingFailed,
            (args, config) => DiscordEmbedFormatter.FormatMappingFailed(
                args,
                _templateProvider.GetTemplates(),
                _tokenMapBuilder.BuildForMappingFailed(args, config.ShokoWebUiBaseUrl),
                config.InstanceName),
            // The Web UI's link tool previews with saveRelease: false (IsSaved = false); import-queue failures always set IsSaved.
            args => !args.IsSuccessful && !args.IsCancelled && args.IsSaved,
            args => (DiscordEmbedFormatter.ResolveFileName(null, args.Video), args.Video?.Size ?? 0));
    }

    private void OnVideoFileDetected(object? sender, VideoFileDetectedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileDetected),
            e,
            c => c.VideoFileDetected,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileDetected(args, config.InstanceName),
            describeForBatch: args => (Path.GetFileName(args.RelativePath), 0L),
            resolveDedupKey: ResolveDetectedFileDedupKey,
            deduplicator: _recentDetectedFiles);

    private void OnVideoFileHashed(object? sender, VideoFileHashedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileHashed),
            e,
            c => c.VideoFileHashed,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileHashed(args, config.InstanceName),
            args => !args.SkipEvents && args.IsNewFile,
            DescribeFileEvent);

    private void OnVideoFileRelocated(object? sender, VideoFileRelocatedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileRelocated),
            e,
            c => c.VideoFileRelocated,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileRelocated(args, config.InstanceName),
            describeForBatch: args => (Path.GetFileName(args.RelativePath), TokenMapBuilder.ResolveFileSize(args.File, args.Video)));

    private void OnVideoFileDeleted(object? sender, VideoFileEventArgs e)
    {
        // Lazy so the lookup runs once, inside TryEnqueue's try/catch and only when the event is enabled.
        var keptCopy = new Lazy<IVideoFile?>(() => DiscordEmbedFormatter.FindKeptCopy(e));
        TryEnqueue(
            nameof(IVideoService.VideoFileDeleted),
            e,
            c => c.VideoFileDeleted,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileDeleted(args, keptCopy.Value, config.InstanceName),
            describeForBatch: DescribeFileEvent,
            resolveBatchKey: _ => keptCopy.Value is null
                ? nameof(IVideoService.VideoFileDeleted)
                : DiscordEmbedFormatter.DuplicateFileRemovedEventName);
    }

    private void OnSeriesAdded(object? sender, SeriesInfoUpdatedEventArgs e) =>
        TryEnqueue(
            nameof(IMetadataService.SeriesAdded),
            e,
            c => c.SeriesAdded,
            (args, config) => DiscordEmbedFormatter.FormatSeriesAdded(
                args,
                _templateProvider.GetTemplates(),
                _tokenMapBuilder.BuildForSeriesAdded(args, config.ShokoWebUiBaseUrl),
                config.InstanceName,
                _imageManager),
            args => args.SeriesInfo is IShokoSeries);

    // Direct replacements (NewReleaseInfo set) are skipped because Shoko raises ReleaseSaved next; other clears (e.g. AniDB refresh, purges) still notify.
    private void OnReleaseDeleted(object? sender, VideoReleaseDeletedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoReleaseService.ReleaseDeleted),
            e,
            c => c.ReleaseDeleted,
            (args, config) => DiscordEmbedFormatter.FormatReleaseDeleted(args, config.InstanceName),
            args => args.NewReleaseInfo is null,
            args => (DiscordEmbedFormatter.ResolveFileName(null, args.Video) ?? args.ReleaseInfo?.OriginalFilename, args.Video?.Size ?? 0));

    private void OnSeriesRemoved(object? sender, SeriesInfoUpdatedEventArgs e) =>
        TryEnqueue(
            nameof(IMetadataService.SeriesRemoved),
            e,
            c => c.SeriesRemoved,
            (args, config) => DiscordEmbedFormatter.FormatSeriesRemoved(args, config.InstanceName),
            args => args.SeriesInfo is IShokoSeries);

    private void TryEnqueue<TArgs>(
        string eventName,
        TArgs? e,
        Func<MetiaConfiguration.EnabledEventsConfiguration, bool> isEnabled,
        Func<TArgs, MetiaConfiguration, NotificationEnvelope> format,
        Func<TArgs, bool>? shouldHandle = null,
        Func<TArgs, (string? FileName, long FileSizeBytes)>? describeForBatch = null,
        Func<TArgs, string>? resolveBatchKey = null,
        Func<TArgs, string?>? resolveDedupKey = null,
        RecentEventDeduplicator? deduplicator = null) where TArgs : EventArgs
    {
        var operation = Guid.NewGuid();
        try
        {
            var trace = Receive(eventName, e, operation);
            if (!TryLoadEnabledConfig(trace, e, isEnabled, out var config, shouldHandle))
                return;

            if (deduplicator is not null
                && resolveDedupKey?.Invoke(e!) is { } dedupKey
                && !deduplicator.TryMarkSeen(dedupKey))
            {
                Filter(trace, "duplicate");
                return;
            }

            var envelope = format(e!, config) with { Trace = trace };
            if (describeForBatch is not null && config.Batching is { Enabled: true } batchSettings)
            {
                var (fileName, fileSizeBytes) = describeForBatch(e!);
                var batchKey = resolveBatchKey?.Invoke(e!) ?? eventName;
                _fileBatcher.Add(new FileEventBatchItem(batchKey, fileName, fileSizeBytes, envelope), batchSettings);
                return;
            }

            Queue(envelope);
        }
        catch (Exception ex)
        {
            _logger.LogError("Metia handling {EventName} failed operation={Operation} error={Error}", eventName, operation, ex.GetType().Name);
        }
    }

    private static (string? FileName, long FileSizeBytes) DescribeFileEvent(VideoFileEventArgs e) =>
        (DiscordEmbedFormatter.ResolveFileName(e.File, e.Video, e.RelativePath), TokenMapBuilder.ResolveFileSize(e.File, e.Video));

    private NotificationTrace Receive(string eventName, EventArgs? args, Guid operation)
    {
        var kind = args switch
        {
            VideoReleaseSearchCompletedEventArgs => "MappingFailed",
            VideoReleaseSavedEventArgs => "Matched",
            _ => eventName,
        };
        string? key = args switch
        {
            VideoReleaseSearchCompletedEventArgs search => ResolveVideoDedupKey(search.Video),
            VideoReleaseSavedEventArgs saved => ResolveVideoDedupKey(saved.Video),
            VideoReleaseDeletedEventArgs deleted => ResolveVideoDedupKey(deleted.Video),
            VideoFileDetectedEventArgs file => ResolveDetectedFileDedupKey(file),
            VideoFileEventArgs file => ResolveVideoDedupKey(file.Video),
            SeriesInfoUpdatedEventArgs { SeriesInfo: IShokoSeries series } => $"series:{series.LocalID}",
            _ => null,
        };
        var trace = NotificationTrace.Create(kind, key, operation);
        _logger.LogDebug("Metia received {Kind} source={Source} operation={Operation} subject={Subject}",
            kind, eventName, operation, trace.Subject);
        return trace;
    }

    private void Filter(NotificationTrace trace, string reason) =>
        _logger.LogDebug("Metia filtered {Kind} operation={Operation} reason={Reason}", trace.Kind, trace.Operation, reason);

    private void Queue(NotificationEnvelope envelope)
    {
        // TryWrite never waits. Wait mode makes a full queue return false instead of reporting a dropped write as accepted.
        if (_channel.Writer.TryWrite(envelope))
            _logger.LogDebug("Metia queued {Kind} operation={Operation}", envelope.Trace.Kind, envelope.Trace.Operation);
        else
            OnNotificationDropped(envelope);
    }

    private bool TryLoadEnabledConfig<TArgs>(
        NotificationTrace trace,
        TArgs? e,
        Func<MetiaConfiguration.EnabledEventsConfiguration, bool> isEnabled,
        out MetiaConfiguration config,
        Func<TArgs, bool>? shouldHandle = null) where TArgs : EventArgs
    {
        ArgumentNullException.ThrowIfNull(e);

        if (shouldHandle is not null && !shouldHandle(e))
        {
            Filter(trace, e switch
            {
                VideoReleaseSearchCompletedEventArgs { IsCancelled: true } => "cancelled search",
                VideoReleaseSearchCompletedEventArgs { IsSaved: false } => "unsaved search",
                VideoReleaseSavedEventArgs => "automatic match handled by SearchCompleted",
                VideoReleaseDeletedEventArgs => "release replacement",
                VideoFileHashedEventArgs => "hash events skipped or existing file",
                SeriesInfoUpdatedEventArgs => "not a Shoko series",
                _ => "event predicate",
            });
            config = null!;
            return false;
        }

        config = _configurationProvider.Load();
        if (string.IsNullOrWhiteSpace(config.DiscordWebhookUrl))
        {
            Filter(trace, "missing webhook");
            return false;
        }

        var enabledEvents = config.EnabledEvents;
        if (enabledEvents is not null && isEnabled(enabledEvents))
            return true;

        Filter(trace, "event disabled");
        return false;
    }

    private void OnNotificationDropped(NotificationEnvelope envelope)
    {
        Filter(envelope.Trace, "queue full or closed");
        if (Interlocked.Increment(ref _droppedNotifications) == 1)
        {
            _logger.LogWarning(
                "Notification queue is full (capacity {Capacity}); dropping new notifications until it drains.",
                ChannelCapacity);
        }
    }

    private static string? ResolveVideoDedupKey(IVideo? video)
    {
        if (video is null)
            return null;

        if (!string.IsNullOrWhiteSpace(video.ED2K) && video.Size > 0)
            return $"ed2k:{video.ED2K.Trim().ToUpperInvariant()}:{video.Size.ToString(CultureInfo.InvariantCulture)}";

        if (video.LocalID > 0)
            return $"id:{video.LocalID.ToString(CultureInfo.InvariantCulture)}";

        return null;
    }

    private static string? ResolveDetectedFileDedupKey(VideoFileDetectedEventArgs args)
    {
        if (!string.IsNullOrWhiteSpace(args.RelativePath))
            return $"{(args.ManagedFolder?.ID ?? 0).ToString(CultureInfo.InvariantCulture)}:{args.RelativePath.Trim().Replace('\\', '/')}";

        if (!string.IsNullOrWhiteSpace(args.Path))
            return args.Path.Trim();

        return null;
    }

    private void ReportDroppedNotifications()
    {
        var dropped = Interlocked.Exchange(ref _droppedNotifications, 0);
        if (dropped > 0)
            _logger.LogWarning("Dropped {Count} notifications while the queue was full.", dropped);
    }

    /// <summary>
    /// Bounded thread-safe TTL cache used to suppress duplicate Shoko Server events within a short window.
    /// </summary>
    private sealed class RecentEventDeduplicator(
        TimeProvider timeProvider,
        TimeSpan ttl,
        StringComparer comparer,
        int maxEntries = 2048)
    {
        private const int PruneThreshold = 64;
        private readonly object _sync = new();
        private readonly Dictionary<string, DateTimeOffset> _entries = new(comparer);

        public bool TryMarkSeen(string key)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            var now = timeProvider.GetUtcNow();

            lock (_sync)
            {
                if (_entries.TryGetValue(key, out var existingExpiry) && existingExpiry > now)
                    return false;

                if (_entries.Count >= PruneThreshold)
                    PruneExpiredLocked(now);

                if (!_entries.ContainsKey(key) && _entries.Count >= maxEntries)
                    EvictEarliestLocked();

                _entries[key] = now + ttl;
                return true;
            }
        }

        private void PruneExpiredLocked(DateTimeOffset now)
        {
            List<string>? expired = null;
            foreach (var (entryKey, expiresAt) in _entries)
            {
                if (expiresAt <= now)
                {
                    expired ??= [];
                    expired.Add(entryKey);
                }
            }

            if (expired is null)
                return;

            foreach (var entryKey in expired)
                _entries.Remove(entryKey);
        }

        private void EvictEarliestLocked()
        {
            string? earliestKey = null;
            var earliestExpiry = DateTimeOffset.MaxValue;
            foreach (var (entryKey, expiresAt) in _entries)
            {
                if (expiresAt < earliestExpiry)
                {
                    earliestExpiry = expiresAt;
                    earliestKey = entryKey;
                }
            }

            if (earliestKey is not null)
                _entries.Remove(earliestKey);
        }
    }
}
