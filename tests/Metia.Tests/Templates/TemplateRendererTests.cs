using Metia.Discord;
using Metia.Templates;

namespace Metia.Tests.Templates;

public class TemplateRendererTests
{
    [Fact]
    public void Render_ValidTokensAndContext_SubstitutesPlaceholdersAndAppliesContext()
    {
        var template = new NotificationTemplate
        {
            Title = "{series.title} - {episode.code}",
            Description = "{embed.status} ({unknown.token})",
            Color = "#57F287",
            Fields =
            [
                new() { Name = "Group ({release.provider})", Value = "{release.group}", Inline = true },
            ],
        };
        var tokens = new Dictionary<string, string?>
        {
            ["series.title"] = "Frieren",
            ["episode.code"] = "Episode 7",
            ["embed.status"] = "Episode Matched",
            ["embed.url"] = "https://shoko.local/webui/episode/7",
            ["release.provider"] = "AniDB",
            ["release.group"] = "SubsPlease",
        };
        var timestamp = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var context = new DiscordEmbedContext(
            AuthorName: "Metia",
            AuthorIconUrl: "https://raw.githubusercontent.com/ShokoAnime/ShokoServer/fc4bbfa183280094060ed3a4d763098be5fccdfc/icon.png",
            FooterText: "Metia",
            ThumbnailUrl: "attachment://poster.jpg",
            ImageUrl: "attachment://backdrop.png",
            Timestamp: timestamp);

        var embed = TemplateRenderer.Render(template, tokens, context);

        Assert.Equal("Frieren - Episode 7", embed.Title);
        Assert.Equal("Episode Matched ()", embed.Description);
        Assert.Equal(0x57F287, embed.Color);
        Assert.Equal("https://shoko.local/webui/episode/7", embed.Url);
        Assert.Equal("Metia", embed.Author?.Name);
        Assert.Equal("https://raw.githubusercontent.com/ShokoAnime/ShokoServer/fc4bbfa183280094060ed3a4d763098be5fccdfc/icon.png", embed.Author?.IconUrl);
        Assert.Equal("Metia", embed.Footer?.Text);
        Assert.Equal("attachment://poster.jpg", embed.Thumbnail?.Url);
        Assert.Equal("attachment://backdrop.png", embed.Image?.Url);
        Assert.Equal(timestamp, embed.Timestamp);

        var field = Assert.Single(embed.Fields!);
        Assert.Equal("Group (AniDB)", field.Name);
        Assert.Equal("SubsPlease", field.Value);
        Assert.True(field.Inline);
    }

    [Theory]
    [InlineData("#E67E22", 0xE67E22)]
    [InlineData("e67e22", 0xE67E22)]
    [InlineData("0xE67E22", 0xE67E22)]
    [InlineData("15105570", 15105570)]
    [InlineData("#FFF", 0xFFFFFF)]
    [InlineData("#F00", 0xFF0000)]
    [InlineData("009900", 0x009900)]
    [InlineData("336699", 0x336699)]
    [InlineData("#1234", 0x5865F2)]
    [InlineData("not-a-color", 0x5865F2)]
    [InlineData(null, 0x5865F2)]
    public void Render_ColorFormatsAndInvalidFallback_ParsesExpectedIntColor(string? colorInput, int expected)
    {
        var template = new NotificationTemplate { Title = "Test", Color = colorInput };
        var context = new DiscordEmbedContext(FallbackColor: 0x5865F2);

        var embed = TemplateRenderer.Render(template, new Dictionary<string, string?>(), context);

        Assert.Equal(expected, embed.Color);
    }

    [Fact]
    public void Render_FieldTokensAllEmpty_OmitsFieldEvenWithSurroundingTextWhileKeepingPartialAndStaticFields()
    {
        var template = new NotificationTemplate
        {
            Title = "Test",
            Fields =
            [
                new() { Name = "Size", Value = "File: {file.size} bytes", Inline = true },
                new() { Name = "WhitespaceToken", Value = "Prefix {missing}", Inline = true },
                new() { Name = "Codecs", Value = "{media.video_codec} / {media.audio_codec}", Inline = true },
                new() { Name = "Notice", Value = "Static label only", Inline = false },
            ],
        };
        var tokens = new Dictionary<string, string?>
        {
            ["file.size"] = "   ",
            ["media.video_codec"] = "h265",
            ["media.audio_codec"] = null,
        };

        var embed = TemplateRenderer.Render(template, tokens);

        Assert.NotNull(embed.Fields);
        Assert.Equal(2, embed.Fields.Count);
        Assert.Equal("Codecs", embed.Fields[0].Name);
        Assert.Equal("h265 / ", embed.Fields[0].Value);
        Assert.Equal("Notice", embed.Fields[1].Name);
        Assert.Equal("Static label only", embed.Fields[1].Value);
    }

