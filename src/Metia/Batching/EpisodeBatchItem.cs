using System.Globalization;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Image;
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
    int VideoId = 0) : IBatchItem
{
    internal Reservation? Owner { get; init; }
    Reservation? IBatchItem.Owner => Owner;

    /// <inheritdoc />
    public string BatchKey => SeriesId.ToString(CultureInfo.InvariantCulture);
}
