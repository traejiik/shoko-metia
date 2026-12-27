using System.Net;
using Metia.Discord;
using Shoko.Abstractions.Core;
using Shoko.Abstractions.Core.Events;
using Shoko.Abstractions.Core.Services;
using Shoko.Abstractions.Plugin;
using Shoko.Abstractions.Plugin.Events;
using Shoko.Abstractions.Plugin.Models;

namespace Metia.Tests.Services;

public partial class EventSubscriberServiceTests
{
    [Fact]
    public async Task ServerRestartRequired_PostsOnEntryAndRearmsWhenReasonsClear()
    {
        var config = AllEventsEnabledConfig();
        var (proxy, systemService) = CreateEventProxy<ISystemService>();
        var (_, _, _, http, _, _, service) = CreateHarness(() => config, systemService: systemService);
        using var lifetime = service;
        await service.StartAsync(default);

        var reason = new RestartReason
        {
            Source = RestartReasonSource.PluginState,
            PluginID = Guid.Empty,
            Key = "plugins",
            Description = "A plugin change requires a restart.",
            RaisedAt = DateTime.UtcNow,
        };
        void Publish(params RestartReason[] reasons) =>
            proxy.Raise(nameof(ISystemService.RestartReasonsChanged), new RestartReasonsChangedEventArgs { Reasons = reasons });

        Publish(reason); // disabled
        config.EnabledEvents.ServerRestartRequired = true;
        Publish(reason); // already required
        Publish();
        Publish(reason);
        Publish(reason);
        Publish();
        Publish(reason);
        await service.StopAsync(default);

        Assert.Equal(["Server Restart Required", "Server Restart Required"], http.Deliveries.Select(post => post.Title));
        Assert.False(proxy.HasSubscribers(nameof(ISystemService.RestartReasonsChanged)));
    }

    [Fact]
    public async Task PluginInstalledOrUpdated_UsesPriorVersionAndWaitsForSuccessfulPlan()
    {
        var config = AllEventsEnabledConfig();
        config.EnabledEvents.PluginInstalledOrUpdated = true;
        config.EnabledEvents.ServerRestartRequired = true;
        var (packages, packageManager) = CreateEventProxy<IPluginPackageManager>();
        var (plugins, pluginManager) = CreateEventProxy<IPluginManager>();
        var (system, systemService) = CreateEventProxy<ISystemService>();
        IReadOnlyList<LocalPluginInfo> previous = [];
        plugins.InvokeMethod = _ => previous;
        var pending = new TaskCompletionSource<IReadOnlyList<LocalPluginInfo>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<IReadOnlyList<LocalPluginInfo>?> result = pending.Task;
        packages.InvokeMethod = _ => result;
        var retryWaiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowRetry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (_, _, _, http, logger, _, service) = CreateHarness(() => config,
            delay: (_, token) =>
            {
                retryWaiting.TrySetResult();
                return allowRetry.Task.WaitAsync(token);
            }, packageManager: packageManager, pluginManager: pluginManager, systemService: systemService);
        using var lifetime = service;
        await service.StartAsync(default);

        var packageId = Guid.NewGuid();
        var old = RegisteredPlugin(packageId, new Version(1, 0));
        var target = RegisteredPlugin(packageId, new Version(1, 1));
        void Begin() => packages.Raise(nameof(IPluginPackageManager.PackageInstallationStarted),
            new PackageInstallationStartedEventArgs
            {
                QueueEntryID = Guid.NewGuid(),
                StartedAt = DateTime.UtcNow,
                Actor = null,
                Package = new PackageInfo
                {
                    Repository = null,
                    Manifest = new PackageManifestInfo
                    {
                        PackageID = packageId, Name = target.Name, Overview = "", Authors = "",
                        RepositoryUrl = null, HomepageUrl = null, Tags = [], Thumbnail = null, Icon = null, Releases = [],
                    },
                    Release = new PackageReleaseInfo
                    {
                        RepositoryID = null, Version = target.Version.Version, Tag = null, SourceRevision = null,
                        ReleasedAt = DateTime.UtcNow, Channel = ReleaseChannel.Stable, ReleaseNotes = "Release notes", Archives = [],
                    },
                    Archive = new PackageArchiveInfo
                    {
                        RuntimeIdentifier = "any", AbstractionVersion = new Version(6, 0, 1), ArchiveUrl = "", ArchiveChecksum = "",
                    },
                    Plugin = null,
                },
            });

        Begin();
        system.Raise(nameof(ISystemService.RestartReasonsChanged), new RestartReasonsChangedEventArgs
        {
            Reasons = [new RestartReason
            {
                Source = RestartReasonSource.PluginState,
                PluginID = Guid.Empty,
                Key = "plugins",
                Description = "A plugin change requires a restart.",
                RaisedAt = DateTime.UtcNow,
            }],
        });
        Assert.Empty(http.Deliveries);
        http.Responses.Enqueue(HttpStatusCode.ServiceUnavailable);
        pending.SetResult([target]);
        await retryWaiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, http.Attempts);
        Assert.Empty(http.Deliveries);
        allowRetry.SetResult();
        await http.WaitForRequestCountAsync(2);

