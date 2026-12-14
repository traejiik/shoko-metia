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

## Troubleshooting repeated notifications

Search Shoko’s JSON logs for `Metia.Services.EventSubscriberService` and `Metia.Discord.DiscordWebhookClient`. In Docker output, look for `EventSubscriberService` or `DiscordWebhookClient`.

At **Info**, look for `Metia delivered MappingFailed`. Repeated entries with the same `subject` and different `operation` IDs indicate separate notifications for the same video. An `unknown` subject cannot identify a video.

At **Debug**, follow an operation ID through receipt, filtering, queueing and HTTP responses. Multiple attempts under one operation indicate a retry or attachment fallback. For a summary, follow the `batch` ID from the individual event to its delivery. A delivery entry means Discord accepted the request.

## Artwork

The Nunito font used to create the wordmark has its own [SIL Open Font License notice](docs/assets/branding/OFL-Nunito.txt).
