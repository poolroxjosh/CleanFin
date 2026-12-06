# CleanFin

CleanFin adds database-driven filtering to Jellyfin 12. CleanFin downloads matching movie records from enabled catalogs. Administrators can review or create records for specific video versions and audio tracks. Jellyfin web users can choose which words CleanFin filters during playback.

## Install from Jellyfin

| Channel | Repository URL |
| --- | --- |
| Stable | [main/manifest.json](https://raw.githubusercontent.com/poolroxjosh/CleanFin/main/manifest.json) |
| Beta | [beta/manifest-beta.json](https://raw.githubusercontent.com/poolroxjosh/CleanFin/beta/manifest-beta.json) |

1. In Jellyfin 12, open **Dashboard → Plugins → Manage Repositories** and add the URL for your preferred channel. Name the entry **CleanFin Beta** or **CleanFin Stable**.
2. If you're switching channels, disable the other CleanFin repository entry. Both channels share one plugin ID, so only one version of CleanFin can be active on a server.
3. Return to **Plugins**, choose **All**, and open **CleanFin**. Select the version under **Install**, confirm, and restart Jellyfin. GitHub prerelease `v0.0.9.1-beta.1` appears in Jellyfin as `0.0.9.1`.

Each new installable build needs a higher four-part version in the project and at the start of the release workflow name. The workflow checks both before building. Jellyfin uses that numeric version for updates, and GitHub uses the beta suffix to label prereleases.

## Use CleanFin

1. In the Jellyfin dashboard, open **Plugins → CleanFin** and search for a movie or episode.
2. Select the video version and embedded audio track in **Records**. CleanFin shows downloaded records and checks the database for tracks with no saved record. If you need a record, choose English subtitles to detect profanity, import JSON, or start a manual record. You can also reopen a detection draft.
3. Select an event to load its audio waveform. Click the waveform to seek, drag **In** and **Out** to trim, and use **Preview mute** to hear the selection silenced. Use the full-title slider to jump to another part of the video. **Exact timestamps and clip position** accepts seconds, `hh:mm:ss.mmm`, or values with the `ms` suffix. **Keep & next** lets you step through a draft.
4. Confirm that the timing matches your copy and save. Select the categories and click **Prepare filtered video**. Use **Export saved JSON** to share the record through a repository pull request.

Enable catalogs and automatic downloads under **Settings → Metadata providers**. Jellyfin runs **Sync CleanFin metadata** at startup and daily by default. You can also run it from **Dashboard → Scheduled Tasks**. Automatic matching uses shared title IDs, the exact runtime, and an unambiguous edition and audio language. The [provider format](database/README.md) explains how to name editions and publish records. The official provider points to `poolroxjosh/CleanFin-Database`. The included starter catalog has no records.

Use **Settings → Word appearance** to customize labels in the user menu. The admin editor and exported records show the literal words. The same dictionary groups related words in preferences, recognizes supported variants in subtitle scans, and matches recorded events during playback.

In Jellyfin Web, open **Settings → CleanFin** or select **CleanFin** from the Modern layout’s avatar menu. Enable content filtering and choose word groups or individual variants. Changes save automatically.

## Playback scope

Play a video from the Jellyfin Web library as usual. CleanFin uses the selected video version and audio track, then streams selected mutes and skips as HLS segments. A verified record with no events selected by your preferences plays normally. When CleanFin cannot apply filtering, **Go back** cancels the request and **Watch anyway** allows unfiltered playback for that attempt.

Filtered HLS uses H.264/AAC stereo at up to 1080p and omits subtitles. Skips shorten the playback timeline. If you resume a title after changing its skips or switching back to unfiltered playback, the position may shift. This beta integrates with Jellyfin Web. Native clients use their own playback flows. Admin-enforced parental restrictions are planned.
