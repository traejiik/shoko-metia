using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Metadata;
using Shoko.Abstractions.Metadata.Anidb;
using Shoko.Abstractions.Metadata.Containers;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Web.Enums;

namespace Metia.Templates;

public sealed partial class TokenMapBuilder
{
    private static readonly WebUILinkType[] SingleEpisodeLinkOrder = [WebUILinkType.Episode, WebUILinkType.Series, WebUILinkType.Video, WebUILinkType.Home];
    private static readonly WebUILinkType[] SeriesOrMovieLinkOrder = [WebUILinkType.Series, WebUILinkType.Video, WebUILinkType.Home];
    private static readonly WebUILinkType[] SeriesAddedLinkOrder = [WebUILinkType.Series, WebUILinkType.Home];
    private static readonly WebUILinkType[] MappingFailedLinkOrder = [WebUILinkType.Video, WebUILinkType.Home];

    [GeneratedRegex(@"\{[a-zA-Z0-9_]+\}", RegexOptions.CultureInvariant)]
    private static partial Regex UnresolvedRoutePlaceholderRegex();

    private static void PopulateLinkTokens(Dictionary<string, string?> tokens, ISeries series)
    {
        var shokoSeries = series as IShokoSeries;
        var anidbId = shokoSeries?.AnidbAnimeID > 0
            ? shokoSeries.AnidbAnimeID
            : (series.Source ?? series.ID?.Source) == MetadataSource.AniDB && series.ID is not null && series.ID.TryGetNumericID<int>(out var parsedAnidbId) && parsedAnidbId > 0
                ? parsedAnidbId
                : (int?)null;

        var anidbLink = anidbId is { } anidbAnimeId ? $"[AniDB](https://anidb.net/anime/{anidbAnimeId})" : null;
        var tmdbLink = ResolveTmdbLink(series, shokoSeries);
        var malLink = ResolveMalLink(series, shokoSeries);
        var imdbLink = ResolveImdbLink(series, shokoSeries);

        SetIfNotEmpty(tokens, "link.anidb", anidbLink);
        SetIfNotEmpty(tokens, "link.tmdb", tmdbLink);
        SetIfNotEmpty(tokens, "link.mal", malLink);
        SetIfNotEmpty(tokens, "link.imdb", imdbLink);

        var combined = new[] { anidbLink, tmdbLink, malLink, imdbLink }
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToArray();
        if (combined.Length > 0)
            tokens["links"] = string.Join(" / ", combined);
    }

    private static string? ResolveTmdbLink(ISeries series, IShokoSeries? shokoSeries)
    {
        var linkedMovie = shokoSeries?.LinkedMovies?.FirstOrDefault(m => m is not null && (m.Source ?? m.ID?.Source) == MetadataSource.TMDB);
        if (linkedMovie is not null && !string.IsNullOrWhiteSpace(linkedMovie.ID?.ID))
            return $"[TMDB](https://www.themoviedb.org/movie/{linkedMovie.ID.ID})";

        var linkedSeries = shokoSeries?.LinkedSeries?.FirstOrDefault(s => s is not null && (s.Source ?? s.ID?.Source) == MetadataSource.TMDB);
        if (linkedSeries is not null && !string.IsNullOrWhiteSpace(linkedSeries.ID?.ID))
            return $"[TMDB](https://www.themoviedb.org/tv/{linkedSeries.ID.ID})";

        var movieXref = series.MetadataMovieCrossReferences?.FirstOrDefault(x => x?.Source == MetadataSource.TMDB && x.ProviderID is not null);
        if (movieXref?.ProviderID is { } movieProviderId && !string.IsNullOrWhiteSpace(movieProviderId.ID))
            return $"[TMDB](https://www.themoviedb.org/movie/{movieProviderId.ID})";

        var seriesXref = series.MetadataSeriesCrossReferences?.FirstOrDefault(x => x?.Source == MetadataSource.TMDB && x.ProviderID is not null);
        if (seriesXref?.ProviderID is { } seriesProviderId && !string.IsNullOrWhiteSpace(seriesProviderId.ID))
        {
            var segment = seriesProviderId.EntityType == MetadataEntityType.Movie ? "movie" : "tv";
            return $"[TMDB](https://www.themoviedb.org/{segment}/{seriesProviderId.ID})";
        }

        return null;
    }

    private static string? ResolveMalLink(ISeries series, IShokoSeries? shokoSeries)
    {
        var malId = shokoSeries?.AnidbAnime?.MalIDs?.FirstOrDefault(id => id > 0);
        if (malId is > 0)
            return $"[MAL](https://myanimelist.net/anime/{malId.Value})";

        var resource = FindCrossReferenceResource(series, shokoSeries, "MAL", "MyAnimeList");
        return FormatResourceLink(resource, "MAL", "https://myanimelist.net/anime/");
    }