        previous = [old];
        result = Task.FromException<IReadOnlyList<LocalPluginInfo>?>(new InvalidOperationException("Dependency failed"));
        Begin();
        Assert.Contains(logger.Entries, entry => entry.Message.Contains("skipped an unsuccessful plugin install plan", StringComparison.Ordinal));
        result = Task.FromCanceled<IReadOnlyList<LocalPluginInfo>?>(new CancellationToken(canceled: true));
        Begin();

        result = Task.FromResult<IReadOnlyList<LocalPluginInfo>?>([target]);
        Begin();
        previous = [target];
        Begin(); // the exact version is already present
        await service.StopAsync(default);

        Assert.Equal(["Plugin Installed", "Server Restart Required", "Plugin Updated"], http.Deliveries.Select(post => post.Title));
        Assert.All(http.Deliveries, post => Assert.Contains("metia-symbol.png", post.AttachmentFileNames));
        Assert.False(packages.HasSubscribers(nameof(IPluginPackageManager.PackageInstallationStarted)));
    }

    [Fact]
    public void PluginEmbed_BoundsChangelogAndOmitsMissingNotes()
    {
        var version = new Version(1, 2, 0);
        var full = DiscordEmbedFormatter.FormatPluginInstalled("Example Plugin", version, true, new string('x', 1100), null);
        var embed = Assert.Single(full.Payload.Embeds!);
        Assert.Equal("Plugin Updated", embed.Title);
        Assert.Null(embed.Description);
        Assert.Equal("Example Plugin", Assert.Single(embed.Fields!, field => field.Name == "Plugin").Value);
        Assert.Equal("1.2.0", Assert.Single(embed.Fields!, field => field.Name == "Version").Value);
        var changelog = Assert.Single(embed.Fields!, field => field.Name == "Changelog");
        Assert.Equal(1024, changelog.Value.Length);
        Assert.EndsWith("...", changelog.Value);

        var absent = DiscordEmbedFormatter.FormatPluginInstalled("Example Plugin", version, false, " ", null);
        var installed = Assert.Single(absent.Payload.Embeds!);
        Assert.Equal("Plugin Installed", installed.Title);
        Assert.Null(installed.Description);
        Assert.DoesNotContain(installed.Fields!, field => field.Name == "Changelog");
    }

    private static LocalPluginInfo RegisteredPlugin(Guid packageId, Version version) => new()
    {
        ID = packageId, Name = "Example Plugin", Description = "", Authors = null, RepositoryUrl = null, HomepageUrl = null,
        Tags = [], Thumbnail = null, Icon = null, InstalledAt = DateTime.UtcNow, IsActive = false, CanUninstall = true,
        Plugin = null, PluginType = null, ServiceRegistrationType = null, ApplicationRegistrationType = null,
        ContainingDirectory = null, DLLs = [], Types = [], Dependencies = [],
        Version = new VersionInformation
        {
            Version = version, RuntimeIdentifier = "any", AbstractionVersion = new Version(6, 0, 1),
            SourceRevision = null, ReleaseTag = null, Channel = ReleaseChannel.Stable, ReleasedAt = DateTime.UtcNow,
        },
    };
}
