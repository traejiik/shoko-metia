using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Metia.History;
using Metia.Notifications;
using Shoko.Abstractions.Metadata;
using Metia.Tests.Services;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Release;
using Xunit.Abstractions;

namespace Metia.Tests.History;

public sealed class LibraryBaselineServiceTests(ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("metia-baseline-");
    private readonly FakeTimeProvider _clock = new();
    private NotificationHistoryStore Open() => new(Path.Combine(_root.FullName, "history.db3"),
        NullLogger<NotificationHistoryStore>.Instance, _clock);
    private LibraryBaselineService Create(NotificationHistoryStore db, Func<IEnumerable<IVideo>> videos) =>
        new(db, videos, _clock, NullLogger<LibraryBaselineService>.Instance);
    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task ExistingLibrary_SeedsSilentlyAndSkipsNormalRestart()
    {
        var epoch = _clock.GetUtcNow();
        using (var db = Open())
        {
            var service = Create(db, () => Enumerable.Range(1, 40000).Reverse().Select(i => Video(i, matched: i % 2 == 0)));
            var timer = Stopwatch.StartNew();
            await service.InitializeAsync(default);
            output.WriteLine($"40000 videos seeded in {timer.ElapsedMilliseconds} ms");
            Assert.Equal(40000, db.Count);
            Assert.True(service.IsComplete);
            Assert.Equal(epoch, db.BaselineEpoch);
            var eligible = 0;
            for (var i = 1; i <= 40000; i++)
            {
                var state = i % 2 == 0 ? Lifecycle.Matched : Lifecycle.Unmatched;
                if (service.Observe(Video(i), new(state)).Current.Eligible)
                    eligible++;
            }
            Assert.Equal(0, eligible);
            Assert.True(service.Observe(Video(1), new(Lifecycle.Matched, "episode")).Current.Eligible);
        }
        _clock.Advance(TimeSpan.FromDays(2));
        using var reopened = Open();
        var restarted = Create(reopened, () => throw new Exception("Unexpected rescan"));
        await restarted.InitializeAsync(default);
        Assert.Equal(epoch, reopened.BaselineEpoch);
        Assert.True(restarted.IsComplete);
    }

    [Fact]
    public async Task InterruptedScan_ResumesAfterLastCommittedPage()
    {
        using var cancel = new CancellationTokenSource();
        using (var db = Open())
        {
            var service = Create(db, () => Enumerable.Range(1, 502).Select(i =>
                Video(i, onRelease: i == 501 ? cancel.Cancel : null)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InitializeAsync(cancel.Token));
            Assert.False(service.IsComplete);
            Assert.Equal(500, db.Count);
        }
        using var reopened = Open();
        var resumed = Create(reopened, () => Enumerable.Range(1, 502).Reverse().Select(i =>
            Video(i, onRelease: i <= 500 ? () => throw new Exception("Repeated page") : null)));
        await resumed.InitializeAsync(default);
        Assert.True(resumed.IsComplete);
        Assert.Equal(502, reopened.Count);
    }

    [Fact]
    public async Task ConcurrentImport_StalePageCannotReplaceLiveTransition()
    {
        using var db = Open();
        using var reading = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        var service = Create(db, () => [Video(7, onRelease: () =>
        {
            reading.Set();
            Assert.True(resume.Wait(TimeSpan.FromSeconds(10)));
        })]);
        var scan = Task.Run(() => service.InitializeAsync(default));
        Assert.True(reading.Wait(TimeSpan.FromSeconds(10)));
        _clock.Advance(TimeSpan.FromMinutes(1));
        var fresh = Video(7, _clock.GetUtcNow().UtcDateTime);
        var live = service.Observe(fresh, new(Lifecycle.Matched, "fresh"));
        resume.Set();
        await scan;
        Assert.True(live.Current.Eligible);
        var repeated = service.Observe(fresh, live.Current);
        Assert.Equal(live.Current, repeated.Previous);
        Assert.Equal(live.Generation, repeated.Generation);
    }

    [Fact]
    public async Task MissingTime_RequiresIndependentImportEvidence()
    {
        using var db = Open();
        var service = Create(db, () => []);
        await service.InitializeAsync(default);
        Assert.False(service.Observe(Video(1), new(Lifecycle.Unmatched)).Current.Eligible);
        Assert.False(service.Observe(Video(2, _clock.GetUtcNow().UtcDateTime), new(Lifecycle.Matched)).Current.Eligible);
        service.RecordNewVideo(Video(3));
        Assert.True(service.Observe(Video(3), new(Lifecycle.Unmatched)).Current.Eligible);
        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(service.Observe(Video(4, _clock.GetUtcNow().UtcDateTime), new(Lifecycle.Matched)).Current.Eligible);
    }

    [Fact]
    public async Task LocalOnlySnapshot_CannotOverwriteNewerContentAlias()
    {
        using var db = Open();
        var service = Create(db, () => [Video(7, hasHash: false)]);
        var current = service.Observe(Video(7, _clock.GetUtcNow().UtcDateTime.AddSeconds(1)), new(Lifecycle.Matched, "live"));
        var receipt = new DeliveryKey(1, null, "Matched", current.Subject, current.Generation);
        db.Confirm(receipt, _clock.GetUtcNow());
        await service.InitializeAsync(default);
        Assert.True(db.WasDelivered(receipt));
        Assert.Equal(current.Current, service.Observe(Video(7), current.Current).Previous);
    }

    [Fact]
    public async Task VerifiedNewVideo_AfterSilentSeedAllowsFirstUnmatchedEvent()
    {
        using var db = Open();
        var service = Create(db, () => [Video(1)]);
        await service.InitializeAsync(default);
        service.RecordNewVideo(Video(1));
        var first = service.Observe(Video(1), new(Lifecycle.Unmatched));
        Assert.True(first.Current.Eligible);
        service.RecordNewVideo(Video(1));
        Assert.Equal(first.Generation, service.Observe(Video(1), new(Lifecycle.Unmatched)).Generation);
    }

    [Fact]
    public async Task IncompleteMapping_EnrichesSilentlyAndKeepsKnownFingerprint()
    {
        using var db = Open();
        var service = Create(db, () => [Video(1, matched: true)]);
        await service.InitializeAsync(default);
        var link = DispatchProxy.Create<IReleaseVideoCrossReference, VideoProxy>();
        var release = DispatchProxy.Create<IReleaseInfo, VideoProxy>();
        ((VideoProxy)(object)release).Link = link;
        var fingerprint = NotificationIdentity.MappingFingerprint(release);
        Assert.NotEmpty(fingerprint);
        var enriched = service.Observe(Video(1), new(Lifecycle.Matched, fingerprint));
        Assert.False(enriched.Current.Eligible);
        var partial = service.Observe(Video(1), new(Lifecycle.Matched));
        Assert.Equal(fingerprint, partial.Current.Fingerprint);
        Assert.Equal(1, partial.Generation);
    }

    [Fact]
    public async Task Rebuild_RefreshesOldRowsButPreservesNewerEventsAndApplicableReceipts()
    {
        using var db = Open();
        var library = new[] { Video(1), Video(2), Video(3) };
        var service = Create(db, () => library);
        await service.InitializeAsync(default);
        var existing = service.Observe(Video(1), new(Lifecycle.Unmatched));
        var key = new DeliveryKey(1, null, "MappingFailed", existing.Subject, existing.Generation);
        db.Confirm(key, _clock.GetUtcNow());
        library = [Video(1), Video(2, matched: true), Video(3, onRelease: () =>
            service.Observe(Video(3), new(Lifecycle.Matched, "live")))];
        await service.RebuildAsync(default);
        Assert.True(db.WasDelivered(key));
        Assert.False(service.Observe(Video(2), new(Lifecycle.Matched)).Current.Eligible);
        Assert.Equal("live", service.Observe(Video(3), new(Lifecycle.Matched, "live")).Previous?.Fingerprint);
    }

    private static IVideo Video(int id, DateTime? imported = null, bool matched = false, Action? onRelease = null, bool hasHash = true)
    {
        var video = DispatchProxy.Create<IVideo, VideoProxy>();
        var proxy = (VideoProxy)(object)video;
        proxy.Id = id;
        proxy.HasHash = hasHash;
        proxy.Imported = imported;
        proxy.Matched = matched;
        proxy.OnRelease = onRelease;
        return video;
    }

    private class VideoProxy : DispatchProxy
    {
        public int Id;
        public bool HasHash;
        public IReleaseVideoCrossReference? Link;
        public DateTime? Imported;
        public bool Matched;
        public Action? OnRelease;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name == "get_ReleaseInfo")
                OnRelease?.Invoke();
            return method.Name switch
            {
                "get_LocalID" => Id,
                "get_Size" => 100L,
                "get_ED2K" => HasHash ? Id.ToString("X32") : null,
                "get_CrossReferences" => new[] { Link },
                "get_IDs" => new[] { MetadataGuid.For("anidb", "episode", "123") },
                "get_PercentageStart" => 0,
                "get_PercentageEnd" => 100,
                "get_ImportedAt" => Imported,
                "get_IsRecognized" => Matched,
                _ => null,
            };
        }
    }
}
