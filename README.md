<h1 align="center">Metia</h1>
<h2 align="center">A Shoko Plugin</h2>

<p align="center"><img src="docs/assets/branding/metia-banner.svg" width="100%" alt="Metia logo: a round mirror drawn as a speech bubble"></p>

> [!IMPORTANT]
> ***Credit:***  
> *Metia builds on [ShokoDenDen](https://github.com/r33Cy/ShokoDenDen) by Reece, used under the MIT license.*

## About

Metia posts Shoko Server events to Discord through a webhook.

## Installation

### Requirements

- Shoko Server with plugin abstractions 6.0.1 or newer.
- A Discord webhook for the channel to post in.

### From the TJK Plugins repository

1. In the Shoko Web UI, open **Settings > Plugin Management > Repositories** and add:

   ```link
   https://raw.githubusercontent.com/traejiik/tjk-plugins/main/shoko-manifest.json
   ```

2. Open **Browse**, install **Metia** and restart Shoko.
3. Open Metia's plugin page and paste your webhook URL.

## Features

- **Events:** new and hashed files, matched episodes, failed matches, relocated and deleted files, deleted releases, and series added or removed. Each one can be turned on or off.
- **[Server notifications](docs/guide.md#server-notifications):** plugin installs and updates with release notes, and alerts when Shoko requires a restart.
- **Batching:** bursts of matched episodes or file events become one summary post.
- **No repeats:** an existing library stays quiet on first start, and each event posts once per webhook.
- **Reminders:** optional reminders for files that still need a manual match.
- **Your own look:** sender name, avatar, accent colour and the card's fields.
- **[History controls](docs/guide.md#manage-notification-history):** clear delivery history or rebuild the library baseline from the plugin page.

The [guide](docs/guide.md) explains how Metia decides what to post.

## Troubleshooting

- **The same notification posts twice:** see [Troubleshooting repeated notifications](docs/guide.md#troubleshooting-repeated-notifications).
- **Shoko logs `Metia history unavailable`:** restore a backup as [Notification history storage](docs/notification-history.md) describes.
- **Something else:** [open an issue](https://github.com/traejiik/shoko-metia/issues) with the Metia and Shoko Server versions and the Metia lines from Shoko's log. Leave your webhook URL out.

## Build

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and git:

```sh
git submodule update --init
dotnet build src/Metia/Metia.csproj -c Release
```

---

[License (MIT)](LICENSE) · [Nunito font license](docs/assets/branding/OFL-Nunito.txt)
