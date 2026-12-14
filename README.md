<h1 align="center">Metia</h1>
<h2 align="center">A Shoko Plugin</h2>

<p align="center"><img src="docs/assets/branding/metia-banner.svg" width="100%" alt="Metia logo: a round mirror drawn as a speech bubble"></p>

Discord webhook notifications for Shoko Server.

## Install

1. In the Shoko Web UI, open **Settings > Plugin Management > Repositories**

2. Add a new repository with the name `TJK Plugins` (or anything you like) and a `Repository URL` of:

   ```link
   https://raw.githubusercontent.com/traejiik/tjk-plugins/main/shoko-manifest.json
   ```

3. Refresh and navigate to **Browse**

4. Search for Metia and click install (or click the dropdown to choose your intended version)

5. Restart Shoko, then open Metia in its dedicated plugin page

## Notification behaviour

Metia announces new imports and matches that resolve a known failure. Existing-library protection records the library silently on startup so unchanged rescans stay quiet. Choose **Legacy age filter** if you want to limit match alerts to recently imported files. Its default window is 10 minutes.

Duplicate prevention applies per event and Discord destination. File cooldowns and reminder intervals start when Discord accepts a post. Unresolved reminders default to **Never**. When enabled, a reminder can be sent on the next failed search after the interval. A failed send leaves the event eligible for a later attempt. Each accepted batch confirms only the members it contains.

### Manage Notification History

| Control | Effect |
| --- | --- |
| Remember history across restarts | Saves delivery records and the library baseline. Changing this setting requires a Shoko restart. |
| Clear delivery history | Forgets which alerts were sent. Keeps the baseline and queues no replay. |
| Rebuild library baseline | Scans the current library silently and keeps delivery records that still apply. |
| Reset notification history | Clears delivery records and builds a fresh protected baseline. |

Before manually replacing the history database, stop Shoko and back up the Metia configuration and database together. If Shoko logs `Metia history unavailable`, restore a known-good backup with the matching configuration and plugin version, then restart. See [Notification history storage](docs/notification-history.md) for the database location and recovery details.

## Troubleshooting repeated notifications

Search Shoko’s JSON logs for `Metia.Services.EventSubscriberService` and `Metia.Discord.DiscordWebhookClient`. In Docker output, look for `EventSubscriberService` or `DiscordWebhookClient`.

At **Info**, look for `Metia delivered MappingFailed`. Repeated entries with the same `subject` and different `operation` IDs indicate separate notifications for the same video. An `unknown` subject cannot identify a video.

At **Debug**, follow an operation ID through receipt, filtering, queueing and HTTP responses. Multiple attempts under one operation indicate a retry or attachment fallback. For a summary, follow the `batch` ID from the individual event to its delivery. A delivery entry means Discord accepted the request. These records are written to Shoko’s logs. Metia does not upload them.

A timeout or restart can leave delivery uncertain. If Discord accepted a request before Metia recorded the receipt, a later attempt can post it again. Check the destination channel and the matching operation ID before changing history settings.

## Artwork

The Nunito font used to create the wordmark has its own [SIL Open Font License notice](docs/assets/branding/OFL-Nunito.txt).
