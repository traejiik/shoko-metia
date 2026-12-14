# Notification reliability release validation

**Decision for the 1.1.1 candidate on 14 December 2026 — Hold publication.**

The candidate was tested on local Shokotest with Shoko Server 6.0.1 and SQLite history schema 2. This was an integration and release decision for the reliability branch. The candidate stays installed on Shokotest. Rollback verification was waived.

## Automated checks

| Check | Result |
| --- | --- |
| Release build | Passed with warnings treated as errors |
| .NET tests | 372 passed |
| Settings tests | 66 passed |
| Code graph | Refreshed |
| Repeated failure incident | One accepted post across four repeated events. If the first event exhausts retries, the next event can still deliver. |
| Batch ownership and retries | Confirmed members of accepted summary posts only. Controlled responses reproduced partial failure, member invalidation, and a shared four-request limit even when rebuilding a summary. |
| Late matches | A known failed mapping resolved after 15 minutes, two hours, and one day in the simulated event tests. |
| Sender identity and fallback | Controlled requests inspect the sender fields in multipart artwork and JSON fallback. Shoko event and HTTP fixtures cover actual formatting and retry logic with synthetic inputs. |

The final review reproduced three regressions before fixing them. A forced search that finds no new candidate now preserves a still-linked video’s match. A failed search after a reimport retains the reimport’s origin so the later match respects the reimport switch. Removing stale members from a batch preserves its existing HTTP request budget.

## Shokotest

The test plugin, Metia configuration, SQLite library and queue, and Metia history were backed up before live validation. The SQLite backup copies passed integrity checks. Existing-library protection started with three unmatched subjects. No real library or production webhook was used.

- The embedded settings page served **Manage Notification History**. Admin configuration saves worked with batching on and off and preserved Notification Behaviour. Invalid settings and unconfirmed maintenance returned HTTP 400. An unauthenticated maintenance request returned HTTP 401.
- The disposable Discord webhook accepted all four test cards from Shoko’s **Test Webhook** action using defaults, sender name only, avatar only, and both overrides. The test action used unsaved settings.

- A generated video went through Shoko’s regular import path. Three recorded provider attempts led to one accepted unbatched failed-match alert. An unchanged scan preserved the content generation. The unresolved state and delivery receipt both survived a restart. Startup and API readiness after the restart took 9.9 seconds in this run.
- After Shoko removed the test location, the same video imported again and began a new lifecycle in the `Reimported` state. With batching on, Discord accepted one file-detected summary and one file-hashed summary. Metia confirmed two members for each summary. The batch ran with both sender overrides set.
- A confirmed baseline rebuild took 17 ms including the local HTTP round trip. All three original unmatched subjects retained their state and generation. After fixture cleanup, Shoko had zero synthetic locations and Metia’s history contained 11 subjects, including test observations. The main history file was 49,152 bytes and SQLite quick check passed. The test webhook was disabled again.

Representative Shoko log messages with operation and subject identifiers redacted:

```text
Metia notification history ready (SQLite schema 2).
Metia notification service started with nine event subscriptions.
Metia delivered MappingFailed operation=[redacted] subject=[redacted]
Metia delivered VideoFileDetectedBatch operation=[redacted] subject=[redacted]
Metia delivered VideoFileHashedBatch operation=[redacted] subject=[redacted]
Metia library baseline complete. History contains 11 subjects.
```

## Release gate

A delayed manual match in the live Shoko library remains unverified. Shokotest contained no indexed series or episode metadata to use for a valid manual link. An episode summary containing series artwork also remains unverified on Discord. Formatter and controlled HTTP tests covered episode batch artwork, sender fields, and attachment rejection with JSON fallback. The simulated late matches do not establish Shoko’s live ordering between saving a release and emitting a match or completion event. Keep existing installations on the current release, or retain **Legacy age filter** if trialing the candidate, until this check passes.
