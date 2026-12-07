# CleanFin

**Customizable content filtering for Jellyfin.**

[![GitHub releases](https://img.shields.io/github/v/release/poolroxjosh/CleanFin?include_prereleases&label=release)](https://github.com/poolroxjosh/CleanFin/releases)
[![Jellyfin](https://img.shields.io/badge/Jellyfin-12-00a4dc)](https://jellyfin.org/)
[![Channel](https://img.shields.io/badge/channel-beta-orange)](https://github.com/poolroxjosh/CleanFin/tree/beta)

## Overview

CleanFin is a Jellyfin plugin that allows users to filter unwanted language and selected scenes during playback without modifying their original media files. Each user can choose which words to filter according to their own preferences.

Filtering is driven by timestamp metadata from the community-maintained [CleanFin Database](https://github.com/poolroxjosh/Cleanfin-Database). Administrators can also generate, review, and edit filtering records for their own media libraries.

> [!NOTE]
> CleanFin is currently in beta. Filtering may be unstable during playback and inconsistent across differing client devices. Parental controls and scene skipping are not yet available (only audio filtering is currently supported).

## Installation

CleanFin can be installed directly through Jellyfin's plugin catalog.

### 1. Add the plugin repository

In Jellyfin 12, open **Dashboard → Plugins → Manage Repositories** and add one of the following repositories.

**Stable**

Repository name: `CleanFin Stable`

```text
https://raw.githubusercontent.com/poolroxjosh/CleanFin/main/manifest.json
```


**Beta (development releases)**

Repository name: `CleanFin Beta`

```text
https://raw.githubusercontent.com/poolroxjosh/CleanFin/beta/manifest-beta.json
```

Adding both plugin repositories will default to installing the beta branch.

### 2. Install CleanFin

1. Return to **Dashboard → Plugins** and select **All**.
2. Find **CleanFin** in the plugin catalog.
3. Select an available version and click **Install**.
4. Restart Jellyfin.

## Features

- **Personalized profanity filtering:** Choose individual words or word groups in your user settings.
- **Community metadata:** Automatically download compatible filtering records from the official curated database.
- **Custom metadata providers:** Connect additional compatible catalogs.
- **Automatic profanity detection:** Generate draft filtering records from English subtitles.
- **Manual record editing:** Adjust timestamps using audio waveforms and listen to or watch muted previews.
- **JSON import and export:** Share filtering metadata without distributing media files.
- **Playback warnings:** Choose whether to continue unfiltered when CleanFin cannot apply filtering.
- **Original media preservation:** Filtering does not modify your source movie or episode files.

## Getting started

### For viewers

1. In Jellyfin Web, open **Settings → CleanFin**. In the Modern layout, CleanFin is also available from the avatar menu.
2. Enable content filtering and select the words or word groups you want muted. Preferences save automatically.
3. Play a movie or episode as usual.

When compatible filtering data is available, CleanFin applies the selected filters. If filtering is unavailable, **Go back** cancels playback and **Watch anyway** allows unfiltered playback to continue.

### For server administrators

Open **Dashboard → Plugins → CleanFin → Settings** to manage filtering records and plugin configurations.

#### Synchronize the metadata database

Under **Settings → Metadata providers**, enable the official catalog and automatic synchronization. CleanFin checks for compatible records at startup and daily by default. To synchronize immediately, run **Sync CleanFin metadata** under **Dashboard → Scheduled Tasks**.

Records are matched using TMDB or IMDb identifiers, runtime, edition, and audio language. Automatic matching requires an exact runtime and an unambiguous edition and audio track.

#### Create or edit a filtering record

1. Open **Records** and search for a movie or episode.
2. Select the correct video version and embedded audio track.
3. Use an available database record, detect profanity from English subtitles, import JSON, or create a record manually.
4. Select an event to inspect its waveform. Drag **In** and **Out** to adjust timing, and use **Preview mute** to hear the result. Use the full-title slider to navigate the media.
5. Review the complete title before marking its coverage as reviewed, then save the record.
6. Select the relevant categories and use **Prepare filtered video** where needed in the current beta.
> [!NOTE]
> Using the **Prepare filtered video** function will render a new copy of the movie. It is recommended that this be used only when strictly necessary or during troubleshooting in order to avoid excessive storage bloat on the server.

The editor accepts exact timestamps in seconds, `hh:mm:ss.mmm`, or milliseconds with the `ms` suffix. **Keep & next** helps review detection drafts one event at a time.

Administrators can also customize the display of profanity labels under **Settings → Word appearance**. The editor and exported records retain the literal words.

## CleanFin Database

The [official metadata database](https://github.com/poolroxjosh/Cleanfin-Database) is a separate public repository containing reviewed filtering timestamps. Its catalog is available at:

```text
https://raw.githubusercontent.com/poolroxjosh/Cleanfin-Database/main/manifest.json
```

The official provider is built into CleanFin. There is no need to add it as a custom provider.

### Contributing filtering records

Community contributions help expand the number of supported titles.

1. Create and carefully review a filtering record for the correct edition and audio track.
2. Save the record and select **Export saved JSON**.
3. Submit the JSON file through a pull request to the [CleanFin Database](https://github.com/poolroxjosh/Cleanfin-Database).

The database automatically validates records and regenerates its manifest after changes are merged. See the [database contribution instructions](https://github.com/poolroxjosh/Cleanfin-Database/blob/main/README.md) for file naming, directory structure, and revision requirements.

Only submit filtering metadata, never audio, video, or subtitle files.

## Current limitations

- Filtered playback currently integrates with Jellyfin Web, not native clients.
- The current beta streams filtered media as HLS using H.264 video and AAC stereo audio at up to 1080p, without subtitles.
- Scene skips shorten the playback timeline and may affect resume positions when switching filtering preferences.
- Automatic profanity detection relies on subtitle accuracy. Generated records should be reviewed before being treated as complete.
- Filtering coverage depends on the availability and accuracy of records for the specific media edition and audio track.
- CleanFin is not currently an administrator-enforced parental control system.

Future development will prioritize reliable real-time audio muting, reduced transcoding overhead, improved record management, and broader client compatibility.

## Support and development

Report bugs or suggest improvements through [GitHub Issues](https://github.com/poolroxjosh/CleanFin/issues). When reporting playback problems, include your Jellyfin and CleanFin versions, client, media format, and relevant logs with private information removed.

- [Releases](https://github.com/poolroxjosh/CleanFin/releases)
- [Stable branch](https://github.com/poolroxjosh/CleanFin/tree/main)
- [Beta branch](https://github.com/poolroxjosh/CleanFin/tree/beta)
- [Metadata provider specification](database/README.md)
