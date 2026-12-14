using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.Video.Services;
using Shoko.Abstractions.Plugin.Enums;
using Shoko.Abstractions.Plugin.Models;
using Metia.Configuration;
using Metia.Discord;
using Metia.History;
using Microsoft.Extensions.Logging;
using Metia.Services;
using Metia.Templates;
using Metia.Web;

namespace Metia;

/// <summary>
/// Entry point and v6 service registration for the Metia notification plugin.
/// </summary>
/// <remarks>
/// Implements plain <see cref="IPlugin"/> rather than <c>IPlugin&lt;MetiaConfiguration&gt;</c> on purpose: a main
/// configuration puts a settings gear on the plugin catalog card, and Metia's settings live on its embedded page.
/// Shoko still finds <see cref="MetiaConfiguration"/> by scanning this assembly.
/// </remarks>
public class MetiaPlugin : IPlugin, IPluginServiceRegistration, IPluginApplicationRegistration
{
    /// <summary>
    /// Stable plugin identifier used for Shoko configuration and template storage paths.
    /// </summary>
    public static readonly Guid PluginId = new("8b48c06b-a6cb-40bf-a5d7-05ebb9ec0deb");

    /// <inheritdoc />
    public Guid ID => PluginId;

    /// <inheritdoc />
    public string Name => "Metia";

    /// <inheritdoc />
    public string? Description => "Sends real-time Discord Webhook notifications for Shoko Server events.";

    /// <inheritdoc />
    public string? EmbeddedThumbnailResourceName => "Metia.assets.catalog.png";

    /// <inheritdoc />
    public string? EmbeddedIconResourceName => "Metia.assets.logo.png";

    /// <inheritdoc />
    public IReadOnlyList<PluginPage> GetPages() =>
    [
        new PluginPage
        {
            Name = "Settings",
            Url = SettingsPageEndpoints.SettingsRoute,
            CanEmbed = true,
            Visibility = PluginPageVisibility.Admin,
        },
    ];

    /// <inheritdoc />
    public static void RegisterServices(IApplicationBuilder application, IApplicationPaths applicationPaths) =>
        SettingsPageEndpoints.Map(application);

    /// <inheritdoc />
    public static void RegisterServices(IServiceCollection serviceCollection, IApplicationPaths applicationPaths)
    {
        serviceCollection.AddHttpClient<DiscordWebhookClient>()
            // Discord credentials are embedded in the request path.
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            })
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        serviceCollection.TryAddSingleton(TimeProvider.System);
        serviceCollection.AddSingleton<NotificationTemplateProvider>();
        serviceCollection.AddSingleton<TokenMapBuilder>();
        serviceCollection.AddSingleton(provider => NotificationHistoryStore.OpenConfigured(
            Path.Combine(applicationPaths.DatabasePath, PluginId.ToString(), "notifications.db3"),
            provider.GetRequiredService<Shoko.Abstractions.Config.ConfigurationProvider<MetiaConfiguration>>().Load().NotificationBehaviour?.RememberHistory ?? true,
            provider.GetRequiredService<ILogger<NotificationHistoryStore>>(), provider.GetRequiredService<TimeProvider>()));
        serviceCollection.AddSingleton<VideoLifecycleTracker>();
        serviceCollection.AddSingleton(provider => new LibraryBaselineService(
            provider.GetRequiredService<NotificationHistoryStore>(),
            provider.GetRequiredService<IVideoService>().GetAllVideos,
            provider.GetRequiredService<TimeProvider>(),
            provider.GetRequiredService<ILogger<LibraryBaselineService>>()));
        serviceCollection.AddHostedService<HistoryMaintenance>();
        serviceCollection.AddHostedService<LibraryBaselineWorker>();
        serviceCollection.AddHostedService<EventSubscriberService>();
    }
}