    [Fact]
    public void Render_OversizedIndividualPropertiesAndFieldCount_ClampsToDiscordFieldLimits()
    {
        var templateWithMaxDescription = new NotificationTemplate
        {
            Title = new string('T', 300),
            Description = new string('D', 5000),
        };
        var embedDesc = TemplateRenderer.Render(
            templateWithMaxDescription,
            new Dictionary<string, string?>(),
            new DiscordEmbedContext(AuthorName: new string('A', 300), FooterText: new string('F', 50)));

        Assert.Equal(256, embedDesc.Title!.Length);
        Assert.Equal(256, embedDesc.Author!.Name.Length);
        Assert.Equal(4096, embedDesc.Description!.Length);

        var templateWithManyFields = new NotificationTemplate
        {
            Title = "Title",
            Description = "Desc",
            Fields = Enumerable.Range(1, 30)
                .Select(i => new NotificationTemplateField
                {
                    Name = $"Field{i}-" + new string('N', 300),
                    Value = new string('V', 1200),
                    Inline = true,
                })
                .ToList(),
        };

        var embedFields = TemplateRenderer.Render(
            templateWithManyFields,
            new Dictionary<string, string?>(),
            new DiscordEmbedContext(FooterText: new string('F', 2500)));

        Assert.Equal(2048, embedFields.Footer!.Text.Length);
        Assert.NotNull(embedFields.Fields);
        Assert.True(embedFields.Fields.Count <= 25);
        Assert.All(embedFields.Fields, f =>
        {
            Assert.InRange(f.Name.Length, 1, 256);
            Assert.InRange(f.Value.Length, 1, 1024);
        });
        Assert.InRange(CalculateTotalEmbedChars(embedFields), 1, 6000);

        var templateWith30ShortFields = new NotificationTemplate
        {
            Title = "Title",
            Fields = Enumerable.Range(1, 30)
                .Select(i => new NotificationTemplateField { Name = $"F{i}", Value = "Val", Inline = true })
                .ToList(),
        };
        var embedMaxCount = TemplateRenderer.Render(templateWith30ShortFields, new Dictionary<string, string?>());
        Assert.NotNull(embedMaxCount.Fields);
        Assert.Equal(25, embedMaxCount.Fields.Count);
    }

    [Fact]
    public void Render_CombinedTextExceeds6000Chars_ClampsTotalEmbedLengthTo6000WithoutEmptyFields()
    {
        var template = new NotificationTemplate
        {
            Title = new string('T', 200),
            Description = new string('D', 3500),
            Fields = Enumerable.Range(1, 10)
                .Select(i => new NotificationTemplateField
                {
                    Name = $"Name{i}",
                    Value = new string('V', 500),
                    Inline = false,
                })
                .ToList(),
        };
        var context = new DiscordEmbedContext(
            AuthorName: new string('A', 100),
            FooterText: new string('F', 200));

        var embed = TemplateRenderer.Render(template, new Dictionary<string, string?>(), context);

        var totalChars = CalculateTotalEmbedChars(embed);
        Assert.InRange(totalChars, 5990, 6000);
        Assert.NotNull(embed.Fields);
        Assert.All(embed.Fields, f =>
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Name));
            Assert.False(string.IsNullOrWhiteSpace(f.Value));
        });
    }

    [Fact]
    public void Render_ShowPosterAndShowBackdropFalse_SuppressesArtworkUrls()
    {
        var template = new NotificationTemplate
        {
            Title = "Manual interaction needed",
            ShowPoster = false,
            ShowBackdrop = false,
        };
        var context = new DiscordEmbedContext(
            ThumbnailUrl: "attachment://poster.jpg",
            ImageUrl: "attachment://backdrop.png");

        var embed = TemplateRenderer.Render(template, new Dictionary<string, string?>(), context);

        Assert.Null(embed.Thumbnail);
        Assert.Null(embed.Image);
    }

    [Fact]
    public void Render_NullFieldEntryInTemplate_SkipsNullEntryWithoutThrowing()
    {
        var template = new NotificationTemplate
        {
            Title = "Test",
            Fields =
            [
                null!,
                new() { Name = "Valid", Value = "Ok", Inline = true },
            ],
        };

        var embed = TemplateRenderer.Render(template, new Dictionary<string, string?>());

        var field = Assert.Single(embed.Fields!);
        Assert.Equal("Valid", field.Name);
        Assert.Equal("Ok", field.Value);
    }

    [Fact]
    public void Render_LeadingWhitespaceFieldAtBudgetEdge_DoesNotEmitWhitespaceOnlyField()
    {
        var tightTemplate = new NotificationTemplate
        {
            Title = new string('T', 250),
            Description = new string('D', 3700),
            Fields =
            [
                new() { Name = "F1", Value = new string('A', 1020), Inline = false }, // 1022
                new() { Name = "F2", Value = new string('B', 1020), Inline = false }, // 1022 -> total: 250 + 3700 + 2044 = 5994 (6 left)
                new() { Name = "Edge", Value = "   abc", Inline = false }, // "Edge" (4) + 2 left -> "  " -> omitted!
            ],
        };

        var tightEmbed = TemplateRenderer.Render(tightTemplate, new Dictionary<string, string?>());

        Assert.Equal(2, tightEmbed.Fields!.Count);
        Assert.All(tightEmbed.Fields, f => Assert.False(string.IsNullOrWhiteSpace(f.Value)));
    }

    [Fact]
    public void Truncate_SurrogatePairAtBoundary_DoesNotEmitUnpairedHighSurrogate()
    {
        // 6 ASCII chars + 2-char emoji ("🔥" at indices 6..7) + trailing chars = 11 chars; maxLength=10 -> cut=7 hits mid-emoji.
        var input = "abcdef\U0001F525xyz";

        var result = TemplateRenderer.Truncate(input, 10);

        Assert.Equal("abcdef...", result);
        Assert.True(result.Length <= 10);
        Assert.False(char.IsHighSurrogate(result[^4]));
    }

    private static int CalculateTotalEmbedChars(DiscordEmbed embed)
    {
        var total = (embed.Title?.Length ?? 0)
            + (embed.Description?.Length ?? 0)
            + (embed.Author?.Name.Length ?? 0)
            + (embed.Footer?.Text.Length ?? 0);

        if (embed.Fields is not null)
        {
            foreach (var field in embed.Fields)
                total += field.Name.Length + field.Value.Length;
        }

        return total;
    }
}
