using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Services;
using Metia.Configuration;
using Metia.Discord;

namespace Metia.Tests.Discord;

public class DiscordWebhookClientTests
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";

    [Theory]
    [InlineData("network,503,204", true, "5,30")]
    [InlineData("500,502,504,204", false, "5,30")]
    [InlineData("429,503,429,network,204", false, "60,5,60")]
    [InlineData("429,429,429,500,204", false, "60,60,60")]
    [InlineData("403,204", false, "")]
    public async Task ScriptedFailure_UsesOneBoundedRetryBudget(string script, bool expected, string waits)
    {
        var outcomes = new Queue<string>(script.Split(','));
        var delays = new List<int>();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var next = outcomes.Dequeue();
            if (next == "network")
                throw new HttpRequestException("private-token");
            var response = new HttpResponseMessage((HttpStatusCode)int.Parse(next));
            if (next == "429")
                response.Headers.TryAddWithoutValidation("Retry-After", "90");
            return Task.FromResult(response);
        });
        var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl },
            (delay, _) => { delays.Add((int)delay.TotalSeconds); return Task.CompletedTask; });
        var result = await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [] }));
        Assert.Equal(expected, result);
        Assert.Equal(waits, string.Join(",", delays));
        Assert.Equal(1 + delays.Count, handler.Requests.Count);
    }

    [Theory]
    [InlineData("  My Library  ", null, "My Library", MetiaConfiguration.DefaultAvatarUrl)]
    [InlineData("  ", " https://example.org/avatar.png ", "Metia", "https://example.org/avatar.png")]
    public async Task SendNotificationAsync_ResolvesSenderFieldsIndependently(
        string? name, string? avatar, string expectedName, string expectedAvatar)
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var config = new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl, SenderName = name, AvatarUrl = avatar };
        var (client, _) = CreateClient(handler, () => config);

        Assert.True(await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload())));
        using var json = JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        Assert.Equal(expectedName, json.RootElement.GetProperty("username").GetString());
        Assert.Equal(expectedAvatar, json.RootElement.GetProperty("avatar_url").GetString());
    }

    [Theory]
    [InlineData("https://discord.com/api/webhooks/123/abc")]
    [InlineData("https://discordapp.com/api/webhooks/123/abc")]
    [InlineData("https://ptb.discord.com/api/webhooks/123/abc")]
    [InlineData("https://canary.discord.com/api/webhooks/123/abc")]
    [InlineData("HTTPS://DISCORD.COM/API/WEBHOOKS/123/abc")]
    public void IsValidWebhookUrl_ValidDiscordUrls_ReturnsTrue(string url)
    {
        Assert.True(DiscordWebhookClient.IsValidWebhookUrl(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-url")]
    [InlineData("/api/webhooks/123/abc")]
    [InlineData("http://discord.com/api/webhooks/123/abc")]
    [InlineData("https://localhost/api/webhooks/123/abc")]
    [InlineData("https://127.0.0.1/api/webhooks/123/abc")]
    [InlineData("https://169.254.169.254/api/webhooks/123/abc")]
    [InlineData("https://evil.com/api/webhooks/123/abc")]
    [InlineData("https://discord.com.evil.com/api/webhooks/123/abc")]
    [InlineData("https://discord.com:8443/api/webhooks/123/abc")]
    [InlineData("https://user:pass@discord.com/api/webhooks/123/abc")]
    [InlineData("https://discord.com/api/v10/users/@me")]
    [InlineData("https://discord.com/api/webhooks")]
    [InlineData("https://discord.com/api/webhooks/")]
    [InlineData("https://discord.com/api/webhooks/../users/@me")]
    public void IsValidWebhookUrl_InvalidOrSsrfUrls_ReturnsFalse(string? url)
    {
        Assert.False(DiscordWebhookClient.IsValidWebhookUrl(url));
    }

    [Fact]
    public async Task SendPayloadAsync_ValidUrlAndPayload_PostsExpectedDiscordJsonAndReturnsTrue()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var config = new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (client, _) = CreateClient(handler, () => config);

        var timestamp = new DateTimeOffset(2026, 12, 2, 1, 0, 0, TimeSpan.Zero);
        var payload = new DiscordWebhookPayload
        {
            Embeds =
            [
                new DiscordEmbed
                {
                    Title = "Episode Matched",
                    Description = "One Piece - 01",
                    Color = 0x57F287,
                    Fields =
                    [
                        new DiscordEmbedField { Name = "Group", Value = "SubsPlease", Inline = true },
                    ],
                    Footer = new DiscordEmbedFooter { Text = "Metia" },
                    Timestamp = timestamp,
                },
            ],
        };

        var result = await client.SendNotificationAsync(new NotificationEnvelope(payload));

        Assert.True(result);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(ValidWebhookUrl, request.Uri?.AbsoluteUri);
        Assert.Equal("application/json", request.ContentType);

        using var json = JsonDocument.Parse(request.Body!);
        var root = json.RootElement;
        Assert.Equal("Metia", root.GetProperty("username").GetString());
        Assert.Equal(MetiaConfiguration.DefaultAvatarUrl, root.GetProperty("avatar_url").GetString());
        Assert.False(root.TryGetProperty("content", out _));
        var embed = root.GetProperty("embeds")[0];
        Assert.Equal("Episode Matched", embed.GetProperty("title").GetString());
        Assert.Equal("One Piece - 01", embed.GetProperty("description").GetString());
        Assert.Equal(0x57F287, embed.GetProperty("color").GetInt32());
        Assert.Equal("SubsPlease", embed.GetProperty("fields")[0].GetProperty("value").GetString());
        Assert.True(embed.GetProperty("fields")[0].GetProperty("inline").GetBoolean());
        Assert.Equal("Metia", embed.GetProperty("footer").GetProperty("text").GetString());
        Assert.Equal(timestamp, embed.GetProperty("timestamp").GetDateTimeOffset());
    }

    [Fact]
    public async Task SendPayloadAsync_RichEmbedProperties_SerialisesUrlAuthorThumbnailAndImage()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

        var payload = new DiscordWebhookPayload
        {
            Embeds =
            [
                new DiscordEmbed
                {
                    Title = "Frieren",
                    Url = "https://shoko.local/webui/collection/series/1",
                    Author = new DiscordEmbedAuthor
                    {
                        Name = "Metia",
                        IconUrl = "https://raw.githubusercontent.com/ShokoAnime/ShokoServer/fc4bbfa183280094060ed3a4d763098be5fccdfc/icon.png",
                    },
                    Thumbnail = new DiscordEmbedMedia { Url = "attachment://poster.jpg" },
                    Image = new DiscordEmbedMedia { Url = "attachment://backdrop.jpg" },
                },
            ],
        };

        var result = await client.SendNotificationAsync(new NotificationEnvelope(payload));

        Assert.True(result);
        var request = Assert.Single(handler.Requests);
        using var json = JsonDocument.Parse(request.Body!);
        var embed = json.RootElement.GetProperty("embeds")[0];
        Assert.Equal("https://shoko.local/webui/collection/series/1", embed.GetProperty("url").GetString());
        Assert.Equal("Metia", embed.GetProperty("author").GetProperty("name").GetString());
        Assert.Equal(
            "https://raw.githubusercontent.com/ShokoAnime/ShokoServer/fc4bbfa183280094060ed3a4d763098be5fccdfc/icon.png",
            embed.GetProperty("author").GetProperty("icon_url").GetString());
        Assert.Equal("attachment://poster.jpg", embed.GetProperty("thumbnail").GetProperty("url").GetString());
        Assert.Equal("attachment://backdrop.jpg", embed.GetProperty("image").GetProperty("url").GetString());
    }

    [Fact]
    public async Task SendPayloadAsync_InvalidUrl_SkipsHttpRequestLogsWarningWithoutLeakingUrlAndReturnsFalse()
    {
        const string invalidUrl = "http://127.0.0.1/api/webhooks/123/super-secret-token";
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var (client, logger) = CreateClient(handler, () => new MetiaConfiguration());

        var result = await client.SendNotificationAsync(invalidUrl, new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = "Test" }] }));

        Assert.False(result);
        Assert.Empty(handler.Requests);
        Assert.Contains(logger.Entries, e =>
            e.Level == LogLevel.Warning &&
            !e.Message.Contains("super-secret-token", StringComparison.Ordinal) &&
            !e.Message.Contains("127.0.0.1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SendPayloadAsync_ReadsWebhookUrlAtPointOfUseFromConfigurationProvider()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var config = new MetiaConfiguration { DiscordWebhookUrl = null };
        var (client, _) = CreateClient(handler, () => config);

        var firstResult = await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = "First" }] }));
        Assert.False(firstResult);
        Assert.Empty(handler.Requests);

        config.DiscordWebhookUrl = ValidWebhookUrl;
        var secondResult = await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = "Second" }] }));
        Assert.True(secondResult);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task SendPayloadAsync_On429WithRetryAfter_DelaysAndRetriesOnce()
    {
        var attempt = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            attempt++;
            if (attempt == 1)
            {
                var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                rateLimited.Headers.TryAddWithoutValidation("Retry-After", "0.01");
                return Task.FromResult(rateLimited);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

        var result = await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = "Burst" }] }));

        Assert.True(result);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Theory]
    [InlineData(2, true, 3)]
    [InlineData(int.MaxValue, false, 4)]
    public async Task SendPayloadAsync_OnRepeated429_RetriesUpToThreeTimes(int rateLimitedAttempts, bool expectedResult, int expectedRequests)
    {
        var attempt = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            attempt++;
            if (attempt <= rateLimitedAttempts)
            {
                var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                rateLimited.Headers.TryAddWithoutValidation("Retry-After", "0.01");
                return Task.FromResult(rateLimited);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

        var result = await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = "Burst" }] }));

        Assert.Equal(expectedResult, result);
        Assert.Equal(expectedRequests, handler.Requests.Count);
    }

    [Fact]
    public async Task SendPayloadAsync_On429WhenCancelledDuringDelay_ReturnsFalseWithoutRetrying()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            rateLimited.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            cts.CancelAfter(20);
            return Task.FromResult(rateLimited);
        });
        var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

        var result = await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = "Cancelled" }] }), cts.Token);

        Assert.False(result);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("1e20")]
    public async Task SendPayloadAsync_On429WithNonFiniteOrHugeRetryAfter_DoesNotThrow(string rawRetryAfter)
    {
        var attempt = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            attempt++;
            if (attempt == 1)
            {
                var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                rateLimited.Headers.TryAddWithoutValidation("Retry-After", rawRetryAfter);
                return Task.FromResult(rateLimited);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));

        var result = await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = "HugeRetryAfter" }] }), cts.Token);

        Assert.False(result);
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task SendPayloadAsync_OnHttpError_LogsAndReturnsFalseWithoutThrowing(HttpStatusCode statusCode)
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(statusCode)));
        var (client, logger) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl }, (_, _) => Task.CompletedTask);

        var result = await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = "Error" }] }));

        Assert.False(result);
        Assert.Contains(logger.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task SendPayloadAsync_OnNetworkException_LogsAndReturnsFalseWithoutThrowing()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            throw new HttpRequestException("https://discord.com/api/webhooks/123/sentinel-token"));
        var (client, logger) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl }, (_, _) => Task.CompletedTask);

        var result = await client.SendNotificationAsync(new NotificationEnvelope(new DiscordWebhookPayload { Embeds = [new DiscordEmbed { Title = "NetworkError" }] }));

        Assert.False(result);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Message.Contains(nameof(HttpRequestException)));
        Assert.DoesNotContain(logger.Entries, e => $"{e.Message} {e.Exception}".Contains("sentinel-token"));
    }

    [Fact]
    public async Task SendNotificationAsync_WithValidAttachments_PostsMultipartPayloadAndFiles()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var posterPath = Path.Combine(tempDir.FullName, "poster.jpg");
            var backdropPath = Path.Combine(tempDir.FullName, "backdrop.png");
            var posterBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };
            var backdropBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 4, 5, 6 };
            await File.WriteAllBytesAsync(posterPath, posterBytes);
            await File.WriteAllBytesAsync(backdropPath, backdropBytes);

            var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
            var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds =
                    [
                        new DiscordEmbed
                        {
                            Title = "Frieren",
                            Thumbnail = new DiscordEmbedMedia { Url = "attachment://poster.jpg" },
                            Image = new DiscordEmbedMedia { Url = "attachment://backdrop.png" },
                        },
                    ],
                },
                [
                    new EmbedAttachment("poster.jpg", posterPath, "image/jpeg"),
                    new EmbedAttachment("backdrop.png", backdropPath, "image/png"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.True(result);
            var request = Assert.Single(handler.Requests);
            Assert.Equal("multipart/form-data", request.ContentType);
            Assert.Equal(3, request.Parts.Count);

            var payloadPart = Assert.Single(request.Parts, p => p.Name == "payload_json");
            Assert.Equal("application/json", payloadPart.ContentType);
            using var json = JsonDocument.Parse(payloadPart.Bytes);
            var embed = json.RootElement.GetProperty("embeds")[0];
            Assert.Equal("attachment://poster.jpg", embed.GetProperty("thumbnail").GetProperty("url").GetString());
            Assert.Equal("attachment://backdrop.png", embed.GetProperty("image").GetProperty("url").GetString());

            var file0 = Assert.Single(request.Parts, p => p.Name == "files[0]");
            Assert.Equal("poster.jpg", file0.FileName);
            Assert.Equal("image/jpeg", file0.ContentType);
            Assert.Equal(posterBytes, file0.Bytes);

            var file1 = Assert.Single(request.Parts, p => p.Name == "files[1]");
            Assert.Equal("backdrop.png", file1.FileName);
            Assert.Equal("image/png", file1.ContentType);
            Assert.Equal(backdropBytes, file1.Bytes);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SendNotificationAsync_MissingAttachment_SkipsFileAndStripsUnattachedReferenceOnly()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var backdropPath = Path.Combine(tempDir.FullName, "backdrop.png");
            var backdropBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1 };
            await File.WriteAllBytesAsync(backdropPath, backdropBytes);

            var missingPosterPath = Path.Combine(tempDir.FullName, "missing-poster.jpg");
            var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
            var (client, logger) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds =
                    [
                        new DiscordEmbed
                        {
                            Title = "Frieren",
                            Thumbnail = new DiscordEmbedMedia { Url = "attachment://missing-poster.jpg" },
                            Image = new DiscordEmbedMedia { Url = "attachment://backdrop.png" },
                        },
                        new DiscordEmbed
                        {
                            Title = "External",
                            Thumbnail = new DiscordEmbedMedia { Url = "https://cdn.example.com/thumb.jpg" },
                        },
                    ],
                },
                [
                    new EmbedAttachment("missing-poster.jpg", missingPosterPath, "image/jpeg"),
                    new EmbedAttachment("backdrop.png", backdropPath, "image/png"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.True(result);
            var request = Assert.Single(handler.Requests);
            Assert.Equal("multipart/form-data", request.ContentType);

            var payloadPart = Assert.Single(request.Parts, p => p.Name == "payload_json");
            using var json = JsonDocument.Parse(payloadPart.Bytes);
            var embed0 = json.RootElement.GetProperty("embeds")[0];
            Assert.False(embed0.TryGetProperty("thumbnail", out _));
            Assert.Equal("attachment://backdrop.png", embed0.GetProperty("image").GetProperty("url").GetString());

            var embed1 = json.RootElement.GetProperty("embeds")[1];
            Assert.Equal("https://cdn.example.com/thumb.jpg", embed1.GetProperty("thumbnail").GetProperty("url").GetString());

            var file0 = Assert.Single(request.Parts, p => p.Name == "files[0]");
            Assert.Equal("backdrop.png", file0.FileName);
            Assert.Equal(backdropBytes, file0.Bytes);
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SendNotificationAsync_AllAttachmentsMissing_FallsBackToPlainJsonWithoutAttachmentUrls()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.jpg");
        var handler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
        var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

        var envelope = new NotificationEnvelope(
            new DiscordWebhookPayload
            {
                Embeds =
                [
                    new DiscordEmbed
                    {
                        Title = "Frieren",
                        Thumbnail = new DiscordEmbedMedia { Url = "attachment://poster.jpg" },
                    },
                ],
            },
            [
                new EmbedAttachment("poster.jpg", missingPath, "image/jpeg"),
            ]);

        var result = await client.SendNotificationAsync(envelope);

        Assert.True(result);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("application/json", request.ContentType);
        using var json = JsonDocument.Parse(request.Body!);
        var embed = json.RootElement.GetProperty("embeds")[0];
        Assert.False(embed.TryGetProperty("thumbnail", out _));
    }

    [Fact]
    public async Task SendNotificationAsync_AttachmentOver4Mb_SkipsOversizedAndKeepsExact4Mb()
    {
        const int fourMb = 4 * 1024 * 1024;
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var exactPosterPath = Path.Combine(tempDir.FullName, "poster.jpg");
            var oversizedBackdropPath = Path.Combine(tempDir.FullName, "backdrop.png");
            await File.WriteAllBytesAsync(exactPosterPath, new byte[fourMb]);
            await File.WriteAllBytesAsync(oversizedBackdropPath, new byte[fourMb + 1]);

            var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
            var (client, logger) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds =
                    [
                        new DiscordEmbed
                        {
                            Title = "Frieren",
                            Thumbnail = new DiscordEmbedMedia { Url = "attachment://poster.jpg" },
                            Image = new DiscordEmbedMedia { Url = "attachment://backdrop.png" },
                        },
                    ],
                },
                [
                    new EmbedAttachment("poster.jpg", exactPosterPath, "image/jpeg"),
                    new EmbedAttachment("backdrop.png", oversizedBackdropPath, "image/png"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.True(result);
            var request = Assert.Single(handler.Requests);
            Assert.Equal("multipart/form-data", request.ContentType);

            var payloadPart = Assert.Single(request.Parts, p => p.Name == "payload_json");
            using var json = JsonDocument.Parse(payloadPart.Bytes);
            var embed = json.RootElement.GetProperty("embeds")[0];
            Assert.Equal("attachment://poster.jpg", embed.GetProperty("thumbnail").GetProperty("url").GetString());
            Assert.False(embed.TryGetProperty("image", out _));

            var file0 = Assert.Single(request.Parts, p => p.Name == "files[0]");
            Assert.Equal("poster.jpg", file0.FileName);
            Assert.Equal(fourMb, file0.Bytes.Length);
            Assert.DoesNotContain(request.Parts, p => p.Name == "files[1]");
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SendNotificationAsync_On429WithAttachments_RetriesIdenticalMultipartWithoutReReadingDisk()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var posterPath = Path.Combine(tempDir.FullName, "poster.jpg");
            var posterBytes = new byte[] { 1, 2, 3, 4, 5 };
            await File.WriteAllBytesAsync(posterPath, posterBytes);

            var attempt = 0;
            var handler = new StubHttpMessageHandler((_, _) =>
            {
                attempt++;
                if (attempt == 1)
                {
                    File.Delete(posterPath);
                    var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    rateLimited.Headers.TryAddWithoutValidation("Retry-After", "0.01");
                    return Task.FromResult(rateLimited);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            });
            var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds =
                    [
                        new DiscordEmbed
                        {
                            Title = "Frieren",
                            Thumbnail = new DiscordEmbedMedia { Url = "attachment://poster.jpg" },
                        },
                    ],
                },
                [
                    new EmbedAttachment("poster.jpg", posterPath, "image/jpeg"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.True(result);
            Assert.Equal(2, handler.Requests.Count);
            foreach (var req in handler.Requests)
            {
                Assert.Equal("multipart/form-data", req.ContentType);
                var payloadPart = Assert.Single(req.Parts, p => p.Name == "payload_json");
                using var json = JsonDocument.Parse(payloadPart.Bytes);
                Assert.Equal(
                    "attachment://poster.jpg",
                    json.RootElement.GetProperty("embeds")[0].GetProperty("thumbnail").GetProperty("url").GetString());

                var file0 = Assert.Single(req.Parts, p => p.Name == "files[0]");
                Assert.Equal("poster.jpg", file0.FileName);
                Assert.Equal(posterBytes, file0.Bytes);
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, null, null, "Metia", MetiaConfiguration.DefaultAvatarUrl)]
    [InlineData(HttpStatusCode.BadRequest, "Library", null, "Library", MetiaConfiguration.DefaultAvatarUrl)]
    [InlineData(HttpStatusCode.BadRequest, null, "https://example.org/library.png", "Metia", "https://example.org/library.png")]
    [InlineData(HttpStatusCode.BadRequest, "Library", "https://example.org/library.png", "Library", "https://example.org/library.png")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "Library", "https://example.org/library.png", "Library", "https://example.org/library.png")]
    public async Task SendNotificationAsync_OnPayloadRejection_FallsBackOnceToPlainJsonWithoutAttachmentMedia(
        HttpStatusCode failureStatus, string? sender, string? avatar, string expectedSender, string expectedAvatar)
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var posterPath = Path.Combine(tempDir.FullName, "poster.jpg");
            await File.WriteAllBytesAsync(posterPath, [1, 2, 3]);

            var attempt = 0;
            var handler = new StubHttpMessageHandler((_, _) =>
            {
                attempt++;
                return Task.FromResult(new HttpResponseMessage(attempt == 1 ? failureStatus : HttpStatusCode.NoContent));
            });
            var (client, logger) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl, SenderName = sender, AvatarUrl = avatar });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds =
                    [
                        new DiscordEmbed
                        {
                            Title = "Frieren",
                            Thumbnail = new DiscordEmbedMedia { Url = "attachment://poster.jpg" },
                            Image = new DiscordEmbedMedia { Url = "https://cdn.example.com/keep.jpg" },
                        },
                    ],
                },
                [
                    new EmbedAttachment("poster.jpg", posterPath, "image/jpeg"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.True(result);
            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal("multipart/form-data", handler.Requests[0].ContentType);
            Assert.Equal("application/json", handler.Requests[1].ContentType);

            using var json = JsonDocument.Parse(handler.Requests[1].Body!);
            var part = Assert.Single(handler.Requests[0].Parts, p => p.Name == "payload_json");
            using var uploaded = JsonDocument.Parse(part.Bytes);
            foreach (var body in new[] { uploaded.RootElement, json.RootElement })
            {
                Assert.Equal(expectedSender, body.GetProperty("username").GetString());
                Assert.Equal(expectedAvatar, body.GetProperty("avatar_url").GetString());
            }
            var embed = json.RootElement.GetProperty("embeds")[0];
            Assert.False(embed.TryGetProperty("thumbnail", out _));
            Assert.Equal("https://cdn.example.com/keep.jpg", embed.GetProperty("image").GetProperty("url").GetString());
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SendNotificationAsync_OnNon429MultipartFailureAndFallbackFailure_ReturnsFalse()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var posterPath = Path.Combine(tempDir.FullName, "poster.jpg");
            await File.WriteAllBytesAsync(posterPath, [1, 2, 3]);

            var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)));
            var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds =
                    [
                        new DiscordEmbed
                        {
                            Title = "Frieren",
                            Thumbnail = new DiscordEmbedMedia { Url = "attachment://poster.jpg" },
                        },
                    ],
                },
                [
                    new EmbedAttachment("poster.jpg", posterPath, "image/jpeg"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.False(result);
            Assert.Equal(2, handler.Requests.Count);
            Assert.Equal("multipart/form-data", handler.Requests[0].ContentType);
            Assert.Equal("application/json", handler.Requests[1].ContentType);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SendNotificationAsync_On429ThenNon429MultipartFailure_FallsBackToPlainJson()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var posterPath = Path.Combine(tempDir.FullName, "poster.jpg");
            await File.WriteAllBytesAsync(posterPath, [1, 2, 3]);

            var attempt = 0;
            var handler = new StubHttpMessageHandler((_, _) =>
            {
                attempt++;
                if (attempt == 1)
                {
                    var rateLimited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    rateLimited.Headers.TryAddWithoutValidation("Retry-After", "0.01");
                    return Task.FromResult(rateLimited);
                }

                return Task.FromResult(new HttpResponseMessage(
                    attempt == 2 ? HttpStatusCode.RequestEntityTooLarge : HttpStatusCode.NoContent));
            });
            var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds =
                    [
                        new DiscordEmbed
                        {
                            Title = "Frieren",
                            Thumbnail = new DiscordEmbedMedia { Url = "attachment://poster.jpg" },
                        },
                    ],
                },
                [
                    new EmbedAttachment("poster.jpg", posterPath, "image/jpeg"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.True(result);
            Assert.Equal(3, handler.Requests.Count);
            Assert.Equal("multipart/form-data", handler.Requests[0].ContentType);
            Assert.Equal("multipart/form-data", handler.Requests[1].ContentType);
            Assert.Equal("application/json", handler.Requests[2].ContentType);
            using var json = JsonDocument.Parse(handler.Requests[2].Body!);
            Assert.False(json.RootElement.GetProperty("embeds")[0].TryGetProperty("thumbnail", out _));
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad\r\nname.jpg")]
    [InlineData("bad\"name.jpg")]
    public async Task SendNotificationAsync_InvalidAttachmentFileName_SkipsWithoutThrowingAndSendsPlainJson(
        string invalidFileName)
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var posterPath = Path.Combine(tempDir.FullName, "poster.jpg");
            await File.WriteAllBytesAsync(posterPath, [1, 2, 3]);

            var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
            var (client, logger) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds = [new DiscordEmbed { Title = "Frieren" }],
                },
                [
                    new EmbedAttachment(invalidFileName, posterPath, "image/jpeg"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.True(result);
            var request = Assert.Single(handler.Requests);
            Assert.Equal("application/json", request.ContentType);
            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Warning);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task SendNotificationAsync_ZeroByteAndLockedAttachments_SkipAndSendPlainJson()
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var emptyPath = Path.Combine(tempDir.FullName, "empty.jpg");
            var lockedPath = Path.Combine(tempDir.FullName, "locked.png");
            await File.WriteAllBytesAsync(emptyPath, []);
            await File.WriteAllBytesAsync(lockedPath, [1, 2, 3]);

            using var lockStream = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent)));
            var (client, logger) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds =
                    [
                        new DiscordEmbed
                        {
                            Title = "Frieren",
                            Thumbnail = new DiscordEmbedMedia { Url = "attachment://empty.jpg" },
                            Image = new DiscordEmbedMedia { Url = "attachment://locked.png" },
                        },
                    ],
                },
                [
                    new EmbedAttachment("empty.jpg", emptyPath, "image/jpeg"),
                    new EmbedAttachment("locked.png", lockedPath, "image/png"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.True(result);
            var request = Assert.Single(handler.Requests);
            Assert.Equal("application/json", request.ContentType);
            using var json = JsonDocument.Parse(request.Body!);
            var embed = json.RootElement.GetProperty("embeds")[0];
            Assert.False(embed.TryGetProperty("thumbnail", out _));
            Assert.False(embed.TryGetProperty("image", out _));
            Assert.True(logger.Entries.Count(e => e.Level == LogLevel.Warning) >= 2);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task SendNotificationAsync_OnAuthOrNotFoundMultipartFailure_SkipsPlainJsonFallback(
        HttpStatusCode failureStatus)
    {
        var tempDir = Directory.CreateTempSubdirectory("metia-test-");
        try
        {
            var posterPath = Path.Combine(tempDir.FullName, "poster.jpg");
            await File.WriteAllBytesAsync(posterPath, [1, 2, 3]);

            var handler = new StubHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(failureStatus)));
            var (client, _) = CreateClient(handler, () => new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl });

            var envelope = new NotificationEnvelope(
                new DiscordWebhookPayload
                {
                    Embeds =
                    [
                        new DiscordEmbed
                        {
                            Title = "Frieren",
                            Thumbnail = new DiscordEmbedMedia { Url = "attachment://poster.jpg" },
                        },
                    ],
                },
                [
                    new EmbedAttachment("poster.jpg", posterPath, "image/jpeg"),
                ]);

            var result = await client.SendNotificationAsync(envelope);

            Assert.False(result);
            var request = Assert.Single(handler.Requests);
            Assert.Equal("multipart/form-data", request.ContentType);
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    private static (DiscordWebhookClient Client, CapturingLogger<DiscordWebhookClient> Logger) CreateClient(
        HttpMessageHandler handler,
        Func<MetiaConfiguration> getConfig, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
        ((ConfigServiceProxy)(object)configService).GetConfig = getConfig;

        var provider = new ConfigurationProvider<MetiaConfiguration>(configService);
        var logger = new CapturingLogger<DiscordWebhookClient>();
        var httpClient = new HttpClient(handler);
        var client = new DiscordWebhookClient(httpClient, provider, logger) { DelayAsync = delay ?? Task.Delay };
        return (client, logger);
    }

    private sealed record RecordedPart(string? Name, string? FileName, string? ContentType, byte[] Bytes);

    private sealed record RecordedRequest(
        HttpMethod Method,
        Uri? Uri,
        string? ContentType,
        string? Body,
        IReadOnlyList<RecordedPart> Parts);

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? body = null;
            List<RecordedPart> parts = [];

            if (request.Content is MultipartContent multipart)
            {
                foreach (var part in multipart)
                {
                    var disposition = part.Headers.ContentDisposition;
                    var bytes = await part.ReadAsByteArrayAsync(cancellationToken);
                    parts.Add(new RecordedPart(
                        disposition?.Name?.Trim('"'),
                        disposition?.FileName?.Trim('"'),
                        part.Headers.ContentType?.MediaType,
                        bytes));
                }
            }
            else if (request.Content is not null)
            {
                body = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            Requests.Add(new RecordedRequest(
                request.Method,
                request.RequestUri,
                request.Content?.Headers.ContentType?.MediaType,
                body,
                parts));

            return await responder(request, cancellationToken);
        }
    }

    private class ConfigServiceProxy : DispatchProxy
    {
        private static readonly ConfigurationInfo DummyInfo =
            (ConfigurationInfo)RuntimeHelpers.GetUninitializedObject(typeof(ConfigurationInfo));

        public Func<MetiaConfiguration>? GetConfig { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            return targetMethod?.Name switch
            {
                nameof(IConfigurationService.GetConfigurationInfo) => DummyInfo,
                nameof(IConfigurationService.Load) => GetConfig?.Invoke() ?? new MetiaConfiguration(),
                _ => null,
            };
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public ConcurrentQueue<LogEntry> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
        }

        public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }
}
