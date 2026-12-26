using System.Globalization;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Image;
using Shoko.Abstractions.Video.Release;
using Metia.Discord;
using Metia.Notifications;

namespace Metia.Templates;

/// <summary>
/// Lightweight snapshot of a matched non-movie episode stored while debouncing a series batch.
/// </summary>
/// <param name="SeriesId">Local Shoko series identifier (<c>IShokoSeries.LocalID</c>).</param>
/// <param name="Episodes">Episode type and number pairs linked to this video file.</param>
/// <param name="FileSizeBytes">Video file size in bytes (0 when unavailable).</param>
/// <param name="ReleaseGroup">Resolved release group name, if known.</param>
/// <param name="Quality">Resolved media quality string, if known.</param>
/// <param name="SeriesTokens">Pre-extracted <c>series.*</c> and <c>link*</c> tokens for the series.</param>
/// <param name="PosterImage">Series poster artwork reference, if enabled/available.</param>
/// <param name="BackdropImage">Series backdrop artwork reference, if enabled/available.</param>
/// <param name="SingleEnvelope">Pre-built individual <c>EpisodeMatched</c> envelope for below-threshold passthrough.</param>
/// <param name="VideoId">Optional local Shoko video identifier (<c>IVideo.LocalID</c>) used to avoid double-counting duplicate video items.</param>
/// <param name="AnidbAnimeId">Optional AniDB anime identifier, which groups episodes matched before their local series exists.</param>
public sealed record EpisodeBatchItem(
    int SeriesId,
    IReadOnlyList<(EpisodeType Type, int Number)> Episodes,
    long FileSizeBytes,
    string? ReleaseGroup,
    string? Quality,
    IReadOnlyDictionary<string, string?> SeriesTokens,
    IImage? PosterImage,
    IImage? BackdropImage,
    NotificationEnvelope SingleEnvelope,
    int VideoId = 0,
    int AnidbAnimeId = 0) : IBatchItem
{
    /// <summary>
    /// Release details from the match, kept to rebuild the card from Shoko's current metadata.
    /// </summary>
    internal IReleaseInfo? ReleaseInfo { get; init; }

    /// <summary>
    /// Whether the series is a movie, which only becomes known here when it was matched before its series existed.
    /// </summary>
    internal bool IsMovie { get; init; }

    bool IBatchItem.CanSummarize => !IsMovie;

    internal Reservation? Owner { get; init; }
    Reservation? IBatchItem.Owner => Owner;

    /// <inheritdoc />
    public string BatchKey => AnidbAnimeId > 0
        ? string.Create(CultureInfo.InvariantCulture, $"anidb:{AnidbAnimeId}")
        : SeriesId.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Picks the item that describes the series: the latest with a title, since early matches can lack one.
    /// </summary>
    internal static EpisodeBatchItem SelectSeriesSource(IReadOnlyList<EpisodeBatchItem> items) =>
        items.LastOrDefault(item => !string.IsNullOrWhiteSpace(item.SeriesTokens?.GetValueOrDefault("series.title"))) ?? items[0];
}
