using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Namotion.Reflection;
using NJsonSchema;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.Config.Enums;
using Shoko.Abstractions.Config.Services;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.UI.Attributes;
using Shoko.Abstractions.UI.Enums;
using Metia.Configuration;
using Metia.Discord;
using Metia.Templates;

namespace Metia.Tests.Configuration;

public class MetiaConfigurationTests : IDisposable
{
    private const string ValidWebhookUrl = "https://discord.com/api/webhooks/123456789012345678/secret-token-value";
    private readonly List<string> _tempDirs = [];

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void NewInstance_HasNoiseFreeDefaults()
    {
        var config = new MetiaConfiguration();

        Assert.Null(config.DiscordWebhookUrl);
        Assert.Null(config.ShokoWebUiBaseUrl);
        Assert.Null(config.InstanceName);
        Assert.NotNull(config.EnabledEvents);
        Assert.True(config.EnabledEvents.ReleaseSaved);
        Assert.True(config.EnabledEvents.MappingFailed);
        Assert.False(config.EnabledEvents.VideoFileDetected);
        Assert.False(config.EnabledEvents.VideoFileHashed);
        Assert.False(config.EnabledEvents.VideoFileRelocated);
        Assert.False(config.EnabledEvents.VideoFileDeleted);
        Assert.False(config.EnabledEvents.SeriesAdded);
        Assert.NotNull(config.Batching);
        Assert.False(config.Batching.Enabled);
        Assert.Equal(30, config.Batching.WindowSeconds);
        Assert.Equal(120, config.Batching.MaxWaitSeconds);
        Assert.Equal(2, config.Batching.MinimumBatchSize);
    }

    [Theory]
    [InlineData(5, 5, 2)]
    [InlineData(15, 60, 2)]
    [InlineData(300, 600, 50)]
    public void Validate_BatchingWithinBounds_ReturnsNoErrors(int windowSeconds, int maxWaitSeconds, int minimumBatchSize)
    {
        var config = new MetiaConfiguration
        {
            Batching = new MetiaConfiguration.BatchingConfiguration
            {
                Enabled = true,
                WindowSeconds = windowSeconds,
                MaxWaitSeconds = maxWaitSeconds,
                MinimumBatchSize = minimumBatchSize,
            },
        };

        var errors = MetiaConfiguration.Validate(config, null!, null!);

        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(4, 60, 2, "Batching.WindowSeconds")]
    [InlineData(301, 600, 2, "Batching.WindowSeconds")]
    [InlineData(15, 4, 2, "Batching.MaxWaitSeconds")]
    [InlineData(15, 601, 2, "Batching.MaxWaitSeconds")]
    [InlineData(30, 20, 2, "Batching.MaxWaitSeconds")]
    [InlineData(15, 60, 1, "Batching.MinimumBatchSize")]
    [InlineData(15, 60, 51, "Batching.MinimumBatchSize")]
    public void Validate_BatchingOutOfRange_ReturnsExpectedFieldError(
        int windowSeconds,
        int maxWaitSeconds,
        int minimumBatchSize,
        string expectedKey)
    {
        var config = new MetiaConfiguration
        {
            Batching = new MetiaConfiguration.BatchingConfiguration
            {
                Enabled = true,
                WindowSeconds = windowSeconds,
                MaxWaitSeconds = maxWaitSeconds,
                MinimumBatchSize = minimumBatchSize,
            },
        };

        var errors = MetiaConfiguration.Validate(config, null!, null!);

        Assert.True(errors.ContainsKey(expectedKey));
    }

    [Fact]
    public void Deserialize_LegacyV1ConfigurationWithoutBatching_PopulatesDefaultsAndValidates()
    {
        const string legacyJson = """
            {
              "DiscordWebhookUrl": "https://discord.com/api/webhooks/123456789012345678/secret-token-value",
              "ShokoWebUiBaseUrl": "https://shoko.example.com",
              "InstanceName": "My Shoko",
              "EnabledEvents": {
                "ReleaseSaved": true,
                "MappingFailed": true
              }
            }
            """;

        var config = JsonSerializer.Deserialize<MetiaConfiguration>(legacyJson);

        Assert.NotNull(config);
        Assert.NotNull(config.Batching);
        Assert.False(config.Batching.Enabled);
        Assert.Equal(30, config.Batching.WindowSeconds);
        Assert.Equal(120, config.Batching.MaxWaitSeconds);
        Assert.Equal(2, config.Batching.MinimumBatchSize);
        Assert.Empty(MetiaConfiguration.Validate(config, null!, null!));
    }

