using Microsoft.Extensions.Logging;
using Metia.History;

namespace Metia.Notifications;

internal sealed record Reservation(Guid Owner, DeliveryKey Key, TimeSpan? Cooldown, bool AllowRepeat = false);

internal sealed class NotificationDeduplicator(NotificationHistoryStore history, TimeProvider clock, ILogger logger)
{
    private readonly object _gate = new();
    private readonly Dictionary<DeliveryKey, DateTimeOffset> _unrecorded = [];

    internal Reservation? TryReserve(DeliveryKey key, TimeSpan? cooldown = null, bool allowRepeat = false)
    {
        lock (_gate)
        {
            if (!allowRepeat && _unrecorded.GetValueOrDefault(key) > clock.GetUtcNow())
                return null;
            _unrecorded.Remove(key);
            var owner = new Reservation(Guid.NewGuid(), key, cooldown, allowRepeat);
            return history.Run(s =>
            {
                if (!allowRepeat && history.LastDelivered(s, key, includeExpired: true) is { } sent &&
                    (cooldown is null || sent + cooldown > clock.GetUtcNow()))
                    return null;
                var inserted = s.Execute("""
                    INSERT OR IGNORE INTO pending(owner,subject,generation,destination,thread,kind,allow_repeat)
                    SELECT @p0,subject,generation,@p3,@p4,@p5,@p6 FROM observations
                    WHERE subject=@p1 AND generation=@p2
                    """, owner.Owner.ToString(), key.Subject, key.Generation, key.Destination.ToString(),
                    key.Thread.ToString(), key.Kind, allowRepeat);
                return inserted == 1 ? owner : null;
            }, write: false);
        }
    }

    internal bool IsCurrent(Reservation owner) => history.Run(s => s.Scalar("""
        SELECT 1 FROM pending p JOIN observations o ON o.subject=p.subject AND o.generation=p.generation
        WHERE owner=@p0 AND (p.allow_repeat=1 OR NOT EXISTS (
            SELECT 1 FROM receipts r WHERE r.subject=p.subject AND r.generation=p.generation
            AND r.destination=p.destination AND r.thread=p.thread AND r.kind=p.kind
            AND (@p1 IS NULL OR r.sent>@p1)))
        """, owner.Owner.ToString(),
        owner.Cooldown is { } ttl ? (clock.GetUtcNow() - ttl).ToUnixTimeMilliseconds() : null) is not null, write: false);

    internal void Complete(Reservation owner, bool delivered)
    {
        lock (_gate)
        {
            var sentAt = clock.GetUtcNow();
            var suppressUntil = owner.Cooldown is { } ttl ? sentAt + ttl : (DateTimeOffset?)null;
            // Keep the last success for an unresolved period so reminder settings
            // can be changed without forgetting when Discord was last notified.
            var expires = owner.Key.Kind == "MappingFailed" ? null : suppressUntil;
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
                _unrecorded[owner.Key] = suppressUntil ?? DateTimeOffset.MaxValue;
                logger.LogError("Metia webhook accepted but receipt storage failed owner={Owner}. Success retained in memory.", owner.Owner);
            }
        }
    }
}
