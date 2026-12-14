using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Services;
using Metia.Configuration;
using Metia.Templates;
using Metia.Web;

namespace Metia.Tests.Web;

public class SettingsPageEndpointsTests
{
    private const string ExpectedRoute = "/api/v3/Plugin/Metia/Settings";
    private const string ExpectedCsp =
        "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; img-src 'self' data: https:; font-src 'self' data:; frame-ancestors 'self'";

    [Fact]
    public void EmbeddedSettingsHtml_LoadsAsNonEmptyResource()
    {
        using var stream = typeof(MetiaPlugin).Assembly
            .GetManifestResourceStream("Metia.Web.settings.html");

        Assert.NotNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var html = reader.ReadToEnd();
        Assert.False(string.IsNullOrWhiteSpace(html));
        Assert.Contains("<!DOCTYPE html>", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("tokens.css")]
    [InlineData("brand.css")]
    [InlineData("settings.css")]
    [InlineData("embed.js")]
    [InlineData("template-editor.js")]
    [InlineData("settings.js")]
    public void SettingsPage_InlinesEmbeddedAsset(string file)
    {
        using var stream = typeof(MetiaPlugin).Assembly.GetManifestResourceStream($"Metia.Web.{file}");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var source = reader.ReadToEnd();
        Assert.False(string.IsNullOrWhiteSpace(source));
        Assert.Contains(source, SettingsPageEndpoints.HtmlContent);
        Assert.DoesNotContain($"/* @{file} */", SettingsPageEndpoints.HtmlContent);
    }

    [Fact]
    public void EmbeddedSettingsHtml_ContainsConfigurationIntegrationContract()
    {
        var html = SettingsPageEndpoints.HtmlContent;

        Assert.Contains("8b48c06b-a6cb-40bf-a5d7-05ebb9ec0deb", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/Plugin/Metia/Settings", html);
        Assert.Contains("/Configuration", html);
        Assert.Contains("***SECRET-UNCHANGED", html);

        string[] requiredFieldKeys =
        [
            "DiscordWebhookUrl",
            "ShokoWebUiBaseUrl",
            "InstanceName",
            "EnabledEvents",
            "ReleaseSaved",
            "MappingFailed",
            "VideoFileDetected",
            "VideoFileHashed",
            "VideoFileRelocated",
            "VideoFileDeleted",
            "SeriesAdded",
        ];

        foreach (var key in requiredFieldKeys)
        {
            Assert.Contains(key, html);
        }

        Assert.Contains("PerformAction", html);
        Assert.Contains("TestWebhook", html);
        Assert.Contains("ResetTemplates", html);
        Assert.Contains("sessionStorage", html);
        Assert.Contains("localStorage", html);
        Assert.Contains("apikey", html);
        Assert.Contains("403", html);
    }

    [Fact]
    public void EmbeddedSettingsHtml_HasNoBlockedModalsOrExternalAssets()
    {
        var html = SettingsPageEndpoints.HtmlContent;

        Assert.DoesNotContain("window.confirm", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<script src=", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<link ", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RegisterServices_MapsSettingsPageEndpointWithSecurityHeaders()
    {
        var builder = WebApplication.CreateBuilder();
        await using var app = builder.Build();
        app.UseRouting();

        MetiaPlugin.RegisterServices(app, null!);

        var dataSources = app.Services.GetRequiredService<IEnumerable<EndpointDataSource>>();
        var endpoint = dataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(ep => ep.RoutePattern.RawText == ExpectedRoute);

        var httpMethods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>();
        Assert.NotNull(httpMethods);
        Assert.Contains(HttpMethods.Get, httpMethods.HttpMethods);
        Assert.NotNull(endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>());

        var context = new DefaultHttpContext();
        await using var bodyStream = new MemoryStream();
        context.Response.Body = bodyStream;

        await endpoint.RequestDelegate!(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", context.Response.ContentType);
        Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
        Assert.Equal("nosniff", context.Response.Headers.XContentTypeOptions.ToString());
        Assert.Equal(ExpectedCsp, context.Response.Headers.ContentSecurityPolicy.ToString());

        bodyStream.Position = 0;
        using var reader = new StreamReader(bodyStream, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        Assert.Equal(SettingsPageEndpoints.HtmlContent, body);
    }

    [Fact]
    public async Task RegisterServices_MapsPublicIconEndpointServingTheSmallMetiaSymbol()
    {
        var builder = WebApplication.CreateBuilder();
        await using var app = builder.Build();
        app.UseRouting();

        MetiaPlugin.RegisterServices(app, null!);

        var endpoint = app.Services.GetRequiredService<IEnumerable<EndpointDataSource>>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(ep => ep.RoutePattern.RawText == SettingsPageEndpoints.IconRoute);
        Assert.Null(endpoint.Metadata.GetMetadata<IAuthorizeData>());

        var context = new DefaultHttpContext();
        await using var bodyStream = new MemoryStream();
        context.Response.Body = bodyStream;

        await endpoint.RequestDelegate!(context);

        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("image/png", context.Response.ContentType);
        Assert.Equal("nosniff", context.Response.Headers.XContentTypeOptions.ToString());
        using var logo = typeof(MetiaPlugin).Assembly.GetManifestResourceStream("Metia.assets.metia-symbol-small.png")!;
        using var expected = new MemoryStream();
        await logo.CopyToAsync(expected);
        Assert.Equal(expected.ToArray(), bodyStream.ToArray());
    }

    [Fact]
    public void HtmlContent_PreviewUsesTheConfiguredDefaultAvatar()
    {
        Assert.Contains($"'{MetiaConfiguration.DefaultAvatarUrl}'", SettingsPageEndpoints.HtmlContent, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public async Task RegisterServices_MapsTemplatesEndpointRequiringAdminOrInitRole(string method)
    {
        await using var fixture = new TemplatesFixture();
        var endpoint = fixture.FindEndpoint(method);

        Assert.NotNull(endpoint.Metadata.GetMetadata<IExcludeFromDescriptionMetadata>());
        var roles = endpoint.Metadata
            .GetOrderedMetadata<AuthorizationPolicy>()
            .SelectMany(policy => policy.Requirements.OfType<RolesAuthorizationRequirement>())
            .SelectMany(requirement => requirement.AllowedRoles)
            .ToArray();
        Assert.Equal(["admin", "init"], roles.Order());
    }

    [Theory]
    [InlineData("PUT", SettingsPageEndpoints.BehaviourRoute)]
    [InlineData("POST", SettingsPageEndpoints.HistoryActionRoute)]
    public async Task BehaviourAndHistory_RequireAdmin(string method, string route)
    {
        await using var fixture = new TemplatesFixture();
        var roles = fixture.FindEndpoint(method, route).Metadata.GetOrderedMetadata<AuthorizationPolicy>()
            .SelectMany(policy => policy.Requirements.OfType<RolesAuthorizationRequirement>())
            .SelectMany(requirement => requirement.AllowedRoles);
        Assert.Equal(["admin"], roles);
    }

    [Fact]
    public async Task Behaviour_RoundTripsOnlyOwnSettingsAndRejectsActionsAndInvalidValues()
    {
        await using var fixture = new TemplatesFixture();
        var settings = new NotificationOptions { MatchPolicy = MatchPolicy.LegacyAgeFilter, LegacyWindowMinutes = 45 };
        var route = SettingsPageEndpoints.BehaviourRoute;
        var valid = JsonSerializer.SerializeToUtf8Bytes(settings);
        var saved = await fixture.SendAsync("PUT", valid, route: route);
        Assert.Equal(StatusCodes.Status200OK, saved.StatusCode);
        Assert.Equal("LegacyAgeFilter", saved.Json!.RootElement
            .GetProperty("NotificationBehaviour").GetProperty("MatchPolicy").GetString());
        Assert.Equal(45, fixture.Config.NotificationBehaviour.LegacyWindowMinutes);
        Assert.Equal("https://shoko.example", fixture.Config.ShokoWebUiBaseUrl);

        settings.LegacyWindowMinutes = 0;
        var rejected = await fixture.SendAsync("PUT", JsonSerializer.SerializeToUtf8Bytes(settings), route: route);
        Assert.Equal(StatusCodes.Status400BadRequest, rejected.StatusCode);
        Assert.Equal(45, fixture.Config.NotificationBehaviour.LegacyWindowMinutes);

        var action = await fixture.SendAsync("PUT", "{\"Confirm\":true}"u8.ToArray(), route: route);
        Assert.Equal(StatusCodes.Status400BadRequest, action.StatusCode);
    }

    [Fact]
    public async Task GetTemplates_ReturnsTemplatesDefaultsAndSampleTokensForAllCards()
    {
        await using var fixture = new TemplatesFixture();

        var response = await fixture.SendAsync("GET");

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.StartsWith("application/json", response.ContentType);
        var root = response.Json!.RootElement;
        foreach (var section in new[] { "Templates", "Defaults", "SampleTokens" })
        {
            var cards = root.GetProperty(section);
            foreach (var card in CardNames)
                Assert.True(cards.TryGetProperty(card, out _), $"{section}.{card} missing");
        }

        Assert.Equal(
            "https://shoko.example/webui/collection/series/1",
            root.GetProperty("SampleTokens").GetProperty("EpisodeMatched").GetProperty("embed.url").GetString());
    }

    [Fact]
    public async Task PutTemplates_ValidSet_PersistsAndReturnsSavedTemplates()
    {
        await using var fixture = new TemplatesFixture();
        var edited = NotificationTemplateSet.CreateDefaults();
        edited.EpisodeMatched.Title = "Edited: {series.title}";

        var response = await fixture.SendAsync("PUT", JsonSerializer.SerializeToUtf8Bytes(edited));

        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(
            "Edited: {series.title}",
            response.Json!.RootElement.GetProperty("Templates").GetProperty("EpisodeMatched").GetProperty("Title").GetString());
        Assert.Contains("Edited: {series.title}", File.ReadAllText(fixture.TemplatesFilePath));
    }

    [Theory]
    [InlineData("badColour", "EpisodeMatched.Color")]
    [InlineData("malformed", "Body")]
    [InlineData("missingCard", "Body")]
    [InlineData("nullCard", "MovieMatched")]
    [InlineData("null", "Body")]
    public async Task PutTemplates_InvalidBody_Returns400WithKeyedErrorsAndLeavesFileUntouched(string scenario, string expectedErrorKey)
    {
        await using var fixture = new TemplatesFixture();
        fixture.Provider.GetTemplates();
        var before = File.ReadAllText(fixture.TemplatesFilePath);

        byte[] body;
        if (scenario == "badColour")
        {
            var invalid = NotificationTemplateSet.CreateDefaults();
            invalid.EpisodeMatched.Color = "not-a-colour";
            body = JsonSerializer.SerializeToUtf8Bytes(invalid);
        }
        else if (scenario == "nullCard")
        {
            var json = JsonSerializer.SerializeToNode(NotificationTemplateSet.CreateDefaults())!.AsObject();
            json["MovieMatched"] = null;
            body = Encoding.UTF8.GetBytes(json.ToJsonString());
        }
        else
        {
            body = Encoding.UTF8.GetBytes(scenario switch
            {
                "malformed" => "{ not json",
                "missingCard" => """{ "EpisodeMatched": { "Title": "Only me", "Fields": [] } }""",
                _ => "null",
            });
        }

        var response = await fixture.SendAsync("PUT", body);

        Assert.Equal(StatusCodes.Status400BadRequest, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty(expectedErrorKey).EnumerateArray());
        Assert.Equal(before, File.ReadAllText(fixture.TemplatesFilePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PutTemplates_BodyOver64KiB_Returns413AndLeavesFileUntouched(bool declareContentLength)
    {
        await using var fixture = new TemplatesFixture();
        fixture.Provider.GetTemplates();
        var before = File.ReadAllText(fixture.TemplatesFilePath);
        var oversized = new byte[SettingsPageEndpoints.MaxTemplatesBodyBytes + 1];
        Array.Fill(oversized, (byte)' ');

        var response = await fixture.SendAsync("PUT", oversized, declareContentLength);

        Assert.Equal(StatusCodes.Status413PayloadTooLarge, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty("Body").EnumerateArray());
        Assert.Equal(before, File.ReadAllText(fixture.TemplatesFilePath));
    }

    [Fact]
    public async Task PutTemplates_WhenWriteFails_Returns500()
    {
        await using var fixture = new TemplatesFixture();
        Directory.CreateDirectory(fixture.TemplatesFilePath);

        var response = await fixture.SendAsync("PUT", JsonSerializer.SerializeToUtf8Bytes(NotificationTemplateSet.CreateDefaults()));

        Assert.Equal(StatusCodes.Status500InternalServerError, response.StatusCode);
        Assert.NotEmpty(response.Json!.RootElement.GetProperty("Errors").GetProperty("Templates").EnumerateArray());
    }

    private static readonly string[] CardNames =
    [
        nameof(NotificationTemplateSet.EpisodeMatched),
        nameof(NotificationTemplateSet.MovieMatched),
        nameof(NotificationTemplateSet.EpisodesBatched),
        nameof(NotificationTemplateSet.SeriesAdded),
        nameof(NotificationTemplateSet.ManualInteractionNeeded),
    ];

    private sealed record TemplatesResponse(int StatusCode, string ContentType, JsonDocument? Json);

    private sealed class TemplatesFixture : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly ServiceProvider _services;
        private readonly string _tempDir = Directory.CreateTempSubdirectory("metia-endpoints-").FullName;

        public TemplatesFixture()
        {
            var builder = WebApplication.CreateBuilder();
            _app = builder.Build();
            _app.UseRouting();
            MetiaPlugin.RegisterServices(_app, null!);

            TemplatesFilePath = Path.Combine(_tempDir, "templates.json");
            Provider = new NotificationTemplateProvider(TemplatesFilePath, NullLogger<NotificationTemplateProvider>.Instance);

            var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
            ConfigProxy = (ConfigServiceProxy)(object)configService;
            ConfigProxy.Config = new MetiaConfiguration { ShokoWebUiBaseUrl = "https://shoko.example" };

            _services = new ServiceCollection()
                .AddSingleton(Provider)
                .AddSingleton(new ConfigurationProvider<MetiaConfiguration>(configService))
                .BuildServiceProvider();
        }

        private ConfigServiceProxy ConfigProxy { get; }

        public MetiaConfiguration Config => ConfigProxy.Config;

        public string TemplatesFilePath { get; }

        public NotificationTemplateProvider Provider { get; }

        public RouteEndpoint FindEndpoint(string method, string route = SettingsPageEndpoints.TemplatesRoute) =>
            _app.Services.GetRequiredService<IEnumerable<EndpointDataSource>>()
                .SelectMany(source => source.Endpoints)
                .OfType<RouteEndpoint>()
                .Single(ep => ep.RoutePattern.RawText == route
                    && ep.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.Contains(method));

        public async Task<TemplatesResponse> SendAsync(string method, byte[]? body = null, bool declareContentLength = true, string route = SettingsPageEndpoints.TemplatesRoute)
        {
            var context = new DefaultHttpContext { RequestServices = _services };
            context.Request.Method = method;
            if (body is not null)
            {
                context.Request.Body = new MemoryStream(body);
                if (declareContentLength)
                    context.Request.ContentLength = body.Length;
            }

            await using var responseBody = new MemoryStream();
            context.Response.Body = responseBody;

            await FindEndpoint(method, route).RequestDelegate!(context);

            Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
            Assert.Equal("nosniff", context.Response.Headers.XContentTypeOptions.ToString());
            responseBody.Position = 0;
            return new TemplatesResponse(
                context.Response.StatusCode,
                context.Response.ContentType ?? string.Empty,
                responseBody.Length > 0 ? await JsonDocument.ParseAsync(responseBody) : null);
        }

        public async ValueTask DisposeAsync()
        {
            await _services.DisposeAsync();
            await _app.DisposeAsync();
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private class ConfigServiceProxy : DispatchProxy
    {
        private static readonly ConfigurationInfo DummyInfo =
            (ConfigurationInfo)RuntimeHelpers.GetUninitializedObject(typeof(ConfigurationInfo));

        public MetiaConfiguration Config { get; set; } = new();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                nameof(IConfigurationService.GetConfigurationInfo) => DummyInfo,
                nameof(IConfigurationService.Load) => Config,
                nameof(IConfigurationService.Save) when args is [MetiaConfiguration next] => Save(next),
                _ => null,
            };

        private bool Save(MetiaConfiguration next)
        {
            Config = next;
            return true;
        }
    }
}
