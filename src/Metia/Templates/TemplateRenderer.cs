using System.Globalization;
using System.Text.RegularExpressions;
using Metia.Discord;

namespace Metia.Templates;

/// <summary>
/// Contextual embed metadata supplied alongside a <see cref="NotificationTemplate"/> during rendering.
/// </summary>
/// <param name="AuthorName">Optional author header text.</param>
/// <param name="AuthorIconUrl">Optional author icon URL rendered next to <paramref name="AuthorName"/>.</param>
/// <param name="FooterText">Optional footer text.</param>
/// <param name="ThumbnailUrl">Optional thumbnail URL (for example <c>https://...</c> or <c>attachment://poster.jpg</c>).</param>
/// <param name="ImageUrl">Optional primary image URL (for example <c>https://...</c> or <c>attachment://backdrop.png</c>).</param>
/// <param name="FallbackColor">Fallback RGB integer colour when the template colour is empty or unparseable.</param>
/// <param name="Timestamp">Optional UTC timestamp displayed in the embed footer.</param>
public sealed record DiscordEmbedContext(
    string? AuthorName = null,
    string? AuthorIconUrl = null,
    string? FooterText = null,
    string? ThumbnailUrl = null,
    string? ImageUrl = null,
    int? FallbackColor = null,
    DateTimeOffset? Timestamp = null);

/// <summary>
/// Renders declarative <see cref="NotificationTemplate"/> definitions against token dictionaries
/// while enforcing Discord embed limits.
/// </summary>
public static partial class TemplateRenderer
{
    private const int MaxTitleLength = 256;
    private const int MaxDescriptionLength = 4096;
    internal const int MaxAuthorNameLength = 256;
    private const int MaxFooterTextLength = 2048;
    private const int MaxFieldNameLength = 256;
    internal const int MaxFieldValueLength = 1024;
    internal const int MaxFieldCount = 25;
    private const int MaxTotalEmbedCharacters = 6000;

    [GeneratedRegex(@"\{([a-zA-Z0-9._-]+)\}")]
    private static partial Regex TokenRegex();

