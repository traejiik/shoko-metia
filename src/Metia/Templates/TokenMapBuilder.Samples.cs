namespace Metia.Templates;

public sealed partial class TokenMapBuilder
{
    /// <summary>
    /// Creates a realistic sample anime token map used for one-click <c>TestWebhook</c> template previews.
    /// </summary>
    /// <param name="shokoWebUiBaseUrl">Optional validated Shoko Web UI base URL.</param>
    /// <returns>Dictionary containing sample values for all smart and atomic tokens.</returns>
    public static IReadOnlyDictionary<string, string?> CreateSampleTokenMap(string? shokoWebUiBaseUrl = null)
    {
        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["embed.title"] = "Frieren: Beyond Journey's End · S1E7 · Like a Fairy Tale",
            ["embed.status"] = "Episode Matched",
            ["series.title"] = "Frieren: Beyond Journey's End",
            ["series.year"] = "2023",
            ["series.type"] = "TV",
            ["series.overview"] = "After a ten-year quest alongside the hero Himmel to defeat the Demon King, the elven mage Frieren begins a new journey to understand humanity and the fleeting nature of time.",
            ["series.rating"] = "9.1",
            ["series.genres"] = "Adventure, Drama, Fantasy",
            ["episode.code"] = "Episode 7",
            ["episode.title"] = "Like a Fairy Tale",
            ["episode.overview"] = "Frieren, Fern, and Stark arrive at a fortified city in the northern plateau where statues commemorate heroes long forgotten, forcing Frieren to confront Aura the Guillotine's envoys.",
            ["episode.air_date"] = "2023-10-20",
            ["tmdb.season"] = "1",
            ["tmdb.episode"] = "7",
            ["tmdb.season_padded"] = "01",
            ["tmdb.episode_padded"] = "07",
            ["media.source"] = "BluRay",
            ["media.resolution"] = "1080p",
            ["media.hdr"] = null,
            ["media.quality"] = "BluRay-1080p",
            ["media.video_codec"] = "h265",
            ["media.audio_codec"] = "flac",
            ["media.audio_channels"] = "2.0",
            ["media.codecs"] = "h265 / flac 2.0",
            ["media.languages"] = "jpn / eng",
            ["media.subtitles"] = "eng",
            ["release.group"] = "SubsPlease",
            ["release.provider"] = "AniDB",
            ["release.filename"] = "[SubsPlease] Sousou no Frieren - 07 (1080p) [A1B2C3D4].mkv",
            ["release.code_block"] = "```\n[SubsPlease] Sousou no Frieren - 07 (1080p) [A1B2C3D4].mkv\n```",
            ["file.name"] = "[SubsPlease] Sousou no Frieren - 07 (1080p) [A1B2C3D4].mkv",
            ["file.path"] = "/anime/Frieren/[SubsPlease] Sousou no Frieren - 07 (1080p) [A1B2C3D4].mkv",
            ["file.size"] = "1.4 GB",
            ["file.ed2k"] = "0123456789ABCDEF0123456789ABCDEF",
            ["link.anidb"] = "[AniDB](https://anidb.net/anime/17617)",
            ["link.tmdb"] = "[TMDB](https://www.themoviedb.org/tv/209867)",
            ["link.mal"] = "[MAL](https://myanimelist.net/anime/52991)",
            ["link.imdb"] = "[IMDb](https://www.imdb.com/title/tt22248376)",
            ["links"] = "[AniDB](https://anidb.net/anime/17617) / [TMDB](https://www.themoviedb.org/tv/209867) / [MAL](https://myanimelist.net/anime/52991) / [IMDb](https://www.imdb.com/title/tt22248376)",
        };

        if (TryParseBaseUri(shokoWebUiBaseUrl, out var baseUri))
            tokens["embed.url"] = CombineUri(baseUri, "/webui", "/collection/series/1");

        return tokens;
    }

    /// <summary>
    /// Creates realistic per-card sample token maps used by the Settings UI live preview.
    /// </summary>
    /// <param name="shokoWebUiBaseUrl">Optional validated Shoko Web UI base URL.</param>
    /// <returns>Sample token maps keyed by <see cref="NotificationTemplateSet"/> card property name.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> CreateSampleTokenMaps(string? shokoWebUiBaseUrl = null)
    {
        var episode = CreateSampleTokenMap(shokoWebUiBaseUrl);
        const string seriesHeading = "Frieren: Beyond Journey's End (2023)";

        return new Dictionary<string, IReadOnlyDictionary<string, string?>>(StringComparer.Ordinal)
        {
            [nameof(NotificationTemplateSet.EpisodeMatched)] = episode,
            [nameof(NotificationTemplateSet.MovieMatched)] = DeriveSampleTokenMap(
                episode,
                ["embed.", "series.", "media.", "release.", "file.", "link"],
                ("series.type", "Movie"),
                ("embed.title", seriesHeading),
                ("embed.status", "Movie Matched")),
            [nameof(NotificationTemplateSet.EpisodesBatched)] = DeriveSampleTokenMap(
                episode,
                ["series.", "link", "embed.url"],
                ("embed.title", "Frieren: Beyond Journey's End · Season 1 · Episodes 1–12"),
                ("embed.status", "12 Episodes Matched"),
                ("batch.title", episode["series.title"] ?? "Unknown"),
                ("batch.count", "12"),
                ("batch.episodes", "E01–E12"),
                ("batch.total_size", "16.8 GB"),
                ("batch.groups", "SubsPlease"),
                ("batch.qualities", "BluRay-1080p")),
            [nameof(NotificationTemplateSet.SeriesAdded)] = DeriveSampleTokenMap(
                episode,
                ["series.", "link", "embed.url"],
                ("embed.title", "Frieren: Beyond Journey's End"),
                ("embed.status", "Series Added")),
            [nameof(NotificationTemplateSet.ManualInteractionNeeded)] = DeriveSampleTokenMap(
                episode,
                ["media.", "release.", "file.", "embed.url"],
                ("embed.title", episode["file.name"] ?? "Unknown"),
                ("embed.status", "Manual interaction needed"),
                ("error.message", "No matching release was found on AniDB for this file.")),
        };
    }

    private static IReadOnlyDictionary<string, string?> DeriveSampleTokenMap(
        IReadOnlyDictionary<string, string?> source,
        string[] keepPrefixes,
        params (string Key, string Value)[] overrides)
    {
        var derived = source
            .Where(pair => keepPrefixes.Any(prefix => pair.Key.StartsWith(prefix, StringComparison.Ordinal)))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

        foreach (var (key, value) in overrides)
            derived[key] = value;

        return derived;
    }
}
