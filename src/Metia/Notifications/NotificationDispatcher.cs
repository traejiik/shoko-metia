using Metia.Configuration;
using Metia.Discord;
using Metia.History;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;

namespace Metia.Notifications;

internal sealed record DeliveryWork(NotificationEnvelope Envelope, IReadOnlyList<Reservation> Members,
    Func<IReadOnlySet<Guid>, DeliveryWork?>? Rebuild = null,
    IReadOnlyList<NotificationEnvelope>? Following = null)
{
    internal TaskCompletionSource Waiting { get; init; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed class NotificationDispatcher(DiscordWebhookClient client,
    ConfigurationProvider<MetiaConfiguration> configuration, NotificationDeduplicator? owners, ILogger logger, LibraryBaselineService? baseline = null)
{
    internal void Release(Reservation? owner)
    {
        if (owner is not null)
            owners!.Complete(owner, false);
    }

    internal bool IsCurrent(Reservation owner, string? url)
    {
        var key = owner.Key;
        return url is not null && new NotificationIdentity(key.Subject).ForDelivery(url, key.Kind, key.Generation) == key
            && owners!.IsCurrent(owner);
    }

    internal async Task DispatchAsync(DeliveryWork work, CancellationToken token)
    {
        await DispatchOneAsync(work, token).ConfigureAwait(false);
        if (work.Following is not { } following)
            return;

        foreach (var envelope in following)
        {
            if (token.IsCancellationRequested)
                return;
            await DispatchOneAsync(new DeliveryWork(envelope, []) { Waiting = work.Waiting }, token).ConfigureAwait(false);
        }
    }

    private async Task DispatchOneAsync(DeliveryWork work, CancellationToken token)
    {
        if (baseline?.BeginDelivery() == false)
        {
            foreach (var owner in work.Members)
                Release(owner);
            return;
        }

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
                obsolete = baseline?.MaintenanceActive == true || !string.Equals(url, configuration.Load().DiscordWebhookUrl, StringComparison.Ordinal);
                obsolete |= work.Members.Any(owner => !IsCurrent(owner, url));
                return !obsolete;
            }

            var waiting = work.Waiting;
            var budget = new DiscordWebhookClient.AttemptBudget();
            while (!budget.Exhausted)
            {
                if (RemoveObsoleteMembers(work, url) is not { } current)
                {
                    obsolete = true;
                    break;
                }

                work = current;
                delivered = await client.SendConfiguredAsync(config, url, work.Envelope, token,
                    () => waiting.TrySetResult(), Current, budget: budget).ConfigureAwait(false);
                if (delivered || !obsolete || work.Rebuild is null || baseline?.MaintenanceActive == true ||
                    !string.Equals(url, configuration.Load().DiscordWebhookUrl, StringComparison.Ordinal))
                    break;
                // The webhook client checks ownership immediately before each
                // request. Rebuild only when we can drop an invalidated member.
                var next = RemoveObsoleteMembers(work, url);
                if (next is null || next.Members.Count == work.Members.Count)
                    break;
                work = next;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            failure = ex.GetType().Name;
        }
        finally
        {
            try
            {
                foreach (var owner in work.Members)
                    owners!.Complete(owner, delivered);
            }
            finally
            {
                baseline?.EndDelivery();
            }
        }

        if (delivered)
            logger.LogInformation("Metia delivered {Kind} operation={Operation} subject={Subject}",
                trace.Kind, trace.Operation, trace.Subject);
        else if (!obsolete && !token.IsCancellationRequested)
            logger.LogError("Metia delivery failed {Kind} operation={Operation} error={Error}",
                trace.Kind, trace.Operation, failure ?? "webhook rejected or exhausted");
    }

    private DeliveryWork? RemoveObsoleteMembers(DeliveryWork work, string? url)
    {
        if (work.Members.Count == 0)
            return work;
        var active = work.Members.Where(owner => IsCurrent(owner, url)).Select(owner => owner.Owner).ToHashSet();
        if (active.Count == work.Members.Count)
            return work;

        // Format before releasing, so an exception leaves ownership with the
        // caller's finally block.
        var next = work.Rebuild?.Invoke(active);
        foreach (var owner in work.Members)
            if (!active.Contains(owner.Owner) || next is null)
                Release(owner);
        return next;
    }
}
