using System.Reflection;
using System.Runtime.CompilerServices;
using Shoko.Abstractions.FileSystem;
using Shoko.Abstractions.FileSystem.Services;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Release;
using Metia.Discord;
using Metia.Services;
using Metia.Templates;

namespace Metia.Tests.Discord;

public class DiscordEmbedFormatterTests
{
    [Fact]
    public void FormatVideoFileDetected_ReturnsBlueEnvelopeWithFilePathAndFolder()
    {
        var folder = Stub<IManagedFolder>(new Dictionary<string, object?>
        {
            [nameof(IManagedFolder.Name)] = "Anime Drop",
        });
        var entry = new FileSystemEntry(Stub<IFileSystem>(), "/media/incoming/episode01.mkv", isDirectory: false);
        var args = new VideoFileDetectedEventArgs("incoming/episode01.mkv", entry, folder);

        var envelope = DiscordEmbedFormatter.FormatVideoFileDetected(args);

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Video File Detected", embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        Assert.Equal("Metia", embed.Author?.Name);
        Assert.Equal(DiscordEmbedFormatter.DefaultAuthorIconUrl, embed.Author?.IconUrl);
        Assert.Equal("Metia", embed.Footer?.Text);
        AssertField(embed, "File", "episode01.mkv");
        AssertField(embed, "Path", args.RelativePath);
        AssertField(embed, "Folder", "Anime Drop", expectedInline: true);
    }

