using System.Text.Json.Serialization;

namespace Metia.Discord;

/// <summary>
/// Top-level payload sent to a Discord Webhook endpoint.
/// </summary>
public sealed record DiscordWebhookPayload
{
    /// <summary>Sender display name for this message.</summary>
    [JsonPropertyName("username")]
    public string? Username { get; init; }

    /// <summary>Sender image for this message.</summary>
    [JsonPropertyName("avatar_url")]
    public string? AvatarUrl { get; init; }

    /// <summary>
    /// Rich embeds attached to the webhook message.
    /// </summary>
    [JsonPropertyName("embeds")]
    public IReadOnlyList<DiscordEmbed>? Embeds { get; init; }
}

/// <summary>
/// Discord Rich Embed object.
/// </summary>
public sealed record DiscordEmbed
{
    /// <summary>
    /// Embed title.
    /// </summary>
    [JsonPropertyName("title")]
    public string? Title { get; init; }

    /// <summary>
    /// Clickable URL rendered on the embed title.
    /// </summary>
    [JsonPropertyName("url")]
    public string? Url { get; init; }

    /// <summary>
    /// Embed description body.
    /// </summary>
    [JsonPropertyName("description")]
    public string? Description { get; init; }

    /// <summary>
    /// RGB colour code rendered on the left border of the embed.
    /// </summary>
    [JsonPropertyName("color")]
    public int? Color { get; init; }

    /// <summary>
    /// Author header rendered above the embed title.
    /// </summary>
    [JsonPropertyName("author")]
    public DiscordEmbedAuthor? Author { get; init; }

    /// <summary>
    /// Thumbnail image displayed in the upper-right corner of the embed.
    /// </summary>
    [JsonPropertyName("thumbnail")]
    public DiscordEmbedMedia? Thumbnail { get; init; }

    /// <summary>
    /// Large primary image displayed inside the embed.
    /// </summary>
    [JsonPropertyName("image")]
    public DiscordEmbedMedia? Image { get; init; }

    /// <summary>
    /// Structured key-value fields displayed inside the embed.
    /// </summary>
    [JsonPropertyName("fields")]
    public IReadOnlyList<DiscordEmbedField>? Fields { get; init; }

    /// <summary>
    /// Footer displayed at the bottom of the embed.
    /// </summary>
    [JsonPropertyName("footer")]
    public DiscordEmbedFooter? Footer { get; init; }

    /// <summary>
    /// ISO-8601 timestamp displayed in the embed footer.
    /// </summary>
    [JsonPropertyName("timestamp")]
    public DateTimeOffset? Timestamp { get; init; }
}

/// <summary>
/// Field entry inside a <see cref="DiscordEmbed"/>.
/// </summary>
public sealed class DiscordEmbedField
{
    /// <summary>
    /// Field heading.
    /// </summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>
    /// Field value.
    /// </summary>
    [JsonPropertyName("value")]
    public required string Value { get; init; }

    /// <summary>
    /// Whether this field should render inline beside adjacent fields.
    /// </summary>
    [JsonPropertyName("inline")]
    public bool Inline { get; init; }
}

/// <summary>
/// Footer metadata inside a <see cref="DiscordEmbed"/>.
/// </summary>
public sealed class DiscordEmbedFooter
{
    /// <summary>
    /// Footer text.
    /// </summary>
    [JsonPropertyName("text")]
    public required string Text { get; init; }
}

/// <summary>
/// Author header metadata inside a <see cref="DiscordEmbed"/>.
/// </summary>
public sealed class DiscordEmbedAuthor
{
    /// <summary>
    /// Author display name.
    /// </summary>
    [JsonPropertyName("name")]
    public required string Name { get; init; }

    /// <summary>
    /// Optional author icon URL rendered next to the author name.
    /// </summary>
    [JsonPropertyName("icon_url")]
    public string? IconUrl { get; init; }
}

/// <summary>
/// Image or thumbnail reference inside a <see cref="DiscordEmbed"/>.
/// </summary>
public sealed class DiscordEmbedMedia
{
    /// <summary>
    /// Public HTTPS URL or <c>attachment://</c> filename reference.
    /// </summary>
    [JsonPropertyName("url")]
    public required string Url { get; init; }
}
