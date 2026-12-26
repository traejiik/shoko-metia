using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Anidb;
using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Events;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Enums;
using Shoko.Abstractions.Video.Events;
using Shoko.Abstractions.Video.Media;
using Shoko.Abstractions.Video.Release;
using Shoko.Abstractions.Video.Services;
using Shoko.Abstractions.Web.Enums;
using Shoko.Abstractions.Web.Services;

namespace Metia.Templates;

/// <summary>
/// Extracts pre-composed smart tokens and atomic metadata, media, and link tokens
/// from Shoko Server v6 entities and events into a token dictionary for <see cref="TemplateRenderer"/>.
/// </summary>
public sealed partial class TokenMapBuilder
{
    private const int OverviewMaxLength = 300;
    private static readonly HashSet<string> UnknownLanguageCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "none",
        "und",
        "unk",
        "x-unk",
        "x-other",
        "x-main",
        "zxx",
        "mul",
        "mis",
        "map",
        "unknown",
        "sdh",
        "undefined",
    };

    private readonly IMetadataService? _metadataService;
    private readonly IWebUIService? _webUiService;
    private readonly ILogger<TokenMapBuilder>? _logger;
    private readonly ConcurrentDictionary<string, byte> _loggedInvalidBaseUrls = new(StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"\[https?://\S+\s+([^\]]+)\]|https?://\S+\s+\[([^\]]+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex AniDbUrlMarkupRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();

    /// <summary>
    /// Initializes a new instance of the <see cref="TokenMapBuilder"/> class.
    /// </summary>
    /// <param name="metadataService">Optional metadata service used for merged genre resolution.</param>
    /// <param name="webUiService">Optional web UI service used to construct Shoko Web UI deep links.</param>
    /// <param name="logger">Optional logger.</param>
    public TokenMapBuilder(
        IMetadataService? metadataService = null,
        IWebUIService? webUiService = null,
        ILogger<TokenMapBuilder>? logger = null)
    {
        _metadataService = metadataService;
        _webUiService = webUiService;
        _logger = logger;
    }

    /// <summary>
    /// Builds a token map for a <see cref="IVideoReleaseService.ReleaseSaved"/> event.
    /// </summary>
    /// <param name="args">Release saved event arguments.</param>
    /// <param name="shokoWebUiBaseUrl">Optional user-configured Shoko Web UI base URL.</param>
    /// <returns>Dictionary of resolved tokens keyed without braces.</returns>
    public IReadOnlyDictionary<string, string?> BuildForReleaseSaved(
        VideoReleaseSavedEventArgs args,
        string? shokoWebUiBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        var video = args.Video;
        var releaseInfo = args.ReleaseInfo;
        var series = video?.Series?.FirstOrDefault();
        var episodes = video?.Episodes?.Where(e => e is not null).ToList() ?? [];
        var singleEpisode = episodes.Count == 1 ? episodes[0] : null;
        var isMovie = series?.Type == AnimeType.Movie;

        PopulateSeriesTokens(tokens, series);
        PopulateEpisodeTokens(tokens, episodes);
        PopulateMediaAndFileTokens(tokens, video, releaseInfo);

        var seriesTitle = tokens.GetValueOrDefault("series.title");
        var seriesYear = tokens.GetValueOrDefault("series.year");
        var episodeCode = tokens.GetValueOrDefault("episode.code");
        var episodeTitle = tokens.GetValueOrDefault("episode.title");
        var fileName = tokens.GetValueOrDefault("file.name");

        if (isMovie)
        {
            var movieHeading = FormatMovieHeading(seriesTitle, seriesYear);
            var isMultiPartMovie = episodes.Count > 1 ||
                (series is not null &&
                 (series.EpisodeCounts?.Episodes > 1 ||
                  series.Episodes?.Count(e => e?.Type == EpisodeType.Episode) > 1));
            var appendEpisodeCode = isMultiPartMovie || singleEpisode?.Type is not null and not EpisodeType.Episode;
            tokens["embed.title"] = appendEpisodeCode && movieHeading is not null && episodeCode is not null
                ? $"{movieHeading} - {episodeCode}"
                : movieHeading ?? fileName ?? "Unknown";
            tokens["embed.status"] = "Movie Matched";
        }
        else
        {
            if (tokens.TryGetValue("tmdb.season", out var season) && tokens.TryGetValue("tmdb.episode", out var number))
                episodeCode = $"S{season}E{number}";
            var titleParts = new[] { seriesTitle, episodeCode, episodeTitle }
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .ToArray();
            tokens["embed.title"] = titleParts.Length > 0
                ? string.Join(" · ", titleParts)
                : fileName ?? "Unknown";
            tokens["embed.status"] = "Episode Matched";
        }

        var linkOrder = !isMovie && singleEpisode is not null ? SingleEpisodeLinkOrder : SeriesOrMovieLinkOrder;
        SetIfNotEmpty(
            tokens,
            "embed.url",
            BuildWebUiUrl(
                shokoWebUiBaseUrl,
                linkOrder,
                series?.LocalID,
                singleEpisode?.LocalID,
                video?.LocalID));

        return tokens;
    }

    /// <summary>
    /// Builds a token map for a debounced batch of non-movie <see cref="IVideoReleaseService.ReleaseSaved"/> events.
    /// </summary>
    /// <param name="items">Ordered episode snapshots belonging to the same series.</param>
    /// <param name="shokoWebUiBaseUrl">Optional user-configured Shoko Web UI base URL.</param>
    /// <returns>Dictionary of resolved batch, series, and link tokens keyed without braces.</returns>
    public IReadOnlyDictionary<string, string?> BuildForEpisodesBatched(
        IReadOnlyList<EpisodeBatchItem> items,
        string? shokoWebUiBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0)
            throw new ArgumentException("Batch must contain at least one episode item.", nameof(items));

        var source = EpisodeBatchItem.SelectSeriesSource(items);
        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (source.SeriesTokens is not null)
        {
            foreach (var (key, value) in source.SeriesTokens)
            {
                if ((key.StartsWith("series.", StringComparison.Ordinal)
                        || key.StartsWith("link.", StringComparison.Ordinal)
                        || string.Equals(key, "links", StringComparison.Ordinal))
                    && !string.IsNullOrWhiteSpace(value))
                {
                    tokens[key] = value;
                }
            }
        }

        var distinctEpisodes = items
            .Where(i => i.Episodes is not null)
            .SelectMany(i => i.Episodes)
            .Distinct()
            .ToList();

        var batchCount = distinctEpisodes.Count > 0 ? distinctEpisodes.Count : items.Count;
        var countText = batchCount.ToString(CultureInfo.InvariantCulture);

        var heading = tokens.GetValueOrDefault("series.title") ?? "Unknown";
        tokens["batch.title"] = heading;
        var mapped = items.Select(item => (
            Season: item.SeriesTokens?.GetValueOrDefault("tmdb.season"),
            Number: item.SeriesTokens?.GetValueOrDefault("tmdb.episode"))).ToList();
        if (mapped.All(ep => int.TryParse(ep.Season, out _) && int.TryParse(ep.Number, out _)))
        {
            foreach (var group in mapped.GroupBy(ep => int.Parse(ep.Season!, CultureInfo.InvariantCulture)).OrderBy(g => g.Key))
            {
                var numbers = group.Select(ep => int.Parse(ep.Number!, CultureInfo.InvariantCulture)).Distinct().Order().ToList();
                heading += $" · Season {group.Key} · {GetEpisodeTypeLabel(EpisodeType.Episode, numbers.Count > 1)} {FormatNumberRuns(numbers)}";
            }
        }
        else
        {
            foreach (var group in distinctEpisodes.GroupBy(ep => ep.Type).OrderBy(g => GetEpisodeTypeMetadata(g.Key).Order))
            {
                var numbers = group.Select(ep => ep.Number).Distinct().Order().ToList();
                heading += $" · {GetEpisodeTypeLabel(group.Key, numbers.Count > 1)} {FormatNumberRuns(numbers)}";
            }
        }
        tokens["embed.title"] = heading;
        tokens["batch.count"] = countText;
        tokens["embed.status"] = batchCount == 1
            ? "1 Episode Matched"
            : $"{countText} Episodes Matched";

        SetIfNotEmpty(tokens, "batch.episodes", FormatBatchedEpisodes(distinctEpisodes));

        var seenVideoIds = new HashSet<int>();
        var totalBytes = 0L;
        foreach (var item in items)
        {
            if (item.VideoId > 0 && !seenVideoIds.Add(item.VideoId))
                continue;

            totalBytes += Math.Max(0L, item.FileSizeBytes);
        }

        if (totalBytes > 0)
            tokens["batch.total_size"] = FormatFileSize(totalBytes);

        if (DeduplicateNames(items.Select(i => i.ReleaseGroup)) is { } groups)
            tokens["batch.groups"] = TemplateRenderer.Truncate(groups, 256);

        if (DeduplicateNames(items.Select(i => i.Quality)) is { } qualities)
            tokens["batch.qualities"] = TemplateRenderer.Truncate(qualities, 256);

        SetIfNotEmpty(
            tokens,
            "embed.url",
            BuildWebUiUrl(shokoWebUiBaseUrl, SeriesAddedLinkOrder, source.SeriesId > 0 ? source.SeriesId : null, null, null));

        return tokens;
    }

    /// <summary>
    /// Builds a token map for a <see cref="IMetadataService.SeriesAdded"/> event.
    /// </summary>
    /// <param name="args">Series info updated event arguments.</param>
    /// <param name="shokoWebUiBaseUrl">Optional user-configured Shoko Web UI base URL.</param>
    /// <returns>Dictionary of resolved tokens keyed without braces.</returns>
    public IReadOnlyDictionary<string, string?> BuildForSeriesAdded(
        SeriesInfoUpdatedEventArgs args,
        string? shokoWebUiBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        var series = args.SeriesInfo;
        PopulateSeriesTokens(tokens, series);

        var seriesTitle = tokens.GetValueOrDefault("series.title");
        var seriesYear = tokens.GetValueOrDefault("series.year");
        var isMovie = series?.Type == AnimeType.Movie;

        tokens["embed.title"] = isMovie
            ? FormatMovieHeading(seriesTitle, seriesYear) ?? "Unknown"
            : seriesTitle ?? "Unknown";
        tokens["embed.status"] = "Series Added";

        var shokoSeriesId = series is IShokoSeries shokoSeries && shokoSeries.LocalID > 0
            ? shokoSeries.LocalID
            : series?.ShokoSeriesIDs?.FirstOrDefault(id => id > 0);
        SetIfNotEmpty(
            tokens,
            "embed.url",
            BuildWebUiUrl(shokoWebUiBaseUrl, SeriesAddedLinkOrder, shokoSeriesId, null, null));

        return tokens;
    }

    /// <summary>
    /// Builds a token map for a failed <see cref="IVideoReleaseService.SearchCompleted"/> event (<c>MappingFailed</c>).
    /// </summary>
    /// <param name="args">Release search completed event arguments.</param>
    /// <param name="shokoWebUiBaseUrl">Optional user-configured Shoko Web UI base URL.</param>
    /// <returns>Dictionary of resolved tokens keyed without braces.</returns>
    public IReadOnlyDictionary<string, string?> BuildForMappingFailed(
        VideoReleaseSearchCompletedEventArgs args,
        string? shokoWebUiBaseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(args);

        var tokens = new Dictionary<string, string?>(StringComparer.Ordinal);
        var video = args.Video;
        PopulateMediaAndFileTokens(tokens, video, args.ReleaseInfo);

        tokens["embed.title"] = FirstNonEmpty(tokens.GetValueOrDefault("file.name"), tokens.GetValueOrDefault("file.ed2k")) ?? "Unknown";
        tokens["embed.status"] = "Manual interaction needed";
        SetIfNotEmpty(tokens, "error.message", args.Exception?.Message);
        SetIfNotEmpty(
            tokens,
            "embed.url",
            BuildWebUiUrl(shokoWebUiBaseUrl, MappingFailedLinkOrder, null, null, video?.LocalID));

        return tokens;
    }

    private void PopulateSeriesTokens(Dictionary<string, string?> tokens, ISeries? series)
    {
        if (series is null)
            return;

        SetIfNotEmpty(tokens, "series.title", series.Title);
        if (series.AirDate is { } airDate)
            tokens["series.year"] = airDate.Year.ToString(CultureInfo.InvariantCulture);

        if (series.Type != AnimeType.Unknown)
            tokens["series.type"] = series.Type.ToString();

        SetIfNotEmpty(tokens, "series.overview", FormatOverview(GetOverviewText(series)));

        if (series.Rating > 0)
            tokens["series.rating"] = series.Rating.ToString("0.0", CultureInfo.InvariantCulture);

        SetIfNotEmpty(tokens, "series.genres", ExtractGenres(series));
        PopulateLinkTokens(tokens, series);
    }

    private static void PopulateEpisodeTokens(Dictionary<string, string?> tokens, IReadOnlyList<IShokoEpisode> episodes)
    {
        if (episodes.Count == 0)
            return;

        if (episodes.Count == 1)
        {
            var episode = episodes[0];
            tokens["episode.code"] = FormatEpisodeCode(episode.Type, episode.EpisodeNumber);
            SetIfNotEmpty(tokens, "episode.title", episode.Title);
            SetIfNotEmpty(tokens, "episode.overview", FormatOverview(GetOverviewText(episode)));
            if (episode.AirDate is { } airDate)
                tokens["episode.air_date"] = airDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var tmdbEpisode = episode.LinkedEpisodes?.FirstOrDefault(e => e is not null && (e.Source ?? e.ID?.Source) == MetadataSource.TMDB);
            if (tmdbEpisode is not null)
            {
                if (tmdbEpisode.SeasonNumber is { } season)
                {
                    tokens["tmdb.season"] = season.ToString(CultureInfo.InvariantCulture);
                    tokens["tmdb.season_padded"] = season.ToString("D2", CultureInfo.InvariantCulture);
                }

                if (tmdbEpisode.EpisodeNumber > 0)
                {
                    tokens["tmdb.episode"] = tmdbEpisode.EpisodeNumber.ToString(CultureInfo.InvariantCulture);
                    tokens["tmdb.episode_padded"] = tmdbEpisode.EpisodeNumber.ToString("D2", CultureInfo.InvariantCulture);
                }
            }

            return;
        }

        SetIfNotEmpty(tokens, "episode.code", FormatMultiEpisodeCode(episodes));
    }

    private static void PopulateMediaAndFileTokens(
        Dictionary<string, string?> tokens,
        IVideo? video,
        IReleaseInfo? releaseInfo)
    {
        var primaryFile = ResolvePrimaryFile(video);
        var fileName = FirstNonEmpty(primaryFile?.FileName, video?.EarliestKnownName);
        SetIfNotEmpty(tokens, "file.name", fileName);
        if (primaryFile is not null)
            SetIfNotEmpty(tokens, "file.path", FirstNonEmpty(primaryFile.RelativePath, SafeGetFilePath(primaryFile)));

        var size = ResolveFileSize(primaryFile, video);
        if (size > 0)
            tokens["file.size"] = FormatFileSize(size);

        SetIfNotEmpty(tokens, "file.ed2k", video?.ED2K);

        string? mediaSource = null;
        if (releaseInfo is not null)
        {
            var groupName = FirstNonEmpty(releaseInfo.Group?.Name, releaseInfo.Group?.ShortName);
            SetIfNotEmpty(tokens, "release.group", groupName);
            SetIfNotEmpty(tokens, "release.provider", releaseInfo.ProviderName);

            if (releaseInfo.Source is not ReleaseSource.Unknown and not ReleaseSource.Other)
            {
                mediaSource = releaseInfo.Source.ToString();
                tokens["media.source"] = mediaSource;
            }
        }

        var releaseFilename = FirstNonEmpty(releaseInfo?.OriginalFilename, fileName);
        if (releaseFilename is not null)
        {
            tokens["release.filename"] = releaseFilename;
            tokens["release.code_block"] = $"```\n{releaseFilename.Replace("```", "``\u200B`", StringComparison.Ordinal)}\n```";
        }

        PopulateTechnicalMediaTokens(tokens, video, releaseInfo, mediaSource);
    }

    private static void PopulateTechnicalMediaTokens(
        Dictionary<string, string?> tokens,
        IVideo? video,
        IReleaseInfo? releaseInfo,
        string? mediaSource)
    {
        var mediaInfo = video?.MediaInfo;
        var videoStream = mediaInfo?.VideoStream ?? mediaInfo?.VideoStreams?.FirstOrDefault();
        var audioStream = mediaInfo?.AudioStreams?.FirstOrDefault(s => s is not null && s.IsDefault)
            ?? mediaInfo?.AudioStreams?.FirstOrDefault(s => s is not null);

        var resolution = ResolveResolution(videoStream);
        var hdr = NonEmptyOrNull(videoStream?.Format?.HDR);

        SetIfNotEmpty(tokens, "media.resolution", resolution);
        SetIfNotEmpty(tokens, "media.hdr", hdr);

        var qualityBase = JoinPair(mediaSource, resolution, "-");
        SetIfNotEmpty(tokens, "media.quality", JoinPair(qualityBase, hdr, " "));

        var videoCodec = FirstNonEmpty(
            videoStream?.Codec?.Simplified,
            videoStream?.Codec?.Name,
            videoStream?.Format?.Name);
        var audioCodec = FirstNonEmpty(
            audioStream?.Codec?.Simplified,
            audioStream?.Format?.Name,
            audioStream?.Codec?.Name);
        var audioChannels = FormatAudioChannels(audioStream?.Channels ?? 0);

        SetIfNotEmpty(tokens, "media.video_codec", videoCodec);
        SetIfNotEmpty(tokens, "media.audio_codec", audioCodec);
        SetIfNotEmpty(tokens, "media.audio_channels", audioChannels);

        var audioSummary = JoinPair(audioCodec, audioChannels, " ");
        SetIfNotEmpty(tokens, "media.codecs", JoinPair(videoCodec, audioSummary, " / "));

        SetIfNotEmpty(
            tokens,
            "media.languages",
            ExtractLanguageList(
                mediaInfo?.AudioStreams,
                video?.AudioLanguages,
                releaseInfo?.MediaInfo?.AudioLanguages));

        SetIfNotEmpty(
            tokens,
            "media.subtitles",
            ExtractLanguageList(
                mediaInfo?.TextStreams,
                video?.SubtitleLanguages,
                releaseInfo?.MediaInfo?.SubtitleLanguages));
    }

    private string? ExtractGenres(ISeries series)
    {
        var shokoSeries = series as IShokoSeries;
        if (_metadataService is not null && shokoSeries is { AnidbAnimeID: > 0 })
        {
            var merged = _metadataService.GetMergedGenres(shokoSeries.AnidbAnimeID);
            if (merged is { Count: > 0 })
            {
                var names = DeduplicateNames(merged.Select(t => t?.Name));
                if (names is not null)
                    return names;
            }
        }

        var fallbackTags = shokoSeries?.AnidbAnime?.Tags?.Cast<ITag>()
            ?? series.Tags;
        if (fallbackTags is null)
            return null;

        var genreNames = fallbackTags
            .Where(t => t is not null
                && t.Kind == TagKind.Genre
                && !t.IsSpoiler
                && !t.IsRestricted
                && t is not IAnidbTagForAnime { IsLocalSpoiler: true })
            .Select(t => t.Name);

        return DeduplicateNames(genreNames);
    }

    private static string? FormatMovieHeading(string? title, string? year) =>
        string.IsNullOrWhiteSpace(title)
            ? null
            : string.IsNullOrWhiteSpace(year)
                ? title
                : $"{title} ({year})";

    private static string FormatEpisodeCode(EpisodeType type, int episodeNumber) =>
        type == EpisodeType.Episode
            ? $"Episode {episodeNumber}"
            : $"{type} {episodeNumber}";

    private static string FormatMultiEpisodeCode(IReadOnlyList<IShokoEpisode> episodes)
    {
        var groups = new List<(EpisodeType Type, List<int> Numbers)>();
        var groupIndices = new Dictionary<EpisodeType, int>();

        foreach (var episode in episodes)
        {
            if (!groupIndices.TryGetValue(episode.Type, out var groupIndex))
            {
                groupIndex = groups.Count;
                groupIndices[episode.Type] = groupIndex;
                groups.Add((episode.Type, []));
            }

            groups[groupIndex].Numbers.Add(episode.EpisodeNumber);
        }

        var parts = new List<string>(groups.Count);
        foreach (var (type, rawNumbers) in groups)
        {
            var numbers = rawNumbers.Distinct().OrderBy(n => n).ToList();
            var label = GetEpisodeTypeLabel(type, plural: numbers.Count > 1);
            parts.Add($"{label} {FormatNumberRuns(numbers)}");
        }

        return string.Join(", ", parts);
    }

    private static string GetEpisodeTypeLabel(EpisodeType type, bool plural) =>
        (type, plural) switch
        {
            (EpisodeType.Episode, true) => "Episodes",
            (EpisodeType.Episode, false) => "Episode",
            (EpisodeType.Credits, _) => "Credits",
            (EpisodeType.Parody, true) => "Parodies",
            (EpisodeType.Parody, false) => "Parody",
            (_, true) => $"{type}s",
            (_, false) => type.ToString(),
        };

    private static string FormatNumberRuns(IReadOnlyList<int> sortedNumbers, Func<int, string>? formatNumber = null)
    {
        var format = formatNumber ?? (static n => n.ToString(CultureInfo.InvariantCulture));
        var ranges = new List<string>();
        var start = sortedNumbers[0];
        var end = start;

        for (var i = 1; i < sortedNumbers.Count; i++)
        {
            var current = sortedNumbers[i];
            if (current == end + 1)
            {
                end = current;
                continue;
            }

            ranges.Add(start == end ? format(start) : $"{format(start)}\u2013{format(end)}");
            start = end = current;
        }

        ranges.Add(start == end ? format(start) : $"{format(start)}\u2013{format(end)}");
        return string.Join(", ", ranges);
    }

    private static string? FormatBatchedEpisodes(IReadOnlyList<(EpisodeType Type, int Number)> episodes)
    {
        if (episodes.Count == 0)
            return null;

        var parts = new List<string>();
        foreach (var group in episodes
            .GroupBy(e => e.Type)
            .Select(g => (Group: g, Meta: GetEpisodeTypeMetadata(g.Key)))
            .OrderBy(x => x.Meta.Order))
        {
            var prefix = group.Meta.Prefix;
            var numbers = group.Group.Select(e => e.Number).Distinct().OrderBy(n => n).ToList();
            parts.Add(FormatNumberRuns(numbers, n => string.Create(CultureInfo.InvariantCulture, $"{prefix}{n:D2}")));
        }

        return string.Join(", ", parts);
    }

    private static (int Order, string Prefix) GetEpisodeTypeMetadata(EpisodeType type) =>
        type switch
        {
            EpisodeType.Episode => (0, "E"),
            EpisodeType.Special => (1, "S"),
            EpisodeType.Credits => (2, "C"),
            EpisodeType.Trailer => (3, "T"),
            EpisodeType.Parody => (4, "P"),
            _ => (5, "O"),
        };

    private static string? GetOverviewText(IWithOverviews? container) =>
        FirstNonEmpty(container?.PreferredOverview?.Value, container?.DefaultOverview?.Value);

    internal static string? FormatOverview(string? rawOverview)
    {
        if (string.IsNullOrWhiteSpace(rawOverview))
            return null;

        var stripped = AniDbUrlMarkupRegex().Replace(rawOverview, "$1$2");
        var normalised = WhitespaceRegex().Replace(stripped, " ").Trim();
        if (string.IsNullOrEmpty(normalised))
            return null;

        if (normalised.Length <= OverviewMaxLength)
            return normalised;

        var maxBody = OverviewMaxLength - 3;
        var lastSpace = normalised.LastIndexOf(' ', maxBody);
        var cutIndex = lastSpace > maxBody / 2 ? lastSpace : maxBody;
        if (cutIndex > 0 && char.IsHighSurrogate(normalised[cutIndex - 1]))
            cutIndex--;
        var body = normalised[..cutIndex].TrimEnd();
        return string.Concat(body, "...");
    }

    private static string? ResolveResolution(IVideoStream? videoStream)
    {
        if (videoStream is null)
            return null;

        if (!string.IsNullOrWhiteSpace(videoStream.Resolution))
            return videoStream.Resolution.Trim();

        if (videoStream.Height > 0)
        {
            return (videoStream.Width, videoStream.Height) switch
            {
                ( >= 3800, _) or (_, >= 2100) => "2160p",
                ( >= 1900, _) or (_, >= 1060) => "1080p",
                ( >= 1260, _) or (_, >= 700) => "720p",
                (_, >= 560) => "576p",
                (_, >= 460) => "480p",
                _ => $"{videoStream.Height}p",
            };
        }

        return null;
    }

    private static string? FormatAudioChannels(int channels) =>
        channels switch
        {
            <= 0 => null,
            1 => "1.0",
            2 => "2.0",
            6 => "5.1",
            8 => "7.1",
            _ => $"{channels}.0",
        };

    private static string? ExtractLanguageList(
        IEnumerable<IStream>? streams,
        params IEnumerable<TitleLanguage>?[] fallbackLanguageSets)
    {
        var seenLanguages = new HashSet<TitleLanguage>();
        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();

        void AddLanguage(string? rawCode, TitleLanguage enumLanguage)
        {
            var code = NormaliseLanguageCode(rawCode);
            var resolvedLanguage = enumLanguage is not TitleLanguage.None and not TitleLanguage.Unknown and not TitleLanguage.Main
                ? enumLanguage
                : TitleLanguage.None;

            if (code is not null && LanguageExtensions.TryGetTitleLanguage(code, out var parsedLanguage))
                resolvedLanguage = parsedLanguage;

            var outputCode = code ?? (resolvedLanguage is not TitleLanguage.None ? NormaliseLanguageCode(resolvedLanguage.GetString()) : null);
            if (outputCode is null)
                return;

            if (resolvedLanguage is not TitleLanguage.None && !seenLanguages.Add(resolvedLanguage))
                return;

            if (seenCodes.Add(outputCode))
                ordered.Add(outputCode);
        }

        if (streams is not null)
        {
            foreach (var stream in streams)
            {
                if (stream is not null)
                    AddLanguage(stream.LanguageCode, stream.Language);
            }
        }

        if (ordered.Count == 0)
        {
            foreach (var fallbackSet in fallbackLanguageSets)
            {
                if (fallbackSet is null)
                    continue;

                foreach (var language in fallbackSet)
                    AddLanguage(null, language);

                if (ordered.Count > 0)
                    break;
            }
        }

        return ordered.Count > 0 ? string.Join(" / ", ordered) : null;
    }

    private static string? NormaliseLanguageCode(string? rawCode)
    {
        if (string.IsNullOrWhiteSpace(rawCode))
            return null;

        var trimmed = rawCode.Trim().ToLowerInvariant();
        return UnknownLanguageCodes.Contains(trimmed) ? null : trimmed;
    }

    private static string? DeduplicateNames(IEnumerable<string?> values)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<string>();
        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            var trimmed = value.Trim();
            if (seen.Add(trimmed))
                ordered.Add(trimmed);
        }

        return ordered.Count > 0 ? string.Join(", ", ordered) : null;
    }

    private static string? JoinPair(string? left, string? right, string separator) =>
        (left, right) switch
        {
            (not null, not null) => $"{left}{separator}{right}",
            (not null, null) => left,
            (null, not null) => right,
            _ => null,
        };

    private static string? SafeGetFilePath(IVideoFile file) =>
        file.IsAvailable ? file.Path : null;

    private static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    private static void SetIfNotEmpty(Dictionary<string, string?> tokens, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            tokens[key] = value.Trim();
    }

    private static string? NonEmptyOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        }

        return null;
    }

    /// <summary>
    /// Picks the file that represents a video: the first available file, else the first file.
    /// </summary>
    /// <param name="video">Video whose files to inspect.</param>
    /// <returns>The primary file, or <c>null</c> when the video has no files.</returns>
    internal static IVideoFile? ResolvePrimaryFile(IVideo? video) =>
        video?.Files?.FirstOrDefault(f => f is not null && f.IsAvailable)
        ?? video?.Files?.FirstOrDefault(f => f is not null);

    /// <summary>
    /// Returns the file's size when known, else the video's size.
    /// </summary>
    /// <param name="file">File whose size to prefer.</param>
    /// <param name="video">Video whose size is the fallback.</param>
    /// <returns>Size in bytes, or <c>0</c> when neither is known.</returns>
    internal static long ResolveFileSize(IVideoFile? file, IVideo? video) =>
        file?.Size > 0 ? file.Size : video?.Size ?? 0;

    internal static string FormatFileSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unitIndex = 0;

        while (value >= 1024 && unitIndex < units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return unitIndex == 0
            ? $"{bytes} B"
            : string.Create(CultureInfo.InvariantCulture, $"{value:0.##} {units[unitIndex]}");
    }
}
