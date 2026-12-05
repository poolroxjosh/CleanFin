# CleanFin architecture

Original media is read-only. Restricted content must never reach restricted clients. Version 0.0.1 is an installation/configuration smoke test, not a filtering or parental-control release.

Target Jellyfin 12.0 API baseline. Future milestones: verify playback interception, force audio transcoding with video stream copy when compatible, enforce authorization on all delivery paths, add per-user policies and delegated parental management, and retrieve edition/track-specific timestamp records from a shared GitHub database. Each event references an exact word or phrase identifier. Local synthetic records are test-only. Optional background transcription and server-side video removal are deferred. Never upload media automatically.

## Video policy
CleanFin must not force a video codec, resolution, bitrate, or delivery method. Only require audio processing when applicable filter events exist; retain Jellyfin's normal video decisions subject to compatible transport. Identity must come from server-authenticated claims, never client-supplied user IDs.

## 0.0.3 experimental probe
Opt-in user/item-scoped audio negotiation changes only. No muting or enforcement. The transcode manager receives generated FFmpeg arguments after output path selection; injecting filters there without accounting for cache identity risks sharing filtered and unfiltered output. Resolve cache isolation and filter injection before enabling muting.

## Local-first roadmap
Prioritize subtitle scanning, targeted speech recognition/forced alignment, and optional full audio scanning. Community database deferred. Coverage must track dictionary and per-definition detection revisions, source identity, analyzer and review status. Default coverage view shows items requiring attention; search includes all items. Manual records are unreviewed and do not certify coverage. v0.0.5 uses a local item/source/track-bound experimental record, all events enabled for the selected test user, and global padding applied only to record playback. File fingerprinting and full coverage tracking remain future work.
