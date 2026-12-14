using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Metia.Notifications;
using Metia.Configuration;
using Shoko.Abstractions.Core.Services;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Release;
using Session = Metia.History.NotificationHistoryStore.Session;

namespace Metia.History;

/// <summary>Establishes a silent starting point for the existing Shoko library.</summary>
public sealed class LibraryBaselineService
{
    private readonly NotificationHistoryStore _history;
    private readonly Func<IEnumerable<IVideo>> _videos;
    private readonly TimeProvider _clock;
    private readonly ILogger<LibraryBaselineService> _logger;
    private readonly SemaphoreSlim _scan = new(1, 1);
    private readonly DateTimeOffset _installed;

    internal LibraryBaselineService(NotificationHistoryStore history, Func<IEnumerable<IVideo>> videos,
        TimeProvider clock, ILogger<LibraryBaselineService> logger)
    {
        _history = history;
        _videos = videos;
        _clock = clock;
        _logger = logger;
        _installed = clock.GetUtcNow();
        if (history.IsAvailable)
        {
            try
            {
                history.SetBaselineEpoch(_installed);
                _installed = history.BaselineEpoch!.Value;
            }
            catch (InvalidOperationException) when (!history.IsAvailable)
            {
                // Storage has entered protected recovery. Never assume a fresh install.
            }
        }
    }

    private readonly object _deliverySync = new();
    private readonly SemaphoreSlim _maintenance = new(1, 1);
    private TaskCompletionSource? _drained;
    private int _activeDeliveries;

    internal bool MaintenanceActive
    {
        get { lock (_deliverySync) return _drained is not null; }
    }

    internal bool BeginDelivery()
    {
        lock (_deliverySync)
        {
            if (_drained is not null)
                return false;
            _activeDeliveries++;
            return true;
        }
    }

    internal void EndDelivery()
    {
        lock (_deliverySync)
        {
            if (--_activeDeliveries == 0)
                _drained?.TrySetResult();
        }
    }

