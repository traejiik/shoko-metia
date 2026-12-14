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
using Metia.Notifications;
using Metia.History;

namespace Metia.Services;

/// <summary>
/// Subscribes to Shoko Server lifecycle and matching events and drains queued notifications in order while delayed retries wait separately.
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
    private readonly NotificationDispatcher _dispatcher;
    private readonly NotificationDeduplicator? _owners;
    private readonly VideoLifecycleTracker? _tracker;
    private readonly ILogger<EventSubscriberService> _logger;
    private readonly Channel<DeliveryWork> _channel;
    private readonly NotificationBatcher<EpisodeBatchItem> _episodeBatcher;
    private readonly NotificationBatcher<FileEventBatchItem> _fileBatcher;
    private readonly RecentEventDeduplicator _recentMatchedVideos;
    private readonly RecentEventDeduplicator _recentDetectedFiles;
    private readonly TimeProvider _timeProvider;
    private readonly LibraryBaselineService? _baseline;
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
    /// <param name="baseline">Existing-library protection supplied by the plugin host.</param>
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
        TimeProvider? timeProvider = null,
        LibraryBaselineService? baseline = null)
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
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _baseline = baseline;
        if (baseline is not null)
        {
            _owners = new NotificationDeduplicator(baseline.History, _timeProvider, logger);
            _tracker = new VideoLifecycleTracker(baseline.History);
        }
        _dispatcher = new NotificationDispatcher(discordWebhookClient, configurationProvider, _owners, logger, baseline);
        _channel = Channel.CreateBounded<DeliveryWork>(
            new BoundedChannelOptions(ChannelCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });
        _episodeBatcher = new NotificationBatcher<EpisodeBatchItem>(
            Queue,
            FormatBatchedEnvelope,
            _dispatcher.Release,
            IsCurrent,
            _timeProvider,
            logger);
        _fileBatcher = new NotificationBatcher<FileEventBatchItem>(
            Queue,
            items => DiscordEmbedFormatter.FormatVideoFilesBatched(
                items[0].EventName,
                items,
                _configurationProvider.Load().InstanceName),
            _dispatcher.Release,
            IsCurrent,
            _timeProvider,
            logger);
        _recentMatchedVideos = new RecentEventDeduplicator(_timeProvider, RecentImportWindow);
        _recentDetectedFiles = new RecentEventDeduplicator(_timeProvider, RecentImportWindow);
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
        // Preserve FIFO for first attempts. Park delayed retries separately,
        // bounding the number of retained attachment sets during an outage.
        var delayed = new List<Task>();
        try
        {
            await foreach (var work in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                var delivery = _dispatcher.DispatchAsync(work, stoppingToken);
                await Task.WhenAny(delivery, work.Waiting.Task).ConfigureAwait(false);
                if (delivery.IsCompleted)
                    await delivery.ConfigureAwait(false);
                else
                    delayed.Add(delivery);

                if (delayed.Count >= 8)
                    await Task.WhenAny(delayed).ConfigureAwait(false);
                for (var i = delayed.Count - 1; i >= 0; i--)
                {
                    if (!delayed[i].IsCompleted)
                        continue;
                    await delayed[i].ConfigureAwait(false);
                    delayed.RemoveAt(i);
                }
                if (_channel.Reader.Count == 0)
                    ReportDroppedNotifications();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            while (_channel.Reader.TryRead(out var pending))
                foreach (var owner in pending.Members)
                    _dispatcher.Release(owner);
            await Task.WhenAll(delayed).ConfigureAwait(false);
            ReportDroppedNotifications();
        }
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
        Reservation? owner = null;
        try
        {
            var trace = Receive(eventName, e, operation, out var identity);
            if (!TryLoadEnabledConfig(
                    trace, identity, e,
                    c => c.ReleaseSaved,
                    out var config, out var transition,
                    shouldHandle))
            {
                return;
            }

            if (_baseline is null && !IsRecentImport(e.Video))
            {
                Filter(trace, "outside import window");
                return;
            }

            var series = e.Video?.Series?.FirstOrDefault();
            var batch = config.Batching is { Enabled: true } && series is { LocalID: > 0 } && series.Type != AnimeType.Movie;
            if (_owners is not null)
            {
                if (!Reserve(config, identity, trace, transition, out owner))
                    return;
            }
            else if (deduplicateByVideo
                && identity is not null
                && !_recentMatchedVideos.TryMarkSeen(identity))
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

            if (batch && series is not null && config.Batching is { } batchSettings)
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
                    e.Video?.LocalID ?? 0) { Owner = owner };

                _episodeBatcher.Add(item, batchSettings);
                return;
            }

            Queue(singleEnvelope, owner);
        }
        catch (Exception ex)
        {
            _dispatcher.Release(owner);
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
        if (e is not null && e.IsSuccessful && e.IsSaved && !e.IsCancelled)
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
            // A forced search can return no candidate while the saved release remains.
            args => !args.IsSuccessful && !args.IsCancelled && args.IsSaved
                && args.Video?.ReleaseInfo is null && args.Video?.IsRecognized != true,
            args => (DiscordEmbedFormatter.ResolveFileName(null, args.Video), args.Video?.Size ?? 0));
    }

    private void OnVideoFileDetected(object? sender, VideoFileDetectedEventArgs e) =>
        TryEnqueue(
            nameof(IVideoService.VideoFileDetected),
            e,
            c => c.VideoFileDetected,
            (args, config) => DiscordEmbedFormatter.FormatVideoFileDetected(args, config.InstanceName),
            describeForBatch: args => (Path.GetFileName(args.RelativePath), 0L),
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
                : DiscordEmbedFormatter.DuplicateFileRemovedEventName,
            isFinalRemoval: () => keptCopy.Value is null);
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
        RecentEventDeduplicator? deduplicator = null,
        Func<bool>? isFinalRemoval = null) where TArgs : EventArgs
    {
        var operation = Guid.NewGuid();
        Reservation? owner = null;
        try
        {
            var trace = Receive(eventName, e, operation, out var identity);
            if (!TryLoadEnabledConfig(trace, identity, e, isEnabled, out var config, out var transition, shouldHandle, isFinalRemoval))
                return;

            if (_owners is not null)
            {
                if (!Reserve(config, identity, trace, transition, out owner))
                    return;
            }
            else if (deduplicator is not null
                && identity is not null
                && !deduplicator.TryMarkSeen(identity))
            {
                Filter(trace, "duplicate");
                return;
            }

            var envelope = format(e!, config) with { Trace = trace };
            if (describeForBatch is not null && config.Batching is { Enabled: true } batchSettings)
            {
                var (fileName, fileSizeBytes) = describeForBatch(e!);
                var batchKey = resolveBatchKey?.Invoke(e!) ?? eventName;
                _fileBatcher.Add(new FileEventBatchItem(batchKey, fileName, fileSizeBytes, envelope) { Owner = owner }, batchSettings);
                return;
            }

            Queue(envelope, owner);
        }
        catch (Exception ex)
        {
            _dispatcher.Release(owner);
            _logger.LogError("Metia handling {EventName} failed operation={Operation} error={Error}", eventName, operation, ex.GetType().Name);
        }
    }

    private static (string? FileName, long FileSizeBytes) DescribeFileEvent(VideoFileEventArgs e) =>
        (DiscordEmbedFormatter.ResolveFileName(e.File, e.Video, e.RelativePath), TokenMapBuilder.ResolveFileSize(e.File, e.Video));

    private NotificationTrace Receive(string eventName, EventArgs? args, Guid operation, out NotificationIdentity? identity)
    {
        var kind = args switch
        {
            VideoReleaseSearchCompletedEventArgs => "MappingFailed",
            VideoReleaseSavedEventArgs => "Matched",
            _ => eventName,
        };
        identity = NotificationIdentity.Resolve(args);
        if (identity is null)
            _logger.LogDebug("Metia cannot deduplicate {Kind} operation={Operation} reason=missing identity", kind, operation);
        var trace = NotificationTrace.Create(kind, identity?.Subject, operation);
        _logger.LogDebug("Metia received {Kind} source={Source} operation={Operation} subject={Subject}",
            kind, eventName, operation, trace.Subject);
        return trace;
    }

    private void Filter(NotificationTrace trace, string reason) =>
        _logger.LogDebug("Metia filtered {Kind} operation={Operation} reason={Reason}", trace.Kind, trace.Operation, reason);

    private bool Reserve(MetiaConfiguration config, NotificationIdentity? identity, NotificationTrace trace,
        Transition? transition, out Reservation? owner)
    {
        owner = null;
        if (identity is null)
            return true;

        if (transition is null)
            throw new InvalidOperationException("Missing event transition.");

        var canonical = identity with { Subject = transition.Subject };
        var key = canonical.ForDelivery(config.DiscordWebhookUrl!, trace.Kind, transition.Generation);
        if (key is null)
            return true;

        var options = config.NotificationBehaviour ?? new();
        owner = _owners!.TryReserve(key, NotificationPolicy.RepeatInterval(key.Subject, trace.Kind, options),
            !options.PreventDuplicates && trace.Kind != "Matched");
        if (owner is not null)
            return true;
        Filter(trace, "duplicate or obsolete");
        return false;
    }

    private bool IsCurrent(Reservation owner) =>
        _dispatcher.IsCurrent(owner, _configurationProvider.Load().DiscordWebhookUrl);

    private void Queue(NotificationEnvelope envelope, Reservation? owner) =>
        Queue(new DeliveryWork(envelope, owner is null ? [] : [owner]));

    private void Queue(DeliveryWork work)
    {
        var envelope = work.Envelope;
        // Wait mode makes a full queue reject writes instead of silently dropping them.
        if (_channel.Writer.TryWrite(work))
            _logger.LogDebug("Metia queued {Kind} operation={Operation}", envelope.Trace.Kind, envelope.Trace.Operation);
        else
        {
            foreach (var owner in work.Members)
                _dispatcher.Release(owner);
            OnNotificationDropped(envelope);
        }
    }

    private bool TryLoadEnabledConfig<TArgs>(
        NotificationTrace trace, NotificationIdentity? identity,
        TArgs? e,
        Func<MetiaConfiguration.EnabledEventsConfiguration, bool> isEnabled,
        out MetiaConfiguration config, out Transition? transition,
        Func<TArgs, bool>? shouldHandle = null, Func<bool>? isFinalRemoval = null) where TArgs : EventArgs
    {
        transition = null;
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
        var enabled = config.EnabledEvents is { } events && isEnabled(events);
        if (_baseline is not null && !_baseline.Allows(e, enabled && !string.IsNullOrWhiteSpace(config.DiscordWebhookUrl), config.NotificationBehaviour ?? new(), out transition))
        {
            Filter(trace, "not eligible under lifecycle policy");
            return false;
        }

        if (transition is null && identity is not null && _tracker is not null)
        {
            var stage = trace.Kind switch
            {
                nameof(IVideoService.VideoFileDetected) => Lifecycle.Detected,
                nameof(IVideoService.VideoFileHashed) => Lifecycle.Hashed,
                nameof(IVideoService.VideoFileRelocated) => Lifecycle.Relocated,
                nameof(IVideoService.VideoFileDeleted) => Lifecycle.Removed,
                nameof(IVideoReleaseService.ReleaseDeleted) => Lifecycle.ReleaseDeleted,
                nameof(IMetadataService.SeriesAdded) => Lifecycle.SeriesAdded,
                nameof(IMetadataService.SeriesRemoved) => Lifecycle.SeriesRemoved,
                _ => throw new InvalidOperationException("Unknown notification event."),
            };
            transition = _tracker.Observe(identity, new VideoState(stage, Eligible: enabled && !string.IsNullOrWhiteSpace(config.DiscordWebhookUrl)),
                isFinalRemoval?.Invoke() == true);
        }

        if (string.IsNullOrWhiteSpace(config.DiscordWebhookUrl))
        {
            Filter(trace, "missing webhook");
            return false;
        }

        if (_baseline?.MaintenanceActive == true)
        {
            Filter(trace, "history maintenance");
            return false;
        }

        if (enabled)
        {
            if (transition?.Current.Eligible != false)
                return true;
            Filter(trace, "previously disabled transition");
            return false;
        }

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
        int maxEntries = 2048)
    {
        private readonly object _sync = new();
        private readonly Dictionary<string, DateTimeOffset> _entries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTimeOffset> _aliases = new(StringComparer.Ordinal);

        public bool TryMarkSeen(NotificationIdentity identity)
        {
            var now = timeProvider.GetUtcNow();
            var key = identity.Subject;
            lock (_sync)
            {
                var local = identity.LocalVideo;
                if (local == key && _aliases.GetValueOrDefault(key) > now)
                    return false;

                if (local is not null && local != key)
                {
                    // Promote a local-only observation once. An alias never
                    // suppresses a different hash at the same local ID.
                    if (_entries.Remove(local, out var expiry) && expiry > _entries.GetValueOrDefault(key))
                        _entries[key] = expiry;

                    // Aliases expire independently so another video observing
                    // the same hash later cannot revive a stale local ID.
                    var until = _entries.GetValueOrDefault(key);
                    Store(_aliases, local, until > now ? until : now + ttl);
                }

                if (_entries.GetValueOrDefault(key) > now)
                    return false;

                Store(_entries, key, now + ttl);
                return true;
            }
        }

        private void Store(Dictionary<string, DateTimeOffset> cache, string key, DateTimeOffset expiry)
        {
            if (cache.Count >= maxEntries && !cache.ContainsKey(key))
                cache.Remove(cache.MinBy(entry => entry.Value).Key);
            cache[key] = expiry;
        }
    }
}