    [Fact]
    public void Validate_BlankOrValidUrls_ReturnsNoErrors()
    {
        var blank = new MetiaConfiguration();
        var valid = new MetiaConfiguration
        {
            DiscordWebhookUrl = ValidWebhookUrl,
            ShokoWebUiBaseUrl = "https://shoko.example.com/webui",
        };

        Assert.Empty(MetiaConfiguration.Validate(blank, null!, null!));
        Assert.Empty(MetiaConfiguration.Validate(valid, null!, null!));
    }

    [Theory]
    [InlineData("http://discord.com/api/webhooks/123/abc")]
    [InlineData("https://example.com/api/webhooks/123/abc")]
    [InlineData("not-a-url")]
    public void Validate_InvalidWebhookUrl_ReturnsFieldError(string invalidWebhookUrl)
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = invalidWebhookUrl };

        var errors = MetiaConfiguration.Validate(config, null!, null!);

        Assert.True(errors.ContainsKey(nameof(MetiaConfiguration.DiscordWebhookUrl)));
        Assert.False(errors.ContainsKey(nameof(MetiaConfiguration.ShokoWebUiBaseUrl)));
    }

    [Theory]
    [InlineData("shoko.example.com")]
    [InlineData("ftp://shoko.example.com")]
    [InlineData("/webui")]
    public void Validate_InvalidWebUiBaseUrl_ReturnsFieldError(string invalidWebUiUrl)
    {
        var config = new MetiaConfiguration
        {
            DiscordWebhookUrl = ValidWebhookUrl,
            ShokoWebUiBaseUrl = invalidWebUiUrl,
        };

        var errors = MetiaConfiguration.Validate(config, null!, null!);

        Assert.True(errors.ContainsKey(nameof(MetiaConfiguration.ShokoWebUiBaseUrl)));
        Assert.False(errors.ContainsKey(nameof(MetiaConfiguration.DiscordWebhookUrl)));
    }

    [Fact]
    public void Configuration_ImplementsRequiredInterfacesAndUiMetadata()
    {
        var type = typeof(MetiaConfiguration);

        Assert.True(type.IsPublic);
        Assert.True(typeof(IPluginConfiguration).IsAssignableFrom(type));
        // Hidden from the plugin catalog gear; the embedded Settings page edits it instead.
        Assert.False(typeof(IVisibleConfiguration).IsAssignableFrom(type));
        Assert.True(typeof(IConfigurationWithMigrations).IsAssignableFrom(type));

        var display = type.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(display);
        Assert.Equal("Metia", display.Name);

        var section = type.GetCustomAttribute<SectionAttribute>();
        Assert.NotNull(section);
        Assert.Equal(DisplaySectionType.FieldSet, section.SectionType);
        Assert.Equal("Discord Webhook", section.DefaultSectionName);
    }

    [Fact]
    public void DiscordWebhookUrl_IsMaskedAsPasswordAndNotRequired()
    {
        var property = typeof(MetiaConfiguration).GetProperty(nameof(MetiaConfiguration.DiscordWebhookUrl));
        Assert.NotNull(property);

        var dataType = property.GetCustomAttribute<DataTypeAttribute>();
        Assert.NotNull(dataType);
        Assert.Equal(DataType.Password, dataType.DataType);

        Assert.Null(property.GetCustomAttribute<RequiredAttribute>());
    }

    [Fact]
    public void OptionalRichNotificationSettings_HaveDisplayAttributesAndAreNotRequired()
    {
        var webUiProp = typeof(MetiaConfiguration).GetProperty(nameof(MetiaConfiguration.ShokoWebUiBaseUrl));
        Assert.NotNull(webUiProp);
        Assert.NotNull(webUiProp.GetCustomAttribute<DisplayAttribute>());
        Assert.Null(webUiProp.GetCustomAttribute<RequiredAttribute>());

        var instanceProp = typeof(MetiaConfiguration).GetProperty(nameof(MetiaConfiguration.InstanceName));
        Assert.NotNull(instanceProp);
        Assert.NotNull(instanceProp.GetCustomAttribute<DisplayAttribute>());
        Assert.Null(instanceProp.GetCustomAttribute<RequiredAttribute>());

        var mappingFailedProp = typeof(MetiaConfiguration.EnabledEventsConfiguration)
            .GetProperty(nameof(MetiaConfiguration.EnabledEventsConfiguration.MappingFailed));
        Assert.NotNull(mappingFailedProp);
        var mappingDisplay = mappingFailedProp.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(mappingDisplay);
        Assert.Equal("Manual Interaction Needed (Mapping Failed)", mappingDisplay.Name);
    }

    [Fact]
    public void LegacyJsonConfiguration_WithoutNewFields_DeserializesCleanly()
    {
        const string legacyJson = """
            {
              "DiscordWebhookUrl": "https://discord.com/api/webhooks/123456789012345678/secret-token-value",
              "EnabledEvents": {
                "ReleaseSaved": true,
                "MappingFailed": true
              }
            }
            """;

        var config = JsonSerializer.Deserialize<MetiaConfiguration>(legacyJson);

        Assert.NotNull(config);
        Assert.Equal(ValidWebhookUrl, config.DiscordWebhookUrl);
        Assert.Null(config.ShokoWebUiBaseUrl);
        Assert.Null(config.InstanceName);
        Assert.True(config.EnabledEvents.ReleaseSaved);
        Assert.True(config.EnabledEvents.MappingFailed);
        Assert.False(config.EnabledEvents.ReleaseDeleted);
        Assert.False(config.EnabledEvents.SeriesRemoved);
    }

    [Fact]
    public void ApplyMigrations_FlatGearKeys_MovesThemIntoNestedObjects()
    {
        const string flatJson = """
            {
              "DiscordWebhookUrl": "https://discord.com/api/webhooks/123456789012345678/secret-token-value",
              "SenderName": "Shoko",
              "NotifyReleaseSaved": false,
              "NotifyMappingFailed": true,
              "NotifySeriesRemoved": true,
              "BatchingEnabled": true,
              "BatchingWindowSeconds": 45,
              "BatchingMaxWaitSeconds": 200,
              "BatchingMinimumBatchSize": 3
            }
            """;

        var migrated = MetiaConfiguration.ApplyMigrations(flatJson, null!);

        Assert.DoesNotContain("\"Notify", migrated, StringComparison.Ordinal);
        Assert.DoesNotContain("\"BatchingEnabled", migrated, StringComparison.Ordinal);
        var config = JsonSerializer.Deserialize<MetiaConfiguration>(migrated);
        Assert.NotNull(config);
        Assert.Equal(ValidWebhookUrl, config.DiscordWebhookUrl);
        Assert.Equal("Shoko", config.SenderName);
        Assert.False(config.EnabledEvents.ReleaseSaved);
        Assert.True(config.EnabledEvents.MappingFailed);
        Assert.True(config.EnabledEvents.SeriesRemoved);
        Assert.False(config.EnabledEvents.VideoFileDetected);
        Assert.True(config.Batching.Enabled);
        Assert.Equal(45, config.Batching.WindowSeconds);
        Assert.Equal(200, config.Batching.MaxWaitSeconds);
        Assert.Equal(3, config.Batching.MinimumBatchSize);
    }

    [Fact]
    public void ApplyMigrations_FlatKeysBesideNestedObject_FlatValuesWin()
    {
        const string mixedJson = """
            {
              "EnabledEvents": { "ReleaseSaved": true, "SeriesAdded": true },
              "NotifyReleaseSaved": false
            }
            """;

        var config = JsonSerializer.Deserialize<MetiaConfiguration>(MetiaConfiguration.ApplyMigrations(mixedJson, null!));

        Assert.NotNull(config);
        Assert.False(config.EnabledEvents.ReleaseSaved);
        Assert.True(config.EnabledEvents.SeriesAdded);
    }

    [Fact]
    public void ApplyMigrations_NestedConfiguration_ReturnsInputUnchanged()
    {
        var json = JsonSerializer.Serialize(new MetiaConfiguration { SenderName = "Shoko" });

        Assert.Same(json, MetiaConfiguration.ApplyMigrations(json, null!));
    }

    [Fact]
    public void Serialize_WritesNestedEventsAndBatchingWithoutFlatKeys()
    {
        var json = JsonSerializer.Serialize(new MetiaConfiguration());

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.GetProperty("EnabledEvents").ValueKind);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.GetProperty("Batching").ValueKind);
        Assert.DoesNotContain(doc.RootElement.EnumerateObject(), property =>
            property.Name.StartsWith("Notify", StringComparison.Ordinal) || property.Name.StartsWith("BatchingEnabled", StringComparison.Ordinal));
    }

    [Fact]
    public void TestWebhook_HasExpectedCustomActionAndDisplayAttributes()
    {
        var method = typeof(MetiaConfiguration).GetMethod(nameof(MetiaConfiguration.TestWebhook));
        Assert.NotNull(method);

        var display = method.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(display);
        Assert.Equal("Test Webhook", display.Name);
        Assert.False(string.IsNullOrWhiteSpace(display.Description));

        var action = method.GetCustomAttribute<CustomActionAttribute>();
        Assert.NotNull(action);
        Assert.Equal(DisplayColorTheme.Primary, action.Theme);
        Assert.Equal(DisplayButtonPosition.End, action.Position);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TestWebhook_WithMissingUrl_ReturnsWarningWithoutResolvingClient(string? url)
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = url };
        var (context, handler, _, _) = CreateContext(config, resolveClient: () => throw new InvalidOperationException("Should not resolve client."));

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Warning, message.Theme);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("http://127.0.0.1/api/webhooks/123/secret-token")]
    [InlineData("https://example.com/api/webhooks/123/secret-token")]
    public void TestWebhook_WithInvalidUrl_ReturnsWarningWithoutHttpCallOrLeakingUrl(string invalidUrl)
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = invalidUrl };
        var (context, handler, _, _) = CreateContext(config, resolveClient: () => throw new InvalidOperationException("Should not resolve client."));

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Warning, message.Theme);
        Assert.DoesNotContain(invalidUrl, message.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-token", message.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void TestWebhook_WithValidUrlAndSuccessResponse_SendsTestEmbedAndReturnsImportant()
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (context, handler, _, _) = CreateContext(config);

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Important, message.Theme);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(ValidWebhookUrl, request.Uri?.AbsoluteUri);

        using var doc = JsonDocument.Parse(request.Body!);
        var embed = doc.RootElement.GetProperty("embeds")[0];
        Assert.Equal("Frieren: Beyond Journey's End · S1E7 · Like a Fairy Tale", embed.GetProperty("title").GetString());
        Assert.Equal("Episode Matched", embed.GetProperty("description").GetString());
        Assert.Equal(0x57F287, embed.GetProperty("color").GetInt32());
        Assert.Equal("Metia", embed.GetProperty("author").GetProperty("name").GetString());
        Assert.False(embed.TryGetProperty("url", out _));
    }

    [Fact]
    public void TestWebhook_WithCustomTemplateInstanceNameAndWebUiUrl_RendersLivePreview()
    {
        var config = new MetiaConfiguration
        {
            DiscordWebhookUrl = ValidWebhookUrl,
            InstanceName = "Living Room Shoko",
            ShokoWebUiBaseUrl = "https://shoko.example.com",
        };
        var (context, handler, _, templateProvider) = CreateContext(config);

        Directory.CreateDirectory(Path.GetDirectoryName(templateProvider.TemplatesFilePath)!);
        File.WriteAllText(
            templateProvider.TemplatesFilePath,
            """{"EpisodeMatched":{"Title":"Preview: {series.title}","Description":"{embed.status}","Color":"#3498DB","Fields":[{"Name":"Rating","Value":"{series.rating}","Inline":true}]}}""");

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Important, message.Theme);

        var request = Assert.Single(handler.Requests);
        using var doc = JsonDocument.Parse(request.Body!);
        var embed = doc.RootElement.GetProperty("embeds")[0];
        Assert.Equal("Preview: Frieren: Beyond Journey's End", embed.GetProperty("title").GetString());
        Assert.Equal("Episode Matched", embed.GetProperty("description").GetString());
        Assert.Equal(0x3498DB, embed.GetProperty("color").GetInt32());
        Assert.Equal("Living Room Shoko", embed.GetProperty("author").GetProperty("name").GetString());
        Assert.Equal("https://shoko.example.com/webui/collection/series/1", embed.GetProperty("url").GetString());
        var field = Assert.Single(embed.GetProperty("fields").EnumerateArray());
        Assert.Equal("Rating", field.GetProperty("name").GetString());
        Assert.Equal("9.1", field.GetProperty("value").GetString());
    }

    [Fact]
    public void TestWebhook_WhenDiscordRejectsRequest_ReturnsDanger()
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (context, _, _, _) = CreateContext(
            config,
            responder: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
    }

    [Fact]
    public void SendTestWebhook_WhenRequestTimesOut_ReturnsDanger()
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (context, _, _, _) = CreateContext(
            config,
            responder: async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            });

        var result = config.SendTestWebhook(context, TimeSpan.FromMilliseconds(50));

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
        Assert.Contains("Timed out", message.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TestWebhook_WhenUnexpectedExceptionOccurs_LogsErrorAndReturnsDanger()
    {
        var config = new MetiaConfiguration { DiscordWebhookUrl = ValidWebhookUrl };
        var (context, _, logger, _) = CreateContext(
            config,
            resolveClient: () => throw new InvalidOperationException("DI resolution failed"));

        var result = config.TestWebhook(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is null && e.Message.Contains(nameof(InvalidOperationException)));
    }

    [Fact]
    public void TestWebhook_WithNullContext_ThrowsArgumentNullException()
    {
        var config = new MetiaConfiguration();

        Assert.Throws<ArgumentNullException>(() => config.TestWebhook(null!));
    }

    [Fact]
    public void ResetTemplates_HasExpectedCustomActionAndDisplayAttributes()
    {
        var method = typeof(MetiaConfiguration).GetMethod(nameof(MetiaConfiguration.ResetTemplates));
        Assert.NotNull(method);

        var display = method.GetCustomAttribute<DisplayAttribute>();
        Assert.NotNull(display);
        Assert.Equal("Reset Templates to Defaults", display.Name);
        Assert.False(string.IsNullOrWhiteSpace(display.Description));

        var action = method.GetCustomAttribute<CustomActionAttribute>();
        Assert.NotNull(action);
        Assert.Equal(DisplayColorTheme.Warning, action.Theme);
        Assert.Equal(DisplayButtonPosition.End, action.Position);
    }

    [Fact]
    public void ResetTemplates_RestoresDefaultTemplatesFileAndReturnsImportant()
    {
        var config = new MetiaConfiguration();
        var (context, _, _, templateProvider) = CreateContext(config);

        Directory.CreateDirectory(Path.GetDirectoryName(templateProvider.TemplatesFilePath)!);
        File.WriteAllText(
            templateProvider.TemplatesFilePath,
            """{"EpisodeMatched":{"Title":"Custom Title","Color":"#000000"}}""");

        Assert.Equal("Custom Title", templateProvider.GetTemplates().EpisodeMatched.Title);

        var result = config.ResetTemplates(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Important, message.Theme);

        var defaults = NotificationTemplateSet.CreateDefaults();
        var reloaded = templateProvider.GetTemplates();
        Assert.Equal(defaults.EpisodeMatched.Title, reloaded.EpisodeMatched.Title);
        Assert.Equal(defaults.EpisodeMatched.Color, reloaded.EpisodeMatched.Color);
    }

    [Fact]
    public void ResetTemplates_WithNullContext_ThrowsArgumentNullException()
    {
        var config = new MetiaConfiguration();

        Assert.Throws<ArgumentNullException>(() => config.ResetTemplates(null!));
    }

    [Fact]
    public void ResetTemplates_WhenResolutionThrows_LogsErrorAndReturnsDanger()
    {
        var config = new MetiaConfiguration();
        var (context, _, logger, _) = CreateContext(
            config,
            resolveService: _ => throw new InvalidOperationException("DI resolution failed"));

        var result = config.ResetTemplates(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error && e.Exception is null && e.Message.Contains(nameof(InvalidOperationException)));
    }

    [Fact]
    public void ResetTemplates_WhenWriteFails_ReturnsDanger()
    {
        var config = new MetiaConfiguration();
        var (context, _, _, templateProvider) = CreateContext(config);

        // Creating a directory at TemplatesFilePath causes File.Move(..., overwrite: true) to fail with IOException/UnauthorizedAccessException.
        Directory.CreateDirectory(templateProvider.TemplatesFilePath);

        var result = config.ResetTemplates(context);

        var message = Assert.Single(result.Messages);
        Assert.Equal(DisplayColorTheme.Danger, message.Theme);
    }

    private (
        ConfigurationActionContext<MetiaConfiguration> Context,
        StubHttpMessageHandler Handler,
        CapturingLogger Logger,
        NotificationTemplateProvider TemplateProvider) CreateContext(
        MetiaConfiguration config,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? responder = null,
        Func<DiscordWebhookClient>? resolveClient = null,
        Func<Type, object>? resolveService = null)
    {
        var handler = new StubHttpMessageHandler(responder ?? ((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent))));
        var logger = new CapturingLogger();

        var tempDir = Path.Combine(Path.GetTempPath(), $"metia-tests-{Guid.NewGuid():N}");
        _tempDirs.Add(tempDir);
        var templatesPath = Path.Combine(tempDir, "templates.json");
        var templateProvider = new NotificationTemplateProvider(templatesPath, new CapturingLogger<NotificationTemplateProvider>());

        var configService = DispatchProxy.Create<IConfigurationService, ConfigServiceProxy>();
        ((ConfigServiceProxy)(object)configService).GetConfig = () => config;
        var provider = new ConfigurationProvider<MetiaConfiguration>(configService);
        var client = new DiscordWebhookClient(new HttpClient(handler), provider, new CapturingLogger<DiscordWebhookClient>());

        var pluginManager = DispatchProxy.Create<IPluginManager, PluginManagerProxy>();
        ((PluginManagerProxy)(object)pluginManager).Resolver = resolveService ?? (serviceType =>
        {
            if (serviceType == typeof(DiscordWebhookClient))
                return resolveClient is not null ? resolveClient() : client;
            if (serviceType == typeof(NotificationTemplateProvider))
                return templateProvider;
            throw new InvalidOperationException($"Unexpected service type: {serviceType}");
        });

        var context = new ConfigurationActionContext<MetiaConfiguration>
        {
            Logger = logger,
            Configuration = config,
            Info = (ConfigurationInfo)RuntimeHelpers.GetUninitializedObject(typeof(ConfigurationInfo)),
            ConfigurationService = configService,
            PluginManager = pluginManager,
            Path = string.Empty,
            ReactiveEventType = ReactiveEventType.Clicked,
            Schema = new JsonSchema(),
            Type = typeof(MetiaConfiguration).ToContextualType(),
        };

        return (context, handler, logger, templateProvider);
    }

    private sealed record RecordedRequest(HttpMethod Method, Uri? Uri, string? Body);

    private sealed class StubHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        public List<RecordedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var content = request.Content;
            if (content is MultipartContent multipart)
            {
                var icon = Assert.Single(multipart, part => part.Headers.ContentDisposition?.FileName?.Trim('"') == "metia-symbol.png");
                Assert.Equal("image/png", icon.Headers.ContentType?.MediaType);
                using var expectedIcon = typeof(MetiaPlugin).Assembly.GetManifestResourceStream("Metia.assets.metia-symbol-small.png")!;
                using var expectedBytes = new MemoryStream();
                await expectedIcon.CopyToAsync(expectedBytes, cancellationToken);
                Assert.Equal(expectedBytes.ToArray(), await icon.ReadAsByteArrayAsync(cancellationToken));
                content = Assert.Single(multipart, part => part.Headers.ContentDisposition?.Name?.Trim('"') == "payload_json");
            }
            var body = content is not null
                ? await content.ReadAsStringAsync(cancellationToken)
                : null;
            Requests.Add(new RecordedRequest(request.Method, request.RequestUri, body));
            return await responder(request, cancellationToken);
        }
    }

    private class PluginManagerProxy : DispatchProxy
    {
        public Func<Type, object>? Resolver { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IPluginManager.GetRequiredService))
            {
                var serviceType = targetMethod.IsGenericMethod
                    ? targetMethod.GetGenericArguments()[0]
                    : args?.FirstOrDefault() as Type;
                if (serviceType is not null && Resolver is not null)
                    return Resolver(serviceType);
            }

            return null;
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

    private class CapturingLogger : ILogger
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

    private sealed class CapturingLogger<T> : CapturingLogger, ILogger<T>;
}
