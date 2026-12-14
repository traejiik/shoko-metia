# Notification history storage

Metia uses the SQLite provider supplied by Shoko. The release plugin references Microsoft.Data.Sqlite.Core 10.0.12 at compile time. Only the test project brings its own SQLite runtime. The server stores Metia's database at `<DatabasePath>/8b48c06b-a6cb-40bf-a5d7-05ebb9ec0deb/notifications.db3`, outside the installation directory.

## Existing-library protection

Metia records a UTC boundary when it first opens its history. After Shoko reports startup complete and its library database is available, Metia reads the current videos, release links and recognition status. It never asks Shoko to run a new search.

Shoko's `GetAllVideos()` returns a complete collection. Metia sorts it by local video ID and commits up to 500 observations and the last processed ID together. Interrupted scans resume after that ID on restart. A completed scan skips enumeration on subsequent starts. A rebuild takes a new scan boundary while retaining the original installation time. Live observations take priority over an older snapshot.

- Existing matches and unresolved videos start silently. Repeated observations of those states remain ineligible.
- A video imported after the installation boundary or verified as new by Shoko's hash event can notify. Detection alone does not establish a new video.
- When import time is missing and no earlier state is known, Metia records the first observation silently. It cannot infer an earlier failure it never observed.
- A known unmatched video can transition to matched. The default match policy allows a known resolution at any age. The ten-minute cutoff is available in Legacy mode.
- If the history database is unavailable, Metia protects against bulk notifications by withholding match and failed-match cards. Check Shoko logs for `Metia history unavailable` and restore access before restarting.

## Single notification delivery

For unbatched events with a stable identity and Discord destination, Metia reserves the event before formatting it. Concurrent copies share that attempt. Pending ownership lives in a connection-local SQLite temporary table in memory so local video IDs can be promoted to hash identities in the same transaction. A restart clears pending work. Metia does not replay interrupted requests.

A successful HTTP response confirms delivery. File cooldowns begin at confirmation. Queue rejection, cancellation, formatting errors and exhausted delivery attempts release ownership. A receipt storage error after Discord accepts a post is logged separately and guarded in memory. An ambiguous timeout or process crash can still produce a duplicate if Discord accepted the original post.

- Network failures and server errors allow two retries after 5 and 30 seconds. Rate limits use Discord's retry delay capped at 60 seconds. A shared limit allows at most four requests including the original and any attachment-free fallback.
- Payload rejection can trigger one JSON fallback. Unauthorized, forbidden and missing webhooks stop immediately. The settings test action keeps its own timeout and skips transient retries.
- The worker can park up to eight delayed requests before applying backpressure. Obsolete generations, already confirmed aliases and changed webhook URLs stop retries.
- Each accepted summary confirms its current members. If a member becomes obsolete before a retry, Metia rebuilds the summary within the original request budget.

## Consistency

- A single writer serializes transactions. A page either commits in full or rolls back. Keep pages bounded so interactive events can run between them.
- Observations record the current state, fingerprint, generation and eligibility. Only a separate confirmation writes a delivery receipt. Pending work stays in memory.
- A receipt belongs to a subject, generation, webhook ID, optional thread and event kind. The store needs no webhook URL, payload or file path.
- File detection and hashing share a physical lifetime with distinct receipt kinds. Removal ends that lifetime. Receipt lookups enforce expiry even before hourly cleanup.
- If opening or validating the database fails, the store warns and refuses history operations. Retain the affected file for recovery. A missing baseline epoch requires initialization before enabling lifecycle-based notifications.

## Validation on 2026-12-14

Shoko Server 6.0.1 in the local shokotest container loaded the plugin, created the database and reopened it after restart. A read-only copy passed SQLite integrity checks. No library scan or Discord delivery was performed.

The release-mode synthetic test wrote 40,000 matched observations with local aliases in 80 transactions of 500 records. One local run measured 1,671 ms and 10,711,040 bytes (10.2 MiB) including creation and close. The test reopened the database and counted the records. This measures local storage cost only. Shoko enumeration, live event throughput and delivery receipts are outside this measurement.

To repeat the measurement, run the following from the repository root.

```sh
dotnet test tests/Metia.Tests -c Release --filter SyntheticLibrary_PersistsFortyThousandObservations --logger "console;verbosity=detailed"
```

## Baseline verification on 2026-12-14

On Shoko Server 6.0.1, the initial scan recorded three unmatched videos with eligibility disabled. The same epoch and three rows survived a restart with no second scan logged. SQLite integrity checks passed and there were no receipts. This baseline check ran before receipt-based delivery tracking was enabled.

The synthetic baseline test seeded 40,000 videos in 2,395 ms in one local release run. Replaying all 40,000 unchanged states produced zero eligible transitions. This uses synthetic Shoko objects and local SQLite, so it excludes server-side library lookup costs. A separate event subscriber test used a recording HTTP handler to verify silence for existing videos and one post for a new import. No live Discord webhook was used.


## Single notification validation on 2026-12-14

A recording HTTP handler replayed four failed matches at 30-minute intervals. With batching off and history enabled, one post succeeded. When the initial event instead exhausted all three server-error attempts, the next event succeeded and the remaining two were suppressed. Tests also covered concurrent duplicates, queue overflow, stale ownership, restart, shutdown, mapping changes, webhook rotation and JSON fallback.

Shoko Server 6.0.1 loaded the plugin and completed startup and baseline initialization. The database passed its integrity check with no persistent pending table. HTTP failure and delivery tests used controlled responses. No live Discord webhook was used.

## Notification Behaviour

Upgrades use the default match policy, **New imports and resolved matches**. A confirmed match can resolve a known failed mapping at any age. The startup baseline keeps unchanged existing matches silent. To retain an import-age check, choose **Legacy age filter** under Notification Behaviour. Its default window is 10 minutes. A missing timestamp passes the age check, subject to baseline protection.

Batch summaries carry a delivery reservation for each member. Only members of an accepted post receive delivery receipts. When a pending failure becomes obsolete because the file was matched or removed, Metia omits it from the next attempt and rebuilds the summary from the remaining members.

File notification cooldowns start when Discord accepts a post. Unresolved reminders default to **Never** and only run on a subsequent qualifying failed search. History is kept across restarts by default. Switch it off and restart Shoko to use a fresh, session-only database. Turning persistence back on and restarting rebuilds the baseline before persistent history is used again.

The three history actions require an administrator and explicit confirmation. Clearing delivery history retains observations and queues no replay. Rebuilding the library baseline scans silently and retains receipts that still apply. Resetting history clears observations and delivery receipts and establishes a protected baseline.

## Batch, lifecycle, and settings review

The automated suite exercised partial batch failure, a resolution during a batch retry, and successful matches after 15 minutes, two hours, and one day. The local Shokotest 6.0.1 review build established a baseline of three subjects. Its settings page served the Notification Behaviour controls. A temporary administrator session verified a valid settings save, an invalid value returning HTTP 400, an unconfirmed history action returning HTTP 400, and an unauthenticated history request returning HTTP 401. Shokotest's webhook was disabled for the review.