    internal async Task MaintainAsync(string action, CancellationToken token)
    {
        await _maintenance.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Task drained;
            lock (_deliverySync)
            {
                _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
                if (_activeDeliveries == 0)
                    _drained.SetResult();
                drained = _drained.Task;
            }
            await drained.WaitAsync(token).ConfigureAwait(false);
            if (!_history.IsAvailable)
                throw new InvalidOperationException("Notification history is unavailable.");
            if (action == "clear-delivery")
                _history.Run(s => s.Execute("DELETE FROM pending; DELETE FROM receipts"));
            else
                await ScanAsync(true, token, reset: action == "reset").ConfigureAwait(false);
        }
        finally
        {
            lock (_deliverySync)
                _drained = null;
            _maintenance.Release();
        }
    }

    internal bool IsComplete => _history.IsAvailable && _history.Run(s =>
        s.Scalar("SELECT value FROM metadata WHERE name='complete'") is 1L, false);

    internal Task InitializeAsync(CancellationToken token) => ScanAsync(false, token);
    internal Task RebuildAsync(CancellationToken token) => ScanAsync(true, token);

    private async Task ScanAsync(bool rebuild, CancellationToken token, bool reset = false)
    {
        await _scan.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!_history.IsAvailable || (!rebuild && IsComplete))
                return;

            var (cursor, boundary) = _history.Run(s =>
            {
                if (reset)
                    NotificationHistoryStore.Reset(s, _clock.GetUtcNow());
                if (rebuild)
                {
                    s.Execute("DELETE FROM pending");
                    s.Execute("DELETE FROM metadata WHERE name IN ('cursor','complete') OR name GLOB 'refresh:*'");
                    s.Execute("INSERT OR REPLACE INTO metadata VALUES('rebuild',@p0)", _clock.GetUtcNow().ToUnixTimeMilliseconds());
                    s.Execute("""
                        INSERT INTO metadata SELECT 'refresh:' || subject,generation FROM observations
                        WHERE subject LIKE 'ed2k:%' OR subject LIKE 'video:%'
                        """);
                }
                var last = (long?)s.Scalar("SELECT value FROM metadata WHERE name='cursor'") ?? 0;
                var cutoff = (long?)s.Scalar("SELECT value FROM metadata WHERE name='rebuild'") ?? _installed.ToUnixTimeMilliseconds();
                return (last, DateTimeOffset.FromUnixTimeMilliseconds(cutoff));
            });

            // GetAllVideos returns a complete, unordered collection. Never read
            // Shoko's lazy release properties while holding the SQLite writer.
            var videos = _videos().Where(v => v.LocalID > cursor).OrderBy(v => v.LocalID);
            foreach (var page in videos.Chunk(500))
            {
                var rows = new List<(NotificationIdentity, VideoState)>(page.Length);
                foreach (var video in page)
                {
                    token.ThrowIfCancellationRequested();
                    if (video.ImportedAt > boundary.UtcDateTime || NotificationIdentity.Resolve(video) is not { } id)
                        continue;

                    var release = video.ReleaseInfo;
                    var fingerprint = Fingerprint(release);
                    var state = release is not null || video.IsRecognized ? Lifecycle.Matched : Lifecycle.Unmatched;
                    rows.Add((id, new VideoState(state, fingerprint, false)));
                }

                var end = page[^1].LocalID;
                _history.Run(s =>
                {
                    foreach (var (id, state) in rows)
                    {
                        token.ThrowIfCancellationRequested();
                        Seed(s, id, state);
                    }
                    token.ThrowIfCancellationRequested();
                    return s.Execute("INSERT OR REPLACE INTO metadata VALUES('cursor',@p0)", end);
                });
                await Task.Yield();
            }

            token.ThrowIfCancellationRequested();
            _history.Run(s =>
            {
                s.Execute("DELETE FROM metadata WHERE name IN ('cursor','rebuild') OR name GLOB 'refresh:*'");
                return s.Execute("INSERT OR REPLACE INTO metadata VALUES('complete',1)");
            });
            _logger.LogInformation("Metia library baseline complete. History contains {Count} subjects.", _history.Count);
        }
        finally
        {
            _scan.Release();
        }
    }

    private static void Seed(Session s, NotificationIdentity id, VideoState state)
    {
        var local = id.LocalVideo;
        if (local is not null)
        {
            var known = s.Scalar("SELECT video FROM aliases WHERE local=@p0", local) as string;
            if (known is not null && known != id.Subject)
                return;
            if (local != id.Subject && s.Scalar("SELECT 1 FROM observations WHERE subject=@p0", local) is not null)
                return;
        }

        if (s.Scalar("SELECT generation FROM observations WHERE subject=@p0", id.Subject) is long generation &&
            s.Scalar("SELECT value FROM metadata WHERE name='refresh:' || @p0", id.Subject) as long? != generation)
            return;

        VideoLifecycleTracker.Observe(s, id, state);
    }

    private static string? Fingerprint(IReleaseInfo? release) =>
        release is not null && NotificationIdentity.MappingFingerprint(release) is { Length: > 0 } value ? value : null;

    // Only valid, saved events reach this point. Tracking stays active when a
    // notification toggle is off, without making those cards eligible later.
    internal NotificationHistoryStore History => _history;

    internal bool Allows(EventArgs args, bool enabled, out Transition? transition) =>
        Allows(args, enabled, new NotificationOptions(), out transition);

    internal bool Allows(EventArgs args, bool enabled, NotificationOptions options, out Transition? transition)
    {
        transition = null;
        if (args is VideoFileHashedEventArgs { IsNewVideo: true } file && _history.IsAvailable)
            RecordNewVideo(file.Video);

        if (args is not (VideoReleaseSavedEventArgs or VideoReleaseSearchCompletedEventArgs))
            return true;
        if (!_history.IsAvailable)
            return false;

        var video = args is VideoReleaseSavedEventArgs match ? match.Video : ((VideoReleaseSearchCompletedEventArgs)args).Video;
        if (NotificationIdentity.Resolve(video) is null)
            return (!options.ProtectExistingLibrary || video?.ImportedAt > _installed.UtcDateTime)
                && (args is not VideoReleaseSavedEventArgs || NotificationPolicy.AllowsMatch(null, options, video?.ImportedAt, _clock.GetUtcNow()));

        var state = args is VideoReleaseSavedEventArgs saved
            ? new VideoState(Lifecycle.Matched, Fingerprint(saved.ReleaseInfo), enabled)
            : new VideoState(Lifecycle.Unmatched, Eligible: enabled);
        transition = Observe(video, state, options.ProtectExistingLibrary, state.State == Lifecycle.Matched
            ? previous => NotificationPolicy.AllowsMatch(previous, options, video.ImportedAt, _clock.GetUtcNow())
            : null);
        return transition.Current.Eligible;
    }

    internal Transition Observe(IVideo video, VideoState next, bool protectExisting = true, Func<VideoState?, bool>? allows = null)
    {
        var id = NotificationIdentity.Resolve(video) ?? throw new ArgumentException("Video identity required.");
        return _history.Run(s =>
        {
            var epoch = s.Scalar("SELECT value FROM metadata WHERE name='epoch'") is long ms
                ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : _installed;
            var protect = video.ImportedAt is not { } imported || imported <= epoch.UtcDateTime;
            var rebuilding = s.Scalar("SELECT value FROM metadata WHERE name='rebuild'") is long;
            var sessionStarting = _history.IsSessionOnly && s.Scalar("SELECT value FROM metadata WHERE name='complete'") is not 1L;
            return VideoLifecycleTracker.Observe(s, id, next, (protectExisting || rebuilding || sessionStarting) && protect, allows: allows);
        });
    }

    internal void RecordNewVideo(IVideo video)
    {
        if (NotificationIdentity.Resolve(video) is { } id)
            _history.Run(s => VideoLifecycleTracker.Observe(s, id, new(Lifecycle.Hashed), verifiedImport: true));
    }
}

internal sealed class LibraryBaselineWorker(ISystemService system, LibraryBaselineService baseline,
    ILogger<LibraryBaselineWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await system.WaitForStartupAsync().WaitAsync(stoppingToken).ConfigureAwait(false);
            await system.WaitForDatabaseUnblockedAsync().WaitAsync(stoppingToken).ConfigureAwait(false);
            await baseline.InitializeAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning("Metia library baseline interrupted. Will resume on restart. Error={Error}", ex.GetType().Name);
        }
    }
}
