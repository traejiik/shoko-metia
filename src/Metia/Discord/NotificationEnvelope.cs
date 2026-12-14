namespace Metia.Discord;

/// <summary>
/// Lightweight descriptor for locally cached Shoko artwork read lazily at delivery time.
/// </summary>
/// <param name="FileName">Filename referenced by <c>attachment://&lt;FileName&gt;</c> and multipart form headers.</param>
/// <param name="LocalPath">Absolute path to the cached artwork file on disk.</param>
/// <param name="ContentType">MIME content type (for example <c>image/jpeg</c> or <c>image/png</c>).</param>
public sealed record EmbedAttachment(
    string FileName,
    string LocalPath,
    string ContentType);

/// <summary>
/// Notification message queued for delivery, pairing a Discord payload with lazy artwork descriptors.
/// </summary>
/// <param name="Payload">Discord webhook payload.</param>
/// <param name="Attachments">Optional local artwork descriptors read only inside <see cref="DiscordWebhookClient"/>.</param>
public sealed record NotificationEnvelope(
    DiscordWebhookPayload Payload,
    IReadOnlyList<EmbedAttachment>? Attachments = null)
{
    internal Services.NotificationTrace Trace { get; init; } = Services.NotificationTrace.Create("Webhook", null);

    /// <summary>
    /// Local artwork descriptors to upload alongside <see cref="Payload"/>.
    /// </summary>
    public IReadOnlyList<EmbedAttachment> Attachments { get; init; } = Attachments ?? [];
}
