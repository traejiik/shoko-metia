using Metia.Notifications;
using Session = Metia.History.NotificationHistoryStore.Session;

namespace Metia.History;

internal enum Lifecycle { Detected, Hashed, Reimported, ReimportUnmatched, Relocated, Matched, Unmatched, ReleaseDeleted, Removed, SeriesAdded, SeriesRemoved }
internal sealed record VideoState(Lifecycle State, string? Fingerprint = null, bool Eligible = true);
internal sealed record Transition(string Subject, VideoState? Previous, VideoState Current, long Generation);

internal sealed class VideoLifecycleTracker(NotificationHistoryStore history)
{
    internal Transition Observe(NotificationIdentity id, VideoState next, bool finalRemoval = false) =>
        history.Run(session =>
        {
            var result = Observe(session, id, next);
            if (finalRemoval && id.Video is { } video)
                Observe(session, new NotificationIdentity(video, video, id.LocalVideo), new(Lifecycle.Removed));
            return result;
        });

    // The caller supplies a bounded page. Cancellation or enumeration failure rolls back the whole page.
    internal void ObservePage(IEnumerable<(NotificationIdentity Identity, VideoState State)> page) =>
        history.Run(session =>
        {
            foreach (var (id, next) in page)
                Observe(session, id, next);
            return true;
        });

    internal static Transition Observe(Session session, NotificationIdentity id, VideoState next,
        bool protectFirst = false, bool verifiedImport = false, Func<VideoState?, bool>? allows = null)
    {
        var video = ResolveVideo(session, id);
        var subject = id.Subject == id.Video ? video! : id.Subject;
        // A live observation (even an unchanged one) takes precedence over a
        // rebuild snapshot. The marker is removed in the same transaction.
        session.Execute("DELETE FROM metadata WHERE name='refresh:' || @p0", subject);
        var physical = subject.StartsWith("file:", StringComparison.Ordinal);
        if (physical)
        {
            if (id.PreviousFile is { } previous && previous != subject)
                session.Execute("DELETE FROM files WHERE file=@p0", previous);

            if (next.State == Lifecycle.Removed)
                session.Execute("DELETE FROM files WHERE file=@p0", subject);
            else if (video is not null)
                session.Execute("INSERT OR REPLACE INTO files VALUES(@p0,@p1)", subject, video);
        }

        VideoState? prior = null;
        long generation = 0;
        using (var command = session.Command("SELECT state,fingerprint,eligible,generation FROM observations WHERE subject=@p0", subject))
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                if (!Enum.TryParse<Lifecycle>(reader.GetString(0), out var state) || !Enum.IsDefined(state))
                    throw new InvalidDataException();
                prior = new(state, reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetBoolean(2));
                generation = reader.GetInt64(3);
                // Late hash notifications can supersede a silent scan, but cannot
                // restart a lifecycle whose real match/failure was already observed.
                if (verifiedImport && (prior.State is Lifecycle.Reimported or Lifecycle.ReimportUnmatched
                    || prior.Eligible && prior.State != Lifecycle.Removed))
                    return new(subject, prior, prior, generation);

                if (verifiedImport && prior.State == Lifecycle.Removed)
                    next = next with { State = Lifecycle.Reimported };

                // A failed search can occur between reimport and its eventual
                // match. Preserve provenance across further searches and restarts.
                if (next.State == Lifecycle.Unmatched &&
                    prior.State is Lifecycle.Removed or Lifecycle.Reimported or Lifecycle.ReimportUnmatched)
                    next = next with { State = Lifecycle.ReimportUnmatched };

                if (prior.State == Lifecycle.Matched && next.State == Lifecycle.Matched)
                {
                    if (next.Fingerprint is null)
                        return new(subject, prior, prior, generation);
                    if (prior.Fingerprint is null)
                    {
                        session.Execute("UPDATE observations SET fingerprint=@p1 WHERE subject=@p0", subject, next.Fingerprint);
                        return new(subject, prior, prior with { Fingerprint = next.Fingerprint }, generation);
                    }
                }

                // Changing a notification toggle cannot resurrect an already observed transition.
                if (prior.State == next.State && prior.Fingerprint == next.Fingerprint)
                    return new(subject, prior, prior, generation);
            }
        }

        if ((prior is null && protectFirst) || allows?.Invoke(prior) == false)
            next = next with { Eligible = false };

        // File events have independent cooldowns within one physical lifetime.
        var newGeneration = prior is null || !physical || prior.State == Lifecycle.Removed || next.State == Lifecycle.Removed;
        if (newGeneration)
            generation = checked(generation + 1);
        session.Execute("""
            INSERT INTO observations VALUES(@p0,@p1,@p2,@p3,@p4)
            ON CONFLICT(subject) DO UPDATE SET state=excluded.state, fingerprint=excluded.fingerprint,
                generation=excluded.generation, eligible=excluded.eligible
            """, subject, next.State.ToString(), next.Fingerprint, generation, next.Eligible);
        if (prior is not null && newGeneration)
            session.Execute("DELETE FROM receipts WHERE subject=@p0", subject);
        return new(subject, prior, next, generation);
    }

    private static string? ResolveVideo(Session session, NotificationIdentity id)
    {
        if (id.LocalVideo is not { } local || id.Video is not { } video)
            return id.Video;

        var known = session.Scalar("SELECT video FROM aliases WHERE local=@p0", local) as string;
        if (local == video)
            return known ?? local;
        if (known == video)
            return video;

        // Only promote a provisional local key. Reusing the same local ID for
        // different content must never transfer the old content's receipts.
        if (known is null)
        {
            // A local ID may gain a hash while a post is queued or retrying.
            // Transfer its owner only if the hash has no conflicting transition.
            session.Execute("""
                UPDATE OR IGNORE pending SET subject=@p1 WHERE subject=@p0 AND
                    (NOT EXISTS(SELECT 1 FROM observations WHERE subject=@p1)
                    OR EXISTS(SELECT 1 FROM observations a JOIN observations b
                        ON a.state=b.state AND a.fingerprint IS b.fingerprint AND a.generation=b.generation
                        WHERE a.subject=@p0 AND b.subject=@p1))
                """, local, video);
            session.Execute("UPDATE OR IGNORE observations SET subject=@p1 WHERE subject=@p0", local, video);
            // If both identities already existed, transfer only confirmations
            // for the same transition. Never overwrite a more recent success.
            if (session.Scalar("SELECT 1 FROM observations WHERE subject=@p0", local) is not null)
            {
                session.Execute("""
                    INSERT INTO receipts(subject,generation,destination,thread,kind,sent,expires)
                    SELECT target.subject,target.generation,r.destination,r.thread,r.kind,r.sent,r.expires
                    FROM receipts r JOIN observations source ON source.subject=r.subject
                    JOIN observations target ON target.subject=@p1
                    WHERE source.subject=@p0 AND source.state=target.state
                        AND source.fingerprint IS target.fingerprint AND source.generation=target.generation
                    ON CONFLICT DO UPDATE SET sent=excluded.sent, expires=excluded.expires WHERE excluded.sent > receipts.sent
                    """, local, video);
                session.Execute("DELETE FROM observations WHERE subject=@p0", local);
            }
            session.Execute("UPDATE files SET video=@p1 WHERE video=@p0", local, video);
        }
        session.Execute("INSERT OR REPLACE INTO aliases VALUES(@p0,@p1)", local, video);
        return video;
    }
}
