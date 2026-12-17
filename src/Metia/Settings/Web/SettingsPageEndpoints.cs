using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Shoko.Abstractions.Config;
using Metia.Configuration;
using Metia.Discord;
using Metia.Templates;
using Metia.History;
using Microsoft.AspNetCore.Routing;

namespace Metia.Web;

/// <summary>
/// Maps the embedded HTML configuration view and admin-authorised template API endpoints for Metia.
/// </summary>
internal static class SettingsPageEndpoints
{
    /// <summary>
    /// Literal route serving the embedded Metia Settings page.
    /// </summary>
    internal const string SettingsRoute = "/api/v3/Plugin/Metia/Settings";

    /// <summary>
    /// Literal route serving the admin-authorised notification template API.
    /// </summary>
    internal const string TemplatesRoute = "/api/v3/Plugin/Metia/Templates";

    /// <summary>
    /// Literal route serving the Metia icon that real notifications attach as the embed author icon, for the preview.
    /// </summary>
    internal const string IconRoute = SettingsRoute + "/metia-symbol-small.png";

    /// <summary>
    /// Maximum accepted <c>PUT</c> body size for the template API.
    /// </summary>
    internal const int MaxTemplatesBodyBytes = 65_536;

    internal const string BehaviourRoute = SettingsRoute + "/Behaviour";
    internal const string HistoryActionRoute = SettingsRoute + "/History/{action}";
    private static readonly SemaphoreSlim BehaviourSave = new(1, 1);

    private const string ResourceName = "Metia.Web.settings.html";
    private const string IconResourceName = "Metia.assets.metia-symbol-small.png";