    [Fact]
    public void FormatVideoFileHashed_ReturnsBlueEnvelopeWithFileSizeAndEd2k()
    {
        var folder = Stub<IManagedFolder>();
        var file = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.FileName)] = "hashed-ep.mkv",
            [nameof(IVideoFile.Path)] = "/media/hashed-ep.mkv",
            [nameof(IVideoFile.Size)] = 524_288_000L, // 500 MB
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.ED2K)] = "11223344AABBCCDD",
        });
        var args = new VideoFileHashedEventArgs("hashed-ep.mkv", folder, file, video)
        {
            UsedExistingHashes = false,
            IsNewVideo = true,
            IsNewFile = true,
            SkipEvents = false,
            Hashes = Array.Empty<IHashDigest>(),
        };

        var envelope = DiscordEmbedFormatter.FormatVideoFileHashed(args, "Custom Node");

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Video File Hashed", embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        Assert.Equal("Custom Node", embed.Author?.Name);
        Assert.Equal("Metia", embed.Footer?.Text);
        AssertField(embed, "File", "hashed-ep.mkv");
        AssertField(embed, "Size", "500 MB", expectedInline: true);
        AssertField(embed, "ED2K", "11223344AABBCCDD", expectedInline: true);
    }

    [Fact]
    public void FormatVideoFileRelocated_ReturnsYellowEnvelopeWithFromAndToPaths()
    {
        var folder = Stub<IManagedFolder>();
        var file = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.Path)] = "/media/Series/ep01.mkv",
        });
        var args = new VideoFileRelocatedEventArgs(
            "Series/ep01.mkv",
            folder,
            "incoming/ep01.mkv",
            folder,
            file,
            Stub<IVideo>(),
            [],
            [],
            []);

        var envelope = DiscordEmbedFormatter.FormatVideoFileRelocated(args);

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Video File Relocated", embed.Title);
        Assert.Equal(0xFEE75C, embed.Color);
        Assert.Equal("Metia", embed.Author?.Name);
        Assert.Equal("Metia", embed.Footer?.Text);
        AssertField(embed, "From", args.PreviousRelativePath);
        AssertField(embed, "To", args.RelativePath);
    }

    [Fact]
    public void FormatVideoFileDeleted_ReturnsRedEnvelopeWithFileAndPath()
    {
        var folder = Stub<IManagedFolder>();
        var file = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.FileName)] = "deleted-ep.mkv",
            [nameof(IVideoFile.Path)] = "/media/Series/deleted-ep.mkv",
        });
        var args = new VideoFileEventArgs("Series/deleted-ep.mkv", folder, file, Stub<IVideo>());

        var envelope = DiscordEmbedFormatter.FormatVideoFileDeleted(args, keptCopy: null);

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Video File Deleted", embed.Title);
        Assert.Equal(0xED4245, embed.Color);
        Assert.Equal("Metia", embed.Author?.Name);
        Assert.Equal("Metia", embed.Footer?.Text);
        AssertField(embed, "File", "deleted-ep.mkv");
        AssertField(embed, "Path", args.RelativePath);
    }

    [Fact]
    public void FormatReleaseDeleted_WithVideo_ReturnsAmberEnvelopeWithAllDetails()
    {
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.EarliestKnownName)] = "deleted-ep.mkv",
            [nameof(IVideo.ED2K)] = "ABCDEF0123456789",
            [nameof(IVideo.Size)] = 1_073_741_824L,
        });
        var releaseInfo = Stub<IReleaseInfo>(new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.ProviderName)] = "AniDB",
            [nameof(IReleaseInfo.ReleaseURI)] = "anidb://file/123",
            [nameof(IReleaseInfo.Group)] = Stub<IReleaseGroup>(new Dictionary<string, object?>
            {
                [nameof(IReleaseGroup.Name)] = "SubsPlease",
            }),
        });

        var envelope = DiscordEmbedFormatter.FormatReleaseDeleted(
            new VideoReleaseDeletedEventArgs { Video = video, ReleaseInfo = releaseInfo, NewReleaseInfo = null });

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Release Deleted", embed.Title);
        Assert.Equal(0xE67E22, embed.Color);
        AssertField(embed, "File", "deleted-ep.mkv");
        AssertField(embed, "ED2K", "ABCDEF0123456789", expectedInline: true);
        AssertField(embed, "Size", TokenMapBuilder.FormatFileSize(1_073_741_824L), expectedInline: true);
        AssertField(embed, "Release Group", "SubsPlease", expectedInline: true);
        AssertField(embed, "Provider", "AniDB", expectedInline: true);
        AssertField(embed, "Release URI", "anidb://file/123");
    }

    [Fact]
    public void FormatReleaseDeleted_WithNullVideo_FallsBackToOriginalFilenameWithoutThrowing()
    {
        var releaseInfo = Stub<IReleaseInfo>(new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.ProviderName)] = "AniDB",
            [nameof(IReleaseInfo.OriginalFilename)] = "[Group] Original.mkv",
        });

        var envelope = DiscordEmbedFormatter.FormatReleaseDeleted(
            new VideoReleaseDeletedEventArgs { Video = null, ReleaseInfo = releaseInfo, NewReleaseInfo = null });

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Release Deleted", embed.Title);
        AssertField(embed, "File", "[Group] Original.mkv");
        AssertField(embed, "Provider", "AniDB", expectedInline: true);
        Assert.DoesNotContain(embed.Fields!, f => f.Name is "Path" or "ED2K" or "Size");
    }

    [Fact]
    public void FormatReleaseDeleted_WithDistinctRelativePath_IncludesPathFieldAndOmitsWhenEqual()
    {
        var nestedFile = StubFile(id: 1, fileName: "ep01.mkv", relativePath: "Anime/Show/ep01.mkv");
        var nestedVideo = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Files)] = new[] { nestedFile },
        });
        var nestedEmbed = Assert.Single(DiscordEmbedFormatter.FormatReleaseDeleted(
            new VideoReleaseDeletedEventArgs { Video = nestedVideo, ReleaseInfo = Stub<IReleaseInfo>(), NewReleaseInfo = null }).Payload.Embeds!);
        AssertField(nestedEmbed, "File", "ep01.mkv");
        AssertField(nestedEmbed, "Path", "Anime/Show/ep01.mkv");

        var rootFile = StubFile(id: 2, fileName: "ep02.mkv", relativePath: "ep02.mkv");
        var rootVideo = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Files)] = new[] { rootFile },
        });
        var rootEmbed = Assert.Single(DiscordEmbedFormatter.FormatReleaseDeleted(
            new VideoReleaseDeletedEventArgs { Video = rootVideo, ReleaseInfo = Stub<IReleaseInfo>(), NewReleaseInfo = null }).Payload.Embeds!);
        AssertField(rootEmbed, "File", "ep02.mkv");
        Assert.DoesNotContain(rootEmbed.Fields!, f => f.Name == "Path");
    }

    [Fact]
    public void FormatSeriesRemoved_ReturnsRedEnvelopeWithTitleYearTypeAndShokoId()
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Frieren",
            [nameof(IShokoSeries.AirDate)] = new PartialDateOnly(new DateTime(2023, 9, 29)),
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.LocalID)] = 42,
        });

        var envelope = DiscordEmbedFormatter.FormatSeriesRemoved(
            new SeriesInfoUpdatedEventArgs(series, UpdateReason.Removed));

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Series Removed", embed.Title);
        Assert.Equal(0xED4245, embed.Color);
        AssertField(embed, "Series", "Frieren (2023)");
        AssertField(embed, "Type", "TV", expectedInline: true);
        AssertField(embed, "Shoko Series ID", "42", expectedInline: true);
    }

    [Fact]
    public void FormatReleaseSaved_TemplatedSeries_UsesEpisodeMatchedAndAttachesPosterAndEpisodeBackdrop()
    {
        var seriesPoster = StubImage("/cache/series-poster.png", "image/png", isAvailable: true);
        var seriesBackdrop = StubImage("/cache/series-backdrop.jpg", "image/jpeg", isAvailable: true);
        var episodeBackdrop = StubImage("/cache/ep-backdrop.webp", "application/octet-stream", isAvailable: true);

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Frieren: Beyond Journey's End",
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = seriesPoster,
            [nameof(IShokoSeries.BackdropImage)] = seriesBackdrop,
        });
        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 7,
            [nameof(IShokoEpisode.Title)] = "Like a Fairy Tale",
            [nameof(IShokoEpisode.BackdropImage)] = episodeBackdrop,
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
        });
        var args = new VideoReleaseSavedEventArgs
        {
            Video = video,
            ReleaseInfo = Stub<IReleaseInfo>(),
        };
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Frieren - Episode 7 - Like a Fairy Tale",
            ["embed.status"] = "Episode Matched",
            ["episode.overview"] = "A quiet journey continues.",
        };

        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var envelope = DiscordEmbedFormatter.FormatReleaseSaved(args, templates, tokens);
        var after = DateTimeOffset.UtcNow.AddSeconds(1);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Frieren - Episode 7 - Like a Fairy Tale", embed.Title);
        Assert.Equal("Episode Matched", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("Metia", embed.Author?.Name);
        Assert.Equal(DiscordEmbedFormatter.DefaultAuthorIconUrl, embed.Author?.IconUrl);
        Assert.Equal("Metia", embed.Footer?.Text);
        Assert.NotNull(embed.Timestamp);
        Assert.InRange(embed.Timestamp!.Value, before, after);
        Assert.Equal("attachment://poster.png", embed.Thumbnail?.Url);
        Assert.Equal("attachment://backdrop.webp", embed.Image?.Url);
        AssertField(embed, "Overview", "A quiet journey continues.");

        Assert.Collection(
            envelope.Attachments,
            poster =>
            {
                Assert.Equal("poster.png", poster.FileName);
                Assert.Equal("/cache/series-poster.png", poster.LocalPath);
                Assert.Equal("image/png", poster.ContentType);
            },
            backdrop =>
            {
                Assert.Equal("backdrop.webp", backdrop.FileName);
                Assert.Equal("/cache/ep-backdrop.webp", backdrop.LocalPath);
                Assert.Equal("image/webp", backdrop.ContentType);
            });
    }

    [Fact]
    public void FormatReleaseSaved_TemplatedSeries_FallsBackToSeriesBackdropAndSkipsUnavailableImages()
    {
        var unavailablePoster = StubImage("/cache/missing.jpg", "image/jpeg", isAvailable: false);
        var unavailableEpisodeBackdrop = StubImage("/cache/ep-missing.jpg", "image/jpeg", isAvailable: false);
        var seriesBackdrop = StubImage("/cache/series-backdrop.jpg", "image/jpeg", isAvailable: true);

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = unavailablePoster,
            [nameof(IShokoSeries.BackdropImage)] = seriesBackdrop,
        });
        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.BackdropImage)] = unavailableEpisodeBackdrop,
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "Test Series - Episode 1" };

        var envelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            tokens,
            instanceName: "  Home Shoko  ");

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Home Shoko", embed.Author?.Name);
        Assert.Null(embed.Thumbnail);
        Assert.Equal("attachment://backdrop.jpg", embed.Image?.Url);

        var attachment = Assert.Single(envelope.Attachments);
        Assert.Equal("backdrop.jpg", attachment.FileName);
        Assert.Equal("/cache/series-backdrop.jpg", attachment.LocalPath);
    }

    [Fact]
    public void FormatReleaseSaved_TemplatedMovie_UsesMovieMatchedAndSeriesArtwork()
    {
        var moviePoster = StubImage("/cache/movie-poster.jpg", "image/jpeg", isAvailable: true);
        var movieBackdrop = StubImage("/cache/movie-backdrop.jpg", "image/jpeg", isAvailable: true);
        var episodeBackdrop = StubImage("/cache/ep-backdrop.jpg", "image/jpeg", isAvailable: true);

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            [nameof(IShokoSeries.PrimaryImage)] = moviePoster,
            [nameof(IShokoSeries.BackdropImage)] = movieBackdrop,
        });
        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.BackdropImage)] = episodeBackdrop,
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.EpisodeMatched.Title = "WRONG TEMPLATE";
        templates.MovieMatched.Color = "not-a-color";
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Suzume (2022)",
            ["embed.status"] = "Movie Matched",
            ["series.overview"] = "Movie synopsis.",
        };

        var envelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            tokens);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Suzume (2022)", embed.Title);
        Assert.Equal("Movie Matched", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        AssertField(embed, "Overview", "Movie synopsis.");
        Assert.Equal(2, envelope.Attachments.Count);
        Assert.Equal("/cache/movie-backdrop.jpg", envelope.Attachments[1].LocalPath);
    }

    [Fact]
    public void FormatReleaseSaved_TemplatedWithArtworkDisabled_OmitsAttachments()
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = StubImage("/cache/poster.jpg", "image/jpeg", isAvailable: true),
            [nameof(IShokoSeries.BackdropImage)] = StubImage("/cache/backdrop.jpg", "image/jpeg", isAvailable: true),
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.EpisodeMatched.ShowPoster = false;
        templates.EpisodeMatched.ShowBackdrop = false;

        var envelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            new Dictionary<string, string?> { ["embed.title"] = "Title" });

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Null(embed.Thumbnail);
        Assert.Null(embed.Image);
        Assert.Empty(envelope.Attachments);
    }

    [Fact]
    public void FormatReleaseSaved_TemplatedMultiEpisodeAndMissingSeries_UsesSeriesBackdropAndHandlesEmptySeries()
    {
        var seriesBackdrop = StubImage("/cache/series-backdrop.jpg", "", isAvailable: true);
        var episode1Backdrop = StubImage("/cache/ep1-backdrop.png", "image/png", isAvailable: true);
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.BackdropImage)] = seriesBackdrop,
        });
        var ep1 = Stub<IShokoEpisode>(new Dictionary<string, object?> { [nameof(IShokoEpisode.BackdropImage)] = episode1Backdrop });
        var ep2 = Stub<IShokoEpisode>();
        var multiEpisodeVideo = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { ep1, ep2 },
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "Multi-Ep" };

        var multiEnvelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = multiEpisodeVideo, ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            tokens);

        var attachment = Assert.Single(multiEnvelope.Attachments);
        Assert.Equal("backdrop.jpg", attachment.FileName);
        Assert.Equal("image/jpeg", attachment.ContentType);
        Assert.Equal("/cache/series-backdrop.jpg", attachment.LocalPath);

        var orphanEnvelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = Stub<IVideo>(), ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            tokens);

        Assert.Empty(orphanEnvelope.Attachments);
        Assert.Equal(0x57F287, Assert.Single(orphanEnvelope.Payload.Embeds!).Color);
    }

    [Fact]
    public void FormatReleaseSaved_ExtensionlessPathAndLongAuthor_InfersExtensionFromContentTypeAndClampsAuthor()
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = StubImage("/cache/poster-blob", "image/gif", isAvailable: true),
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
        });
        var longInstanceName = new string('A', 300);

        var releaseEnvelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Stub<IReleaseInfo>() },
            NotificationTemplateSet.CreateDefaults(),
            new Dictionary<string, string?> { ["embed.title"] = "Test" },
            longInstanceName);

        var poster = Assert.Single(releaseEnvelope.Attachments);
        Assert.Equal("poster.gif", poster.FileName);
        Assert.Equal("image/gif", poster.ContentType);

        var fileEnvelope = DiscordEmbedFormatter.FormatVideoFileDetected(
            new VideoFileDetectedEventArgs("ep.mkv", new FileSystemEntry(Stub<IFileSystem>(), "/media/ep.mkv", false), Stub<IManagedFolder>()),
            longInstanceName);

        var fileAuthor = Assert.Single(fileEnvelope.Payload.Embeds!).Author?.Name;
        Assert.NotNull(fileAuthor);
        Assert.Equal(256, fileAuthor!.Length);
        Assert.EndsWith("...", fileAuthor, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatSeriesAdded_Templated_UsesSeriesAddedTemplateAndAttachesSeriesArtwork()
    {
        var seriesPoster = StubImage("/cache/series-poster.jpg", "image/jpeg", isAvailable: true);
        var seriesBackdrop = StubImage("/cache/series-backdrop.png", "image/png", isAvailable: true);
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Title)] = "Dungeon Meshi",
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = seriesPoster,
            [nameof(IShokoSeries.BackdropImage)] = seriesBackdrop,
        });
        var args = new SeriesInfoUpdatedEventArgs(series, UpdateReason.Added);
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Dungeon Meshi",
            ["embed.status"] = "Series Added",
            ["series.overview"] = "Adventurers cook monsters.",
            ["series.type"] = "TV",
        };

        var envelope = DiscordEmbedFormatter.FormatSeriesAdded(args, templates, tokens, "Custom Shoko");

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Dungeon Meshi", embed.Title);
        Assert.Equal("Series Added", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("Custom Shoko", embed.Author?.Name);
        Assert.Equal("Metia", embed.Footer?.Text);
        Assert.Equal("attachment://poster.jpg", embed.Thumbnail?.Url);
        Assert.Equal("attachment://backdrop.png", embed.Image?.Url);
        AssertField(embed, "Overview", "Adventurers cook monsters.");
        AssertField(embed, "Type", "TV", expectedInline: true);
        Assert.Equal(2, envelope.Attachments.Count);
    }

    [Fact]
    public void FormatMappingFailed_Templated_UsesAmberAndNeverAttachesArtwork()
    {
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.EarliestKnownName)] = "unmatched-file.mkv",
        });
        var args = CreateSearchCompletedArgs(video, new InvalidOperationException("No match found."));
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.ManualInteractionNeeded.ShowPoster = true;
        templates.ManualInteractionNeeded.ShowBackdrop = true;
        templates.ManualInteractionNeeded.Color = "";
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "unmatched-file.mkv",
            ["embed.status"] = "Manual interaction needed",
            ["error.message"] = "No match found.",
        };

        var envelope = DiscordEmbedFormatter.FormatMappingFailed(args, templates, tokens);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("unmatched-file.mkv", embed.Title);
        Assert.Equal("Manual interaction needed", embed.Description);
        Assert.Equal(0xE67E22, embed.Color);
        Assert.Equal("Metia", embed.Author?.Name);
        Assert.Equal("Metia", embed.Footer?.Text);
        Assert.Null(embed.Thumbnail);
        Assert.Null(embed.Image);
        Assert.Empty(envelope.Attachments);
        AssertField(embed, "Reason", "No match found.");
    }

    [Fact]
    public void FormatEpisodesBatched_Templated_UsesEpisodesBatchedTemplateAndAttachesSeriesArtwork()
    {
        var seriesPoster = StubImage("/cache/batch-poster.jpg", "image/jpeg", isAvailable: true);
        var seriesBackdrop = StubImage("/cache/batch-backdrop.png", "image/png", isAvailable: true);
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>
        {
            ["embed.title"] = "Frieren (2023) · Episodes 1–5",
            ["batch.title"] = "Frieren (2023)",
            ["embed.status"] = "5 Episodes Matched",
            ["embed.url"] = "https://shoko.example.com/webui/collection/series/42",
            ["series.overview"] = "An elven mage reflects on mortality.",
            ["batch.episodes"] = "E01\u2013E05",
            ["batch.total_size"] = "7.2 GB",
            ["batch.qualities"] = "BluRay-1080p",
            ["batch.groups"] = "SubsPlease",
            ["links"] = "[AniDB](https://anidb.net/anime/17617)",
        };

        var envelope = DiscordEmbedFormatter.FormatEpisodesBatched(
            templates,
            tokens,
            "My Shoko",
            seriesPoster,
            seriesBackdrop);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Frieren (2023)", embed.Title);
        Assert.Equal("5 Episodes Matched", embed.Description);
        Assert.Equal("https://shoko.example.com/webui/collection/series/42", embed.Url);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("My Shoko", embed.Author?.Name);
        Assert.Equal("attachment://poster.jpg", embed.Thumbnail?.Url);
        Assert.Equal("attachment://backdrop.png", embed.Image?.Url);
        AssertField(embed, "Overview", "An elven mage reflects on mortality.", expectedInline: false);
        AssertField(embed, "Episodes", "E01\u2013E05", expectedInline: true);
        AssertField(embed, "Total Size", "7.2 GB", expectedInline: true);
        AssertField(embed, "Quality", "BluRay-1080p", expectedInline: true);
        AssertField(embed, "Groups", "SubsPlease", expectedInline: true);
        AssertField(embed, "Links", "[AniDB](https://anidb.net/anime/17617)", expectedInline: false);
        Assert.Equal(2, envelope.Attachments.Count);
    }

    [Fact]
    public void TestNotification_Templated_RendersSampleTokensThroughEpisodeMatchedTemplate()
    {
        var templates = NotificationTemplateSet.CreateDefaults();
        templates.EpisodeMatched.Title = "Custom Preview: {series.title}";
        templates.EpisodeMatched.Color = "#3498DB";

        var envelope = DiscordEmbedFormatter.TestNotification(templates, instanceName: "Test Instance");

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("Custom Preview: Frieren: Beyond Journey's End", embed.Title);
        Assert.Equal("Episode Matched", embed.Description);
        Assert.Equal(0x3498DB, embed.Color);
        Assert.Equal("Test Instance", embed.Author?.Name);
        Assert.Equal("Metia", embed.Footer?.Text);
        Assert.NotNull(embed.Timestamp);
        Assert.Null(embed.Thumbnail);
        Assert.Null(embed.Image);
        Assert.Empty(envelope.Attachments);
        AssertField(embed, "Rating", "9.1", expectedInline: true);
        AssertField(embed, "Quality", "BluRay-1080p", expectedInline: true);
    }

    [Fact]
    public void FormatMethods_WithNullArgs_ThrowArgumentNullException()
    {
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?>();
        var releaseArgs = new VideoReleaseSavedEventArgs { Video = Stub<IVideo>(), ReleaseInfo = Stub<IReleaseInfo>() };
        var mappingArgs = CreateSearchCompletedArgs(Stub<IVideo>(), exception: null);
        var seriesArgs = new SeriesInfoUpdatedEventArgs(Stub<IShokoSeries>(), UpdateReason.Added);

        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatReleaseSaved(null!, templates, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatReleaseSaved(releaseArgs, null!, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatReleaseSaved(releaseArgs, templates, null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatMappingFailed(null!, templates, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatMappingFailed(mappingArgs, null!, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatMappingFailed(mappingArgs, templates, null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileDetected(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileHashed(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileRelocated(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFileDeleted(null!, keptCopy: null));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatReleaseDeleted(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatSeriesRemoved(null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatSeriesAdded(null!, templates, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatSeriesAdded(seriesArgs, null!, tokens));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatSeriesAdded(seriesArgs, templates, null!));
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.TestNotification(null!));
    }

    [Fact]
    public void FormatReleaseSaved_WithRemoteImageManager_UsesPublicHttpsUrlsAndZeroAttachments()
    {
        var seriesPoster = StubRemoteImage(MetadataSource.AniDB, "12345.jpg", isAvailable: false);
        var episodeBackdrop = StubRemoteImage(MetadataSource.TMDB, "/abcBackdrop.jpg", isAvailable: false);

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.PrimaryImage)] = seriesPoster,
        });
        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.BackdropImage)] = episodeBackdrop,
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new IShokoSeries[] { series },
            [nameof(IVideo.Episodes)] = new IShokoEpisode[] { episode },
        });
        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.AniDB] = "https://cdn.anidb.net/images/main/{0}",
            [MetadataSource.TMDB] = "https://image.tmdb.org/t/p/original{0}",
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "Frieren - Episode 7" };

        var envelope = DiscordEmbedFormatter.FormatReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = Stub<IReleaseInfo>() },
            templates,
            tokens,
            imageManager: imageManager);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("https://cdn.anidb.net/images/main/12345.jpg", embed.Thumbnail?.Url);
        Assert.Equal("https://image.tmdb.org/t/p/original/abcBackdrop.jpg", embed.Image?.Url);
        Assert.Empty(envelope.Attachments);
    }

    [Fact]
    public void FormatSeriesAdded_WithRemoteAndLocalFallback_PrefersRemoteUrlsAndFallsBackToLocalAttachments()
    {
        var remotePoster = StubRemoteImage(MetadataSource.AniDB, "999.png", isAvailable: true, localPath: "/cache/poster.png");
        var localBackdrop = Stub<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.Source)] = MetadataSource.User,
            [nameof(IImage.ResourceID)] = "user-hash",
            [nameof(IImage.LocalPath)] = "/cache/user-backdrop.jpg",
            [nameof(IImage.ContentType)] = "image/jpeg",
            [nameof(IImage.IsAvailable)] = true,
        });
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.PrimaryImage)] = remotePoster,
            [nameof(IShokoSeries.BackdropImage)] = localBackdrop,
        });
        var imageManager = StubImageManager(new Dictionary<MetadataSource, string?>
        {
            [MetadataSource.AniDB] = "https://cdn.anidb.net/images/main/{0}",
            [MetadataSource.User] = "https://should-not-be-used/{0}",
        });
        var templates = NotificationTemplateSet.CreateDefaults();
        var tokens = new Dictionary<string, string?> { ["embed.title"] = "The Prince of Tennis II" };

        var envelope = DiscordEmbedFormatter.FormatSeriesAdded(
            new SeriesInfoUpdatedEventArgs(series, UpdateReason.Added),
            templates,
            tokens,
            imageManager: imageManager);

        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal("https://cdn.anidb.net/images/main/999.png", embed.Thumbnail?.Url);
        Assert.Equal("attachment://backdrop.jpg", embed.Image?.Url);
        var attachment = Assert.Single(envelope.Attachments);
        Assert.Equal("/cache/user-backdrop.jpg", attachment.LocalPath);
    }

    [Theory]
    [InlineData("[SubsPlease] Episode 02.mkv")]
    [InlineData("/[SubsPlease] Episode 02.mkv")]
    [InlineData("\\[SubsPlease] Episode 02.mkv")]
    public void FormatVideoFileDetectedAndDeleted_RootFileWithoutSubfolder_OmitsRedundantPathField(string relativePath)
    {
        var folder = Stub<IManagedFolder>(new Dictionary<string, object?> { [nameof(IManagedFolder.Name)] = "Drop" });
        var entry = new FileSystemEntry(Stub<IFileSystem>(), $"/drop/{Path.GetFileName(relativePath)}", isDirectory: false);
        var detected = DiscordEmbedFormatter.FormatVideoFileDetected(new VideoFileDetectedEventArgs(relativePath, entry, folder));

        var detectedEmbed = Assert.Single(detected.Payload.Embeds!);
        AssertField(detectedEmbed, "File", "[SubsPlease] Episode 02.mkv");
        AssertField(detectedEmbed, "Folder", "Drop", expectedInline: true);
        Assert.DoesNotContain(detectedEmbed.Fields!, f => f.Name == "Path");

        var deleted = DiscordEmbedFormatter.FormatVideoFileDeleted(
            new VideoFileEventArgs(relativePath, folder, Stub<IVideoFile>(), Stub<IVideo>()),
            keptCopy: null);
        var deletedEmbed = Assert.Single(deleted.Payload.Embeds!);
        AssertField(deletedEmbed, "File", "[SubsPlease] Episode 02.mkv");
        Assert.DoesNotContain(deletedEmbed.Fields!, f => f.Name == "Path");
    }

    private static IImage StubRemoteImage(
        MetadataSource source,
        string resourceId,
        bool isAvailable,
        string? localPath = null) =>
        Stub<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.Source)] = source,
            [nameof(IImage.ResourceID)] = resourceId,
            [nameof(IImage.LocalPath)] = localPath ?? string.Empty,
            [nameof(IImage.ContentType)] = "image/jpeg",
            [nameof(IImage.IsAvailable)] = isAvailable,
        });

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

    private static VideoReleaseSearchCompletedEventArgs CreateSearchCompletedArgs(IVideo video, Exception? exception) =>
        new()
        {
            IsSaved = false,
            IsAutomatic = true,
            AttemptedProviders = Array.Empty<ReleaseProviderInfo>(),
            SelectedProvider = null,
            Video = video,
            ReleaseInfo = null,
            Exception = exception,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            IsCancelled = false,
        };

    [Theory]
    [InlineData("VideoFileDetected", "Video Files Detected (3)", 0x5865F2)]
    [InlineData("VideoFileHashed", "Video Files Hashed (3)", 0x5865F2)]
    [InlineData("VideoFileRelocated", "Video Files Relocated (3)", 0xFEE75C)]
    [InlineData("VideoFileDeleted", "Video Files Deleted (3)", 0xED4245)]
    [InlineData("SearchCompleted", "Manual Interaction Needed (3)", 0xE67E22)]
    [InlineData("ReleaseDeleted", "Releases Deleted (3)", 0xE67E22)]
    [InlineData("DuplicateFileRemoved", "Duplicate Files Removed (3)", 0x5865F2)]
    public void FormatVideoFilesBatched_UsesPluralTitleCountAndSingleCardColour(string eventName, string expectedTitle, int expectedColour)
    {
        var items = CreateFileItems(eventName, 3);

        var envelope = DiscordEmbedFormatter.FormatVideoFilesBatched(eventName, items, "Custom Node");

        Assert.Empty(envelope.Attachments);
        var embed = Assert.Single(envelope.Payload.Embeds!);
        Assert.Equal(expectedTitle, embed.Title);
        Assert.Equal(expectedColour, embed.Color);
        Assert.Equal("Custom Node", embed.Author?.Name);
        Assert.Equal("Metia", embed.Footer?.Text);
        AssertField(embed, "Files", string.Join('\n', items.Select(item => $"• {item.FileName}")));
    }

    [Fact]
    public void FormatVideoFilesBatched_ListsFileNamesAlphabeticallyAndSumsSizes()
    {
        var items = new[]
        {
            new FileEventBatchItem("VideoFileHashed", "b.mkv", 1_048_576L, SingleEnvelopeStub),
            new FileEventBatchItem("VideoFileHashed", "  ", 0L, SingleEnvelopeStub),
            new FileEventBatchItem("VideoFileHashed", "C.mkv", 0L, SingleEnvelopeStub),
            new FileEventBatchItem("VideoFileHashed", "a.mkv", 1_048_576L, SingleEnvelopeStub),
        };

        var embed = Assert.Single(DiscordEmbedFormatter.FormatVideoFilesBatched("VideoFileHashed", items).Payload.Embeds!);

        AssertField(embed, "Files", "• a.mkv\n• b.mkv\n• C.mkv", expectedInline: false);
        AssertField(embed, "Total Size", TokenMapBuilder.FormatFileSize(2_097_152L), expectedInline: true);
    }

    [Fact]
    public void FormatVideoFilesBatched_WhenAllSizesAreZero_OmitsTotalSize()
    {
        var embed = Assert.Single(DiscordEmbedFormatter
            .FormatVideoFilesBatched("VideoFileDetected", CreateFileItems("VideoFileDetected", 2))
            .Payload.Embeds!);

        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Total Size");
    }

    [Fact]
    public void FormatVideoFilesBatched_WhenNamesExceedFieldLimit_TruncatesWithMoreLine()
    {
        var items = CreateFileItems("VideoFileHashed", 100, nameLength: 40);

        var embed = Assert.Single(DiscordEmbedFormatter.FormatVideoFilesBatched("VideoFileHashed", items).Payload.Embeds!);

        var value = Assert.Single(embed.Fields!, f => f.Name == "Files").Value;
        Assert.True(value.Length <= 1024, $"Files field was {value.Length} characters.");
        var lines = value.Split('\n');
        var shown = lines.Length - 1;
        Assert.InRange(shown, 1, 99);
        Assert.Equal($"(+{100 - shown} more)", lines[^1]);
        Assert.Equal($"• {items[0].FileName}", lines[0]);
    }

    [Fact]
    public void FormatVideoFilesBatched_CountsBulletsInTheFieldLimit()
    {
        var items = new[]
        {
            new FileEventBatchItem("VideoFileHashed", new string('a', 506), 0, SingleEnvelopeStub),
            new FileEventBatchItem("VideoFileHashed", new string('b', 516), 0, SingleEnvelopeStub),
        };

        var embed = Assert.Single(DiscordEmbedFormatter.FormatVideoFilesBatched("VideoFileHashed", items).Payload.Embeds!);

        AssertField(embed, "Files", $"• {items[0].FileName}\n(+1 more)");
    }

    [Fact]
    public void FormatVideoFilesBatched_WhenEventNameUnknown_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DiscordEmbedFormatter.FormatVideoFilesBatched("SeriesAdded", CreateFileItems("SeriesAdded", 2)));

    [Fact]
    public void FormatVideoFileDeleted_WhenAnotherFileRemains_ReturnsBlueDuplicateCardWithKeptRelativePath()
    {
        var args = CreateDeleteArgs(
            removed: StubFile(id: 1, fileName: "dup.mkv", relativePath: "Drop/dup.mkv", size: 1_048_576L),
            remaining: StubFile(id: 2, fileName: "orig.mkv", relativePath: "Show/orig.mkv"));

        var embed = Assert.Single(DiscordEmbedFormatter.FormatVideoFileDeleted(args, DiscordEmbedFormatter.FindKeptCopy(args)).Payload.Embeds!);

        Assert.Equal("Duplicate File Removed", embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        AssertField(embed, "File", "dup.mkv");
        AssertField(embed, "Kept", "Show/orig.mkv");
        AssertField(embed, "Size", TokenMapBuilder.FormatFileSize(1_048_576L), expectedInline: true);
    }

    [Fact]
    public void FormatVideoFileDeleted_WhenKeptCopyHasNoRelativePath_FallsBackToFileName()
    {
        var args = CreateDeleteArgs(
            removed: StubFile(id: 1, fileName: "dup.mkv"),
            remaining: StubFile(id: 2, fileName: "orig.mkv", relativePath: "  "));

        var embed = Assert.Single(DiscordEmbedFormatter.FormatVideoFileDeleted(args, DiscordEmbedFormatter.FindKeptCopy(args)).Payload.Embeds!);

        AssertField(embed, "Kept", "orig.mkv");
        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Size");
    }

    [Fact]
    public void FormatVideoFileDeleted_WhenOnlyTheRemovedFileIsListed_StaysRedDeleteCard()
    {
        var removed = StubFile(id: 1, fileName: "last.mkv");
        var args = CreateDeleteArgs(removed, remaining: removed);

        var embed = Assert.Single(DiscordEmbedFormatter.FormatVideoFileDeleted(args, DiscordEmbedFormatter.FindKeptCopy(args)).Payload.Embeds!);

        Assert.Equal("Video File Deleted", embed.Title);
        Assert.Equal(0xED4245, embed.Color);
        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Kept");
    }

    [Fact]
    public void FindKeptCopy_WhenDeletedFileIsNull_ReturnsNull()
    {
        var args = (VideoFileEventArgs)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(VideoFileEventArgs));
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Files)] = new[] { StubFile(id: 2, fileName: "orig.mkv") },
        });
        typeof(VideoFileEventArgs)
            .GetField($"<{nameof(VideoFileEventArgs.Video)}>k__BackingField", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(args, video);

        Assert.Null(DiscordEmbedFormatter.FindKeptCopy(args));
    }

    [Theory]
    [InlineData(1, "Duplicate Files Removed (1)", "1 original still in the library")]
    [InlineData(3, "Duplicate Files Removed (3)", "3 originals still in the library")]
    public void FormatVideoFilesBatched_ForDuplicates_ReturnsBlueCardWithKeptCount(int count, string expectedTitle, string expectedKept)
    {
        var items = CreateFileItems(DiscordEmbedFormatter.DuplicateFileRemovedEventName, count);

        var embed = Assert.Single(DiscordEmbedFormatter
            .FormatVideoFilesBatched(DiscordEmbedFormatter.DuplicateFileRemovedEventName, items)
            .Payload.Embeds!);

        Assert.Equal(expectedTitle, embed.Title);
        Assert.Equal(0x5865F2, embed.Color);
        AssertField(embed, "Kept", expectedKept, expectedInline: false);
        Assert.Equal(["Files", "Kept"], embed.Fields!.Select(f => f.Name));
    }

    [Fact]
    public void FormatVideoFilesBatched_ForRealDeletes_OmitsKeptField()
    {
        var embed = Assert.Single(DiscordEmbedFormatter
            .FormatVideoFilesBatched("VideoFileDeleted", CreateFileItems("VideoFileDeleted", 2))
            .Payload.Embeds!);

        Assert.DoesNotContain(embed.Fields!, f => f.Name == "Kept");
    }

    [Fact]
    public void FormatVideoFilesBatched_WhenItemsNullOrEmpty_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => DiscordEmbedFormatter.FormatVideoFilesBatched("VideoFileHashed", null!));
        Assert.Throws<ArgumentException>(() => DiscordEmbedFormatter.FormatVideoFilesBatched("VideoFileHashed", []));
    }

    private static IVideoFile StubFile(int id, string fileName, string? relativePath = null, long size = 0L) =>
        Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.ID)] = id,
            [nameof(IVideoFile.FileName)] = fileName,
            [nameof(IVideoFile.RelativePath)] = relativePath ?? string.Empty,
            [nameof(IVideoFile.Size)] = size,
        });

    private static VideoFileEventArgs CreateDeleteArgs(IVideoFile removed, IVideoFile remaining) =>
        new(
            $"Drop/{removed.FileName}",
            Stub<IManagedFolder>(),
            removed,
            Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Files)] = new[] { removed, remaining },
            }));

    private static NotificationEnvelope SingleEnvelopeStub { get; } = new(new DiscordWebhookPayload());

    private static List<FileEventBatchItem> CreateFileItems(string eventName, int count, int nameLength = 8) =>
        Enumerable.Range(1, count)
            .Select(i => new FileEventBatchItem(
                eventName,
                $"{i:D3}".PadRight(nameLength, 'x') + ".mkv",
                0L,
                SingleEnvelopeStub))
            .ToList();

    private static void AssertField(DiscordEmbed embed, string name, string expectedValue, bool? expectedInline = null)
    {
        var field = Assert.Single(embed.Fields!, f => f.Name == name);
        Assert.Equal(expectedValue, field.Value);
        if (expectedInline is not null)
            Assert.Equal(expectedInline.Value, field.Inline);
    }

    private static IImage StubImage(string localPath, string contentType, bool isAvailable) =>
        Stub<IImage>(new Dictionary<string, object?>
        {
            [nameof(IImage.LocalPath)] = localPath,
            [nameof(IImage.ContentType)] = contentType,
            [nameof(IImage.IsAvailable)] = isAvailable,
        });

    private static T Stub<T>(IReadOnlyDictionary<string, object?>? properties = null) where T : class
    {
        var instance = DispatchProxy.Create<T, PropertyBagProxy>();
        ((PropertyBagProxy)(object)instance).Properties = properties;
        return instance;
    }

    private class PropertyBagProxy : DispatchProxy
    {
        public IReadOnlyDictionary<string, object?>? Properties { get; set; }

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
}
