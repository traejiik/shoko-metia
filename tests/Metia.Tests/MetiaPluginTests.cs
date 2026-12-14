using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.Plugin.Enums;
using Shoko.Abstractions.Web.Services;
using Metia.Configuration;
using Metia.Discord;
using Metia.Services;
using Metia.Templates;

namespace Metia.Tests;

public class MetiaPluginTests
{
    [Fact]
    public void WebhookPipeline_OmitsFrameworkRequestLoggers()
    {
        var services = new ServiceCollection();
        MetiaPlugin.RegisterServices(services, null!);
        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IHttpMessageHandlerFactory>();
        var handler = factory.CreateHandler(nameof(DiscordWebhookClient));
        while (handler is DelegatingHandler layer)
        {
            Assert.DoesNotContain("Logging", layer.GetType().Name);
            handler = layer.InnerHandler!;
        }
        Assert.IsType<SocketsHttpHandler>(handler);
    }

    [Fact]
    public void ActivatorCreateInstance_CreatesPluginWithValidIdentity()
    {
        var instance = Activator.CreateInstance(typeof(MetiaPlugin));

        var plugin = Assert.IsAssignableFrom<IPlugin>(instance);
        Assert.Equal(new Guid("8b48c06b-a6cb-40bf-a5d7-05ebb9ec0deb"), plugin.ID);
        Assert.Equal("Metia", plugin.Name);
        Assert.False(string.IsNullOrWhiteSpace(plugin.Description));
    }

    [Fact]
    public void Plugin_HasNoMainConfiguration_SoTheCatalogShowsNoGear()
    {
        Assert.DoesNotContain(typeof(MetiaPlugin).GetInterfaces(), type =>
            type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IPlugin<>));
    }

    [Fact]
    public void Plugin_ImplementsServiceRegistration()
    {
        Assert.True(typeof(IPluginServiceRegistration).IsAssignableFrom(typeof(MetiaPlugin)));
    }

    [Fact]
    public void Plugin_ImplementsApplicationRegistration()
    {
        Assert.True(typeof(IPluginApplicationRegistration).IsAssignableFrom(typeof(MetiaPlugin)));
    }

    [Fact]
    public void GetPages_ReturnsOneEmbeddableAdminSettingsPage()
    {
        IPlugin plugin = new MetiaPlugin();

        var page = Assert.Single(plugin.GetPages());

        Assert.Equal("Settings", page.Name);
        Assert.Equal("/api/v3/Plugin/Metia/Settings", page.Url);
        Assert.True(page.CanEmbed);
        Assert.Equal(PluginPageVisibility.Admin, page.Visibility);
    }

    [Fact]
    public void Plugin_EmbedsThumbnailAndIconResource()
    {
        IPlugin plugin = new MetiaPlugin();

        Assert.Equal("Metia.assets.catalog.png", plugin.EmbeddedThumbnailResourceName);
        Assert.Equal("Metia.assets.logo.png", plugin.EmbeddedIconResourceName);

        using var stream = typeof(MetiaPlugin).Assembly
            .GetManifestResourceStream(plugin.EmbeddedThumbnailResourceName!);
        Assert.NotNull(stream);
        Assert.True(stream.Length > 0);
    }

    [Fact]
    public void RegisterServices_RegistersEventSubscriberServiceAsHostedService()
    {
        var services = new ServiceCollection();

        MetiaPlugin.RegisterServices(services, null!);

        Assert.Contains(services, descriptor =>
            descriptor.ServiceType == typeof(IHostedService) &&
            descriptor.ImplementationType == typeof(EventSubscriberService));
    }

    [Fact]
    public void RegisterServices_RegistersDiscordWebhookClient()
    {
        var services = new ServiceCollection();

        MetiaPlugin.RegisterServices(services, null!);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(DiscordWebhookClient));
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IHttpClientFactory));
    }

    [Fact]
    public void RegisterServices_RegistersTemplateProviderAndTokenMapBuilderAsSingletons()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(DispatchProxy.Create<IApplicationPaths, StubProxy>());
        services.AddSingleton(DispatchProxy.Create<IMetadataService, StubProxy>());
        services.AddSingleton(DispatchProxy.Create<IWebUIService, StubProxy>());

        MetiaPlugin.RegisterServices(services, null!);

        Assert.Contains(services, d =>
            d.ServiceType == typeof(NotificationTemplateProvider) &&
            d.Lifetime == ServiceLifetime.Singleton);
        Assert.Contains(services, d =>
            d.ServiceType == typeof(TokenMapBuilder) &&
            d.Lifetime == ServiceLifetime.Singleton);

        using var provider = services.BuildServiceProvider();
        var templateProvider1 = provider.GetRequiredService<NotificationTemplateProvider>();
        var templateProvider2 = provider.GetRequiredService<NotificationTemplateProvider>();
        var tokenMapBuilder1 = provider.GetRequiredService<TokenMapBuilder>();
        var tokenMapBuilder2 = provider.GetRequiredService<TokenMapBuilder>();

        Assert.Same(templateProvider1, templateProvider2);
        Assert.Same(tokenMapBuilder1, tokenMapBuilder2);
    }

    [Fact]
    public void RegisterServices_RegistersSystemTimeProvider()
    {
        var services = new ServiceCollection();

        MetiaPlugin.RegisterServices(services, null!);

        using var provider = services.BuildServiceProvider();
        Assert.Same(TimeProvider.System, provider.GetRequiredService<TimeProvider>());
    }

    private class StubProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.ReturnType == typeof(string) ? Path.GetTempPath() : null;
    }
}