    // PascalCase output matches templates.json; every card is required on PUT so a partial body cannot silently reset cards.
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.General)
    {
        PropertyNameCaseInsensitive = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                typeInfo =>
                {
                    if (typeInfo.Type != typeof(NotificationTemplateSet))
                        return;

                    foreach (var property in typeInfo.Properties)
                        property.IsRequired = true;
                },
            },
        },
    };

    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data: https:; font-src 'self' data:; frame-ancestors 'self'";

    private static readonly Lazy<string> CachedHtml = new(LoadEmbeddedHtml);

    private static readonly Lazy<byte[]> CachedIcon = new(() =>
    {
        using var stream = typeof(SettingsPageEndpoints).Assembly.GetManifestResourceStream(IconResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{IconResourceName}' was not found.");
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    });

    /// <summary>
    /// Cached UTF-8 HTML payload for the embedded Settings page.
    /// </summary>
    internal static string HtmlContent => CachedHtml.Value;

    /// <summary>
    /// Registers the embedded Settings page and admin-authorised Templates API routes on the Shoko Server request pipeline.
    /// </summary>
    /// <param name="application">Application builder supplied by Shoko Server.</param>
    internal static void Map(IApplicationBuilder application)
    {
        ArgumentNullException.ThrowIfNull(application);

        application.UseEndpoints(endpoints =>
        {
            endpoints.MapGet(SettingsRoute, WriteSettingsPageAsync)
                .ExcludeFromDescription();
            endpoints.MapGet(IconRoute, WriteIconAsync)
                .ExcludeFromDescription();
            endpoints.MapPut(BehaviourRoute, SaveBehaviourAsync)
                .ExcludeFromDescription()
                .RequireAuthorization(policy => policy.RequireRole("admin"));
            endpoints.MapPost(HistoryActionRoute, RunHistoryActionAsync)
                .ExcludeFromDescription()
                .RequireAuthorization(policy => policy.RequireRole("admin"));
            endpoints.MapGet(TemplatesRoute, WriteTemplatesAsync)
                .ExcludeFromDescription()
                .RequireAuthorization(policy => policy.RequireRole("admin", "init"));
            endpoints.MapPut(TemplatesRoute, SaveTemplatesAsync)
                .ExcludeFromDescription()
                .RequireAuthorization(policy => policy.RequireRole("admin", "init"));
        });
    }

    private static async Task SaveBehaviourAsync(HttpContext context)
    {
        var bytes = await ReadBoundedBodyAsync(context.Request, context.RequestAborted);
        if (bytes is null)
        {
            await WriteErrorAsync(context, StatusCodes.Status413PayloadTooLarge, "Body", "Settings body is too large.");
            return;
        }

        NotificationOptions? options;
        try
        {
            // Require a complete group and reject keys for other groups or actions.
            var strict = new JsonSerializerOptions(JsonOptions)
            {
                UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
                TypeInfoResolver = new DefaultJsonTypeInfoResolver
                {
                    Modifiers = { info =>
                    {
                        if (info.Type == typeof(NotificationOptions))
                            foreach (var property in info.Properties)
                                property.IsRequired = true;
                    } },
                },
            };
            options = JsonSerializer.Deserialize<NotificationOptions>(bytes, strict);
        }
        catch (JsonException)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Body", "Supply the complete Notification Behaviour group.");
            return;
        }

        if (options is null)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Body", "Notification Behaviour is required.");
            return;
        }

        var errors = options.Validate();
        if (errors.Count != 0)
        {
            await WriteJsonAsync(context, StatusCodes.Status400BadRequest, new { Errors = errors });
            return;
        }

        await BehaviourSave.WaitAsync(context.RequestAborted);
        try
        {
            var provider = context.RequestServices.GetRequiredService<ConfigurationProvider<MetiaConfiguration>>();
            var config = provider.Load(copy: true);
            var restart = (config.NotificationBehaviour?.RememberHistory ?? true) != options.RememberHistory;
            config.NotificationBehaviour = options;
            provider.Save(config);
            await WriteJsonAsync(context, StatusCodes.Status200OK, new { NotificationBehaviour = options, RestartRequired = restart });
        }
        finally
        {
            BehaviourSave.Release();
        }
    }

    private static async Task RunHistoryActionAsync(HttpContext context)
    {
        var action = context.GetRouteValue("action") as string;
        if (action is not ("clear-delivery" or "rebuild" or "reset"))
        {
            await WriteErrorAsync(context, StatusCodes.Status404NotFound, "Action", "Unknown history action.");
            return;
        }

        var body = await ReadBoundedBodyAsync(context.Request, context.RequestAborted);
        try
        {
            using var json = JsonDocument.Parse(body ?? []);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("Confirm", out var confirmed) || confirmed.ValueKind != JsonValueKind.True)
                throw new JsonException();
        }
        catch (JsonException)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Confirm", "Confirm the history action first.");
            return;
        }

        var baseline = context.RequestServices.GetRequiredService<LibraryBaselineService>();
        var system = context.RequestServices.GetRequiredService<Shoko.Abstractions.Core.Services.ISystemService>();
        try
        {
            await system.WaitForStartupAsync().WaitAsync(context.RequestAborted);
            await system.WaitForDatabaseUnblockedAsync().WaitAsync(context.RequestAborted);
            // Once confirmed and started, finish a rebuild even if the browser leaves the page.
            await baseline.MaintainAsync(action, context.RequestServices
                .GetRequiredService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>().ApplicationStopping);
            await WriteJsonAsync(context, StatusCodes.Status200OK, new { Completed = true });
        }
        catch (InvalidOperationException)
        {
            await WriteErrorAsync(context, StatusCodes.Status503ServiceUnavailable, "History", "Notification history is unavailable.");
        }
    }

    private static Task WriteTemplatesAsync(HttpContext context)
    {
        var provider = context.RequestServices.GetRequiredService<NotificationTemplateProvider>();
        var config = context.RequestServices.GetRequiredService<ConfigurationProvider<MetiaConfiguration>>().Load();

        return WriteJsonAsync(context, StatusCodes.Status200OK, new
        {
            Templates = provider.GetTemplates(),
            Defaults = NotificationTemplateSet.CreateDefaults(),
            SampleTokens = TokenMapBuilder.CreateSampleTokenMaps(config.ShokoWebUiBaseUrl),
            ServerEventPreviews = CreateServerEventPreviews(),
        });
    }

    private static IReadOnlyDictionary<string, DiscordEmbed> CreateServerEventPreviews()
    {
        var version = new Version(1, 4, 0);
        const string notes = "- Add more detail to import notifications.\n- Improve notification delivery after a temporary outage.";
        return new Dictionary<string, DiscordEmbed>
        {
            ["PluginInstalled"] = DiscordEmbedFormatter.FormatPluginInstalled("Example Plugin", version, false, notes, null).Payload.Embeds![0],
            ["PluginUpdated"] = DiscordEmbedFormatter.FormatPluginInstalled("Example Plugin", version, true, notes, null).Payload.Embeds![0],
            ["ServerRestartRequired"] = DiscordEmbedFormatter.FormatRestartRequired(
                ["One or more plugin changes require a restart to take effect."]).Payload.Embeds![0],
        };
    }

    private static async Task SaveTemplatesAsync(HttpContext context)
    {
        var provider = context.RequestServices.GetRequiredService<NotificationTemplateProvider>();

        var bodyBytes = await ReadBoundedBodyAsync(context.Request, context.RequestAborted);
        if (bodyBytes is null)
        {
            await WriteErrorAsync(context, StatusCodes.Status413PayloadTooLarge, "Body", $"Request body must not exceed {MaxTemplatesBodyBytes} bytes.");
            return;
        }

        NotificationTemplateSet? templates;
        try
        {
            templates = JsonSerializer.Deserialize<NotificationTemplateSet>(bodyBytes, JsonOptions);
        }
        catch (JsonException ex)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Body", ex.Message);
            return;
        }

        if (templates is null)
        {
            await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "Body", "A template set object is required.");
            return;
        }

        var validationErrors = NotificationTemplateProvider.Validate(templates);
        if (validationErrors.Count > 0)
        {
            await WriteJsonAsync(context, StatusCodes.Status400BadRequest, new { Errors = validationErrors });
            return;
        }

        if (!provider.TrySaveTemplates(templates, out var saved))
        {
            await WriteErrorAsync(
                context,
                StatusCodes.Status500InternalServerError,
                "Templates",
                "Failed to write notification templates. Check the Shoko Server logs for details.");
            return;
        }

        await WriteJsonAsync(context, StatusCodes.Status200OK, new { Templates = saved });
    }

    /// <summary>
    /// Reads the request body, returning <c>null</c> if it exceeds <see cref="MaxTemplatesBodyBytes"/>.
    /// Never buffers more than <see cref="MaxTemplatesBodyBytes"/> + 1 bytes.
    /// </summary>
    private static async Task<byte[]?> ReadBoundedBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength > MaxTemplatesBodyBytes)
            return null;

        var buffer = new byte[MaxTemplatesBodyBytes + 1];
        var read = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
        return read > MaxTemplatesBodyBytes ? null : buffer[..read];
    }

    private static Task WriteErrorAsync(HttpContext context, int statusCode, string key, string message) =>
        WriteJsonAsync(context, statusCode, new { Errors = new Dictionary<string, string[]> { [key] = [message] } });

    private static Task WriteJsonAsync(HttpContext context, int statusCode, object body)
    {
        var response = context.Response;
        response.StatusCode = statusCode;
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";

        return response.WriteAsJsonAsync(body, JsonOptions, context.RequestAborted);
    }

    private static Task WriteSettingsPageAsync(HttpContext context)
    {
        var response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;

        return response.WriteAsync(HtmlContent, context.RequestAborted);
    }

    // The same public brand image the plugin catalog shows, so it needs no authorisation.
    private static Task WriteIconAsync(HttpContext context)
    {
        var response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "image/png";
        response.Headers.CacheControl = "public, max-age=86400";
        response.Headers.XContentTypeOptions = "nosniff";

        return response.Body.WriteAsync(CachedIcon.Value, context.RequestAborted).AsTask();
    }

    private static string LoadEmbeddedHtml()
    {
        var html = ReadResource(ResourceName);
        foreach (var file in new[] { "tokens.css", "brand.css", "settings.css", "embed.js", "template-editor.js", "settings.js" })
            html = html.Replace($"/* @{file} */", ReadResource($"Metia.Web.{file}"), StringComparison.Ordinal);
        return html;
    }

    private static string ReadResource(string resourceName)
    {
        using var stream = typeof(SettingsPageEndpoints).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{resourceName}' was not found.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
