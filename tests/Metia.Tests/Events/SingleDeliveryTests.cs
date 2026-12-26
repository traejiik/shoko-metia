using System.Net;
using Metia.History;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Services;

namespace Metia.Tests.Services;

public partial class EventSubscriberServiceTests
{
    private NotificationHistoryStore OpenHistory(FakeTimeProvider clock)
    {
        var directory = Directory.CreateTempSubdirectory("metia-delivery-").FullName;
        _tempDirs.Add(directory);
        return new NotificationHistoryStore(Path.Combine(directory, "history.db3"),
            new CapturingLogger<NotificationHistoryStore>(), clock);
    }

    private static LibraryBaselineService StartHistory(NotificationHistoryStore db, FakeTimeProvider clock)
    {
        var result = new LibraryBaselineService(db, () => [], clock, new CapturingLogger<LibraryBaselineService>());
        clock.Advance(TimeSpan.FromMinutes(1));
        return result;
    }

    private static IVideo ImportedVideo(FakeTimeProvider clock, int id) => StubWith<IVideo>(new Dictionary<string, object?>
    {
        [nameof(IVideo.LocalID)] = id,
        [nameof(IVideo.ImportedAt)] = clock.GetUtcNow().UtcDateTime,
    });

    private static long Rows(NotificationHistoryStore db, string table) =>
        db.Run(s => (long)s.Scalar($"SELECT COUNT(*) FROM {table}")!, false);

