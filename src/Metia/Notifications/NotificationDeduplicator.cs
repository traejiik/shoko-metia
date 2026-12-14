using Microsoft.Extensions.Logging;
using Metia.History;

namespace Metia.Notifications;

internal sealed record Reservation(Guid Owner, DeliveryKey Key, TimeSpan? Cooldown);

internal sealed class NotificationDeduplicator(NotificationHistoryStore history, TimeProvider clock, ILogger logger)
{
    private readonly object _gate = new();
    private readonly Dictionary<DeliveryKey, DateTimeOffset> _unrecorded = [];

    internal Reservation? TryReserve(DeliveryKey key, TimeSpan? cooldown = null)
    {
        lock (_gate)
        {
            if (_unrecorded.GetValueOrDefault(key) > clock.GetUtcNow())
                return null;
            _unrecorded.Remove(key);
            var owner = new Reservation(Guid.NewGuid(), key, cooldown);
            return history.Run(s =>
            {
                if (history.LastDelivered(s, key).HasValue)
                    return null;
                var inserted = s.Execute("""
                    INSERT OR IGNORE INTO pending(owner,subject,generation,destination,thread,kind)
                    SELECT @p0,subject,generation,@p3,@p4,@p5 FROM observations
                    WHERE subject=@p1 AND generation=@p2
                    """, owner.Owner.ToString(), key.Subject, key.Generation, key.Destination.ToString(),
                    key.Thread.ToString(), key.Kind);
                return inserted == 1 ? owner : null;
            }, write: false);
        }
    }

    internal bool IsCurrent(Reservation owner) => history.Run(s => s.Scalar("""
        SELECT 1 FROM pending p JOIN observations o ON o.subject=p.subject AND o.generation=p.generation
        WHERE owner=@p0 AND NOT EXISTS (
            SELECT 1 FROM receipts r WHERE r.subject=p.subject AND r.generation=p.generation
            AND r.destination=p.destination AND r.thread=p.thread AND r.kind=p.kind
            AND (r.expires IS NULL OR r.expires>@p1))
        """, owner.Owner.ToString(), clock.GetUtcNow().ToUnixTimeMilliseconds()) is not null, write: false);

    internal void Complete(Reservation owner, bool delivered)
    {
        lock (_gate)
        {
            var sentAt = clock.GetUtcNow();
            var expires = owner.Cooldown is { } ttl ? sentAt + ttl : (DateTimeOffset?)null;
            try
            {
                history.Run(s =>
                {
                    var subject = s.Scalar("DELETE FROM pending WHERE owner=@p0 RETURNING subject", owner.Owner.ToString()) as string;
                    if (subject is null || !delivered)
                        return 0;
                    return NotificationHistoryStore.Confirm(s, owner.Key with { Subject = subject }, sentAt, expires);
                }, write: delivered);
            }
            catch (InvalidOperationException) when (!history.IsAvailable)
            {
                if (!delivered)
                    return;
                _unrecorded[owner.Key] = expires ?? DateTimeOffset.MaxValue;
                logger.LogError("Metia webhook accepted but receipt storage failed owner={Owner}. Success retained in memory.", owner.Owner);
            }
        }
    }
}
