using Xunit.Abstractions;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Metia.History;
using Metia.Notifications;
using Metia.Tests.Services;

namespace Metia.Tests.History;

public sealed class NotificationHistoryStoreTests(ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("metia-history-");
    private string PathName => Path.Combine(_root.FullName, "history.db3");
    private static readonly NotificationIdentity Video = new("ed2k:ABC:100", "ed2k:ABC:100", "video:1");
    private static readonly VideoState Failed = new(Lifecycle.Unmatched);
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-13T20:17:00Z");
    private readonly FakeTimeProvider _clock = new(Now);
    private NotificationHistoryStore Open() => new(PathName, NullLogger<NotificationHistoryStore>.Instance, _clock);
    public void Dispose() => _root.Delete(true);

    private static DeliveryKey Key(Transition t) => new(123, null, "MappingFailed", t.Subject, t.Generation);

    [Fact]
    public void Reopen_SeparatesObservationFromConfirmation()
    {
        DeliveryKey key;
        using (var db = Open())
        {
            Assert.True(db.IsAvailable);
            Assert.Null(db.BaselineEpoch);
            db.SetBaselineEpoch(Now);
            var tracker = new VideoLifecycleTracker(db);
            key = Key(tracker.Observe(Video, Failed));
            Assert.False(db.WasDelivered(key));
            tracker.Observe(new("video:2"), new(Lifecycle.Matched, "episode1", false));
        }
        using (var db = Open())
        {
            Assert.Equal(Now, db.BaselineEpoch);
            var tracker = new VideoLifecycleTracker(db);
            var repeat = tracker.Observe(new("video:1", "video:1", "video:1"), Failed);
            Assert.Equal(Failed, repeat.Previous);
            Assert.Equal(key, Key(repeat));
            Assert.False(db.WasDelivered(key));
            Assert.False(tracker.Observe(new("video:2"), new(Lifecycle.Matched, "episode1")).Current.Eligible);
            db.Confirm(key, Now);
        }
        using var reopened = Open();
        Assert.Equal(Now, reopened.LastDelivered(key));
        Assert.False(reopened.WasDelivered(key with { Destination = 456 }));
        var resolved = new VideoLifecycleTracker(reopened).Observe(Video, new(Lifecycle.Matched, "episode2"));
        Assert.Equal(key.Generation + 1, resolved.Generation);
        reopened.Confirm(key, Now.AddMinutes(1));
        Assert.False(reopened.WasDelivered(key));
    }

    [Fact]
    public void Enrichment_PreservesReceiptsAndSeparatesPhysicalCopies()
    {
        using var db = Open();
        var tracker = new VideoLifecycleTracker(db);
        var original = tracker.Observe(new("video:1", "video:1", "video:1"), Failed);
        db.Confirm(Key(original), Now);
        var enriched = tracker.Observe(Video, Failed);
        Assert.True(db.WasDelivered(Key(enriched)));
        var file = new NotificationIdentity("file:A", Video.Video, Video.LocalVideo);
        tracker.Observe(file, new(Lifecycle.Hashed));
        tracker.Observe(file with { Subject = "file:B" }, new(Lifecycle.Hashed));
        tracker.Observe(file, new(Lifecycle.Removed));
        Assert.Equal(Video.Video, db.VideoForFile("file:B"));
        Assert.Null(db.VideoForFile("file:A"));
        Assert.True(db.WasDelivered(Key(enriched)));
        var replacement = tracker.Observe(new("ed2k:XYZ:100", "ed2k:XYZ:100", "video:1"), Failed);
        Assert.False(db.WasDelivered(Key(replacement)));
    }

    [Fact]
    public void ConcurrentRepeats_AllocateOneGeneration()
    {
        using var db = Open();
        var tracker = new VideoLifecycleTracker(db);
        Parallel.For(0, 100, i =>
        {
            var change = tracker.Observe(Video, Failed);
            Assert.Equal(1, change.Generation);
            db.Confirm(Key(change), Now.AddSeconds(i));
        });
        Assert.Equal(Now.AddSeconds(99), db.LastDelivered(Key(tracker.Observe(Video, Failed))));
    }

    [Fact]
    public void TwoProvisionalSubjects_MergeOnlyCompatibleReceipts()
    {
        using var db = Open();
        var tracker = new VideoLifecycleTracker(db);
        var hash = Video with { LocalVideo = null };
        var local = new NotificationIdentity("video:1", "video:1", "video:1");
        var canonical = Key(tracker.Observe(hash, Failed));
        db.Confirm(canonical, Now);
        db.Confirm(Key(tracker.Observe(local, Failed)), Now.AddMinutes(1));
        var merged = tracker.Observe(Video, Failed);
        Assert.Equal(Now.AddMinutes(1), db.LastDelivered(Key(merged)));
        Assert.Equal(1, db.Count);

        var unrelated = tracker.Observe(new("video:2", "video:2", "video:2"), new(Lifecycle.Matched, "episode1"));
        db.Confirm(Key(unrelated) with { Destination = 999 }, Now);
        tracker.Observe(Video with { LocalVideo = "video:2" }, Failed);
        Assert.False(db.WasDelivered(canonical with { Destination = 999 }));
    }

    [Fact]
    public void FileStages_HaveSeparateCooldownsUntilRemoval()
    {
        using var db = Open();
        var tracker = new VideoLifecycleTracker(db);
        var file = new NotificationIdentity("file:A");
        var detection = Key(tracker.Observe(file, new(Lifecycle.Detected))) with { Kind = "Detected" };
        db.Confirm(detection, Now);
        var hashed = tracker.Observe(file, new(Lifecycle.Hashed));
        Assert.False(db.WasDelivered(Key(hashed) with { Kind = "Hashed" }));
        Assert.True(db.WasDelivered(detection));
        tracker.Observe(file, new(Lifecycle.Removed));
        Assert.False(db.WasDelivered(detection));
        Assert.True(tracker.Observe(file, new(Lifecycle.Detected)).Generation > detection.Generation);
    }

    [Fact]
    public void Expiry_DoesNotWaitForCleanup()
    {
        using var db = Open();
        var file = Key(new VideoLifecycleTracker(db).Observe(new("file:1"), new(Lifecycle.Detected)));
        db.Confirm(file, Now, Now.AddMinutes(10));
        Assert.True(db.WasDelivered(file));
        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.False(db.WasDelivered(file));
    }

    [Fact]
    public void Expiry_PrunesFileReceiptsOnly()
    {
        using var db = Open();
        var tracker = new VideoLifecycleTracker(db);
        var active = Key(tracker.Observe(Video, Failed));
        var file = Key(tracker.Observe(new("file:1"), new(Lifecycle.Detected))) with { Kind = "VideoFileDetected" };
        db.Confirm(active, Now);
        db.Confirm(file, Now, Now.AddMinutes(10));
        db.Prune(Now.AddMinutes(10));
        Assert.False(db.WasDelivered(file));
        Assert.True(db.WasDelivered(active));
    }

    [Fact]
    public void InterruptedPage_RollsBackAllChanges()
    {
        using var db = Open();
        var tracker = new VideoLifecycleTracker(db);
        Assert.Throws<OperationCanceledException>(() => tracker.ObservePage(Interrupted()));
        Assert.Null(tracker.Observe(Video, Failed).Previous);

        static IEnumerable<(NotificationIdentity, VideoState)> Interrupted()
        {
            yield return (Video, Failed);
            throw new OperationCanceledException();
        }
    }

    [Fact]
    public void CorruptDatabase_IsPreservedAndCannotReportUnseen()
    {
        File.WriteAllText(PathName, "damaged history");
        using var db = Open();
        Assert.False(db.IsAvailable);
        Assert.Throws<InvalidOperationException>(() => new VideoLifecycleTracker(db).Observe(Video, Failed));
        Assert.Equal("damaged history", File.ReadAllText(PathName));
    }

    [Fact]
    public void UnwritableDirectory_DisablesHistory()
    {
        File.WriteAllText(PathName, "file instead of directory");
        using var db = new NotificationHistoryStore(Path.Combine(PathName, "child"), NullLogger<NotificationHistoryStore>.Instance);
        Assert.False(db.IsAvailable);
    }

    [Fact]
    public void ReadOnlyStore_ProtectsTheExistingHistory()
    {
        if (OperatingSystem.IsWindows())
            return;

        using (var db = Open())
            db.SetBaselineEpoch(Now);
        var mode = File.GetUnixFileMode(PathName);
        try
        {
            File.SetUnixFileMode(PathName, UnixFileMode.UserRead);
            using var readOnly = Open();
            Assert.False(readOnly.IsAvailable);
        }
        finally
        {
            File.SetUnixFileMode(PathName, mode);
        }
        using var restored = Open();
        Assert.Equal(Now, restored.BaselineEpoch);
    }

    [Fact]
    public void MissingTables_DoNotPassIntegrityCheckAsReady()
    {
        using (var db = Open())
            db.SetBaselineEpoch(Now);
        Sql("DROP TABLE receipts;");
        using var damaged = Open();
        Assert.False(damaged.IsAvailable);
    }

    [Fact]
    public void Migration_PreservesEpochAndRejectsFutureSchemas()
    {
        Sql("CREATE TABLE metadata (name TEXT PRIMARY KEY, value INTEGER NOT NULL); INSERT INTO metadata VALUES ('epoch',123); PRAGMA user_version=1;");
        using (var db = Open())
        {
            Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(123), db.BaselineEpoch);
            Assert.Null(new VideoLifecycleTracker(db).Observe(Video, Failed).Previous);
        }
        Sql("PRAGMA user_version=99;");
        using var future = Open();
        Assert.False(future.IsAvailable);
    }

    private void Sql(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={PathName};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    [Fact]
    public void SyntheticLibrary_PersistsFortyThousandObservations()
    {
        var watch = Stopwatch.StartNew();
        using (var db = Open())
        {
            var tracker = new VideoLifecycleTracker(db);
            foreach (var page in Enumerable.Range(1, 40000).Chunk(500))
                tracker.ObservePage(page.Select(i => (new NotificationIdentity($"ed2k:{i:X32}:100", $"ed2k:{i:X32}:100", $"video:{i}"),
                    new VideoState(Lifecycle.Matched, i.ToString("X64"), false))));
        }
        watch.Stop();
        output.WriteLine($"40000 records: {watch.ElapsedMilliseconds} ms, {new FileInfo(PathName).Length} bytes");
        using var reopened = Open();
        Assert.Equal(40000, reopened.Count);
    }
}
