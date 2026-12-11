using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Metia.Templates;

/// <summary>
/// Declarative layout definitions for the Metia notification cards.
/// </summary>
public sealed class NotificationTemplateSet
{
    /// <summary>
    /// Template used when a release is matched for a non-movie series.
    /// </summary>
    public NotificationTemplate EpisodeMatched { get; set; } = CreateMediaMatchedDefault("{episode.overview}");

    /// <summary>
    /// Template used when a release is matched for a movie entry.
    /// </summary>
    public NotificationTemplate MovieMatched { get; set; } = CreateMediaMatchedDefault("{series.overview}");

    /// <summary>
    /// Template used when multiple matched episodes for a series are combined into one batched summary.
    /// </summary>
    public NotificationTemplate EpisodesBatched { get; set; } = CreateEpisodesBatchedDefault();

    /// <summary>
    /// Template used when a new series or movie is added to Shoko.
    /// </summary>
    public NotificationTemplate SeriesAdded { get; set; } = CreateSeriesAddedDefault();

    /// <summary>
    /// Template used when automatic release matching fails and requires manual intervention.
    /// </summary>
    public NotificationTemplate ManualInteractionNeeded { get; set; } = CreateManualInteractionNeededDefault();

    /// <summary>
    /// Creates a fresh copy of the built-in default template set.
    /// </summary>
    public static NotificationTemplateSet CreateDefaults() => new();

    private static NotificationTemplate CreateMediaMatchedDefault(string overviewToken) => new()
    {
        Title = "{embed.title}",
        Description = "{embed.status}",
        Color = "#57F287",
        ShowPoster = true,
        ShowBackdrop = true,
        Fields =
        [
            new() { Name = "Overview", Value = overviewToken, Inline = false },
            new() { Name = "Rating", Value = "{series.rating}", Inline = true },
            new() { Name = "Genres", Value = "{series.genres}", Inline = true },
            new() { Name = "Quality", Value = "{media.quality}", Inline = true },
            new() { Name = "Codecs", Value = "{media.codecs}", Inline = true },
            new() { Name = "Group", Value = "{release.group}", Inline = true },
            new() { Name = "Size", Value = "{file.size}", Inline = true },
            new() { Name = "Languages", Value = "{media.languages}", Inline = true },
            new() { Name = "Subtitles", Value = "{media.subtitles}", Inline = true },
            new() { Name = "Links", Value = "{links}", Inline = false },
            new() { Name = "Release", Value = "{release.code_block}", Inline = false },
        ],
    };

    private static NotificationTemplate CreateEpisodesBatchedDefault() => new()
    {
        Title = "{embed.title}",
        Description = "{embed.status}",
        Color = "#57F287",
        ShowPoster = true,
        ShowBackdrop = true,
        Fields =
        [
            new() { Name = "Overview", Value = "{series.overview}", Inline = false },
            new() { Name = "Episodes", Value = "{batch.episodes}", Inline = true },
            new() { Name = "Total Size", Value = "{batch.total_size}", Inline = true },
            new() { Name = "Quality", Value = "{batch.qualities}", Inline = true },
            new() { Name = "Groups", Value = "{batch.groups}", Inline = true },
            new() { Name = "Links", Value = "{links}", Inline = false },
        ],
    };

    private static NotificationTemplate CreateSeriesAddedDefault() => new()
    {
        Title = "{embed.title}",
        Description = "{embed.status}",
        Color = "#57F287",
        ShowPoster = true,
        ShowBackdrop = true,
        Fields =
        [
            new() { Name = "Overview", Value = "{series.overview}", Inline = false },
            new() { Name = "Rating", Value = "{series.rating}", Inline = true },
            new() { Name = "Genres", Value = "{series.genres}", Inline = true },
            new() { Name = "Type", Value = "{series.type}", Inline = true },
            new() { Name = "Links", Value = "{links}", Inline = false },
        ],
    };

    private static NotificationTemplate CreateManualInteractionNeededDefault() => new()
    {
        Title = "{embed.title}",
        Description = "{embed.status}",
        Color = "#E67E22",
        ShowPoster = false,
        ShowBackdrop = false,
        Fields =
        [
            new() { Name = "Reason", Value = "{error.message}", Inline = false },
            new() { Name = "Quality", Value = "{media.quality}", Inline = true },
            new() { Name = "Codecs", Value = "{media.codecs}", Inline = true },
            new() { Name = "Size", Value = "{file.size}", Inline = true },
            new() { Name = "Languages", Value = "{media.languages}", Inline = true },
            new() { Name = "Subtitles", Value = "{media.subtitles}", Inline = true },
            new() { Name = "Download", Value = "{release.code_block}", Inline = false },
        ],
    };
}

/// <summary>
/// Declarative layout template for a single rich Discord embed card.
/// </summary>
public sealed class NotificationTemplate
{
    /// <summary>
    /// Template string for the embed title (supports <c>{token}</c> placeholders).
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    /// Template string for the embed description (supports <c>{token}</c> placeholders).
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Left-border colour as a hex string (for example <c>#57F287</c>) or decimal integer fallback.
    /// </summary>
    [JsonConverter(typeof(FlexibleColorConverter))]
    public string? Color { get; set; }

    /// <summary>
    /// Whether to attach the poster artwork as the embed thumbnail when available.
    /// </summary>
    public bool ShowPoster { get; set; } = true;

    /// <summary>
    /// Whether to attach the backdrop artwork as the large embed image when available.
    /// </summary>
    public bool ShowBackdrop { get; set; } = true;

    /// <summary>
    /// Ordered field definitions rendered inside the embed.
    /// </summary>
    public List<NotificationTemplateField> Fields { get; set; } = [];
}

/// <summary>
/// Single field definition inside a <see cref="NotificationTemplate"/>.
/// </summary>
public sealed class NotificationTemplateField
{
    /// <summary>
    /// Field heading (supports <c>{token}</c> placeholders).
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Field value template (supports <c>{token}</c> placeholders).
    /// </summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>
    /// Whether this field should render inline beside adjacent fields.
    /// </summary>
    public bool Inline { get; set; }
}

internal sealed class FlexibleColorConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Null => null,
            JsonTokenType.String => reader.GetString(),
            JsonTokenType.Number when reader.TryGetInt32(out var numeric) =>
                numeric is >= 0 and <= 0xFFFFFF
                    ? $"#{numeric:X6}"
                    : numeric.ToString(CultureInfo.InvariantCulture),
            _ => throw new JsonException($"Unexpected token {reader.TokenType} for Color."),
        };

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null)
            writer.WriteNullValue();
        else
            writer.WriteStringValue(value);
    }
}
