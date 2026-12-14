using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Anidb;
using Shoko.Abstractions.Metadata.CrossReferences;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Plugin.Models;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Enums;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Media;
using Shoko.Abstractions.Video.Release;
using Shoko.Abstractions.Web;
using Shoko.Abstractions.Web.Enums;
using Shoko.Abstractions.Web.Services;
using Metia.Discord;
using Metia.Templates;

namespace Metia.Tests.Templates;

public class TokenMapBuilderTests
{
    [Fact]
    public void BuildForReleaseSaved_SeriesFullMetadata_PopulatesSmartAndAtomicTokens()
    {
        var tmdbEpisode = Stub<IEpisode>(new Dictionary<string, object?>
        {
            [nameof(IEpisode.ID)] = MetadataGuid.For("tmdb", "episode", "9901"),
            [nameof(IEpisode.SeasonNumber)] = 1,
            [nameof(IEpisode.EpisodeNumber)] = 7,
        });

        var episode = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.LocalID)] = 707,
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 7,
            [nameof(IShokoEpisode.Title)] = "Like a Fairy Tale",
            [nameof(IShokoEpisode.PreferredOverview)] = CreateText("Frieren arrives in the northern plateau."),
            [nameof(IShokoEpisode.AirDate)] = new DateOnly(2023, 10, 20),
            [nameof(IShokoEpisode.LinkedEpisodes)] = new IEpisode[] { tmdbEpisode },
        });

        var anidbAnime = Stub<IAnidbAnime>(new Dictionary<string, object?>
        {
            [nameof(IAnidbAnime.AnidbID)] = 17617,
            [nameof(IAnidbAnime.MalIDs)] = new[] { 52991 },
        });

        var tmdbSeries = Stub<ISeries>(new Dictionary<string, object?>
        {
            [nameof(ISeries.ID)] = MetadataGuid.For("tmdb", "series", "209867"),
            [nameof(ISeries.CrossSourceIDs)] = new[]
            {
                new MetadataGuid(MetadataSource.Parse("imdb"), MetadataEntityType.Series, "tt22248376"),
            },
        });

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.LocalID)] = 42,
            [nameof(IShokoSeries.AnidbAnimeID)] = 17617,
            [nameof(IShokoSeries.Title)] = "Frieren: Beyond Journey's End",
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.AirDate)] = new PartialDateOnly(2023, 9, 29),
            [nameof(IShokoSeries.Rating)] = 9.14,
            [nameof(IShokoSeries.PreferredOverview)] = CreateText("An elven mage reflects on mortality."),
            [nameof(IShokoSeries.AnidbAnime)] = anidbAnime,
            [nameof(IShokoSeries.LinkedSeries)] = new ISeries[] { anidbAnime, tmdbSeries },
        });

        var videoStream = Stub<IVideoStream>(new Dictionary<string, object?>
        {
            [nameof(IVideoStream.Resolution)] = "1080p",
            [nameof(IVideoStream.Codec)] = Stub<IStreamCodecInfo>(new Dictionary<string, object?>
            {
                [nameof(IStreamCodecInfo.Simplified)] = "h265",
            }),
            [nameof(IVideoStream.Format)] = Stub<IStreamFormatInfo>(new Dictionary<string, object?>
            {
                [nameof(IStreamFormatInfo.HDR)] = "HDR10",
            }),
        });

        var audioStream = Stub<IAudioStream>(new Dictionary<string, object?>
        {
            [nameof(IAudioStream.IsDefault)] = true,
            [nameof(IAudioStream.Channels)] = 6,
            [nameof(IAudioStream.Language)] = TitleLanguage.Japanese,
            [nameof(IAudioStream.LanguageCode)] = "jpn",
            [nameof(IAudioStream.Codec)] = Stub<IStreamCodecInfo>(new Dictionary<string, object?>
            {
                [nameof(IStreamCodecInfo.Simplified)] = "eac3",
            }),
        });

        var textStream = Stub<ITextStream>(new Dictionary<string, object?>
        {
            [nameof(ITextStream.Language)] = TitleLanguage.English,
            [nameof(ITextStream.LanguageCode)] = "eng",
        });

        var mediaInfo = Stub<IMediaInfo>(new Dictionary<string, object?>
        {
            [nameof(IMediaInfo.VideoStream)] = videoStream,
            [nameof(IMediaInfo.AudioStreams)] = new[] { audioStream },
            [nameof(IMediaInfo.TextStreams)] = new[] { textStream },
        });

        var videoFile = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.IsAvailable)] = true,
            [nameof(IVideoFile.FileName)] = "[SubsPlease] Frieren - 07 (1080p).mkv",
            [nameof(IVideoFile.Path)] = "/anime/Frieren/[SubsPlease] Frieren - 07 (1080p).mkv",
            [nameof(IVideoFile.Size)] = 1_610_612_736L,
        });

        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.LocalID)] = 301,
            [nameof(IVideo.ED2K)] = "AABBCCDD11223344",
            [nameof(IVideo.Size)] = 1_610_612_736L,
            [nameof(IVideo.Series)] = new[] { series },
            [nameof(IVideo.Episodes)] = new[] { episode },
            [nameof(IVideo.Files)] = new[] { videoFile },
            [nameof(IVideo.MediaInfo)] = mediaInfo,
        });

        var releaseInfo = Stub<IReleaseInfo>(new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.Source)] = ReleaseSource.Web,
            [nameof(IReleaseInfo.ProviderName)] = "AniDB",
            [nameof(IReleaseInfo.OriginalFilename)] = "[SubsPlease] Sousou no Frieren - 07 (1080p) [ABCDEF01].mkv",
            [nameof(IReleaseInfo.Group)] = Stub<IReleaseGroup>(new Dictionary<string, object?>
            {
                [nameof(IReleaseGroup.Name)] = "SubsPlease",
                [nameof(IReleaseGroup.ShortName)] = "SP",
            }),
        });

        var metadataService = Stub<IMetadataService>(
            methodResults: new Dictionary<string, object?>
            {
                [nameof(IMetadataService.GetMergedGenres)] = new[]
                {
                    CreateTag("Adventure", TagKind.Genre),
                    CreateTag("Drama", TagKind.Genre),
                    CreateTag("Fantasy", TagKind.Genre),
                },
            });

        var webUiService = CreateWebUiService("/webui", new Dictionary<WebUILinkType, string>
        {
            [WebUILinkType.Series] = "/series/{seriesID}",
            [WebUILinkType.Episode] = "/series/{seriesID}/episode/{episodeID}",
            [WebUILinkType.Home] = "/",
        });

        var builder = new TokenMapBuilder(metadataService, webUiService, NullLogger<TokenMapBuilder>.Instance);
        var tokens = builder.BuildForReleaseSaved(
            new VideoReleaseSavedEventArgs { Video = video, ReleaseInfo = releaseInfo },
            "https://shoko.example.com/");

        Assert.Equal("Frieren: Beyond Journey's End · S1E7 · Like a Fairy Tale", tokens["embed.title"]);
        Assert.Equal("https://shoko.example.com/webui/series/42/episode/707", tokens["embed.url"]);
        Assert.Equal("Episode Matched", tokens["embed.status"]);

        Assert.Equal("Frieren: Beyond Journey's End", tokens["series.title"]);
        Assert.Equal("2023", tokens["series.year"]);
        Assert.Equal("TV", tokens["series.type"]);
        Assert.Equal("An elven mage reflects on mortality.", tokens["series.overview"]);
        Assert.Equal("9.1", tokens["series.rating"]);
        Assert.Equal("Adventure, Drama, Fantasy", tokens["series.genres"]);

        Assert.Equal("Episode 7", tokens["episode.code"]);
        Assert.Equal("Like a Fairy Tale", tokens["episode.title"]);
        Assert.Equal("Frieren arrives in the northern plateau.", tokens["episode.overview"]);
        Assert.Equal("2023-10-20", tokens["episode.air_date"]);

        Assert.Equal("1", tokens["tmdb.season"]);
        Assert.Equal("7", tokens["tmdb.episode"]);
        Assert.Equal("01", tokens["tmdb.season_padded"]);
        Assert.Equal("07", tokens["tmdb.episode_padded"]);

        Assert.Equal("Web", tokens["media.source"]);
        Assert.Equal("1080p", tokens["media.resolution"]);
        Assert.Equal("HDR10", tokens["media.hdr"]);
        Assert.Equal("Web-1080p HDR10", tokens["media.quality"]);
        Assert.Equal("h265", tokens["media.video_codec"]);
        Assert.Equal("eac3", tokens["media.audio_codec"]);
        Assert.Equal("5.1", tokens["media.audio_channels"]);
        Assert.Equal("h265 / eac3 5.1", tokens["media.codecs"]);
        Assert.Equal("jpn", tokens["media.languages"]);
        Assert.Equal("eng", tokens["media.subtitles"]);

        Assert.Equal("SubsPlease", tokens["release.group"]);
        Assert.Equal("AniDB", tokens["release.provider"]);
        Assert.Equal("[SubsPlease] Sousou no Frieren - 07 (1080p) [ABCDEF01].mkv", tokens["release.filename"]);
        Assert.Equal("```\n[SubsPlease] Sousou no Frieren - 07 (1080p) [ABCDEF01].mkv\n```", tokens["release.code_block"]);

        Assert.Equal("[SubsPlease] Frieren - 07 (1080p).mkv", tokens["file.name"]);
        Assert.Equal("/anime/Frieren/[SubsPlease] Frieren - 07 (1080p).mkv", tokens["file.path"]);
        Assert.Equal("1.5 GB", tokens["file.size"]);
        Assert.Equal("AABBCCDD11223344", tokens["file.ed2k"]);

        Assert.Equal("[AniDB](https://anidb.net/anime/17617)", tokens["link.anidb"]);
        Assert.Equal("[TMDB](https://www.themoviedb.org/tv/209867)", tokens["link.tmdb"]);
        Assert.Equal("[MAL](https://myanimelist.net/anime/52991)", tokens["link.mal"]);
        Assert.Equal("[IMDb](https://www.imdb.com/title/tt22248376)", tokens["link.imdb"]);
        Assert.Equal(
            "[AniDB](https://anidb.net/anime/17617) / [TMDB](https://www.themoviedb.org/tv/209867) / [MAL](https://myanimelist.net/anime/52991) / [IMDb](https://www.imdb.com/title/tt22248376)",
            tokens["links"]);
    }

    [Fact]
    public void BuildForReleaseSaved_MovieSingleAndMultiPart_FormatsRadarrTitleAndYear()
    {
        var singleEp = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.LocalID)] = 10,
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 1,
        });

        var trailerEp = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.LocalID)] = 12,
            [nameof(IShokoEpisode.Type)] = EpisodeType.Trailer,
            [nameof(IShokoEpisode.EpisodeNumber)] = 1,
        });
        var movieWithYear = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.LocalID)] = 100,
            [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            [nameof(IShokoSeries.Title)] = "Spirited Away",
            [nameof(IShokoSeries.AirDate)] = new PartialDateOnly(2001, 7, 20),
            [nameof(IShokoSeries.PreferredOverview)] = CreateText("A girl enters a spirit world."),
            [nameof(IShokoSeries.Episodes)] = new[] { singleEp, trailerEp },
        });

        var builder = new TokenMapBuilder();
        var singleTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { movieWithYear },
                [nameof(IVideo.Episodes)] = new[] { singleEp },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });

        Assert.Equal("Spirited Away (2001)", singleTokens["embed.title"]);
        Assert.Equal("Movie Matched", singleTokens["embed.status"]);
        Assert.Equal("A girl enters a spirit world.", singleTokens["series.overview"]);

        var trailerTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { movieWithYear },
                [nameof(IVideo.Episodes)] = new[] { trailerEp },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });
        Assert.Equal("Spirited Away (2001) - Trailer 1", trailerTokens["embed.title"]);

        var part2Ep = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.LocalID)] = 11,
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 2,
        });
        var multiPartMovie = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.LocalID)] = 101,
            [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            [nameof(IShokoSeries.Title)] = "Kara no Kyoukai",
            [nameof(IShokoSeries.Episodes)] = new[] { singleEp, part2Ep },
        });

        var multiTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { multiPartMovie },
                [nameof(IVideo.Episodes)] = new[] { singleEp },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });

        Assert.Equal("Kara no Kyoukai - Episode 1", multiTokens["embed.title"]);
        Assert.False(multiTokens.ContainsKey("series.year"));

        var multiVideoFileTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { movieWithYear },
                [nameof(IVideo.Episodes)] = new[] { singleEp, part2Ep },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });
        Assert.Equal("Spirited Away (2001) - Episodes 1\u20132", multiVideoFileTokens["embed.title"]);
    }

    [Fact]
    public void BuildForReleaseSaved_MultiEpisodeAndSpecialNumbers_FormatsRangesAndOmitsSingleEpisodeFields()
    {
        var ep1 = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 1,
            [nameof(IShokoEpisode.Title)] = "Part 1",
            [nameof(IShokoEpisode.PreferredOverview)] = CreateText("Ep 1 overview"),
            [nameof(IShokoEpisode.AirDate)] = new DateOnly(2024, 1, 1),
        });
        var ep2 = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 2,
            [nameof(IShokoEpisode.Title)] = "Part 2",
        });
        var ep4 = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 4,
        });
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.Title)] = "Oshi no Ko",
        });

        var builder = new TokenMapBuilder();

        var contiguousTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { series },
                [nameof(IVideo.Episodes)] = new[] { ep2, ep1 },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });

        Assert.Equal("Episodes 1\u20132", contiguousTokens["episode.code"]);
        Assert.Equal("Oshi no Ko · Episodes 1\u20132", contiguousTokens["embed.title"]);
        Assert.False(contiguousTokens.ContainsKey("episode.title"));
        Assert.False(contiguousTokens.ContainsKey("episode.overview"));
        Assert.False(contiguousTokens.ContainsKey("episode.air_date"));
        Assert.False(contiguousTokens.ContainsKey("tmdb.episode"));

        var gappedTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { series },
                [nameof(IVideo.Episodes)] = new[] { ep1, ep4 },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });

        Assert.Equal("Episodes 1, 4", gappedTokens["episode.code"]);

        var specialEp = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Special,
            [nameof(IShokoEpisode.EpisodeNumber)] = 2,
        });
        var creditsEp = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Credits,
            [nameof(IShokoEpisode.EpisodeNumber)] = 1,
        });

        var specialTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { series },
                [nameof(IVideo.Episodes)] = new[] { specialEp },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });
        Assert.Equal("Special 2", specialTokens["episode.code"]);

        var creditsTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { series },
                [nameof(IVideo.Episodes)] = new[] { creditsEp },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });
        Assert.Equal("Credits 1", creditsTokens["episode.code"]);
    }

    [Fact]
    public void BuildForReleaseSaved_EpisodeWithoutOverviewDoesNotFallbackToSeries_StripsAniDbMarkupAndTruncates()
    {
        var longMarkupText = "Adapted from [https://anidb.net/ch12345 Example Hero]   story.\n\n" +
            string.Join(' ', Enumerable.Repeat("adventure", 50));

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.Title)] = "Test Anime",
            [nameof(IShokoSeries.PreferredOverview)] = CreateText(longMarkupText),
        });
        var episodeWithoutOverview = Stub<IShokoEpisode>(new Dictionary<string, object?>
        {
            [nameof(IShokoEpisode.Type)] = EpisodeType.Episode,
            [nameof(IShokoEpisode.EpisodeNumber)] = 3,
        });

        var builder = new TokenMapBuilder();
        var tokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { series },
                [nameof(IVideo.Episodes)] = new[] { episodeWithoutOverview },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });

        Assert.False(tokens.ContainsKey("episode.overview"));
        var seriesOverview = tokens["series.overview"];
        Assert.NotNull(seriesOverview);
        Assert.StartsWith("Adapted from Example Hero story.", seriesOverview, StringComparison.Ordinal);
        Assert.DoesNotContain("https://anidb.net", seriesOverview, StringComparison.Ordinal);
        Assert.DoesNotContain("  ", seriesOverview, StringComparison.Ordinal);
        Assert.True(seriesOverview.Length <= 300);
        Assert.EndsWith("...", seriesOverview, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildForReleaseSaved_FallbackGenresAndDeduplicatedLanguagesAndPartialLinks_HandleEdgeCases()
    {
        var anidbAnime = Stub<IAnidbAnime>(new Dictionary<string, object?>
        {
            [nameof(IAnidbAnime.AnidbID)] = 500,
            [nameof(IAnidbAnime.Tags)] = new IAnidbTagForAnime[]
            {
                CreateAnidbTag("Action", TagKind.Genre),
                CreateAnidbTag("action", TagKind.Genre),
                CreateAnidbTag("SpoilerGenre", TagKind.Genre, isSpoiler: true),
                CreateAnidbTag("LocalSpoilerGenre", TagKind.Genre, isLocalSpoiler: true),
                CreateAnidbTag("AdultGenre", TagKind.Genre, isRestricted: true),
                CreateAnidbTag("Mecha", TagKind.Tag),
                CreateAnidbTag("Sci-Fi", TagKind.Genre),
            },
        });

        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.AnidbAnimeID)] = 500,
            [nameof(IShokoSeries.Type)] = AnimeType.OVA,
            [nameof(IShokoSeries.Title)] = "Test OVA",
            [nameof(IShokoSeries.Rating)] = 0d,
            [nameof(IShokoSeries.AnidbAnime)] = anidbAnime,
            [nameof(IShokoSeries.Resources)] = new[]
            {
                new Resource { Type = ResourceType.CrossReference, Name = "IMDb", ID = "tt0094625", Url = "https://www.imdb.com/title/tt0094625" },
            },
        });

        var audio1 = Stub<IAudioStream>(new Dictionary<string, object?>
        {
            [nameof(IAudioStream.Language)] = TitleLanguage.Japanese,
            [nameof(IAudioStream.LanguageCode)] = "JPN",
        });
        var audio2 = Stub<IAudioStream>(new Dictionary<string, object?>
        {
            [nameof(IAudioStream.Language)] = TitleLanguage.Japanese,
            [nameof(IAudioStream.LanguageCode)] = "jpn",
        });
        var audio3 = Stub<IAudioStream>(new Dictionary<string, object?>
        {
            [nameof(IAudioStream.Language)] = TitleLanguage.Unknown,
            [nameof(IAudioStream.LanguageCode)] = "und",
        });
        var audio4 = Stub<IAudioStream>(new Dictionary<string, object?>
        {
            [nameof(IAudioStream.Language)] = TitleLanguage.Japanese,
            [nameof(IAudioStream.LanguageCode)] = null,
        });
        var audio5 = Stub<IAudioStream>(new Dictionary<string, object?>
        {
            [nameof(IAudioStream.Language)] = TitleLanguage.Unknown,
            [nameof(IAudioStream.LanguageCode)] = "zxx",
        });
        var audio6 = Stub<IAudioStream>(new Dictionary<string, object?>
        {
            [nameof(IAudioStream.Language)] = TitleLanguage.English,
            [nameof(IAudioStream.LanguageCode)] = null,
        });

        var mediaInfo = Stub<IMediaInfo>(new Dictionary<string, object?>
        {
            [nameof(IMediaInfo.AudioStreams)] = new[] { audio1, audio2, audio3, audio4, audio5, audio6 },
            [nameof(IMediaInfo.TextStreams)] = Array.Empty<ITextStream>(),
        });

        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.Series)] = new[] { series },
            [nameof(IVideo.MediaInfo)] = mediaInfo,
            [nameof(IVideo.SubtitleLanguages)] = new HashSet<TitleLanguage> { TitleLanguage.English, TitleLanguage.Spanish },
        });

        var builder = new TokenMapBuilder();
        var tokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = video,
            ReleaseInfo = Stub<IReleaseInfo>(),
        });

        Assert.Equal("Action, Sci-Fi", tokens["series.genres"]);
        Assert.False(tokens.ContainsKey("series.rating"));
        Assert.Equal("jpn / en", tokens["media.languages"]);
        Assert.Equal("en / es", tokens["media.subtitles"]);
        Assert.False(tokens.ContainsKey("link.tmdb"));
        Assert.False(tokens.ContainsKey("link.mal"));
        Assert.Equal("[AniDB](https://anidb.net/anime/500) / [IMDb](https://www.imdb.com/title/tt0094625)", tokens["links"]);
    }

    [Fact]
    public void BuildForReleaseSaved_UnavailableFileAndReleaseMediaInfoLanguagesAndTmdbMalFallbacks_WorkSafely()
    {
        var tmdbMovie = Stub<IMovie>(new Dictionary<string, object?>
        {
            [nameof(IMovie.ID)] = MetadataGuid.For("tmdb", "movie", "129"),
        });
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.AnidbAnimeID)] = 112,
            [nameof(IShokoSeries.Type)] = AnimeType.Movie,
            [nameof(IShokoSeries.Title)] = "Spirited Away",
            [nameof(IShokoSeries.LinkedMovies)] = new[] { tmdbMovie },
            [nameof(IShokoSeries.Resources)] = new[]
            {
                new Resource { Type = ResourceType.Website, Name = "Formal Site", ID = "999", Url = "https://example.com" },
                new Resource { Type = ResourceType.CrossReference, Name = "MAL", ID = "199", Url = "https://myanimelist.net/anime/199" },
            },
        });

        var unavailableFile = Stub<IVideoFile>(
            new Dictionary<string, object?>
            {
                [nameof(IVideoFile.IsAvailable)] = false,
                [nameof(IVideoFile.FileName)] = "offline.mkv",
            },
            throwingProperties: new HashSet<string> { nameof(IVideoFile.Path) });
        var availableFile = Stub<IVideoFile>(new Dictionary<string, object?>
        {
            [nameof(IVideoFile.IsAvailable)] = true,
            [nameof(IVideoFile.FileName)] = "online.mkv",
            [nameof(IVideoFile.Path)] = "/anime/online.mkv",
        });

        var releaseInfo = Stub<IReleaseInfo>(new Dictionary<string, object?>
        {
            [nameof(IReleaseInfo.MediaInfo)] = Stub<IReleaseMediaInfo>(new Dictionary<string, object?>
            {
                [nameof(IReleaseMediaInfo.AudioLanguages)] = new[] { TitleLanguage.Japanese },
                [nameof(IReleaseMediaInfo.SubtitleLanguages)] = new[] { TitleLanguage.English },
            }),
        });

        var builder = new TokenMapBuilder();
        var availableTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { series },
                [nameof(IVideo.Files)] = new[] { unavailableFile, availableFile },
            }),
            ReleaseInfo = releaseInfo,
        });

        Assert.Equal("online.mkv", availableTokens["file.name"]);
        Assert.Equal("/anime/online.mkv", availableTokens["file.path"]);
        Assert.Equal("ja", availableTokens["media.languages"]);
        Assert.Equal("en", availableTokens["media.subtitles"]);
        Assert.Equal("[TMDB](https://www.themoviedb.org/movie/129)", availableTokens["link.tmdb"]);
        Assert.Equal("[MAL](https://myanimelist.net/anime/199)", availableTokens["link.mal"]);

        var unavailableOnlyTokens = builder.BuildForReleaseSaved(new VideoReleaseSavedEventArgs
        {
            Video = Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.Series)] = new[] { series },
                [nameof(IVideo.Files)] = new[] { unavailableFile },
            }),
            ReleaseInfo = Stub<IReleaseInfo>(),
        });
        Assert.Equal("offline.mkv", unavailableOnlyTokens["file.name"]);
        Assert.False(unavailableOnlyTokens.ContainsKey("file.path"));
    }

    [Fact]
    public void BuildForSeriesAdded_PopulatesSeriesMetadataAndWebUiLink()
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.LocalID)] = 88,
            [nameof(IShokoSeries.AnidbAnimeID)] = 18000,
            [nameof(IShokoSeries.Title)] = "Dungeon Meshi",
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.AirDate)] = new PartialDateOnly(2024, 1, 4),
            [nameof(IShokoSeries.Rating)] = 8.42,
            [nameof(IShokoSeries.PreferredOverview)] = CreateText("Adventurers cook monsters in a dungeon."),
        });

        var webUi = CreateWebUiService("/", new Dictionary<WebUILinkType, string>
        {
            [WebUILinkType.Series] = "/webui/series/{seriesID}",
            [WebUILinkType.Home] = "/",
        });

        var builder = new TokenMapBuilder(webUiService: webUi);
        var tokens = builder.BuildForSeriesAdded(
            new SeriesInfoUpdatedEventArgs(series, UpdateReason.Added),
            "http://192.168.1.50:8111");

        Assert.Equal("Dungeon Meshi", tokens["embed.title"]);
        Assert.Equal("Series Added", tokens["embed.status"]);
        Assert.Equal("http://192.168.1.50:8111/webui/series/88", tokens["embed.url"]);
        Assert.Equal("8.4", tokens["series.rating"]);
        Assert.Equal("TV", tokens["series.type"]);
        Assert.Equal("Adventurers cook monsters in a dungeon.", tokens["series.overview"]);
        Assert.False(tokens.ContainsKey("file.size"));

        var movieSeries = Stub<ISeries>(new Dictionary<string, object?>
        {
            [nameof(ISeries.ID)] = MetadataGuid.For("anidb", "series", "99"),
            [nameof(ISeries.Title)] = "Akira",
            [nameof(ISeries.Type)] = AnimeType.Movie,
            [nameof(ISeries.AirDate)] = new PartialDateOnly(1988, 7, 16),
        });
        var movieTokens = builder.BuildForSeriesAdded(
            new SeriesInfoUpdatedEventArgs(movieSeries, UpdateReason.Added),
            "http://192.168.1.50:8111");
        Assert.Equal("Akira (1988)", movieTokens["embed.title"]);
        Assert.Equal("http://192.168.1.50:8111/", movieTokens["embed.url"]);
        Assert.Equal("[AniDB](https://anidb.net/anime/99)", movieTokens["link.anidb"]);
    }

    [Fact]
    public void BuildForMappingFailed_ExtractsPartialMediaInfoAndErrorAndHandlesSparseVideo()
    {
        var videoStream = Stub<IVideoStream>(new Dictionary<string, object?>
        {
            [nameof(IVideoStream.Width)] = 1920,
            [nameof(IVideoStream.Height)] = 1080,
            [nameof(IVideoStream.Codec)] = Stub<IStreamCodecInfo>(new Dictionary<string, object?>
            {
                [nameof(IStreamCodecInfo.Simplified)] = "h264",
            }),
        });
        var audioStream = Stub<IAudioStream>(new Dictionary<string, object?>
        {
            [nameof(IAudioStream.Channels)] = 2,
            [nameof(IAudioStream.LanguageCode)] = "jpn",
            [nameof(IAudioStream.Codec)] = Stub<IStreamCodecInfo>(new Dictionary<string, object?>
            {
                [nameof(IStreamCodecInfo.Simplified)] = "aac",
            }),
        });
        var video = Stub<IVideo>(new Dictionary<string, object?>
        {
            [nameof(IVideo.LocalID)] = 555,
            [nameof(IVideo.EarliestKnownName)] = "Unknown.Anime.01.1080p.mkv",
            [nameof(IVideo.Size)] = 524_288_000L,
            [nameof(IVideo.ED2K)] = "DEAD1234BEEF",
            [nameof(IVideo.MediaInfo)] = Stub<IMediaInfo>(new Dictionary<string, object?>
            {
                [nameof(IMediaInfo.VideoStream)] = videoStream,
                [nameof(IMediaInfo.AudioStreams)] = new[] { audioStream },
            }),
        });

        var webUi = CreateWebUiService("/webui", new Dictionary<WebUILinkType, string>
        {
            [WebUILinkType.Video] = "/video/{videoID}",
        });
        var builder = new TokenMapBuilder(webUiService: webUi);

        var tokens = builder.BuildForMappingFailed(
            CreateSearchCompletedArgs(video, new InvalidOperationException("No match found in AniDB")),
            "https://shoko.example.com/custom");

        Assert.Equal("Unknown.Anime.01.1080p.mkv", tokens["embed.title"]);
        Assert.Equal("Manual interaction needed", tokens["embed.status"]);
        Assert.Equal("https://shoko.example.com/custom/webui/video/555", tokens["embed.url"]);
        Assert.Equal("No match found in AniDB", tokens["error.message"]);
        Assert.Equal("1080p", tokens["media.quality"]);
        Assert.Equal("h264 / aac 2.0", tokens["media.codecs"]);
        Assert.Equal("500 MB", tokens["file.size"]);
        Assert.Equal("jpn", tokens["media.languages"]);
        Assert.Equal("```\nUnknown.Anime.01.1080p.mkv\n```", tokens["release.code_block"]);

        var sparseTokens = builder.BuildForMappingFailed(
            CreateSearchCompletedArgs(Stub<IVideo>(new Dictionary<string, object?>
            {
                [nameof(IVideo.ED2K)] = "ONLYED2K",
            }), null),
            null);

        Assert.Equal("ONLYED2K", sparseTokens["embed.title"]);
        Assert.False(sparseTokens.ContainsKey("embed.url"));
        Assert.False(sparseTokens.ContainsKey("media.quality"));
        Assert.False(sparseTokens.ContainsKey("error.message"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-url")]
    [InlineData("/relative/path")]
    [InlineData("ftp://shoko.local")]
    [InlineData("javascript:alert(1)")]
    public void BuildForReleaseSaved_InvalidOrUnsetWebUiBaseUrl_OmitsEmbedUrlWithNoExternalFallback(string? invalidBaseUrl)
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.LocalID)] = 42,
            [nameof(IShokoSeries.AnidbAnimeID)] = 17617,
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.Title)] = "Frieren",
        });
        var webUi = CreateWebUiService("/webui", new Dictionary<WebUILinkType, string>
        {
            [WebUILinkType.Series] = "/series/{seriesID}",
            [WebUILinkType.Home] = "/",
        });

        var builder = new TokenMapBuilder(webUiService: webUi, logger: NullLogger<TokenMapBuilder>.Instance);
        var tokens = builder.BuildForReleaseSaved(
            new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(new Dictionary<string, object?> { [nameof(IVideo.Series)] = new[] { series } }),
                ReleaseInfo = Stub<IReleaseInfo>(),
            },
            invalidBaseUrl);

        Assert.False(tokens.ContainsKey("embed.url"));
        Assert.NotNull(tokens["link.anidb"]);
    }

    [Fact]
    public void CreateSampleTokenMap_RendersCleanlyThroughDefaultEpisodeTemplate()
    {
        var tokens = TokenMapBuilder.CreateSampleTokenMap();
        Assert.False(tokens.ContainsKey("embed.url"));

        var embed = TemplateRenderer.Render(NotificationTemplateSet.CreateDefaults().EpisodeMatched, tokens);
        Assert.Equal("Frieren: Beyond Journey's End · S1E7 · Like a Fairy Tale", embed.Title);
        Assert.Null(embed.Url);
        Assert.Equal("Episode Matched", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        Assert.NotEmpty(embed.Fields!);

        var tokensWithUrl = TokenMapBuilder.CreateSampleTokenMap("https://shoko.example.com");
        Assert.Equal("https://shoko.example.com/webui/collection/series/1", tokensWithUrl["embed.url"]);

        var tokensWithTrailingMount = TokenMapBuilder.CreateSampleTokenMap("http://10.0.0.32:8111/webui");
        Assert.Equal("http://10.0.0.32:8111/webui/collection/series/1", tokensWithTrailingMount["embed.url"]);

        var tokensWithSubpathMount = TokenMapBuilder.CreateSampleTokenMap("https://shoko.example.com/shoko/webui/");
        Assert.Equal("https://shoko.example.com/shoko/webui/collection/series/1", tokensWithSubpathMount["embed.url"]);
    }

    [Fact]
    public void CreateSampleTokenMaps_ReturnsCardSpecificMapsForAllFiveCards()
    {
        var maps = TokenMapBuilder.CreateSampleTokenMaps("https://shoko.example");

        Assert.Equal(
            new[]
            {
                nameof(NotificationTemplateSet.EpisodeMatched),
                nameof(NotificationTemplateSet.MovieMatched),
                nameof(NotificationTemplateSet.EpisodesBatched),
                nameof(NotificationTemplateSet.SeriesAdded),
                nameof(NotificationTemplateSet.ManualInteractionNeeded),
            }.Order(),
            maps.Keys.Order());

        Assert.Equal("Episode Matched", maps[nameof(NotificationTemplateSet.EpisodeMatched)]["embed.status"]);
        Assert.Contains("episode.title", maps[nameof(NotificationTemplateSet.EpisodeMatched)].Keys);

        var movie = maps[nameof(NotificationTemplateSet.MovieMatched)];
        Assert.Equal("Movie Matched", movie["embed.status"]);
        Assert.Equal("Movie", movie["series.type"]);
        Assert.DoesNotContain(movie.Keys, key => key.StartsWith("episode.") || key.StartsWith("tmdb."));
        Assert.Contains("media.quality", movie.Keys);

        var batch = maps[nameof(NotificationTemplateSet.EpisodesBatched)];
        Assert.Equal("12", batch["batch.count"]);
        Assert.Contains("batch.episodes", batch.Keys);
        Assert.Contains("series.title", batch.Keys);
        Assert.DoesNotContain(batch.Keys, key => key.StartsWith("episode.") || key.StartsWith("media."));

        var seriesAdded = maps[nameof(NotificationTemplateSet.SeriesAdded)];
        Assert.Equal("Series Added", seriesAdded["embed.status"]);
        Assert.DoesNotContain(seriesAdded.Keys, key => key.StartsWith("media.") || key.StartsWith("batch."));

        var manual = maps[nameof(NotificationTemplateSet.ManualInteractionNeeded)];
        Assert.False(string.IsNullOrWhiteSpace(manual["error.message"]));
        Assert.Equal(manual["file.name"], manual["embed.title"]);
        Assert.DoesNotContain(manual.Keys, key => key.StartsWith("series.") || key.StartsWith("episode."));
    }

    [Fact]
    public void CreateSampleTokenMaps_EmbedUrlPresentOnlyWhenBaseUrlIsValid()
    {
        foreach (var map in TokenMapBuilder.CreateSampleTokenMaps("https://shoko.example").Values)
            Assert.Equal("https://shoko.example/webui/collection/series/1", map["embed.url"]);

        foreach (var map in TokenMapBuilder.CreateSampleTokenMaps(null).Values)
            Assert.DoesNotContain("embed.url", map.Keys);
    }

    [Theory]
    [InlineData("http://10.0.0.32:8111/webui", "http://10.0.0.32:8111/webui/collection/series/42")]
    [InlineData("http://10.0.0.32:8111/webui/", "http://10.0.0.32:8111/webui/collection/series/42")]
    [InlineData("https://shoko.example.com/shoko/webui/", "https://shoko.example.com/shoko/webui/collection/series/42")]
    [InlineData("https://shoko.example.com/custom", "https://shoko.example.com/custom/webui/collection/series/42")]
    public void BuildForReleaseSaved_WebUiBaseUrlEndingWithMountPath_DoesNotDoubleWebUiSegment(
        string baseUrl,
        string expectedUrl)
    {
        var series = Stub<IShokoSeries>(new Dictionary<string, object?>
        {
            [nameof(IShokoSeries.LocalID)] = 42,
            [nameof(IShokoSeries.Type)] = AnimeType.TV,
            [nameof(IShokoSeries.Title)] = "Frieren",
        });
        var webUi = CreateWebUiService("/webui", new Dictionary<WebUILinkType, string>
        {
            [WebUILinkType.Series] = "/collection/series/{seriesID}",
        });
        var builder = new TokenMapBuilder(webUiService: webUi);

        var tokens = builder.BuildForReleaseSaved(
            new VideoReleaseSavedEventArgs
            {
                Video = Stub<IVideo>(new Dictionary<string, object?> { [nameof(IVideo.Series)] = new[] { series } }),
                ReleaseInfo = Stub<IReleaseInfo>(),
            },
            baseUrl);

        Assert.Equal(expectedUrl, tokens["embed.url"]);
    }

    [Theory]
    [InlineData(
        "* Based on a fantasy isekai light novel series written by http://anidb.net/cr64951 [Tanaka Yuu] and illustrated by http://anidb.net/cr9167 [Llo].",
        "* Based on a fantasy isekai light novel series written by Tanaka Yuu and illustrated by Llo.")]
    [InlineData(
        "Adapted from [https://anidb.net/anime/123 Some Anime].",
        "Adapted from Some Anime.")]
    public void FormatOverview_StripsBothAniDbUrlMarkupForms(string rawOverview, string expected)
    {
        Assert.Equal(expected, TokenMapBuilder.FormatOverview(rawOverview));
    }

    [Fact]
    public void BuildMethods_WithNullArgs_ThrowArgumentNullException()
    {
        var builder = new TokenMapBuilder();

        Assert.Throws<ArgumentNullException>(() => builder.BuildForReleaseSaved(null!));
        Assert.Throws<ArgumentNullException>(() => builder.BuildForSeriesAdded(null!));
        Assert.Throws<ArgumentNullException>(() => builder.BuildForMappingFailed(null!));
        Assert.Throws<ArgumentNullException>(() => builder.BuildForEpisodesBatched(null!));
    }

    [Fact]
    public void BuildForEpisodesBatched_CompressesRangesDeduplicatesMetadataAndCopiesSeriesTokens()
    {
        var webUi = CreateWebUiService("/webui", new Dictionary<WebUILinkType, string>
        {
            [WebUILinkType.Series] = "/collection/series/{seriesID}",
        });
        var builder = new TokenMapBuilder(webUiService: webUi);
        var seriesTokens = new Dictionary<string, string?>
        {
            ["series.title"] = "Frieren: Beyond Journey's End",
            ["series.year"] = "2023",
            ["series.type"] = "TV",
            ["series.overview"] = "An elven mage reflects on mortality.",
            ["series.rating"] = "9.1",
            ["series.genres"] = "Adventure, Fantasy",
            ["link.anidb"] = "[AniDB](https://anidb.net/anime/17617)",
            ["links"] = "[AniDB](https://anidb.net/anime/17617)",
        };
        var dummyEnvelope = new NotificationEnvelope(new DiscordWebhookPayload());

        // Out-of-order arrivals with duplicate episode, special, multiple groups/qualities.
        var items = new List<EpisodeBatchItem>
        {
            new(42, [(EpisodeType.Episode, 3)], 1_073_741_824L, "SubsPlease", "BluRay-1080p", seriesTokens, null, null, dummyEnvelope),
            new(42, [(EpisodeType.Special, 1)], 536_870_912L, "Erai-raws", "WEB-1080p", seriesTokens, null, null, dummyEnvelope),
            new(42, [(EpisodeType.Episode, 1), (EpisodeType.Episode, 2)], 2_147_483_648L, "SubsPlease", "BluRay-1080p", seriesTokens, null, null, dummyEnvelope),
            new(42, [(EpisodeType.Episode, 5), (EpisodeType.Episode, 7)], 1_073_741_824L, "judas", "BluRay-1080p", seriesTokens, null, null, dummyEnvelope),
            new(42, [(EpisodeType.Episode, 4)], 536_870_912L, null, "WEB-1080p", seriesTokens, null, null, dummyEnvelope),
        };

        var tokens = builder.BuildForEpisodesBatched(items, "https://shoko.example.com");

        Assert.Equal("Frieren: Beyond Journey's End · Episodes 1–5, 7 · Special 1", tokens["embed.title"]);
        Assert.Equal("Frieren: Beyond Journey's End", tokens["batch.title"]);
        Assert.Equal("7 Episodes Matched", tokens["embed.status"]);
        Assert.Equal("https://shoko.example.com/webui/collection/series/42", tokens["embed.url"]);
        Assert.Equal("7", tokens["batch.count"]);
        Assert.Equal("E01\u2013E05, E07, S01", tokens["batch.episodes"]);
        Assert.Equal("5 GB", tokens["batch.total_size"]);
        Assert.Equal("SubsPlease, Erai-raws, judas", tokens["batch.groups"]);
        Assert.Equal("BluRay-1080p, WEB-1080p", tokens["batch.qualities"]);
        Assert.Equal("An elven mage reflects on mortality.", tokens["series.overview"]);
        Assert.Equal("[AniDB](https://anidb.net/anime/17617)", tokens["links"]);
    }

    [Fact]
    public void BuildForEpisodesBatched_CapsLongGroupsAndQualitiesGracefully()
    {
        var builder = new TokenMapBuilder();
        var dummyEnvelope = new NotificationEnvelope(new DiscordWebhookPayload());
        var items = Enumerable.Range(1, 20)
            .Select(i => new EpisodeBatchItem(
                7,
                [(EpisodeType.Episode, i)],
                100_000,
                $"VeryLongReleaseGroupNameNumber{i:D2}",
                $"VeryLongQualityDescriptorNumber{i:D2}",
                new Dictionary<string, string?> { ["series.title"] = "Long Groups Show" },
                null,
                null,
                dummyEnvelope))
            .ToList();

        var tokens = builder.BuildForEpisodesBatched(items);

        Assert.Equal("Long Groups Show · Episodes 1–20", tokens["embed.title"]);
        Assert.Equal("E01\u2013E20", tokens["batch.episodes"]);
        Assert.NotNull(tokens["batch.groups"]);
        Assert.True(tokens["batch.groups"]!.Length <= 256);
        Assert.EndsWith("...", tokens["batch.groups"], StringComparison.Ordinal);
        Assert.NotNull(tokens["batch.qualities"]);
        Assert.True(tokens["batch.qualities"]!.Length <= 256);
        Assert.EndsWith("...", tokens["batch.qualities"], StringComparison.Ordinal);
    }

    [Fact]
    public void BuildForEpisodesBatched_WhenDuplicateVideoIdsPresent_DoesNotDoubleCountTotalSize()
    {
        var builder = new TokenMapBuilder();
        var dummyEnvelope = new NotificationEnvelope(new DiscordWebhookPayload());
        var seriesTokens = new Dictionary<string, string?> { ["series.title"] = "Nichijou" };

        var items = new List<EpisodeBatchItem>
        {
            new(1, [(EpisodeType.Episode, 1)], 500_000_000L, "DB", "BluRay-1080p", seriesTokens, null, null, dummyEnvelope, VideoId: 42),
            new(1, [(EpisodeType.Episode, 1)], 500_000_000L, "DB", "BluRay-1080p", seriesTokens, null, null, dummyEnvelope, VideoId: 42),
            new(1, [(EpisodeType.Episode, 2)], 300_000_000L, "DB", "BluRay-1080p", seriesTokens, null, null, dummyEnvelope, VideoId: 43),
            // Items without a VideoId (VideoId == 0) are not collapsed.
            new(1, [(EpisodeType.Episode, 3)], 100_000_000L, "DB", "BluRay-1080p", seriesTokens, null, null, dummyEnvelope, VideoId: 0),
            new(1, [(EpisodeType.Episode, 4)], 100_000_000L, "DB", "BluRay-1080p", seriesTokens, null, null, dummyEnvelope, VideoId: 0),
        };

        var tokens = builder.BuildForEpisodesBatched(items);

        Assert.Equal("4 Episodes Matched", tokens["embed.status"]);
        Assert.Equal(TokenMapBuilder.FormatFileSize(1_000_000_000L), tokens["batch.total_size"]);
    }

    [Fact]
    public void FormatOverview_SurrogatePairAtTruncationBoundary_DoesNotSplitEmoji()
    {
        // 296 ASCII chars + 2-char emoji ("🔥" at indices 296..297) + 4 more chars = 302 chars, no spaces.
        // maxBody = 297 falls between high and low surrogate of the emoji.
        var rawOverview = $"{new string('a', 296)}\U0001F525zzzz";

        var formatted = TokenMapBuilder.FormatOverview(rawOverview);

        Assert.NotNull(formatted);
        Assert.Equal($"{new string('a', 296)}...", formatted);
        Assert.False(char.IsHighSurrogate(formatted[^4]));
    }

    private static IText CreateText(string value) =>
        Stub<IText>(new Dictionary<string, object?> { [nameof(IText.Value)] = value });

    private static IAnidbTagForAnime CreateAnidbTag(
        string name,
        TagKind kind,
        bool isSpoiler = false,
        bool isLocalSpoiler = false,
        bool isRestricted = false) =>
        Stub<IAnidbTagForAnime>(new Dictionary<string, object?>
        {
            [nameof(ITag.Name)] = name,
            [nameof(ITag.Kind)] = kind,
            [nameof(ITag.IsSpoiler)] = isSpoiler,
            [nameof(IAnidbTagForAnime.IsLocalSpoiler)] = isLocalSpoiler,
            [nameof(ITag.IsRestricted)] = isRestricted,
        });

    private static VideoReleaseSearchCompletedEventArgs CreateSearchCompletedArgs(IVideo video, Exception? exception) =>
        new()
        {
            IsSaved = false,
            IsAutomatic = true,
            AttemptedProviders = [],
            SelectedProvider = null,
            Video = video,
            ReleaseInfo = null,
            Exception = exception,
            StartedAt = DateTime.UtcNow,
            CompletedAt = DateTime.UtcNow,
            IsCancelled = false,
        };

    private static ITag CreateTag(string name, TagKind kind, bool isSpoiler = false, bool isRestricted = false) =>
        Stub<ITag>(new Dictionary<string, object?>
        {
            [nameof(ITag.Name)] = name,
            [nameof(ITag.Kind)] = kind,
            [nameof(ITag.IsSpoiler)] = isSpoiler,
            [nameof(ITag.IsRestricted)] = isRestricted,
        });

    private static IWebUIService CreateWebUiService(string mountPath, IReadOnlyDictionary<WebUILinkType, string> links)
    {
        var provider = Stub<IWebUIProvider>(new Dictionary<string, object?>
        {
            [nameof(IWebUIProvider.MountPath)] = mountPath,
            [nameof(IWebUIProvider.Links)] = links,
        });

        var pluginInfo = (LocalPluginInfo)RuntimeHelpers.GetUninitializedObject(typeof(LocalPluginInfo));
        var providerInfo = new WebUIProviderInfo
        {
            ID = Guid.NewGuid(),
            Version = new Version(1, 0, 0),
            Name = "Shoko Web UI",
            Description = "Web UI",
            Provider = provider,
            ConfigurationInfo = null,
            PluginInfo = pluginInfo,
        };
        typeof(WebUIProviderInfo)
            .GetProperty(nameof(WebUIProviderInfo.MountPath))!
            .SetValue(providerInfo, mountPath);

        return Stub<IWebUIService>(new Dictionary<string, object?>
        {
            [nameof(IWebUIService.ActiveProvider)] = providerInfo,
        });
    }

    private static T Stub<T>(
        IReadOnlyDictionary<string, object?>? properties = null,
        IReadOnlyDictionary<string, object?>? methodResults = null,
        IReadOnlySet<string>? throwingProperties = null) where T : class
    {
        var instance = DispatchProxy.Create<T, PropertyBagProxy>();
        var proxy = (PropertyBagProxy)(object)instance;
        proxy.Properties = properties;
        proxy.MethodResults = methodResults;
        proxy.ThrowingProperties = throwingProperties;
        return instance;
    }

    private class PropertyBagProxy : DispatchProxy
    {
        public IReadOnlyDictionary<string, object?>? Properties { get; set; }
        public IReadOnlyDictionary<string, object?>? MethodResults { get; set; }
        public IReadOnlySet<string>? ThrowingProperties { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null)
                return null;

            if (targetMethod.Name.StartsWith("get_", StringComparison.Ordinal))
            {
                var propertyName = targetMethod.Name["get_".Length..];
                if (ThrowingProperties is not null && ThrowingProperties.Contains(propertyName))
                    throw new NullReferenceException($"Property {propertyName} is unavailable.");
                if (Properties is not null && Properties.TryGetValue(propertyName, out var value))
                    return value;
            }

            if (MethodResults is not null && MethodResults.TryGetValue(targetMethod.Name, out var methodValue))
                return methodValue;

            if (targetMethod.ReturnType.IsGenericType)
            {
                var genericDef = targetMethod.ReturnType.GetGenericTypeDefinition();
                if (genericDef == typeof(IReadOnlyList<>))
                    return Array.CreateInstance(targetMethod.ReturnType.GetGenericArguments()[0], 0);
                if (genericDef == typeof(IReadOnlySet<>))
                    return Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(targetMethod.ReturnType.GetGenericArguments()[0]));
            }

            return targetMethod.ReturnType.IsValueType
                ? Activator.CreateInstance(targetMethod.ReturnType)
                : null;
        }
    }
}