    /// <summary>
    /// Renders <paramref name="template"/> using <paramref name="tokens"/> and optional <paramref name="context"/>.
    /// </summary>
    /// <param name="template">Declarative notification template.</param>
    /// <param name="tokens">Token dictionary mapping token names (without braces) to string values.</param>
    /// <param name="context">Optional contextual metadata (author, footer, artwork URLs, timestamp).</param>
    /// <returns>A rendered <see cref="DiscordEmbed"/>.</returns>
    public static DiscordEmbed Render(
        NotificationTemplate template,
        IReadOnlyDictionary<string, string?> tokens,
        DiscordEmbedContext? context = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(tokens);

        var remaining = MaxTotalEmbedCharacters;
        var title = TakeFromBudget(NonEmptyOrNull(ReplaceTokens(template.Title, tokens)), MaxTitleLength, ref remaining);
        var authorName = TakeFromBudget(NonEmptyOrNull(context?.AuthorName), MaxAuthorNameLength, ref remaining);
        var footerText = TakeFromBudget(NonEmptyOrNull(context?.FooterText), MaxFooterTextLength, ref remaining);
        var description = TakeFromBudget(NonEmptyOrNull(ReplaceTokens(template.Description, tokens)), MaxDescriptionLength, ref remaining);
        var url = NonEmptyOrNull(tokens.GetValueOrDefault("embed.url"));
        var color = ParseColor(template.Color) ?? context?.FallbackColor;

        var fields = new List<DiscordEmbedField>();
        if (template.Fields is not null)
        {
            foreach (var field in template.Fields)
            {
                if (field is null)
                    continue;

                if (fields.Count >= MaxFieldCount)
                    break;

                var name = ReplaceTokens(field.Name, tokens, out var nameTokenCount, out var nameNonEmptyCount);
                var value = ReplaceTokens(field.Value, tokens, out var valueTokenCount, out var valueNonEmptyCount);
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value))
                    continue;

                if (valueTokenCount > 0 && valueNonEmptyCount == 0)
                    continue;

                if (nameTokenCount > 0 && nameNonEmptyCount == 0)
                    continue;

                var clampedName = Truncate(name, MaxFieldNameLength);
                if (string.IsNullOrWhiteSpace(clampedName) || remaining <= clampedName.Length)
                    break;

                var fieldRemaining = remaining - clampedName.Length;
                var clampedValue = TakeFromBudget(value, MaxFieldValueLength, ref fieldRemaining);
                if (clampedValue is null)
                    break;

                remaining = fieldRemaining;
                fields.Add(new DiscordEmbedField
                {
                    Name = clampedName,
                    Value = clampedValue,
                    Inline = field.Inline,
                });
            }
        }

        return new DiscordEmbed
        {
            Title = title,
            Url = url,
            Description = description,
            Color = color,
            Author = authorName is not null
                ? new DiscordEmbedAuthor
                {
                    Name = authorName,
                    IconUrl = NonEmptyOrNull(context?.AuthorIconUrl),
                }
                : null,
            Thumbnail = template.ShowPoster && NonEmptyOrNull(context?.ThumbnailUrl) is { } thumb
                ? new DiscordEmbedMedia { Url = thumb }
                : null,
            Image = template.ShowBackdrop && NonEmptyOrNull(context?.ImageUrl) is { } image
                ? new DiscordEmbedMedia { Url = image }
                : null,
            Fields = fields.Count > 0 ? fields : null,
            Footer = footerText is not null ? new DiscordEmbedFooter { Text = footerText } : null,
            Timestamp = context?.Timestamp,
        };
    }

    internal static int? ParseColor(string? rawColor)
    {
        if (string.IsNullOrWhiteSpace(rawColor))
            return null;

        var trimmed = rawColor.Trim();
        if (trimmed.StartsWith('#'))
            return ParseHexRgb(trimmed[1..]);

        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return ParseHexRgb(trimmed[2..]);

        if (trimmed.Length == 6 && ParseHexRgb(trimmed) is { } hexColor)
            return hexColor;

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numeric)
            && numeric is >= 0 and <= 0xFFFFFF)
            return numeric;

        return null;
    }

    private static int? ParseHexRgb(string hex)
    {
        if (hex.Length == 3)
            hex = string.Concat([hex[0], hex[0], hex[1], hex[1], hex[2], hex[2]]);

        if (hex.Length != 6)
            return null;

        return int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
            && value is >= 0 and <= 0xFFFFFF
                ? value
                : null;
    }

    private static string? ReplaceTokens(string? input, IReadOnlyDictionary<string, string?> tokens) =>
        ReplaceTokens(input, tokens, out _, out _);

    private static string? ReplaceTokens(
        string? input,
        IReadOnlyDictionary<string, string?> tokens,
        out int tokenCount,
        out int nonEmptyTokenCount)
    {
        tokenCount = 0;
        nonEmptyTokenCount = 0;

        if (string.IsNullOrEmpty(input))
            return input;

        var total = 0;
        var nonEmpty = 0;
        var rendered = TokenRegex().Replace(input, match =>
        {
            total++;
            var resolved = tokens.GetValueOrDefault(match.Groups[1].Value);
            if (!string.IsNullOrWhiteSpace(resolved))
                nonEmpty++;

            return resolved ?? string.Empty;
        });

        tokenCount = total;
        nonEmptyTokenCount = nonEmpty;
        return rendered;
    }

    private static string? NonEmptyOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? TakeFromBudget(string? value, int fieldLimit, ref int remaining)
    {
        if (value is null || remaining <= 0)
            return null;

        var clamped = Truncate(value, Math.Min(fieldLimit, remaining));
        if (string.IsNullOrWhiteSpace(clamped))
            return null;

        remaining -= clamped.Length;
        return clamped;
    }

    internal static string Truncate(string value, int maxLength)
    {
        if (value.Length <= maxLength)
            return value;

        var cut = maxLength <= 3 ? maxLength : maxLength - 3;
        if (cut > 0 && char.IsHighSurrogate(value[cut - 1]))
            cut--;

        return maxLength <= 3
            ? value[..cut]
            : string.Concat(value.AsSpan(0, cut), "...");
    }
}
