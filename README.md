# CleanFin

CleanFin adds database-driven filtering to Jellyfin 12. An administrator can find a curated record or create one from scratch, review timestamps against a specific video version and audio track, and prepare a filtered copy for playback from the CleanFin dashboard.

## Install from Jellyfin

| Channel | Repository URL |
| --- | --- |
| Stable | [main/manifest.json](https://raw.githubusercontent.com/poolroxjosh/CleanFin/main/manifest.json) |
| Beta | [beta/manifest-beta.json](https://raw.githubusercontent.com/poolroxjosh/CleanFin/beta/manifest-beta.json) |

1. In Jellyfin 12, open **Dashboard → Plugins → Manage Repositories** and add the URL for your preferred channel. Name the entry **CleanFin Beta** or **CleanFin Stable**.
2. If you're switching channels, disable the other CleanFin repository entry. Both channels share one plugin ID, so only one version of CleanFin can be active on a server.
3. Return to **Plugins**, choose **All**, and open **CleanFin**. Select the version under **Install**, confirm, and restart Jellyfin. GitHub prerelease `v0.0.9.0-beta.1` appears in Jellyfin as `0.0.9.0`.

Each new installable build needs a higher four-part version in the project and release workflow. Jellyfin uses that numeric version for updates, and GitHub uses the beta suffix to label prereleases.

## Use CleanFin

1. In the Jellyfin dashboard, open **Plugins → CleanFin** and search for a movie or episode.
2. Select the video version and embedded audio track. Choose **Find database records**, **Import JSON**, or **Start a manual record**. If there is a matching record from an older CleanFin detection run, you can open it as a draft.
3. Add or edit **Mute audio** and **Skip scene** events. Enter times in seconds or as `hh:mm:ss.mmm`. Compare original and filtered previews. In an original preview, focus the player and press **I** or **O** to set the start or end from the playhead.
4. Confirm that the timing matches your copy and save. Select the categories you want and click **Prepare filtered video**. Use **Export saved JSON** to share the record through a repository pull request.

The [provider format](database/README.md) includes the starter catalog and JSON schemas. Enable additional catalogs under **Metadata providers**. The official provider URL is configured for `poolroxjosh/CleanFin-Database`. The starter catalog is empty and can be published there once the repository exists. Searches and imports require your selection. The **Optional detection tools** link opens the existing subtitle and speech tools for draft creation.

## Playback scope

Filtered playback is available in the administrator dashboard player. Jellyfin’s native Play button, other clients, and resume state use Jellyfin’s regular playback. CleanFin cannot enforce parental restrictions through those routes. The filtered player delivers a separate H.264/AAC stereo MP4 with no subtitle or alternate audio tracks. FFmpeg prepares the complete copy before playback, at up to 1080p. Only one CleanFin render runs at a time, and the server retains up to two completed renders for up to four hours of playback access. CleanFin grants the browser temporary access to the prepared video. Source media is read in place.
