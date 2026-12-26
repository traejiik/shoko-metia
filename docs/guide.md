# Metia guide

How Metia decides what to post, and how to manage and troubleshoot it. The [README](../README.md) has the short version, installation and build steps.

## Notification behaviour

Metia announces new imports and matches that resolve a known failure. Existing-library protection records the library silently on startup so unchanged rescans stay quiet. Choose **Legacy age filter** if you want to limit match alerts to recently imported files. Its default window is 10 minutes.

Duplicate prevention applies per event and Discord destination. File cooldowns and reminder intervals start when Discord accepts a post. Unresolved reminders default to **Never**. When enabled, a reminder can be sent on the next failed search after the interval. A failed send leaves the event eligible for a later attempt. Each accepted batch confirms only the members it contains.

With batching on, Metia rebuilds matched-episode cards from Shoko’s current details just before posting, so the first episodes of a new series join its batch with the right title and artwork. Movies are always posted individually.

### Server notifications

Both server notifications are off by default. Turn them on independently under **Enabled Events**.

- **Plugin Installed or Updated** posts when a repository install or upgrade completes while Shoko is running. It shows the plugin name, version and release notes when supplied. Shoko’s startup updater runs before Metia loads, so those upgrades appear in Shoko’s startup log.
- **Server Restart Required** posts the first time Shoko reports a pending restart, with the reasons Shoko provides. Further changes while the restart is still required share that reminder. Once the reasons clear, a new change can trigger another reminder.

When a plugin install or update triggers both notifications, the plugin notification goes first.

## Manage notification history

| Control | Effect |
| --- | --- |
| Remember history across restarts | Saves delivery records and the library baseline. Changing this setting requires a Shoko restart. |
| Clear delivery history | Forgets which alerts were sent. Keeps the baseline and queues no replay. |
| Rebuild library baseline | Scans the current library silently and keeps delivery records that still apply. |
| Reset notification history | Clears delivery records and builds a fresh protected baseline. |

Before manually replacing the history database, stop Shoko and back up the Metia configuration and database together. If Shoko logs `Metia history unavailable`, restore a known-good backup with the matching configuration and plugin version, then restart. See [Notification history storage](notification-history.md) for the database location and recovery details.

## Troubleshooting repeated notifications

Search Shoko’s JSON logs for `Metia.Services.EventSubscriberService` and `Metia.Discord.DiscordWebhookClient`. In Docker output, look for `EventSubscriberService` or `DiscordWebhookClient`.

At **Info**, look for `Metia delivered MappingFailed`. Repeated entries with the same `subject` and different `operation` IDs indicate separate notifications for the same video. An `unknown` subject cannot identify a video.

At **Debug**, follow an operation ID through receipt, filtering, queueing and HTTP responses. Multiple attempts under one operation indicate a retry or attachment fallback. For a summary, follow the `batch` ID from the individual event to its delivery. A delivery entry means Discord accepted the request. These records are written to Shoko’s logs. Metia does not upload them.

A timeout or restart can leave delivery uncertain. If Discord accepted a request before Metia recorded the receipt, a later attempt can post it again. Check the destination channel and the matching operation ID before changing history settings.
