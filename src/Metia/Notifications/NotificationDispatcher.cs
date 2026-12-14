using Metia.Configuration;
using Metia.Discord;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;

namespace Metia.Notifications;

internal sealed record DeliveryWork(NotificationEnvelope Envelope, Reservation? Owner)
{
    internal TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class NotificationDispatcher(DiscordWebhookClient client,
    ConfigurationProvider<MetiaConfiguration> configuration, NotificationDeduplicator? owners, ILogger logger)
{
    internal void Release(Reservation? owner)
    {
        if (owner is not null)
            owners!.Complete(owner, false);
    }

    internal async Task DispatchAsync(DeliveryWork work, CancellationToken token)
    {
        var trace = work.Envelope.Trace;
        var delivered = false;
        var obsolete = false;
        string? failure = null;
        try
        {
            var config = configuration.Load();
            var url = config.DiscordWebhookUrl;
            bool Current()
            {
                // Re-read before a retry so disabling or rotating a webhook stops
                // the old request even while the worker is sleeping.
                obsolete = !string.Equals(url, configuration.Load().DiscordWebhookUrl, StringComparison.Ordinal);
                if (!obsolete && work.Owner is { } owner)
                {
                    var key = owner.Key;
                    obsolete = url is null || new NotificationIdentity(key.Subject).ForDelivery(url, key.Kind, key.Generation) != key
                        || !owners!.IsCurrent(owner);
                }
                return !obsolete;
            }

            delivered = await client.SendConfiguredAsync(config, url, work.Envelope, token,
                () => work.Waiting.TrySetResult(), Current).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            failure = ex.GetType().Name;
        }
        finally
        {
            if (work.Owner is { } owner)
                owners!.Complete(owner, delivered);
        }

        if (delivered)
            logger.LogInformation("Metia delivered {Kind} operation={Operation} subject={Subject}",
                trace.Kind, trace.Operation, trace.Subject);
        else if (!obsolete && !token.IsCancellationRequested)
            logger.LogError("Metia delivery failed {Kind} operation={Operation} error={Error}",
                trace.Kind, trace.Operation, failure ?? "webhook rejected or exhausted");
    }
}
