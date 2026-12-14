using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Metia.Configuration;

namespace Metia.Discord;

/// <summary>
/// Validates Discord webhook URLs and dispatches Rich Embed payloads with rate-limit handling.
/// </summary>
public sealed class DiscordWebhookClient
{
    private const string WebhookPathPrefix = "/api/webhooks/";
    private const string AttachmentUrlPrefix = "attachment://";
    private const long MaxAttachmentBytes = 4 * 1024 * 1024;
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(1);
    private const int MaxRetries = 3;
    private static readonly TimeSpan[] TransientDelays = [TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30)];
    internal Func<TimeSpan, CancellationToken, Task> DelayAsync { get; init; } = Task.Delay;
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(60);
    private static readonly IReadOnlySet<string> EmptyAttachmentUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "discord.com",
        "discordapp.com",
        "ptb.discord.com",
        "canary.discord.com",
    };
    private static readonly Lazy<LoadedAttachment> Symbol = new(() =>
    {
        using var stream = typeof(DiscordWebhookClient).Assembly.GetManifestResourceStream("Metia.assets.metia-symbol-small.png")
            ?? throw new InvalidOperationException("Metia icon resource is missing.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return new LoadedAttachment(new EmbedAttachment("metia-symbol.png", "", "image/png"), bytes.ToArray());
    });

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _httpClient;
    private readonly ConfigurationProvider<MetiaConfiguration> _configurationProvider;
    private readonly ILogger<DiscordWebhookClient> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DiscordWebhookClient"/> class.
    /// </summary>
    /// <param name="httpClient">Configured HTTP client instance.</param>
    /// <param name="configurationProvider">Shoko configuration provider for <see cref="MetiaConfiguration"/>.</param>
    /// <param name="logger">Logger instance.</param>
    public DiscordWebhookClient(
        HttpClient httpClient,
        ConfigurationProvider<MetiaConfiguration> configurationProvider,
        ILogger<DiscordWebhookClient> logger)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(configurationProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _httpClient = httpClient;
        _configurationProvider = configurationProvider;
        _logger = logger;
    }

    /// <summary>
    /// Validates that <paramref name="url"/> is an HTTPS Discord webhook endpoint.
    /// </summary>
    /// <param name="url">Candidate webhook URL.</param>
    /// <returns><c>true</c> if the URL targets an allowed Discord webhook path over HTTPS; otherwise <c>false</c>.</returns>
    public static bool IsValidWebhookUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return false;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo))
            return false;

        if (!AllowedHosts.Contains(uri.Host))
            return false;

        return uri.AbsolutePath.StartsWith(WebhookPathPrefix, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(uri.AbsolutePath[WebhookPathPrefix.Length..]);
    }

    /// <summary>
    /// Sends <paramref name="envelope"/> (including any local artwork attachments) to the webhook URL
    /// configured in <see cref="MetiaConfiguration"/>.
    /// </summary>
    /// <param name="envelope">Notification envelope containing the payload and optional lazy attachment descriptors.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if Discord accepted the notification; otherwise <c>false</c>.</returns>
    public Task<bool> SendNotificationAsync(NotificationEnvelope envelope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var config = _configurationProvider.Load();
        return SendConfiguredAsync(config, config.DiscordWebhookUrl, envelope, cancellationToken);
    }

    /// <summary>
    /// Sends <paramref name="envelope"/> (including any local artwork attachments) to an explicit <paramref name="webhookUrl"/>.
    /// </summary>
    /// <param name="webhookUrl">Target Discord webhook URL.</param>
    /// <param name="envelope">Notification envelope containing the payload and optional lazy attachment descriptors.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> if Discord accepted the notification; otherwise <c>false</c>.</returns>
    public Task<bool> SendNotificationAsync(
        string? webhookUrl,
        NotificationEnvelope envelope,
        CancellationToken cancellationToken = default) =>
        SendConfiguredAsync(_configurationProvider.Load(), webhookUrl, envelope, cancellationToken);

    internal sealed class AttemptBudget
    {
        internal int Attempts { get; set; }
        internal int TransientRetries { get; set; }
        internal bool UsePlainJson { get; set; }
        internal bool Exhausted => Attempts > MaxRetries;
    }

    internal async Task<bool> SendConfiguredAsync(
        MetiaConfiguration config, string? webhookUrl, NotificationEnvelope envelope, CancellationToken cancellationToken,
        Action? waiting = null, Func<bool>? stillCurrent = null, bool retryTransient = true, AttemptBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentNullException.ThrowIfNull(envelope.Payload);

        if (string.IsNullOrWhiteSpace(webhookUrl))
            return false;

        if (!IsValidWebhookUrl(webhookUrl))
        {
            _logger.LogWarning("Skipping Discord webhook delivery because the configured URL failed validation.");
            return false;
        }

        budget ??= new AttemptBudget();
        try
        {
            var payloadToSend = envelope.Payload with
            {
                Username = string.IsNullOrWhiteSpace(config.SenderName) ? "Metia" : config.SenderName.Trim(),
                AvatarUrl = string.IsNullOrWhiteSpace(config.AvatarUrl) ? MetiaConfiguration.DefaultAvatarUrl : config.AvatarUrl.Trim(),
            };
            List<LoadedAttachment> loadedAttachments = [];

            if (budget.UsePlainJson)
                payloadToSend = StripUnattachedMedia(payloadToSend, EmptyAttachmentUrls);
            else
            {
                if (envelope.Attachments.Count > 0)
                {
                    loadedAttachments = await LoadAttachmentsAsync(envelope.Attachments, cancellationToken).ConfigureAwait(false);
                }
                if (payloadToSend.Embeds?.Any(embed => embed.Author?.IconUrl == DiscordEmbedFormatter.DefaultAuthorIconUrl) == true)
                    loadedAttachments.Add(Symbol.Value);

                if (envelope.Attachments.Count > 0)
                {
                    var attachedUrls = loadedAttachments
                        .Select(a => $"{AttachmentUrlPrefix}{a.Descriptor.FileName}")
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    payloadToSend = StripUnattachedMedia(payloadToSend, attachedUrls);
                }
            }

            var json = JsonSerializer.Serialize(payloadToSend, SerializerOptions);

            var operation = envelope.Trace.Operation;
            while (!budget.Exhausted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (stillCurrent?.Invoke() == false)
                {
                    _logger.LogDebug("Metia skipped obsolete delivery operation={Operation}", operation);
                    return false;
                }

                var attempt = ++budget.Attempts;
                TimeSpan delay;
                try
                {
                    using var response = await PostAsync(webhookUrl, json, loadedAttachments, cancellationToken).ConfigureAwait(false);
                    LogResponse(operation, attempt, response);
                    if (response.IsSuccessStatusCode)
                        return true;

                    var status = response.StatusCode;
                    if (attempt <= MaxRetries && status == HttpStatusCode.TooManyRequests)
                        delay = GetRetryAfterDelay(response);
                    else if (attempt <= MaxRetries && retryTransient && (int)status is >= 500 and < 600 && budget.TransientRetries < TransientDelays.Length)
                        delay = TransientDelays[budget.TransientRetries++];
                    else if (attempt <= MaxRetries && loadedAttachments.Count > 0 &&
                        status is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnsupportedMediaType or HttpStatusCode.UnprocessableEntity)
                    {
                        _logger.LogWarning("Metia attachment rejected status={Status} operation={Operation}, falling back to plain JSON",
                            (int)status, operation);
                        json = JsonSerializer.Serialize(StripUnattachedMedia(payloadToSend, EmptyAttachmentUrls), SerializerOptions);
                        loadedAttachments.Clear();
                        budget.UsePlainJson = true;
                        continue;
                    }
                    else
                    {
                        _logger.LogWarning("Discord webhook delivery failed with HTTP status {StatusCode} operation={Operation}", (int)status, operation);
                        return false;
                    }
                    _logger.LogWarning("Metia webhook status={Status} operation={Operation} attempt={Attempt} retry in {DelayMs} ms",
                        (int)status, operation, attempt, delay.TotalMilliseconds);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
                {
                    if (!retryTransient || attempt > MaxRetries || budget.TransientRetries >= TransientDelays.Length)
                    {
                        _logger.LogError("Metia webhook operation={Operation} failed error={Error}", operation, ex.GetType().Name);
                        return false;
                    }
                    delay = TransientDelays[budget.TransientRetries++];
                    _logger.LogWarning("Metia webhook error={Error} operation={Operation} attempt={Attempt} retry in {DelayMs} ms",
                        ex.GetType().Name, operation, attempt, delay.TotalMilliseconds);
                }
                waiting?.Invoke();
                await DelayAsync(delay, cancellationToken).ConfigureAwait(false);
            }
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("Discord webhook delivery was cancelled.");
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogError("Metia webhook operation={Operation} failed error={Error}", envelope.Trace.Operation, ex.GetType().Name);
            return false;
        }
    }

    private void LogResponse(Guid operation, int attempt, HttpResponseMessage response) =>
        _logger.LogDebug("Metia webhook operation={Operation} attempt={Attempt} status={Status}",
            operation, attempt, (int)response.StatusCode);

    private Task<HttpResponseMessage> PostAsync(
        string webhookUrl,
        string json,
        IReadOnlyList<LoadedAttachment> loadedAttachments,
        CancellationToken cancellationToken) =>
        loadedAttachments.Count > 0
            ? PostMultipartAsync(webhookUrl, json, loadedAttachments, cancellationToken)
            : PostJsonAsync(webhookUrl, json, cancellationToken);

    private async Task<HttpResponseMessage> PostJsonAsync(string webhookUrl, string json, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, webhookUrl)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

        return await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> PostMultipartAsync(
        string webhookUrl,
        string json,
        IReadOnlyList<LoadedAttachment> attachments,
        CancellationToken cancellationToken)
    {
        using var multipart = new MultipartFormDataContent();
        multipart.Add(new StringContent(json, Encoding.UTF8, "application/json"), "payload_json");

        for (var i = 0; i < attachments.Count; i++)
        {
            var attachment = attachments[i];
            var fileContent = new ByteArrayContent(attachment.Bytes);
            fileContent.Headers.ContentType = MediaTypeHeaderValue.TryParse(attachment.Descriptor.ContentType, out var mediaType)
                ? mediaType
                : new MediaTypeHeaderValue("application/octet-stream");
            multipart.Add(fileContent, $"files[{i}]", attachment.Descriptor.FileName);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, webhookUrl)
        {
            Content = multipart,
        };

        return await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<LoadedAttachment>> LoadAttachmentsAsync(
        IReadOnlyList<EmbedAttachment> attachments,
        CancellationToken cancellationToken)
    {
        var loaded = new List<LoadedAttachment>(attachments.Count);
        foreach (var attachment in attachments)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(attachment.FileName)
                || attachment.FileName.IndexOfAny(['\r', '\n', '"']) >= 0)
            {
                _logger.LogWarning("Skipping Discord attachment with invalid filename.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(attachment.LocalPath) || !File.Exists(attachment.LocalPath))
            {
                _logger.LogWarning("Skipping missing Discord attachment.");
                continue;
            }

            try
            {
                await using var stream = new FileStream(
                    attachment.LocalPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite,
                    bufferSize: 81920,
                    useAsync: true);

                if (stream.Length == 0 || stream.Length > MaxAttachmentBytes)
                {
                    _logger.LogWarning(
                        "Skipping Discord attachment with invalid size ({ByteLength} bytes).",
                        stream.Length);
                    continue;
                }

                var bytes = new byte[stream.Length];
                await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
                loaded.Add(new LoadedAttachment(attachment, bytes));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                _logger.LogWarning("Skipping unreadable Discord attachment error={Error}", ex.GetType().Name);
            }
        }

        return loaded;
    }

    private static DiscordWebhookPayload StripUnattachedMedia(
        DiscordWebhookPayload payload,
        IReadOnlySet<string> attachedUrls)
    {
        if (payload.Embeds is null or { Count: 0 })
            return payload;

        var changed = false;
        var updatedEmbeds = new DiscordEmbed[payload.Embeds.Count];
        for (var i = 0; i < payload.Embeds.Count; i++)
        {
            var embed = payload.Embeds[i];
            var keepThumbnail = !IsUnattachedReference(embed.Thumbnail, attachedUrls);
            var keepImage = !IsUnattachedReference(embed.Image, attachedUrls);

            var keepAuthorIcon = embed.Author?.IconUrl != DiscordEmbedFormatter.DefaultAuthorIconUrl ||
                attachedUrls.Contains(DiscordEmbedFormatter.DefaultAuthorIconUrl);
            if (keepThumbnail && keepImage && keepAuthorIcon)
            {
                updatedEmbeds[i] = embed;
                continue;
            }

            changed = true;
            updatedEmbeds[i] = embed with
            {
                Author = keepAuthorIcon ? embed.Author : new DiscordEmbedAuthor { Name = embed.Author!.Name },
                Thumbnail = keepThumbnail ? embed.Thumbnail : null,
                Image = keepImage ? embed.Image : null,
            };
        }

        return changed ? payload with { Embeds = updatedEmbeds } : payload;
    }

    private static bool IsUnattachedReference(DiscordEmbedMedia? media, IReadOnlySet<string> attachedUrls) =>
        media is not null
        && media.Url.StartsWith(AttachmentUrlPrefix, StringComparison.OrdinalIgnoreCase)
        && !attachedUrls.Contains(media.Url);

    private sealed record LoadedAttachment(EmbedAttachment Descriptor, byte[] Bytes);

    private static TimeSpan GetRetryAfterDelay(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;
        TimeSpan? parsed = retryAfter?.Delta;

        if (parsed is null && retryAfter?.Date is { } date)
            parsed = date - DateTimeOffset.UtcNow;

        if (parsed is null
            && response.Headers.TryGetValues("Retry-After", out var values)
            && double.TryParse(values.FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && double.IsFinite(seconds)
            && seconds > 0)
        {
            parsed = TimeSpan.FromSeconds(Math.Min(seconds, MaxRetryDelay.TotalSeconds));
        }

        if (parsed is null || parsed <= TimeSpan.Zero)
            return DefaultRetryDelay;

        return parsed.Value > MaxRetryDelay ? MaxRetryDelay : parsed.Value;
    }
}