    [Fact]
    public async Task Rescan_WithExistingRelease_DoesNotRearmMatchedVideo()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var config = AllEventsEnabledConfig();
        var baseline = StartHistory(db, clock);
        var release = ManualRelease();
        var video = StubWith<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.LocalID)] = 1,
            [nameof(IVideo.ImportedAt)] = clock.GetUtcNow().UtcDateTime.AddDays(-1),
            [nameof(IVideo.ReleaseInfo)] = release,
            [nameof(IVideo.IsRecognized)] = true,
        });
        baseline.Observe(video, new(Lifecycle.Matched, Eligible: false));
        var (_, events, _, http, _, _, service) = CreateHarness(() => config, timeProvider: clock, baseline: baseline);
        using var lifetime = service;
        await service.StartAsync(default);

        events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, false, false, true));
        events.Raise(nameof(IVideoReleaseService.ReleaseSaved), new Shoko.Abstractions.Video.Events.VideoReleaseSavedEventArgs
        {
            Video = video,
            ReleaseInfo = release,
        });
        await service.StopAsync(default);

        Assert.Empty(http.Deliveries);
        Assert.Equal("Matched", db.Run(s => s.Scalar("SELECT state FROM observations WHERE subject='video:1'"), false));
    }

    [Fact]
    public async Task BatchedDelivery_PruningMembersDoesNotRestartTheHttpAttemptBudget()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var config = AllEventsEnabledConfig();
        config.Batching = new() { Enabled = true, MinimumBatchSize = 2 };
        var baseline = StartHistory(db, clock);
        var videos = Enumerable.Range(1, 6).Select(id => ImportedVideo(clock, id)).ToArray();
        var resolved = 0;
        var (_, events, _, http, _, _, service) = CreateHarness(() => config, timeProvider: clock,
            baseline: baseline, delay: (_, _) =>
            {
                baseline.Observe(videos[resolved++], new(Lifecycle.Matched, "episode"));
                return Task.CompletedTask;
            });
        using var lifetime = service;
        await service.StartAsync(default);

        for (var i = 0; i < 5; i++)
            http.Responses.Enqueue(HttpStatusCode.TooManyRequests);
        foreach (var video in videos)
            events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, false, false, true));
        await service.StopAsync(default);

        Assert.Equal(4, http.Attempts);
        Assert.Empty(http.Deliveries);
        Assert.Equal(0, Rows(db, "pending"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReimportNotifications_RespectSettingAfterARepeatedFailedSearch(bool notifyReimports)
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var config = AllEventsEnabledConfig();
        config.NotificationBehaviour.NotifyReimports = notifyReimports;
        var baseline = StartHistory(db, clock);
        var video = ImportedVideo(clock, 1);
        baseline.Observe(video, new(Lifecycle.Removed));
        baseline.RecordNewVideo(video);
        var (_, events, _, http, _, _, service) = CreateHarness(() => config, timeProvider: clock, baseline: baseline);
        using var lifetime = service;
        await service.StartAsync(default);

        for (var i = 0; i < 2; i++)
            events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, false, false, true));
        await http.WaitForRequestCountAsync(1);
        events.Raise(nameof(IVideoReleaseService.ReleaseSaved), new Shoko.Abstractions.Video.Events.VideoReleaseSavedEventArgs
        {
            Video = video,
            ReleaseInfo = ManualRelease(),
        });
        await service.StopAsync(default);

        Assert.Equal(notifyReimports ? 2 : 1, http.Deliveries.Count);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(120)]
    [InlineData(1440)]
    public async Task Lifecycle_DelayedResolutionSendsExactlyOneMatch(int minutes)
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var (_, events, _, http, _, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock,
            baseline: StartHistory(db, clock));
        using var lifetime = service;
        await service.StartAsync(default);
        var video = ImportedVideo(clock, 1);
        events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, false, false, true));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (Rows(db, "pending") != 0)
            await Task.Delay(5, deadline.Token);
        clock.Advance(TimeSpan.FromMinutes(minutes));
        for (var i = 0; i < 2; i++)
            events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, true, false, true));
        await service.StopAsync(default);
        Assert.Equal(2, http.Deliveries.Count);
    }

    [Fact]
    public async Task BatchedDelivery_ResolutionRemovesOnlyObsoleteMemberBeforeRetry()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var config = AllEventsEnabledConfig();
        config.Batching = new() { Enabled = true, MinimumBatchSize = 2 };
        var baseline = StartHistory(db, clock);
        var resolved = ImportedVideo(clock, 1);
        var unresolved = ImportedVideo(clock, 2);
        var (_, events, _, http, _, _, service) = CreateHarness(() => config, timeProvider: clock,
            baseline: baseline, delay: (_, _) =>
            {
                baseline.Observe(resolved, new(Lifecycle.Matched, "episode"));
                return Task.CompletedTask;
            });
        using var lifetime = service;
        await service.StartAsync(default);

        http.Responses.Enqueue(HttpStatusCode.ServiceUnavailable);
        foreach (var video in new[] { resolved, unresolved })
            events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, false, false, true));
        await service.StopAsync(default);

        Assert.Single(http.Deliveries);
        Assert.Equal(2, http.Attempts);
        Assert.Equal(1, Rows(db, "receipts"));
        Assert.Equal(0, Rows(db, "pending"));
        Assert.True(db.WasDelivered(new(123456789012345678, null, "MappingFailed", "video:2", 1)));
    }

    [Fact]
    public async Task BatchedDelivery_RefreshedMatchesRetryAndConfirmEveryMember()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var config = AllEventsEnabledConfig();
        config.Batching = new() { Enabled = true, MinimumBatchSize = 2 };
        var (videos, events, _, http, _, _, service) = CreateHarness(() => config, timeProvider: clock,
            baseline: StartHistory(db, clock), delay: (_, _) => Task.CompletedTask);
        using var lifetime = service;
        var imported = clock.GetUtcNow().UtcDateTime;
        var series = BatchSeries(55, 777, "Fool Night");
        videos.InvokeWithArguments = (method, args) =>
            method.Name == nameof(IVideoService.GetVideoByID) && args is [int id] ? BatchVideo(id, 777, series, id, imported) : null;
        await service.StartAsync(default);

        http.Responses.Enqueue(HttpStatusCode.ServiceUnavailable);
        foreach (var id in new[] { 1, 2, 1 })
            RaiseManualMatch(events, BatchVideo(id, 777, null, null, imported));
        Assert.Equal(2, Rows(db, "pending"));
        await service.StopAsync(default);

        Assert.Equal("2 Episodes Matched", Assert.Single(http.Deliveries).Description);
        Assert.Equal(2, http.Attempts);
        Assert.Equal(2, Rows(db, "receipts"));
        Assert.Equal(0, Rows(db, "pending"));
    }

    [Fact]
    public async Task BatchedDelivery_SplitPostsConfirmIndependently()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var config = AllEventsEnabledConfig();
        config.Batching = new() { Enabled = true, MinimumBatchSize = 2 };
        var (_, events, _, http, _, _, service) = CreateHarness(() => config, timeProvider: clock,
            baseline: StartHistory(db, clock), delay: (_, _) => Task.CompletedTask);
        using var lifetime = service;
        await service.StartAsync(default);

        http.Responses.Enqueue(HttpStatusCode.Forbidden);
        for (var id = 1; id <= 52; id++)
            events.Raise(nameof(IVideoReleaseService.SearchCompleted),
                CreateSearchCompletedArgs(ImportedVideo(clock, id), false, false, true));
        await service.StopAsync(default);

        Assert.Single(http.Deliveries);
        Assert.Equal(2, Rows(db, "receipts"));
        Assert.Equal(0, Rows(db, "pending"));
        Assert.True(db.WasDelivered(new(123456789012345678, null, "MappingFailed", "video:52", 1)));
        Assert.False(db.WasDelivered(new(123456789012345678, null, "MappingFailed", "video:1", 1)));
    }

    [Fact]
    public async Task BatchedDelivery_ConfirmsOnlyAcceptedMembers()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var config = AllEventsEnabledConfig();
        config.Batching = new() { Enabled = true, WindowSeconds = 5, MinimumBatchSize = 2 };
        var (_, events, _, http, _, _, service) = CreateHarness(() => config, timeProvider: clock,
            baseline: StartHistory(db, clock), delay: (_, _) => Task.CompletedTask);
        using var lifetime = service;
        await service.StartAsync(default);

        void Raise(int id) => events.Raise(nameof(IVideoReleaseService.SearchCompleted),
            CreateSearchCompletedArgs(ImportedVideo(clock, id), false, false, true));

        http.Responses.Enqueue(HttpStatusCode.Forbidden);
        Raise(1);
        Raise(1);
        Raise(2);
        Assert.Equal(2, Rows(db, "pending"));
        clock.Advance(TimeSpan.FromSeconds(5));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (Rows(db, "pending") != 0)
            await Task.Delay(5, deadline.Token);
        Assert.Equal(0, Rows(db, "receipts"));

        Raise(1);
        Raise(2);
        Raise(3);
        Raise(3);
        await service.StopAsync(default);
        Assert.Single(http.Deliveries);
        Assert.Equal(3, Rows(db, "receipts"));
        Assert.Equal(0, Rows(db, "pending"));
    }

    [Fact]
    public async Task SingleDelivery_FailedSendCanRepeatThenSuccessSuppressesConcurrentCopies()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var baseline = StartHistory(db, clock);
        var (_, events, _, http, logger, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock, baseline: baseline);
        using var lifetime = service;
        await service.StartAsync(default);
        var video = ImportedVideo(clock, 77);
        void Raise() => events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, true, false, true));
        http.ThrowOnFirstRequest(new InvalidOperationException("transport failure"));
        Raise();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!logger.Entries.Any(e => e.Level == LogLevel.Error))
            await Task.Delay(5, timeout.Token);
        Parallel.For(0, 100, _ => Raise());
        await service.StopAsync(default);
        Assert.Single(http.Deliveries);
        Assert.True(db.WasDelivered(new(123456789012345678, null, "Matched", "video:77", 1)));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 4)]
    public async Task SingleDelivery_RepeatedMappingFailures_OnlyOneAcceptedPost(bool exhaustFirst, int attempts)
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 13, 20, 16, 0, TimeSpan.Zero));
        using var db = OpenHistory(clock);
        var (_, events, _, http, logger, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock,
            baseline: StartHistory(db, clock), delay: (_, _) => Task.CompletedTask);
        using var lifetime = service;
        await service.StartAsync(default);
        var video = ImportedVideo(clock, 18452);
        if (exhaustFirst)
            for (var i = 0; i < 3; i++)
                http.Responses.Enqueue(HttpStatusCode.ServiceUnavailable);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        for (var i = 0; i < 4; i++)
        {
            events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, false, false, true));
            while (Rows(db, "pending") != 0)
                await Task.Delay(5, deadline.Token);
            Assert.Equal(exhaustFirst && i == 0 ? 0 : 1, Rows(db, "receipts"));
            clock.Advance(TimeSpan.FromMinutes(30));
        }
        await service.StopAsync(default);
        Assert.Single(http.Deliveries);
        Assert.Equal(attempts, http.Attempts);
        Assert.Equal(exhaustFirst ? 2 : 3, logger.Entries.Count(x => x.Message.Contains("reason=duplicate")));
    }

    [Fact]
    public async Task SingleDelivery_DisabledRemovalStillRearmsSeriesAdded()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var (_, _, events, http, _, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock,
            baseline: StartHistory(db, clock));
        using var lifetime = service;
        await service.StartAsync(default);
        var series = StubWith<IShokoSeries>(new Dictionary<string, object?> { [nameof(IShokoSeries.LocalID)] = 2 });
        void Add() => events.Raise(nameof(IMetadataService.SeriesAdded), new SeriesInfoUpdatedEventArgs(series, UpdateReason.Added));
        Add();
        await http.WaitForRequestCountAsync(1);
        events.Raise(nameof(IMetadataService.SeriesRemoved), new SeriesInfoUpdatedEventArgs(series, UpdateReason.Removed));
        Add();
        await service.StopAsync(default);
        Assert.Equal(2, http.Deliveries.Count);
    }

    [Fact]
    public async Task SingleDelivery_FormattingExceptionReleasesReservation()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var (_, events, _, http, logger, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock,
            baseline: StartHistory(db, clock));
        using var lifetime = service;
        await service.StartAsync(default);
        var malformed = ImportedVideo(clock, 1);
        var properties = (Dictionary<string, object?>)((PropertyBagProxy)(object)malformed).Properties!;
        properties[nameof(IVideo.Files)] = "unexpected type";
        events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(malformed, true, false, true));
        Assert.Contains(logger.Entries, x => x.Level == LogLevel.Error && x.Message.Contains("handling"));
        Assert.Equal(0, Rows(db, "pending"));
        events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(ImportedVideo(clock, 1), true, false, true));
        await service.StopAsync(default);
        Assert.Single(http.Deliveries);
        Assert.Equal(1, Rows(db, "receipts"));
    }

    [Fact]
    public async Task SingleDelivery_DroppedWriteCanBeSubmittedAgain()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var (_, events, _, http, logger, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock,
            baseline: StartHistory(db, clock));
        using var lifetime = service;
        using var entered = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        http.BlockFirstRequestOn(entered, resume);
        await service.StartAsync(default);
        void Raise(int id) => events.Raise(nameof(IVideoReleaseService.SearchCompleted),
            CreateSearchCompletedArgs(ImportedVideo(clock, id), false, false, true));
        Raise(1);
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            for (var i = 2; i <= 258; i++)
                Raise(i);
            Assert.Single(logger.Entries, x => x.Message.Contains("queue full or closed"));
            Assert.Equal(257, Rows(db, "pending"));
        }
        finally
        {
            resume.Set();
        }
        await http.WaitForRequestCountAsync(257);
        Raise(258);
        await service.StopAsync(default);
        Assert.Equal(258, http.Deliveries.Count);
        Assert.Equal(0, Rows(db, "pending"));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, 2, 1)]
    [InlineData(HttpStatusCode.Unauthorized, 1, 0)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 3, 0)]
    public async Task SingleDelivery_ConfirmsOnlyAcceptedAttempts(HttpStatusCode status, int attempts, int receipts)
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var (_, events, _, http, _, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock,
            baseline: StartHistory(db, clock), delay: (_, _) => Task.CompletedTask);
        using var lifetime = service;
        await service.StartAsync(default);
        http.Responses.Enqueue(status);
        if (status == HttpStatusCode.ServiceUnavailable)
        {
            http.Responses.Enqueue(status);
            http.Responses.Enqueue(status);
        }
        events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(ImportedVideo(clock, 1), false, false, true));
        await service.StopAsync(default);
        Assert.Equal(attempts, http.Attempts);
        Assert.Equal(receipts, Rows(db, "receipts"));
        Assert.Equal(0, Rows(db, "pending"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SingleDelivery_ObsoleteRetryIsSkipped(bool destinationChanged)
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var config = AllEventsEnabledConfig();
        var baseline = StartHistory(db, clock);
        var video = ImportedVideo(clock, 1);
        var (_, events, _, http, logger, _, service) = CreateHarness(() => config, timeProvider: clock,
            baseline: baseline, delay: (_, _) =>
            {
                if (destinationChanged)
                    config.DiscordWebhookUrl = null;
                else
                    baseline.Observe(video, new(Lifecycle.Matched, "episode"));
                return Task.CompletedTask;
            });
        using var lifetime = service;
        await service.StartAsync(default);
        http.Responses.Enqueue(HttpStatusCode.ServiceUnavailable);
        events.Raise(nameof(IVideoReleaseService.SearchCompleted), CreateSearchCompletedArgs(video, false, false, true));
        await service.StopAsync(default);
        Assert.Equal(1, http.Attempts);
        Assert.Equal(0, Rows(db, "pending"));
        Assert.Equal(0, Rows(db, "receipts"));
        Assert.DoesNotContain(logger.Entries, x => x.Level == LogLevel.Error);
    }

    [Fact]
    public async Task SingleDelivery_RetryWaitDoesNotBlockAnotherVideoAndShutdownReleasesOwner()
    {
        var clock = new FakeTimeProvider();
        using var db = OpenHistory(clock);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (_, events, _, http, _, _, service) = CreateHarness(() => AllEventsEnabledConfig(), timeProvider: clock,
            baseline: StartHistory(db, clock), delay: (_, token) =>
            {
                waiting.TrySetResult();
                return Task.Delay(Timeout.Infinite, token);
            });
        using var lifetime = service;
        await service.StartAsync(default);
        http.Responses.Enqueue(HttpStatusCode.ServiceUnavailable);
        void Raise(int id) => events.Raise(nameof(IVideoReleaseService.SearchCompleted),
            CreateSearchCompletedArgs(ImportedVideo(clock, id), false, false, true));
        Raise(1);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Raise(1);
        Raise(2);
        await http.WaitForRequestCountAsync(1);
        using var deadline = new CancellationTokenSource(100);
        await service.StopAsync(deadline.Token);
        await service.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(2, http.Attempts);
        Assert.Equal(0, Rows(db, "pending"));
        Assert.Equal(1, Rows(db, "receipts"));
    }
}
