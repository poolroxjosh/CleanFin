# CleanFin architecture

## Metadata and local review

The [portable format](../database/README.md) uses elapsed source milliseconds and a specific edition, runtime, and audio language. Provider searches use IMDb or TMDB IDs and return candidates in configured provider order. Provider files stay separate from the local library. Importing a candidate opens it in the editor, where an administrator checks its timing on the exact local file and embedded audio track.

The local library stores one record per Jellyfin item, media source, and audio stream. Each save uses the loaded record's version as a precondition and replaces the file atomically. The binding combines a local path, size, modification time, runtime, and stream identity. Changes to that binding require administrator review before another render. Coverage review is separate from timestamp verification. Export includes only the portable record.

Existing detection and the opt-in HLS mute experiment live under **Optional detection tools**. Legacy scan records can be opened as drafts for the matching item, version, and track. The database workflow only reads local media for an explicit preview or render.

## Filtered delivery

An administrator selects categories from a verified local record. CleanFin merges overlapping skips, trims the video and selected audio on the source timeline, applies sample-based muting, and concatenates the retained ranges into a separate MP4. The server publishes the rendered file after FFmpeg finishes successfully and checks that the source file is still the bound file. The dashboard player uses the condensed timeline. Short review previews use the same renderer.

The dashboard authorizes preparation and issues temporary browser access to a single finished render. Jellyfin native playback and playback progress remain Jellyfin's responsibility. Future native enforcement needs to cover alternate delivery and download routes, client negotiation, audio selection, subtitle remapping, and seek and resume translation. The current player is intended for administrator use.
