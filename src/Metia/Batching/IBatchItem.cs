using Metia.Discord;
using Metia.Notifications;

namespace Metia.Templates;

/// <summary>
/// An item that <see cref="Metia.Services.NotificationBatcher{TItem}"/> can group and debounce.
/// </summary>
public interface IBatchItem
{
    /// <summary>
    /// Gets the key items are grouped by; items sharing a key are debounced into one batch (ordinal comparison).
    /// </summary>
    string BatchKey { get; }

    internal Reservation? Owner => null;

    /// <summary>
    /// Gets a value indicating whether the item may appear in a summary; otherwise its batch sends individual cards.
    /// </summary>
    bool CanSummarize => true;

    /// <summary>
    /// Gets the pre-built individual envelope emitted when the batch stays below the minimum batch size.
    /// </summary>
    NotificationEnvelope SingleEnvelope { get; }
}
