using Metia.Discord;
using Metia.Notifications;

namespace Metia.Templates;

/// <summary>
/// Lightweight snapshot of a video file event stored while debouncing a per-event-type batch.
/// </summary>
/// <param name="EventName">Video service event name (for example <c>VideoFileHashed</c>); also the batch key.</param>
/// <param name="FileName">Resolved file name shown on the single card, if known.</param>
/// <param name="FileSizeBytes">File size in bytes (0 when unavailable).</param>
/// <param name="SingleEnvelope">Pre-built individual envelope for below-threshold passthrough.</param>
public sealed record FileEventBatchItem(
    string EventName,
    string? FileName,
    long FileSizeBytes,
    NotificationEnvelope SingleEnvelope) : IBatchItem
{
    internal Reservation? Owner { get; init; }
    Reservation? IBatchItem.Owner => Owner;

    /// <inheritdoc />
    public string BatchKey => EventName;
}
