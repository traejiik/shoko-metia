using Shoko.Abstractions.Metadata.Enums;
using Metia.Configuration;
using Metia.Discord;
using Metia.Services;
using Metia.Templates;

namespace Metia.Tests.Services;

public class NotificationBatcherTests
{
    [Fact]
    public void Add_SingleEpisodeBelowMinimumBatchSize_FlushesOriginalEnvelopeAfterWindow()
    {
        var timeProvider = new FakeTimeProvider();
        var emitted = new List<NotificationEnvelope>();
        var batchFormatCalls = 0;
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            emitted.Add,
            items =>
            {
                batchFormatCalls++;
                return CreateEnvelope($"Batched {items.Count}");
            },
            timeProvider);

        var settings = new MetiaConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        var single = CreateEnvelope("Single Episode 1");
        batcher.Add(CreateItem(seriesId: 10, episodeNumber: 1, single), settings);

        timeProvider.Advance(TimeSpan.FromSeconds(14));
        Assert.Empty(emitted);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        Assert.Same(single, Assert.Single(emitted));
        Assert.Equal(0, batchFormatCalls);
    }

    [Fact]
    public void Add_MultipleEpisodesForSameSeries_ResetsDebounceWindowAndEmitsOneBatch()
    {
        var timeProvider = new FakeTimeProvider();
        var emitted = new List<NotificationEnvelope>();
        IReadOnlyList<EpisodeBatchItem>? formattedItems = null;
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            emitted.Add,
            items =>
            {
                formattedItems = items;
                return CreateEnvelope($"Batched {items.Count}");
            },
            timeProvider);

        var settings = new MetiaConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        batcher.Add(CreateItem(seriesId: 42, episodeNumber: 1), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(10));
        Assert.Empty(emitted);

        batcher.Add(CreateItem(seriesId: 42, episodeNumber: 2), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(10));
        Assert.Empty(emitted);

        batcher.Add(CreateItem(seriesId: 42, episodeNumber: 3), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(14));
        Assert.Empty(emitted);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        var envelope = Assert.Single(emitted);
        Assert.Equal("Batched 3", envelope.Payload.Embeds![0].Title);
        Assert.NotNull(formattedItems);
        Assert.Equal(3, formattedItems.Count);
    }

    [Fact]
    public void Add_SeparateSeries_BatchAndFlushIndependently()
    {
        var timeProvider = new FakeTimeProvider();
        var emitted = new List<NotificationEnvelope>();
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            emitted.Add,
            items => CreateEnvelope($"Series {items[0].SeriesId}: {items.Count}"),
            timeProvider);

        var settings = new MetiaConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 10,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        batcher.Add(CreateItem(seriesId: 1, episodeNumber: 1), settings);
        batcher.Add(CreateItem(seriesId: 1, episodeNumber: 2), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(6));

        batcher.Add(CreateItem(seriesId: 2, episodeNumber: 1), settings);
        batcher.Add(CreateItem(seriesId: 2, episodeNumber: 2), settings);

        timeProvider.Advance(TimeSpan.FromSeconds(4));
        var first = Assert.Single(emitted);
        Assert.Equal("Series 1: 2", first.Payload.Embeds![0].Title);

        timeProvider.Advance(TimeSpan.FromSeconds(6));
        Assert.Equal(2, emitted.Count);
        Assert.Equal("Series 2: 2", emitted[1].Payload.Embeds![0].Title);
    }

    [Fact]
    public void Add_ContinuousArrivals_ForcesFlushAtMaxWaitSecondsCeiling()
    {
        var timeProvider = new FakeTimeProvider();
        var emitted = new List<NotificationEnvelope>();
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            emitted.Add,
            items => CreateEnvelope($"Batched {items.Count}"),
            timeProvider);

        var settings = new MetiaConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 10,
            MaxWaitSeconds = 25,
            MinimumBatchSize = 2,
        };

        // Arrive at t=0, 8, 16, 24 — each resets the 10s debounce past t=25, so MaxWaitSeconds must trigger at t=25.
        batcher.Add(CreateItem(seriesId: 99, episodeNumber: 1), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(8));
        batcher.Add(CreateItem(seriesId: 99, episodeNumber: 2), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(8));
        batcher.Add(CreateItem(seriesId: 99, episodeNumber: 3), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(8));
        batcher.Add(CreateItem(seriesId: 99, episodeNumber: 4), settings);

        Assert.Empty(emitted);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        var envelope = Assert.Single(emitted);
        Assert.Equal("Batched 4", envelope.Payload.Embeds![0].Title);
    }

    [Fact]
    public void Add_FiftyItemsSafetyCap_FlushesImmediatelyAndStartsFreshBatch()
    {
        var timeProvider = new FakeTimeProvider();
        var emitted = new List<NotificationEnvelope>();
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            emitted.Add,
            items => CreateEnvelope($"Batched {items.Count}"),
            timeProvider);

        var settings = new MetiaConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        for (var i = 1; i <= NotificationBatcher<EpisodeBatchItem>.MaxBatchSize; i++)
            batcher.Add(CreateItem(seriesId: 50, episodeNumber: i), settings);

        var firstBatch = Assert.Single(emitted);
        Assert.Equal("Batched 50", firstBatch.Payload.Embeds![0].Title);

        var item51 = CreateEnvelope("Single Episode 51");
        batcher.Add(CreateItem(seriesId: 50, episodeNumber: 51, item51), settings);
        Assert.Single(emitted);

        timeProvider.Advance(TimeSpan.FromSeconds(15));
        Assert.Equal(2, emitted.Count);
        Assert.Same(item51, emitted[1]);
    }

    [Fact]
    public void FlushAll_DrainsPendingBatchesRespectingMinimumBatchSize()
    {
        var timeProvider = new FakeTimeProvider();
        var emitted = new List<NotificationEnvelope>();
        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            emitted.Add,
            items => CreateEnvelope($"Batched {items[0].SeriesId}: {items.Count}"),
            timeProvider);

        var settings = new MetiaConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        var singleSeries2 = CreateEnvelope("Single Series 2");
        batcher.Add(CreateItem(seriesId: 1, episodeNumber: 1), settings);
        batcher.Add(CreateItem(seriesId: 1, episodeNumber: 2), settings);
        batcher.Add(CreateItem(seriesId: 2, episodeNumber: 1, singleSeries2), settings);

        batcher.FlushAll();

        Assert.Equal(2, emitted.Count);
        Assert.Contains(emitted, e => e.Payload.Embeds![0].Title == "Batched 1: 2");
        Assert.Contains(emitted, e => ReferenceEquals(e, singleSeries2));

        // Advancing time later should not double-emit.
        timeProvider.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(2, emitted.Count);
    }

    [Fact]
    public void Dispose_CancelsPendingTimersAndIgnoresLateAdds()
    {
        var timeProvider = new FakeTimeProvider();
        var emitted = new List<NotificationEnvelope>();
        var batcher = new NotificationBatcher<EpisodeBatchItem>(
            emitted.Add,
            items => CreateEnvelope($"Batched {items.Count}"),
            timeProvider);

        var settings = new MetiaConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        batcher.Add(CreateItem(seriesId: 10, episodeNumber: 1), settings);
        batcher.Dispose();

        batcher.Add(CreateItem(seriesId: 10, episodeNumber: 2), settings);
        timeProvider.Advance(TimeSpan.FromSeconds(60));

        Assert.Empty(emitted);
    }

    [Fact]
    public async Task FlushAll_WaitsForInFlightTimerEmitBeforeReturning()
    {
        var timeProvider = new FakeTimeProvider();
        var emitted = new List<NotificationEnvelope>();
        using var formatEntered = new ManualResetEventSlim(false);
        using var allowFormatFinish = new ManualResetEventSlim(false);

        using var batcher = new NotificationBatcher<EpisodeBatchItem>(
            emitted.Add,
            items =>
            {
                formatEntered.Set();
                Assert.True(allowFormatFinish.Wait(TimeSpan.FromSeconds(5)));
                return CreateEnvelope($"Batched {items.Count}");
            },
            timeProvider);

        var settings = new MetiaConfiguration.BatchingConfiguration
        {
            Enabled = true,
            WindowSeconds = 15,
            MaxWaitSeconds = 60,
            MinimumBatchSize = 2,
        };

        batcher.Add(CreateItem(seriesId: 15, episodeNumber: 1), settings);
        batcher.Add(CreateItem(seriesId: 15, episodeNumber: 2), settings);

        var advanceTask = Task.Run(() => timeProvider.Advance(TimeSpan.FromSeconds(15)));
        Assert.True(formatEntered.Wait(TimeSpan.FromSeconds(5)));

        var flushTask = Task.Run(() => batcher.FlushAll());
        Assert.NotSame(flushTask, await Task.WhenAny(flushTask, Task.Delay(50)));

        allowFormatFinish.Set();
        await advanceTask;
        await flushTask;

        Assert.Single(emitted);
    }

    private static EpisodeBatchItem CreateItem(int seriesId, int episodeNumber, NotificationEnvelope? single = null) =>
        new(
            seriesId,
            [(EpisodeType.Episode, episodeNumber)],
            1_000_000,
            "SubsPlease",
            "1080p",
            new Dictionary<string, string?> { ["series.title"] = $"Series {seriesId}" },
            null,
            null,
            single ?? CreateEnvelope($"Single {seriesId}-{episodeNumber}"));

    private static NotificationEnvelope CreateEnvelope(string title) =>
        new(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = title }] });
}
