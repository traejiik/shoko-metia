using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Services;
using Shoko.Abstractions.FileSystem;
using Shoko.Abstractions.FileSystem.Services;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Core.Services;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Release;
using Shoko.Abstractions.Video.Services;
using Metia.Configuration;
using Metia.History;
using Metia.Discord;
using Metia.Services;
using Metia.Templates;

namespace Metia.Tests.Services;

public partial class EventSubscriberServiceTests : IDisposable
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";
    private readonly List<string> _tempDirs = [];

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Baseline_SilencesExistingRescanAndAllowsNewImport()
    {
        var clock = new FakeTimeProvider();
        var directory = Directory.CreateTempSubdirectory("metia-rescan-").FullName;
        _tempDirs.Add(directory);
        using var db = new NotificationHistoryStore(Path.Combine(directory, "history.db3"),
            new CapturingLogger<NotificationHistoryStore>(), clock);
        IVideo Video(int id, bool recognized, DateTime? imported = null) =>
            StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = id,
                [nameof(IVideo.ImportedAt)] = imported,
                [nameof(IVideo.IsRecognized)] = recognized,
            });
        var matched = Video(1, true);
        var unresolved = Video(2, false);
        var baseline = new LibraryBaselineService(db, () => [matched, unresolved], clock,
            new CapturingLogger<LibraryBaselineService>());
        await baseline.InitializeAsync(default);
        var (_, events, _, http, logger, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock, baseline: baseline);
        using var lifetime = service;
        await service.StartAsync(default);
        void Search(IVideo video, bool success) => events.Raise(nameof(IVideoReleaseService.SearchCompleted),
            CreateSearchCompletedArgs(video, success, false, true));
        Search(matched, true);
        Search(unresolved, false);
        Search(Video(3, false), false);
        clock.Advance(TimeSpan.FromMinutes(1));
        Search(Video(4, true, clock.GetUtcNow().UtcDateTime), true);
        await service.StopAsync(default);
        Assert.Equal(["Episode Matched"], http.DeliveredLabels);
        Assert.Equal(3, logger.Entries.Count(x => x.Message.Contains("reason=not eligible under lifecycle policy")));
    }

    [Fact]
    public async Task AutomaticMatch_ExpiredAliasCannotSuppressReusedId()
    {
        var clock = new FakeTimeProvider();
        var (_, events, _, http, logger, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock);
        using var lifetime = service;
        await service.StartAsync(default);
        void Match(int id, string? hash)
        {
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = id,
                [nameof(IVideo.ED2K)] = hash,
                [nameof(IVideo.Size)] = 123L,
            });
            events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, true, false, true));
        }

        Match(1, "ABC");
        clock.Advance(TimeSpan.FromMinutes(11));
        Match(2, "ABC");
        Match(1, null);
        Match(0, null);
        Match(0, null);
        await service.StopAsync(default);
        Assert.Equal(5, http.DeliveredLabels.Count);
        Assert.Equal(2, logger.Entries.Count(x => x.Message.Contains("reason=missing identity")));
    }

    [Fact]
    public async Task AutomaticMatch_AliasesDoNotReduceVideoCapacity()
    {
        var clock = new FakeTimeProvider();
        var (_, events, _, _, logger, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock);
        using var lifetime = service;
        await service.StartAsync(default);
        foreach (var id in Enumerable.Range(1, 2048).Append(1))
        {
            clock.Advance(TimeSpan.FromMilliseconds(1));
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = id,
                [nameof(IVideo.ED2K)] = id.ToString("X32"),
                [nameof(IVideo.Size)] = 123L,
            });
            events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, true, false, true));
        }
        await service.StopAsync(default);
        Assert.Single(logger.Entries, x => x.Message.Contains("reason=duplicate"));
    }

    [Fact]
    public async Task AutomaticMatch_EnrichingLocalIdPreservesIdentityWithoutHidingReplacement()
    {
        var clock = new FakeTimeProvider();
        var (_, events, _, http, logger, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock);
        using var lifetime = service;
        await service.StartAsync(default);
        foreach (var hash in new string?[] { null, "ABC", "DEF" })
        {
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 42,
                [nameof(IVideo.ED2K)] = hash,
                [nameof(IVideo.Size)] = 123L,
            });
            events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, true, false, true));
        }
        await service.StopAsync(default);
        Assert.Equal(2, http.DeliveredLabels.Count);
        Assert.Single(logger.Entries, x => x.Message.Contains("reason=duplicate"));
    }

    [Fact]
    public async Task RepeatedFailure_WithoutHistory_TracksOutcome()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 20, 17, 0, TimeSpan.Zero));
        var (_, events, _, http, logger, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock);
        using var lifetime = service;
        await service.StartAsync(default);
        var video = StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.LocalID)] = 18452,
            [nameof(IVideo.ImportedAt)] = clock.GetUtcNow().UtcDateTime,
        });
        for (int i = 0; i < 4; i++)
        {
            events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, false, false, true));
            await http.WaitForRequestCountAsync(i + 1);
            clock.Advance(TimeSpan.FromMinutes(30));
        }
        await service.StopAsync(default);
        Assert.Equal(4, http.DeliveredLabels.Count);
        var received = logger.Entries.Where(x => x.Message.StartsWith("Metia received MappingFailed")).ToArray();
        Assert.Equal(4, received.Length);
        Assert.Single(received.Select(x => x.Message.Split("subject=")[1]).Distinct());
        foreach (var entry in received)
        {
            var operation = entry.Message.Split("operation=")[1].Split(' ')[0];
            Assert.Single(logger.Entries, x => x.Message.StartsWith("Metia queued") && x.Message.Contains(operation));
            Assert.Single(logger.Entries, x => x.Level == LogLevel.Information &&
                x.Message.StartsWith("Metia delivered MappingFailed") && x.Message.Contains(operation));
        }
    }

    [Fact]
    public async Task MonitoredEvents_WhenAllEnabled_AreFormattedAndDeliveredSequentially()
    {
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            var videoFile = Stub<IVideoFile>();
            var video = Stub<IVideo>();

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: false, isSaved: true));
            videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                "test.mkv", new FileSystemEntry(Stub<IFileSystem>(), "/media/test.mkv", isDirectory: false), folder));
            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, videoFile, video, skipEvents: false, isNewFile: true));
            videoProxy.Raise(nameof(IVideoService.VideoFileRelocated), new VideoFileRelocatedEventArgs(
                "new/test.mkv", folder, "old/test.mkv", folder, videoFile, video, [], [], []));
            videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                "test.mkv", folder, videoFile, video));
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Added));

            await httpHandler.WaitForRequestCountAsync(7);

            Assert.Equal(
                [
                    "Episode Matched",
                    "Manual interaction needed",
                    "Video File Detected",
                    "Video File Hashed",
                    "Video File Relocated",
                    "Video File Deleted",
                    "Series Added",
                ],
                httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task EventFiltering_UsesPointOfUseConfigurationAndSkipsDisabledEvents()
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            var videoFile = Stub<IVideoFile>();
            var video = Stub<IVideo>();

            // Default config disables file lifecycle and series-added events.
            videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                "ignored.mkv", new FileSystemEntry(Stub<IFileSystem>(), "/media/ignored.mkv", isDirectory: false), folder));
            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, videoFile, video, skipEvents: false, isNewFile: true));
            videoProxy.Raise(nameof(IVideoService.VideoFileRelocated), new VideoFileRelocatedEventArgs(
                "new/ignored.mkv", folder, "old/ignored.mkv", folder, videoFile, video, [], [], []));
            videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                "ignored.mkv", folder, videoFile, video));
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Added));

            // Enabled by default: acts as an ordering barrier proving disabled events were never queued.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);

            // Toggle SeriesAdded at runtime; point-of-use Load() must pick it up immediately.
            config.EnabledEvents.SeriesAdded = true;
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Added));

            await httpHandler.WaitForRequestCountAsync(2);
            Assert.Equal(["Episode Matched", "Series Added"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileHashed_WithSkipEventsOrNotNewFile_IsIgnored()
    {
        var (videoProxy, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            var videoFile = Stub<IVideoFile>();
            var video = Stub<IVideo>();

            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, videoFile, video, skipEvents: true, isNewFile: true));
            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, videoFile, video, skipEvents: false, isNewFile: false));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenSuccessfulCancelledOrUnsavedPreview_IsIgnored()
    {
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var video = Stub<IVideo>();

            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: true, isCancelled: false));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: true));
            // The Web UI's link-tool preview finding nothing.
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: false, isSaved: false));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SeriesAdded_ForNonShokoSeries_IsIgnored()
    {
        var (_, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                Stub<ISeries>(), UpdateReason.Added));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseDeleted_AndSeriesRemoved_AreOffByDefault()
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        Assert.False(config.EnabledEvents.ReleaseDeleted);
        Assert.False(config.EnabledEvents.SeriesRemoved);

        var (_, releaseProxy, metadataProxy, httpHandler, _, _, service) = CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
                NewReleaseInfo = null,
            });
            metadataProxy.Raise(nameof(IMetadataService.SeriesRemoved), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Removed));

            // Enabled by default: ordering barrier proving the disabled events were never queued.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseDeleted_WhenEnabled_SkipsReplacementsAndHandlesNullVideo()
    {
        var config = new MetiaConfiguration
        {
            DiscordWebhookUrl = ValidWebhookUrl,
            EnabledEvents = new MetiaConfiguration.EnabledEventsConfiguration { ReleaseDeleted = true },
        };
        var (_, releaseProxy, _, httpHandler, logger, _, service) = CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = Stub<IReleaseInfo>(),
                NewReleaseInfo = null,
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = Stub<IReleaseInfo>(),
                NewReleaseInfo = Stub<IReleaseInfo>(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = null,
                ReleaseInfo = Stub<IReleaseInfo>(),
                NewReleaseInfo = null,
            });
            // Barrier: the channel is FIFO, so anything wrongly enqueued above would be delivered before this.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(3);
            Assert.Equal(["Release Deleted", "Release Deleted", "Episode Matched"], httpHandler.DeliveredLabels);
            Assert.DoesNotContain(logger.Entries, entry => entry.Level == LogLevel.Error);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SeriesRemoved_WhenEnabled_OnlyFiresForShokoSeries()
    {
        var config = new MetiaConfiguration
        {
            DiscordWebhookUrl = ValidWebhookUrl,
            EnabledEvents = new MetiaConfiguration.EnabledEventsConfiguration { SeriesRemoved = true },
        };
        var (_, releaseProxy, metadataProxy, httpHandler, _, _, service) = CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            metadataProxy.Raise(nameof(IMetadataService.SeriesRemoved), new SeriesInfoUpdatedEventArgs(
                Stub<IShokoSeries>(), UpdateReason.Removed));
            metadataProxy.Raise(nameof(IMetadataService.SeriesRemoved), new SeriesInfoUpdatedEventArgs(
                Stub<ISeries>(), UpdateReason.Removed));
            // Barrier: the channel is FIFO, so anything wrongly enqueued above would be delivered before this.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(2);
            Assert.Equal(["Series Removed", "Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task Enqueue_WhenChannelIsFull_LogsOneDropWarningThenTheTotalOnceDrained()
    {
        var (_, releaseProxy, _, httpHandler, logger, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        using var pauseGate = new ManualResetEventSlim(false);
        using var workerEnteredGate = new ManualResetEventSlim(false);
        httpHandler.BlockFirstRequestOn(workerEnteredGate, pauseGate);

        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            };

            // Item #1 starts draining and pauses inside the HTTP handler, holding the worker while the 256-slot channel fills.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            Assert.True(workerEnteredGate.Wait(TimeSpan.FromSeconds(5)));

            // 256 fill the channel; the last 4 are dropped.
            for (var i = 0; i < 260; i++)
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            Assert.Equal(257, logger.Entries.Count(e => e.Message.StartsWith("Metia queued")));
            Assert.Equal(4, logger.Entries.Count(e => e.Message.Contains("queue full or closed")));
            Assert.Single(logger.Entries, e =>
                e.Level == LogLevel.Warning &&
                e.Message.Contains("Notification queue is full", StringComparison.Ordinal));

            pauseGate.Set();
            await httpHandler.WaitForRequestCountAsync(257);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!logger.Entries.Any(e => e.Message == "Dropped 4 notifications while the queue was full."))
                await Task.Delay(10, timeout.Token);

            Assert.Single(logger.Entries, e => e.Message.StartsWith("Dropped ", StringComparison.Ordinal));
        }
        finally
        {
            pauseGate.Set();
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_OnlyManualLinksSendEpisodeMatched()
    {
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ReleaseFrom("AniDB"),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ReleaseFrom("AniDB+User"),
            });
            // Barrier: a provider match wrongly enqueued above would arrive before this.
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                Stub<IVideo>(), isSuccessful: false, isCancelled: false, isSaved: true));

            await httpHandler.WaitForRequestCountAsync(3);
            Assert.Equal(["Episode Matched", "Episode Matched", "Manual interaction needed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenSavedSendsEpisodeMatched_AndWhenAutoDeletedSendsNothing()
    {
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                Stub<IVideo>(), isSuccessful: true, isCancelled: true, isSaved: false));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                Stub<IVideo>(), isSuccessful: true, isCancelled: false, isSaved: true));

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task Matched_WhenVideoWasImportedLongAgo_SendsNothingOnEitherPath()
    {
        var clock = new FakeTimeProvider();
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var oldVideo = VideoImportedAt(clock.GetUtcNow().UtcDateTime.AddDays(-30));
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = oldVideo,
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                oldVideo, isSuccessful: true, isCancelled: false, isSaved: true));
            // Barrier: a fresh import, so anything wrongly enqueued above would be delivered first.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = VideoImportedAt(clock.GetUtcNow().UtcDateTime.AddMinutes(-1)),
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Single(httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task StopAsync_WhenBatchingDisabled_DeliversCardsStillQueued()
    {
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            await service.StopAsync(CancellationToken.None);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task HandlerException_IsCaughtLoggedAndDoesNotPropagate()
    {
        var (_, releaseProxy, _, _, logger, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var exception = Record.Exception(() =>
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), null));

            Assert.Null(exception);
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains(nameof(ArgumentNullException)));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task UnconfiguredWebhookUrl_SkipsQueueingAndResumesWhenUrlIsSet()
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = null };
        var (_, releaseProxy, _, httpHandler, logger, _, service) =
            CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            };

            // Filling past 256 while unconfigured must neither enqueue (no drop warning) nor send HTTP requests.
            for (var i = 0; i < 260; i++)
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            Assert.Empty(httpHandler.DeliveredLabels);
            Assert.DoesNotContain(logger.Entries, e =>
                e.Level == LogLevel.Warning &&
                e.Message.Contains("Notification queue is full", StringComparison.Ordinal));

            config.DiscordWebhookUrl = ValidWebhookUrl;
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task DeliveryException_IsLoggedAndConsumerLoopContinues()
    {
        var (_, releaseProxy, _, httpHandler, logger, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        httpHandler.ThrowOnFirstRequest(new InvalidOperationException("/private/sentinel-file"));
        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            };

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
            Assert.Contains(logger.Entries, e =>
                e.Level == LogLevel.Error &&
                e.Message.Contains(nameof(InvalidOperationException)));
            Assert.DoesNotContain(logger.Entries, e => $"{e.Message} {e.Exception}".Contains("sentinel-file"));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task StopAsync_DetachesAllHandlersAndExitsCleanly()
    {
        var (videoProxy, releaseProxy, metadataProxy, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            Assert.True(releaseProxy.HasSubscribers(nameof(IVideoReleaseService.ReleaseSaved)));
            Assert.True(releaseProxy.HasSubscribers(nameof(IVideoReleaseService.SearchCompleted)));
            Assert.True(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileDetected)));
            Assert.True(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileHashed)));
            Assert.True(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileRelocated)));
            Assert.True(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileDeleted)));
            Assert.True(metadataProxy.HasSubscribers(nameof(IMetadataService.SeriesAdded)));

            await service.StopAsync(CancellationToken.None);

            Assert.False(releaseProxy.HasSubscribers(nameof(IVideoReleaseService.ReleaseSaved)));
            Assert.False(releaseProxy.HasSubscribers(nameof(IVideoReleaseService.SearchCompleted)));
            Assert.False(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileDetected)));
            Assert.False(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileHashed)));
            Assert.False(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileRelocated)));
            Assert.False(videoProxy.HasSubscribers(nameof(IVideoService.VideoFileDeleted)));
            Assert.False(metadataProxy.HasSubscribers(nameof(IMetadataService.SeriesAdded)));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            });

            Assert.Empty(httpHandler.DeliveredLabels);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task StartAsync_DoesNotSeedTemplatesFileBeforeFirstEvent()
    {
        var (_, _, _, _, _, templateProvider, service) = CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            Assert.False(File.Exists(templateProvider.TemplatesFilePath));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task RichEvents_DeliverTemplatedEmbedsWithMultipartArtwork()
    {
        var config = AllEventsEnabledConfig();
        config.InstanceName = "Media Node";

        var (_, releaseProxy, metadataProxy, httpHandler, _, templateProvider, service) = CreateHarness(() => config);
        var artworkDir = Path.GetDirectoryName(templateProvider.TemplatesFilePath)!;
        Directory.CreateDirectory(artworkDir);
        var posterPath = Path.Combine(artworkDir, "poster.jpg");
        var episodeBackdropPath = Path.Combine(artworkDir, "ep-backdrop.png");
        var movieBackdropPath = Path.Combine(artworkDir, "movie-backdrop.jpg");
        File.WriteAllBytes(posterPath, [0xFF, 0xD8, 0xFF, 0xD9]);
        File.WriteAllBytes(episodeBackdropPath, [0x89, 0x50, 0x4E, 0x47]);
        File.WriteAllBytes(movieBackdropPath, [0xFF, 0xD8, 0xFF, 0xD9]);

        var poster = StubWith<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.LocalPath)] = posterPath,
            [nameof(IImage.ContentType)] = "image/jpeg",
            [nameof(IImage.IsAvailable)] = true,
        });
        var epBackdrop = StubWith<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.LocalPath)] = episodeBackdropPath,
            [nameof(IImage.ContentType)] = "image/png",
            [nameof(IImage.IsAvailable)] = true,
        });
        var movieBackdrop = StubWith<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.LocalPath)] = movieBackdropPath,
            [nameof(IImage.ContentType)] = "image/jpeg",
            [nameof(IImage.IsAvailable)] = true,
        });

        var tvSeries = StubWith<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Frieren",
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = poster,
            [nameof(IShokoSeries.BackdropImage)] = movieBackdrop,
        });
        var episode = StubWith<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 7,
            [nameof(IShokoEpisode.Title)] = "Like a Fairy Tale",
            [nameof(IShokoEpisode.BackdropImage)] = epBackdrop,
        });
        var tvVideo = StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { tvSeries },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
            [nameof(IVideo.EarliestKnownName)] = "frieren-07.mkv",
        });

        var movieSeries = StubWith<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Suzume",
            [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            [nameof(IShokoSeries.AirDate)] = new PartialDateOnly(2022, 11, 11),
            [nameof(IShokoSeries.PrimaryImage)] = poster,
            [nameof(IShokoSeries.BackdropImage)] = movieBackdrop,
        });
        var movieVideo = StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { movieSeries },
            [nameof(IVideo.EarliestKnownName)] = "suzume.mkv",
        });

        var failedVideo = StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.EarliestKnownName)] = "unknown-release.mkv",
        });

        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = tvVideo,
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = movieVideo,
                ReleaseInfo = ManualRelease(),
            });
            metadataProxy.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(
                tvSeries, UpdateReason.Added));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                failedVideo, isSuccessful: false, isCancelled: false, isSaved: true));

            await httpHandler.WaitForRequestCountAsync(4);

            var deliveries = httpHandler.Deliveries;
            Assert.Equal(4, deliveries.Count);

            Assert.Equal("Frieren · Episode 7 · Like a Fairy Tale", deliveries[0].Title);
            Assert.Equal("Episode Matched", deliveries[0].Description);
            Assert.Equal(0x57F287, deliveries[0].Color);
            Assert.Equal("Media Node", deliveries[0].AuthorName);
            Assert.Equal("attachment://poster.jpg", deliveries[0].ThumbnailUrl);
            Assert.Equal("attachment://backdrop.png", deliveries[0].ImageUrl);
            Assert.Equal(["poster.jpg", "backdrop.png", "metia-symbol.png"], deliveries[0].AttachmentFileNames);

            Assert.Equal("Suzume (2022)", deliveries[1].Title);
            Assert.Equal("Movie Matched", deliveries[1].Description);
            Assert.Equal(0x57F287, deliveries[1].Color);
            Assert.Equal(["poster.jpg", "backdrop.jpg", "metia-symbol.png"], deliveries[1].AttachmentFileNames);

            Assert.Equal("Frieren", deliveries[2].Title);
            Assert.Equal("Series Added", deliveries[2].Description);
            Assert.Equal(0x57F287, deliveries[2].Color);
            Assert.Equal(["poster.jpg", "backdrop.jpg", "metia-symbol.png"], deliveries[2].AttachmentFileNames);

            Assert.Equal("unknown-release.mkv", deliveries[3].Title);
            Assert.Equal("Manual interaction needed", deliveries[3].Description);
            Assert.Equal(0xE67E22, deliveries[3].Color);
            Assert.Equal(["metia-symbol.png"], deliveries[3].AttachmentFileNames);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task TemplatesFileEdit_IsReflectedOnNextEvent()
    {
        var (_, releaseProxy, _, httpHandler, _, templateProvider, service) =
            CreateHarness(() => AllEventsEnabledConfig());
        await service.StartAsync(CancellationToken.None);

        try
        {
            var args = new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(),
                ReleaseInfo = ManualRelease(),
            };

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal("Episode Matched", httpHandler.Deliveries[0].Description);

            File.WriteAllText(
                templateProvider.TemplatesFilePath,
                """{"EpisodeMatched":{"Title":"Custom: {file.name}","Description":"Live Reloaded","Color":"#123456"}}""");
            File.SetLastWriteTimeUtc(templateProvider.TemplatesFilePath, DateTime.UtcNow.AddSeconds(2));

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), args);
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Equal("Custom: /media/test.mkv", httpHandler.Deliveries[1].Title);
            Assert.Equal("Live Reloaded", httpHandler.Deliveries[1].Description);
            Assert.Equal(0x123456, httpHandler.Deliveries[1].Color);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WithImageManager_SendsRemoteArtworkAsPlainJsonWithoutAttachments()
    {
        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.AniDB] = "https://cdn.anidb.net/images/main/{0}",
            [MetadataSource.TMDB] = "https://image.tmdb.org/t/p/original/{0}",
        });
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => AllEventsEnabledConfig(), imageManager);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var poster = StubWith<IImage>(new Dictionary<string, object?>
            {
                [nameof(IImage.Source)] = MetadataSource.AniDB,
                [nameof(IImage.ResourceID)] = "12345.jpg",
                [nameof(IImage.IsAvailable)] = false,
            });
            var backdrop = StubWith<IImage>(new Dictionary<string, object?>
            {
                [nameof(IImage.Source)] = MetadataSource.TMDB,
                [nameof(IImage.ResourceID)] = "backdrop.jpg",
                [nameof(IImage.IsAvailable)] = false,
            });
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
                [nameof(IShokoSeries.Title)] = "Frieren",
                [nameof(IShokoSeries.PrimaryImage)] = poster,
            });
            var episode = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.BackdropImage)] = backdrop,
            });
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
            });

            releaseProxy.Raise(
                nameof(IVideoReleaseService.ReleaseSaved),
                new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = ManualRelease() });
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("https://cdn.anidb.net/images/main/12345.jpg", delivery.ThumbnailUrl);
            Assert.Equal("https://image.tmdb.org/t/p/original/backdrop.jpg", delivery.ImageUrl);
            Assert.Equal(["metia-symbol.png"], delivery.AttachmentFileNames);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenBatchingDisabled_DeliversEachEpisodeImmediately()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = false;
        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 42,
                [nameof(IShokoSeries.Title)] = "Frieren",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
            });
            var ep1 = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                [nameof(IShokoEpisode.EpisodeNumber)] = 1,
                [nameof(IShokoEpisode.Title)] = "The Journey's End",
            });
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep1 },
            });

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(1);
            Assert.Equal(["Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenBatchingEnabled_DebouncesNonMovieEpisodesIntoSingleBatchEmbed()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;

        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 42,
                [nameof(IShokoSeries.Title)] = "Frieren",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
            });

            for (var epNum = 1; epNum <= 3; epNum++)
            {
                var episode = StubWith<IShokoEpisode>(new Dictionary<string, object?>
                {
                    [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                    [nameof(IShokoEpisode.EpisodeNumber)] = epNum,
                    [nameof(IShokoEpisode.Title)] = $"Episode {epNum}",
                });
                var video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                    [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
                    [nameof(IVideo.Size)] = 1_073_741_824L,
                });

                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
                {
                    Video = video,
                    ReleaseInfo = ManualRelease(),
                });
            }

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Frieren", delivery.Title);
            Assert.Equal("3 Episodes Matched", delivery.Description);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenBatchingEnabled_BypassesMoviesAndMissingSeriesId()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;

        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var movieSeries = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 100,
                [nameof(IShokoSeries.Title)] = "Spirited Away",
                [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            });
            var movieVideo = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new IShokoSeries[] { movieSeries },
            });
            var orphanVideo = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.EarliestKnownName)] = "orphan.mkv",
            });

            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = movieVideo,
                ReleaseInfo = ManualRelease(),
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = orphanVideo,
                ReleaseInfo = ManualRelease(),
            });

            await httpHandler.WaitForRequestCountAsync(2);
            Assert.Equal(["Movie Matched", "Episode Matched"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenEpisodeMatchesBeforeItsSeriesExists_JoinsTheSeriesBatchWithCurrentMetadata()
    {
        var fakeTime = new FakeTimeProvider();
        var config = BatchedMatchConfig();
        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.AniDB] = "https://cdn.anidb.net/images/main/{0}",
        });
        var (videoProxy, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, imageManager: imageManager, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var poster = StubWith<IImage>(new Dictionary<string, object?>
            {
                [nameof(IImage.Source)] = MetadataSource.AniDB,
                [nameof(IImage.ResourceID)] = "777.jpg",
                [nameof(IImage.IsAvailable)] = false,
            });
            // The series record exists by the second match, but AniDB has not filled in its title or poster yet.
            var untitledSeries = BatchSeries(55, 777, null);
            var series = BatchSeries(55, 777, "Fool Night", poster: poster);
            var currentVideos = new Dictionary<int, IVideo>
            {
                [101] = BatchVideo(101, 777, series, 1),
                [102] = BatchVideo(102, 777, series, 2),
            };
            videoProxy.InvokeWithArguments = (method, args) =>
                method.Name == nameof(IVideoService.GetVideoByID) && args is [int id] ? currentVideos.GetValueOrDefault(id) : null;

            RaiseManualMatch(releaseProxy, BatchVideo(101, 777, null, null));
            RaiseManualMatch(releaseProxy, BatchVideo(102, 777, untitledSeries, 2));

            Assert.Empty(httpHandler.Deliveries);
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.StartsWith("Fool Night", delivery.Title, StringComparison.Ordinal);
            Assert.Equal("2 Episodes Matched", delivery.Description);
            Assert.Equal("https://cdn.anidb.net/images/main/777.jpg", delivery.ThumbnailUrl);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenLoneEpisodeMatchesBeforeItsSeriesExists_SendsItsCardWithCurrentMetadata()
    {
        var fakeTime = new FakeTimeProvider();
        var config = BatchedMatchConfig();
        var (videoProxy, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var current = BatchVideo(101, 777, BatchSeries(55, 777, "Fool Night"), 1);
            videoProxy.InvokeWithArguments = (method, args) =>
                method.Name == nameof(IVideoService.GetVideoByID) && args is [101] ? current : null;

            RaiseManualMatch(releaseProxy, BatchVideo(101, 777, null, null));
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.StartsWith("Fool Night", delivery.Title, StringComparison.Ordinal);
            Assert.Equal("Episode Matched", delivery.Description);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenBufferedSeriesTurnsOutToBeAMovie_SendsIndividualMovieCards()
    {
        var fakeTime = new FakeTimeProvider();
        var config = BatchedMatchConfig();
        var (videoProxy, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var movie = BatchSeries(66, 888, "Akira", AnimeType.Movie);
            videoProxy.InvokeWithArguments = (method, args) =>
                method.Name == nameof(IVideoService.GetVideoByID) && args is [int id] ? BatchVideo(id, 888, movie, 1) : null;

            RaiseManualMatch(releaseProxy, BatchVideo(201, 888, null, null));
            RaiseManualMatch(releaseProxy, BatchVideo(202, 888, null, null));
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Equal(["Movie Matched", "Movie Matched"], httpHandler.DeliveredLabels);
            Assert.All(httpHandler.Deliveries, delivery => Assert.StartsWith("Akira", delivery.Title, StringComparison.Ordinal));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseSaved_WhenRefreshFailsAtFlush_WarnsAndSendsTheSavedDetails()
    {
        var fakeTime = new FakeTimeProvider();
        var config = BatchedMatchConfig();
        var (videoProxy, releaseProxy, _, httpHandler, logger, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            videoProxy.InvokeWithArguments = (method, _) => method.Name == nameof(IVideoService.GetVideoByID)
                ? throw new InvalidOperationException("Database is closing")
                : null;

            // The untitled early match must not decide the summary's title.
            RaiseManualMatch(releaseProxy, BatchVideo(301, 17617, null, null));
            RaiseManualMatch(releaseProxy, BatchVideo(302, 17617, BatchSeries(42, 17617, "Frieren"), 2));
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.StartsWith("Frieren", delivery.Title, StringComparison.Ordinal);
            var warning = Assert.Single(logger.Entries, entry => entry.Level == LogLevel.Warning);
            Assert.Contains("could not refresh", warning.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("Database is closing", warning.Message, StringComparison.Ordinal);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    private static MetiaConfiguration BatchedMatchConfig()
    {
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;
        return config;
    }

    private static void RaiseManualMatch(EventRaisingProxy<IVideoReleaseService> releaseProxy, IVideo video) =>
        releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
        {
            Video = video,
            ReleaseInfo = ManualRelease(),
        });

    private static IShokoSeries BatchSeries(int id, int anidbId, string? title, AnimeType type = AnimeType.TV, IImage? poster = null) =>
        StubWith<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.LocalID)] = id,
            [nameof(IShokoSeries.AnidbAnimeID)] = anidbId,
            [nameof(IShokoSeries.Title)] = title,
            [nameof(IShokoSeries.Type)] = type,
            [nameof(IShokoSeries.PrimaryImage)] = poster,
        });

    private static IVideo BatchVideo(int id, int anidbId, IShokoSeries? series, int? episodeNumber, DateTime? importedAt = null) =>
        StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.LocalID)] = id,
            [nameof(IVideo.ImportedAt)] = importedAt,
            [nameof(IVideo.EarliestKnownName)] = $"file-{id}.mkv",
            [nameof(IVideo.CrossReferences)] = new[]
            {
                StubWith<IVideoCrossReference>(new Dictionary<string, object?>
                {
                    [nameof(IVideoCrossReference.AnidbAnimeID)] = anidbId,
                }),
            },
            [nameof(IVideo.Series)] = series is null ? [] : new[] { series },
            [nameof(IVideo.Episodes)] = episodeNumber is null ? [] : new[]
            {
                StubWith<IShokoEpisode>(new Dictionary<string, object?>
                {
                    [nameof(IShokoEpisode.LocalID)] = 1000 + id,
                    [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                    [nameof(IShokoEpisode.EpisodeNumber)] = episodeNumber,
                }),
            },
        });

    [Fact]
    public async Task StopAsync_WhenBatchingEnabled_FlushesPendingBatchBeforeShutdown()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = true;
        config.Batching.WindowSeconds = 15;
        config.Batching.MaxWaitSeconds = 60;
        config.Batching.MinimumBatchSize = 2;

        var (_, releaseProxy, _, httpHandler, _, _, service) =
            CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 77,
                [nameof(IShokoSeries.Title)] = "Shutdown Series",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
            });

            for (var epNum = 1; epNum <= 2; epNum++)
            {
                var episode = StubWith<IShokoEpisode>(new Dictionary<string, object?>
                {
                    [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                    [nameof(IShokoEpisode.EpisodeNumber)] = epNum,
                });
                var video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                    [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
                });
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
                {
                    Video = video,
                    ReleaseInfo = ManualRelease(),
                });
            }

            Assert.Empty(httpHandler.Deliveries);
            await service.StopAsync(CancellationToken.None);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("2 Episodes Matched", delivery.Description);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileHashed_WhenBatchingEnabled_DebouncesBurstIntoOneSummaryCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 3);

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Video Files Hashed (3)"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileEvents_WhenBatchingEnabled_BatchEachEventTypeSeparately()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 2);
            var folder = Stub<IManagedFolder>();
            for (var i = 0; i < 2; i++)
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileRelocated), new VideoFileRelocatedEventArgs(
                    "new/test.mkv", folder, "old/test.mkv", folder, Stub<IVideoFile>(), Stub<IVideo>(), [], [], []));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Equal(
                ["Video Files Hashed (2)", "Video Files Relocated (2)"],
                httpHandler.DeliveredLabels.OrderBy(label => label, StringComparer.Ordinal));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileHashed_WhenBatchBelowMinimumSize_EmitsOriginalSingleCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 1);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Video File Hashed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileHashed_WhenBatchingDisabled_DeliversEachCardImmediately()
    {
        var config = AllEventsEnabledConfig();
        config.Batching.Enabled = false;
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: new FakeTimeProvider());
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 3);

            await httpHandler.WaitForRequestCountAsync(3);
            Assert.Equal(["Video File Hashed", "Video File Hashed", "Video File Hashed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task StopAsync_WhenFileBatchPending_FlushesSummaryCardBeforeShutdown()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            RaiseHashed(videoProxy, 2);
            Assert.Empty(httpHandler.Deliveries);

            await service.StopAsync(CancellationToken.None);

            Assert.Equal(["Video Files Hashed (2)"], httpHandler.DeliveredLabels);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileRelocated_WhenBatchingEnabled_SummaryListsNewFileNames()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            foreach (var fileName in new[] { "Show - 01.mkv", "Show - 02.mkv" })
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileRelocated), new VideoFileRelocatedEventArgs(
                    Path.Combine("Show", fileName), folder, Path.Combine("Old", fileName), folder,
                    Stub<IVideoFile>(), Stub<IVideo>(), [], [], []));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Video Files Relocated (2)", delivery.Title);
            Assert.Equal("• Show - 01.mkv\n• Show - 02.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDetected_WhenBatchingEnabled_SummaryListsFileNames()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            foreach (var fileName in new[] { "Show - 01.mkv", "Show - 02.mkv" })
            {
                var relativePath = Path.Combine("Show", fileName);
                videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                    relativePath,
                    new FileSystemEntry(Stub<IFileSystem>(), "/media/" + relativePath, isDirectory: false),
                    folder));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Video Files Detected (2)", delivery.Title);
            Assert.Equal("• Show - 01.mkv\n• Show - 02.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDetected_WhenSamePathFiresRepeatedlyWithinWindow_DeduplicatesWithinAndAcrossBatches()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, logger, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = StubWith<IManagedFolder>(new Dictionary<string, object?>
            {
                [nameof(IManagedFolder.ID)] = 1,
            });
            var ep1Path = Path.Combine("Show", "Ep01.mkv");
            var ep2Path = Path.Combine("Show", "Ep02.mkv");

            // Burst 1: duplicate events for the same two paths.
            for (var i = 0; i < 3; i++)
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                    ep1Path,
                    new FileSystemEntry(Stub<IFileSystem>(), "/media/" + ep1Path, isDirectory: false),
                    folder));
            }
            for (var i = 0; i < 2; i++)
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                    ep2Path,
                    new FileSystemEntry(Stub<IFileSystem>(), "/media/" + ep2Path, isDirectory: false),
                    folder));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(3, logger.Entries.Count(x => x.Message.Contains("reason=duplicate")));
            Assert.Equal(2, logger.Entries.Count(x => x.Message.StartsWith("Metia batched operation=")));
            Assert.DoesNotContain(logger.Entries, x => x.Message.Contains("Ep01.mkv"));
            var firstDelivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Video Files Detected (2)", firstDelivery.Title);
            Assert.Equal("• Ep01.mkv\n• Ep02.mkv", firstDelivery.FilesFieldValue);

            // Burst 2: 45s later (still within 10m window) — same paths must be suppressed.
            fakeTime.Advance(TimeSpan.FromSeconds(45));
            foreach (var path in new[] { ep1Path, ep2Path })
            {
                videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                    path,
                    new FileSystemEntry(Stub<IFileSystem>(), "/media/" + path, isDirectory: false),
                    folder));
            }

            fakeTime.Advance(TimeSpan.FromSeconds(20));
            Assert.Single(httpHandler.Deliveries);

            // After the 10-minute window expires, the same path is announced again.
            fakeTime.Advance(TimeSpan.FromMinutes(10));
            videoProxy.Raise(nameof(IVideoService.VideoFileDetected), new VideoFileDetectedEventArgs(
                ep1Path,
                new FileSystemEntry(Stub<IFileSystem>(), "/media/" + ep1Path, isDirectory: false),
                folder));

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Equal(2, httpHandler.Deliveries.Count);
            Assert.Equal("Video File Detected", httpHandler.Deliveries[1].Title);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenSameVideoMatchesRepeatedlyWithinWindow_SuppressesDuplicates()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var series = StubWith<IShokoSeries>(new Dictionary<string, object?>
            {
                [nameof(IShokoSeries.LocalID)] = 8168,
                [nameof(IShokoSeries.Title)] = "Nichijou",
                [nameof(IShokoSeries.Type)] = AnimeType.TV,
            });
            var ep1 = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                [nameof(IShokoEpisode.EpisodeNumber)] = 1,
                [nameof(IShokoEpisode.Title)] = "Episode 1",
            });
            var ep2 = StubWith<IShokoEpisode>(new Dictionary<string, object?>
            {
                [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
                [nameof(IShokoEpisode.EpisodeNumber)] = 2,
                [nameof(IShokoEpisode.Title)] = "Episode 2",
            });

            var importedAt = fakeTime.GetUtcNow().UtcDateTime;
            var video1 = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 101,
                [nameof(IVideo.ED2K)] = "ABC",
                [nameof(IVideo.Size)] = 400_000_000L,
                [nameof(IVideo.ImportedAt)] = importedAt,
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep1 },
            });
            var video2 = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 102,
                [nameof(IVideo.ED2K)] = "DEF",
                [nameof(IVideo.Size)] = 300_000_000L,
                [nameof(IVideo.ImportedAt)] = importedAt,
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep2 },
            });

            // Video 101 fires twice, Video 102 once.
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video1, isSuccessful: true, isCancelled: false, isSaved: true));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video1, isSuccessful: true, isCancelled: false, isSaved: true));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video2, isSuccessful: true, isCancelled: false, isSaved: true));

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var batchDelivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("2 Episodes Matched", batchDelivery.Description);
            Assert.Equal(TokenMapBuilder.FormatFileSize(700_000_000L), batchDelivery.TotalSizeFieldValue);

            // Duplicate SearchCompleted for video 101 after flush (still within 10m window) is ignored.
            fakeTime.Advance(TimeSpan.FromMinutes(2));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video1, isSuccessful: true, isCancelled: false, isSaved: true));
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            Assert.Single(httpHandler.Deliveries);

            // Manual ReleaseSaved (AniDB+User) for video 101 within the same window is NOT suppressed.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseSaved), new VideoReleaseSavedEventArgs
            {
                Video = video1,
                ReleaseInfo = ManualRelease(),
            });
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(2);
            Assert.Equal("Episode Matched", httpHandler.Deliveries[1].Description);

            // After 10-minute window expires, a fresh automatic match for video 101 is accepted again.
            fakeTime.Advance(TimeSpan.FromMinutes(10));
            var refreshedVideo1 = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.LocalID)] = 101,
                [nameof(IVideo.ED2K)] = "ABC",
                [nameof(IVideo.Size)] = 400_000_000L,
                [nameof(IVideo.ImportedAt)] = fakeTime.GetUtcNow().UtcDateTime,
                [nameof(IVideo.Series)] = new IShokoSeries[] { series },
                [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep1 },
            });
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                refreshedVideo1, isSuccessful: true, isCancelled: false, isSaved: true));
            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(3);
            Assert.Equal(3, httpHandler.Deliveries.Count);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenFailedAndBatchingEnabled_BatchesIntoOneCompactCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            foreach (var fileName in new[] { "Show - 01.mkv", "Show - 02.mkv", "Show - 03.mkv" })
            {
                var video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.EarliestKnownName)] = fileName,
                });
                releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                    video, isSuccessful: false, isCancelled: false, isSaved: true));
            }

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Manual Interaction Needed (3)", delivery.Title);
            Assert.Equal("• Show - 01.mkv\n• Show - 02.mkv\n• Show - 03.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task ReleaseDeleted_WhenBatchingEnabled_BatchesIntoOneCompactCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = new MetiaConfiguration
        {
            DiscordWebhookUrl = ValidWebhookUrl,
            EnabledEvents = new MetiaConfiguration.EnabledEventsConfiguration { ReleaseDeleted = true },
            Batching = FileBatching(minimumBatchSize: 2),
        };
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            foreach (var fileName in new[] { "Show - 03.mkv", "Show - 01.mkv", "Show - 02.mkv" })
            {
                releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
                {
                    Video = StubWith<IVideo>(new Dictionary<string, object?>
                    {
                        [nameof(IVideo.EarliestKnownName)] = fileName,
                    }),
                    ReleaseInfo = Stub<IReleaseInfo>(),
                    NewReleaseInfo = null,
                });
            }

            // A direct replacement is skipped before it can reach the batcher.
            releaseProxy.Raise(nameof(IVideoReleaseService.ReleaseDeleted), new VideoReleaseDeletedEventArgs
            {
                Video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.EarliestKnownName)] = "Replaced.mkv",
                }),
                ReleaseInfo = Stub<IReleaseInfo>(),
                NewReleaseInfo = Stub<IReleaseInfo>(),
            });

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Releases Deleted (3)", delivery.Title);
            Assert.Equal("• Show - 01.mkv\n• Show - 02.mkv\n• Show - 03.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenFailedBelowMinimumBatchSize_EmitsOriginalTemplatedCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                Stub<IVideo>(), isSuccessful: false, isCancelled: false, isSaved: true));

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Manual interaction needed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task SearchCompleted_WhenSuccessfulOrCancelledAndBatchingEnabled_SendsNothing()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 1);
        var (_, releaseProxy, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var video = Stub<IVideo>();
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: true, isCancelled: false));
            releaseProxy.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(
                video, isSuccessful: false, isCancelled: true));

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await service.StopAsync(CancellationToken.None);

            Assert.Empty(httpHandler.Deliveries);
        }
        finally
        {
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDeleted_WhenBatchingEnabled_DebouncesIntoSummaryCard()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var folder = Stub<IManagedFolder>();
            foreach (var fileName in new[] { "Show - 01.mkv", "Show - 02.mkv" })
            {
                var file = StubWith<IVideoFile>(new Dictionary<string, object?>
                {
                    [nameof(IVideoFile.FileName)] = fileName,
                });
                videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                    Path.Combine("Show", fileName), folder, file, Stub<IVideo>()));
            }

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(1);

            var delivery = Assert.Single(httpHandler.Deliveries);
            Assert.Equal("Video Files Deleted (2)", delivery.Title);
            Assert.Equal("• Show - 01.mkv\n• Show - 02.mkv", delivery.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDeleted_WhenBatchingEnabled_BatchesDuplicateRemovalsSeparatelyFromRealDeletes()
    {
        var fakeTime = new FakeTimeProvider();
        var config = AllEventsEnabledConfig();
        config.Batching = FileBatching(minimumBatchSize: 2);
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config, timeProvider: fakeTime);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var original = StubWith<IVideoFile>(new Dictionary<string, object?>
            {
                [nameof(IVideoFile.ID)] = 100,
                [nameof(IVideoFile.FileName)] = "Show - 01.mkv",
            });
            var folder = Stub<IManagedFolder>();
            foreach (var (id, fileName) in new[] { (1, "dup-1.mkv"), (2, "dup-2.mkv") })
            {
                var removed = StubWith<IVideoFile>(new Dictionary<string, object?>
                {
                    [nameof(IVideoFile.ID)] = id,
                    [nameof(IVideoFile.FileName)] = fileName,
                });
                var video = StubWith<IVideo>(new Dictionary<string, object?>
                {
                    [nameof(IVideo.Files)] = new[] { removed, original },
                });
                videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                    $"Drop/{fileName}", folder, removed, video));
            }

            var lastCopy = StubWith<IVideoFile>(new Dictionary<string, object?>
            {
                [nameof(IVideoFile.ID)] = 3,
                [nameof(IVideoFile.FileName)] = "gone.mkv",
            });
            videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                "Show/gone.mkv",
                folder,
                lastCopy,
                StubWith<IVideo>(new Dictionary<string, object?> { [nameof(IVideo.Files)] = new[] { lastCopy } })));

            Assert.Empty(httpHandler.Deliveries);

            fakeTime.Advance(TimeSpan.FromSeconds(15));
            await httpHandler.WaitForRequestCountAsync(2);

            Assert.Equivalent(
                new[] { "Duplicate Files Removed (2)", "Video File Deleted" },
                httpHandler.Deliveries.Select(d => d.Title).ToArray());
            var duplicateCard = Assert.Single(httpHandler.Deliveries, d => d.Title.StartsWith("Duplicate", StringComparison.Ordinal));
            Assert.Equal("• dup-1.mkv\n• dup-2.mkv", duplicateCard.FilesFieldValue);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    [Fact]
    public async Task VideoFileDeleted_WhenBatchingDisabledAndAnotherFileRemains_SendsDuplicateCardImmediately()
    {
        var config = AllEventsEnabledConfig();
        var (videoProxy, _, _, httpHandler, _, _, service) = CreateHarness(() => config);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var removed = StubWith<IVideoFile>(new Dictionary<string, object?>
            {
                [nameof(IVideoFile.ID)] = 1,
                [nameof(IVideoFile.FileName)] = "dup.mkv",
            });
            var original = StubWith<IVideoFile>(new Dictionary<string, object?>
            {
                [nameof(IVideoFile.ID)] = 2,
                [nameof(IVideoFile.FileName)] = "orig.mkv",
            });
            var video = StubWith<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Files)] = new[] { removed, original },
            });
            videoProxy.Raise(nameof(IVideoService.VideoFileDeleted), new VideoFileEventArgs(
                "Drop/dup.mkv", Stub<IManagedFolder>(), removed, video));

            await httpHandler.WaitForRequestCountAsync(1);

            Assert.Equal(["Duplicate File Removed"], httpHandler.DeliveredLabels);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            service.Dispose();
        }
    }

    private static MetiaConfiguration.BatchingConfiguration FileBatching(int minimumBatchSize) => new()
    {
        Enabled = true,
        WindowSeconds = 15,
        MaxWaitSeconds = 60,
        MinimumBatchSize = minimumBatchSize,
    };

    private static void RaiseHashed(EventRaisingProxy<IVideoService> videoProxy, int count)
    {
        var folder = Stub<IManagedFolder>();
        for (var i = 0; i < count; i++)
        {
            videoProxy.Raise(nameof(IVideoService.VideoFileHashed), CreateHashedArgs(
                folder, Stub<IVideoFile>(), Stub<IVideo>(), skipEvents: false, isNewFile: true));
        }
    }

    private static MetiaConfiguration AllEventsEnabledConfig() => new()
    {
        DiscordWebhookUrl = ValidWebhookUrl,
        EnabledEvents = new MetiaConfiguration.EnabledEventsConfiguration
        {
            ReleaseSaved = true,
            MappingFailed = true,
            VideoFileDetected = true,
            VideoFileHashed = true,
            VideoFileRelocated = true,
            VideoFileDeleted = true,
            SeriesAdded = true,
        },
    };

    private (
        EventRaisingProxy<IVideoService> VideoProxy,
        EventRaisingProxy<IVideoReleaseService> ReleaseProxy,
        EventRaisingProxy<IMetadataService> MetadataProxy,
        RecordingHttpMessageHandler HttpHandler,
        CapturingLogger<EventSubscriberService> Logger,
        NotificationTemplateProvider TemplateProvider,
        EventSubscriberService Service) CreateHarness(
            Func<MetiaConfiguration> getConfig,
            IImageManager? imageManager = null,
            TimeProvider? timeProvider = null,
            LibraryBaselineService? baseline = null,
            Func<TimeSpan, CancellationToken, Task>? delay = null,
            IPluginPackageManager? packageManager = null,
            IPluginManager? pluginManager = null,
            ISystemService? systemService = null)
    {
        var (videoProxy, videoService) = CreateEventProxy<IVideoService>();
        var (releaseProxy, releaseService) = CreateEventProxy<IVideoReleaseService>();
        var (metadataProxy, metadataService) = CreateEventProxy<IMetadataService>();

        var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
        ((ConfigServiceProxy)(object)configService).GetConfig = getConfig;
        var configProvider = new ConfigurationProvider<MetiaConfiguration>(configService);

        var tempDir = Path.Combine(Path.GetTempPath(), $"metia-service-tests-{Guid.NewGuid():N}");
        _tempDirs.Add(tempDir);
        var templateProvider = new NotificationTemplateProvider(
            Path.Combine(tempDir, "templates.json"),
            new CapturingLogger<NotificationTemplateProvider>());
        var tokenMapBuilder = new TokenMapBuilder(metadataService);

        var httpHandler = new RecordingHttpMessageHandler();
        var webhookClient = new DiscordWebhookClient(
            new HttpClient(httpHandler),
            configProvider,
            new CapturingLogger<DiscordWebhookClient>()) { DelayAsync = delay ?? Task.Delay };

        var logger = new CapturingLogger<EventSubscriberService>();
        var service = new EventSubscriberService(
            videoService,
            releaseService,
            metadataService,
            configProvider,
            templateProvider,
            tokenMapBuilder,
            webhookClient,
            logger,
            imageManager,
            timeProvider,
            baseline,
            packageManager,
            pluginManager,
            systemService);

        return (videoProxy, releaseProxy, metadataProxy, httpHandler, logger, templateProvider, service);
    }

    private static IImageManager StubImageManager(IReadOnlyDictionary<MetadataSource, string?> templates)
    {
        var proxy = DispatchProxy.Create<IImageManager, ImageManagerProxy>();
        ((ImageManagerProxy)(object)proxy).Templates = templates;
        return proxy;
    }

    private class ImageManagerProxy : DispatchProxy
    {
        public IReadOnlyDictionary<MetadataSource, string?>? Templates { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IImageManager.GetTemplateUrlForSource)
                && args is [MetadataSource source]
                && Templates is not null
                && Templates.TryGetValue(source, out var url))
            {
                return url;
            }

            return null;
        }
    }

    private static VideoFileHashedEventArgs CreateHashedArgs(
        IManagedFolder folder,
        IVideoFile videoFile,
        IVideo video,
        bool skipEvents,
        bool isNewFile) =>
        new("test.mkv", folder, videoFile, video)
        {
            UsedExistingHashes = false,
            IsNewVideo = true,
            IsNewFile = isNewFile,
            SkipEvents = skipEvents,
            Hashes = Array.Empty<IHashDigest>(),
        };

    private static VideoReleaseSearchCompletedEventArgs CreateSearchCompletedArgs(
        IVideo video,
        bool isSuccessful,
        bool isCancelled,
        bool isSaved = false) =>
        new()
        {
            IsSaved = isSaved,
            IsAutomatic = true,
            AttemptedProviders = Array.Empty<ReleaseProviderInfo>(),
            SelectedProvider = isSuccessful
                ? (ReleaseProviderInfo)RuntimeHelpers.GetUninitializedObject(typeof(ReleaseProviderInfo))
                : null,
            Video = video,
            ReleaseInfo = isSuccessful ? Stub<IReleaseInfo>() : null,
            Exception = null,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            IsCancelled = isCancelled,
        };

    private static (EventRaisingProxy<T> Proxy, T Instance) CreateEventProxy<T>() where T : class
    {
        var instance = DispatchProxy.Create<T, EventRaisingProxy<T>>();
        return ((EventRaisingProxy<T>)(object)instance, instance);
    }

    private static T Stub<T>() where T : class
    {
        var instance = DispatchProxy.Create<T, PropertyBagProxy>();
        ((PropertyBagProxy)(object)instance).DefaultStringValue = "/media/test.mkv";
        return instance;
    }

    private static IVideo VideoImportedAt(DateTime importedAtUtc)
    {
        var instance = Stub<IVideo>();
        ((PropertyBagProxy)(object)instance).Properties = new Dictionary<string, object?>
        {
            [nameof(IVideo.ImportedAt)] = importedAtUtc,
        };
        return instance;
    }

    private static IReleaseInfo ManualRelease() => ReleaseFrom("User");

    private static IReleaseInfo ReleaseFrom(string providerName)
    {
        var instance = Stub<IReleaseInfo>();
        ((PropertyBagProxy)(object)instance).Properties = new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.ProviderName)] = providerName,
        };
        return instance;
    }

    private static T StubWith<T>(IReadOnlyDictionary<string, object?> properties) where T : class
    {
        var instance = DispatchProxy.Create<T, PropertyBagProxy>();
        ((PropertyBagProxy)(object)instance).Properties = properties;
        return instance;
    }

    private sealed record RecordedDelivery(
        string Title,
        string? Description,
        int? Color,
        string? AuthorName,
        string? ThumbnailUrl,
        string? ImageUrl,
        IReadOnlyList<string> AttachmentFileNames,
        string? FilesFieldValue,
        string? TotalSizeFieldValue = null);

    private sealed class RecordingHttpMessageHandler : HttpMessageHandler
    {
        private readonly ConcurrentQueue<RecordedDelivery> _deliveries = new();
        private readonly SemaphoreSlim _deliveredSignal = new(0);
        private ManualResetEventSlim? _enteredGate;
        private ManualResetEventSlim? _pauseGate;
        private int _blockedOnce;
        private Exception? _firstRequestException;
        public ConcurrentQueue<HttpStatusCode> Responses { get; } = new();
        public int Attempts;

        public IReadOnlyList<RecordedDelivery> Deliveries => _deliveries.ToArray();

        public IReadOnlyList<string> DeliveredLabels =>
            _deliveries.Select(d => d.Description ?? d.Title).ToArray();

        public void BlockFirstRequestOn(ManualResetEventSlim enteredGate, ManualResetEventSlim pauseGate)
        {
            _enteredGate = enteredGate;
            _pauseGate = pauseGate;
        }

        public void ThrowOnFirstRequest(Exception exception) => _firstRequestException = exception;

        public async Task WaitForRequestCountAsync(int totalExpectedCount, int timeoutMs = 5000)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            while (_deliveries.Count < totalExpectedCount)
                await _deliveredSignal.WaitAsync(cts.Token);
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Attempts);
            if (Responses.TryDequeue(out var status))
                return new HttpResponseMessage(status);
            var exceptionToThrow = Interlocked.Exchange(ref _firstRequestException, null);
            if (exceptionToThrow is not null)
                throw exceptionToThrow;

            if (_pauseGate is not null && Interlocked.Exchange(ref _blockedOnce, 1) == 0)
            {
                _enteredGate?.Set();
                _pauseGate.Wait(TimeSpan.FromSeconds(5));
            }

            if (request.Content is not null)
            {
                string? jsonBody = null;
                var attachmentFileNames = new List<string>();

                if (request.Content is MultipartContent multipart)
                {
                    foreach (var part in multipart)
                    {
                        var partName = part.Headers.ContentDisposition?.Name?.Trim('"');
                        if (string.Equals(partName, "payload_json", StringComparison.Ordinal))
                        {
                            jsonBody = await part.ReadAsStringAsync(cancellationToken);
                        }
                        else if (part.Headers.ContentDisposition?.FileName?.Trim('"') is { Length: > 0 } fileName)
                        {
                            attachmentFileNames.Add(fileName);
                        }
                    }
                }
                else
                {
                    jsonBody = await request.Content.ReadAsStringAsync(cancellationToken);
                }

                if (jsonBody is not null)
                {
                    using var doc = JsonDocument.Parse(jsonBody);
                    var embed = doc.RootElement.GetProperty("embeds")[0];
                    var title = embed.TryGetProperty("title", out var titleProp) ? titleProp.GetString() ?? "" : "";
                    var description = embed.TryGetProperty("description", out var descProp) ? descProp.GetString() : null;
                    int? color = embed.TryGetProperty("color", out var colorProp) ? colorProp.GetInt32() : null;
                    var authorName = embed.TryGetProperty("author", out var authorProp) && authorProp.TryGetProperty("name", out var authorNameProp)
                        ? authorNameProp.GetString()
                        : null;
                    var thumbnailUrl = embed.TryGetProperty("thumbnail", out var thumbProp) && thumbProp.TryGetProperty("url", out var thumbUrlProp)
                        ? thumbUrlProp.GetString()
                        : null;
                    var imageUrl = embed.TryGetProperty("image", out var imgProp) && imgProp.TryGetProperty("url", out var imgUrlProp)
                        ? imgUrlProp.GetString()
                        : null;

                    string? filesFieldValue = null;
                    string? totalSizeFieldValue = null;
                    if (embed.TryGetProperty("fields", out var fieldsProp))
                    {
                        foreach (var field in fieldsProp.EnumerateArray())
                        {
                            var fieldName = field.GetProperty("name").GetString();
                            if (fieldName == "Files")
                                filesFieldValue = field.GetProperty("value").GetString();
                            else if (fieldName == "Total Size")
                                totalSizeFieldValue = field.GetProperty("value").GetString();
                        }
                    }

                    _deliveries.Enqueue(new RecordedDelivery(
                        title,
                        description,
                        color,
                        authorName,
                        thumbnailUrl,
                        imageUrl,
                        attachmentFileNames,
                        filesFieldValue,
                        totalSizeFieldValue));
                    _deliveredSignal.Release();
                }
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }

    private class ConfigServiceProxy : DispatchProxy
    {
        private static readonly ConfigurationInfo DummyInfo =
            (ConfigurationInfo)RuntimeHelpers.GetUninitializedObject(typeof(ConfigurationInfo));

        public Func<MetiaConfiguration>? GetConfig { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name switch
            {
                nameof(IConfigurationService.GetConfigurationInfo) => DummyInfo,
                nameof(IConfigurationService.Load) => GetConfig?.Invoke() ?? new MetiaConfiguration(),
                _ => null,
            };
        }
    }

    private class EventRaisingProxy<T> : DispatchProxy where T : class
    {
        private readonly Dictionary<string, Delegate?> _handlers = new();
        public Func<MethodInfo, object?>? InvokeMethod { get; set; }
        public Func<MethodInfo, object?[]?, object?>? InvokeWithArguments { get; set; }

        public bool HasSubscribers(string eventName) =>
            _handlers.TryGetValue(eventName, out var handler) && handler is not null;

        public void Raise(string eventName, object? args)
        {
            if (_handlers.TryGetValue(eventName, out var handler) && handler is not null)
                handler.DynamicInvoke(this, args);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;
            if (args is not [Delegate del])
                return InvokeWithArguments is { } invoke ? invoke(targetMethod, args) : InvokeMethod?.Invoke(targetMethod);

            if (targetMethod.Name.StartsWith("add_", StringComparison.Ordinal))
            {
                var eventName = targetMethod.Name["add_".Length..];
                _handlers[eventName] = Delegate.Combine(_handlers.GetValueOrDefault(eventName), del);
            }
            else if (targetMethod.Name.StartsWith("remove_", StringComparison.Ordinal))
            {
                var eventName = targetMethod.Name["remove_".Length..];
                _handlers[eventName] = Delegate.Remove(_handlers.GetValueOrDefault(eventName), del);
            }

            return null;
        }
    }

    private class PropertyBagProxy : DispatchProxy
    {
        public IReadOnlyDictionary<string, object?>? Properties { get; set; }
        public string? DefaultStringValue { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            if (Properties is not null && targetMethod.Name.StartsWith("get_", StringComparison.Ordinal))
            {
                var propertyName = targetMethod.Name["get_".Length..];
                if (Properties.TryGetValue(propertyName, out var value))
                    return value;
            }

            if (DefaultStringValue is not null && targetMethod.ReturnType == typeof(string))
                return DefaultStringValue;

            if (targetMethod.ReturnType.IsGenericType &&
                targetMethod.ReturnType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                return Array.CreateInstance(targetMethod.ReturnType.GetGenericArguments()[0], 0);
            }

            return targetMethod.ReturnType.IsValueType
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
        }

        public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}