    private static string? ResolveImdbLink(ISeries series, IShokoSeries? shokoSeries)
    {
        foreach (var candidate in EnumerateRelatedMetadata(series, shokoSeries))
        {
            var imdbGuid = candidate.CrossSourceIDs?.FirstOrDefault(id =>
                id is not null &&
                string.Equals(id.Source?.Value, "imdb", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(id.ID));
            if (imdbGuid is not null)
                return $"[IMDb](https://www.imdb.com/title/{imdbGuid.ID})";
        }

        var resource = FindCrossReferenceResource(series, shokoSeries, "IMDb");
        return FormatResourceLink(resource, "IMDb", "https://www.imdb.com/title/");
    }

    private static string? FormatResourceLink(Resource? resource, string label, string idUrlPrefix)
    {
        if (resource is null)
            return null;

        if (!string.IsNullOrWhiteSpace(resource.ID))
            return $"[{label}]({idUrlPrefix}{resource.ID.Trim()})";

        return IsHttpUrl(resource.Url) ? $"[{label}]({resource.Url})" : null;
    }

    private static IEnumerable<IWithCrossSources> EnumerateRelatedMetadata(ISeries series, IShokoSeries? shokoSeries)
    {
        yield return series;

        if (shokoSeries?.AnidbAnime is { } anime)
            yield return anime;

        if (shokoSeries?.LinkedMovies is { } linkedMovies)
        {
            foreach (var movie in linkedMovies)
            {
                if (movie is not null)
                    yield return movie;
            }
        }

        if (shokoSeries?.LinkedSeries is { } linkedSeries)
        {
            foreach (var linked in linkedSeries)
            {
                if (linked is not null)
                    yield return linked;
            }
        }
    }

    private static Resource? FindCrossReferenceResource(ISeries series, IShokoSeries? shokoSeries, params string[] exactNames)
    {
        foreach (var holder in EnumerateRelatedMetadata(series, shokoSeries).OfType<IWithResources>())
        {
            var resources = holder.Resources;
            if (resources is null)
                continue;

            foreach (var resource in resources)
            {
                if (resource is null || resource.Type != ResourceType.CrossReference || string.IsNullOrWhiteSpace(resource.Name))
                    continue;

                var trimmedName = resource.Name.Trim();
                if (exactNames.Any(n => string.Equals(trimmedName, n, StringComparison.OrdinalIgnoreCase)))
                    return resource;
            }
        }

        return null;
    }

    private string? BuildWebUiUrl(
        string? rawBaseUrl,
        IReadOnlyList<WebUILinkType> linkPriority,
        int? seriesId,
        int? episodeId,
        int? videoId)
    {
        if (string.IsNullOrWhiteSpace(rawBaseUrl))
            return null;

        if (!TryParseBaseUri(rawBaseUrl, out var baseUri))
        {
            var trimmed = rawBaseUrl.Trim();
            if (_loggedInvalidBaseUrls.TryAdd(trimmed, 0))
                _logger?.LogWarning("Ignoring invalid ShokoWebUiBaseUrl '{BaseUrl}'; expected an absolute http or https URI.", trimmed);
            return null;
        }

        var activeProvider = _webUiService?.ActiveProvider;
        if (activeProvider?.Links is null)
            return null;

        foreach (var linkType in linkPriority)
        {
            if (!activeProvider.Links.TryGetValue(linkType, out var template) || string.IsNullOrWhiteSpace(template))
                continue;

            var route = template;
            if (seriesId is > 0)
                route = route.Replace("{seriesID}", seriesId.Value.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
            if (episodeId is > 0)
                route = route.Replace("{episodeID}", episodeId.Value.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
            if (videoId is > 0)
                route = route.Replace("{videoID}", videoId.Value.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);

            if (UnresolvedRoutePlaceholderRegex().IsMatch(route))
                continue;

            return CombineUri(baseUri, activeProvider.MountPath, route);
        }

        return null;
    }

    internal static bool TryParseBaseUri(string? rawBaseUrl, out Uri baseUri)
    {
        baseUri = null!;
        if (string.IsNullOrWhiteSpace(rawBaseUrl))
            return false;

        if (!Uri.TryCreate(rawBaseUrl.Trim(), UriKind.Absolute, out var parsed))
            return false;

        if (parsed.Scheme is not ("http" or "https") || string.IsNullOrWhiteSpace(parsed.Host))
            return false;

        baseUri = parsed;
        return true;
    }

    private static string CombineUri(Uri baseUri, string? mountPath, string? route)
    {
        var authority = baseUri.GetLeftPart(UriPartial.Authority);
        var pathParts = new List<string>();

        var basePath = baseUri.AbsolutePath.Trim('/');
        if (!string.IsNullOrEmpty(basePath))
            pathParts.Add(basePath);

        var trimmedMount = mountPath?.Trim('/');
        if (!string.IsNullOrEmpty(trimmedMount)
            && !basePath.Equals(trimmedMount, StringComparison.OrdinalIgnoreCase)
            && !basePath.EndsWith($"/{trimmedMount}", StringComparison.OrdinalIgnoreCase))
        {
            pathParts.Add(trimmedMount);
        }

        var trimmedRoute = route?.Trim('/');
        if (!string.IsNullOrEmpty(trimmedRoute))
            pathParts.Add(trimmedRoute);

        return pathParts.Count == 0
            ? $"{authority}/"
            : $"{authority}/{string.Join('/', pathParts)}";
    }
}
