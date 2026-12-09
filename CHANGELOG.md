# Changelog

## 2.3.0
10/12/2026

### Added
- Loved track sync with ListenBrainz, in both directions and each one optional (all three new settings are off by default):
  - *Tools->ScrobblerBrainz+: Sync loved tracks* loves the tracks you've loved on ListenBrainz in MusicBee, and can be given a hotkey. Setting: **Sync loved tracks from the server when MusicBee starts**.
  - Setting: **Send loves and unloves to the server as they happen**. Loving or unloving a track in MusicBee sends it to ListenBrainz, using the recording MusicBrainz ID in the file's tags. Tracks without one aren't sent. Loves that can't be sent, because the server is down, are kept in `ScrobblerBrainzPlus\pending-loves.dat` and sent when MusicBee next starts or syncs loved tracks.
  - Setting: **When syncing, clear loves in MusicBee that the server doesn't have**. It never clears when the server has no loved tracks, when some of its loved tracks couldn't be identified, for another copy of a loved track, or for a love that's waiting to be sent. Bans are never touched.
  - Changes made by the sync aren't sent back to the server, and changing a star rating doesn't send anything.
  - Koito and other servers without loved tracks are refused, and the loved settings are greyed out for Koito's URL.

### Changed
- The settings now open in their own dialog from the plugin's **Configure** button, grouped into Server, Scrobbling, Play counts and Loved tracks, instead of inline in MusicBee's preferences. The dialog uses MusicBee's skin colours and font, scrolls when it's taller than the screen, and saves with **OK**, which now refuses to save while a value is invalid instead of quietly keeping the old one.
- One shared HTTP client is used for every request, instead of a new one for each MusicBee notification, sync and test. The token and the request timeout still apply per request, so changes to either take effect straight away.
- The user token is trimmed of surrounding spaces when it's saved.

### Fixed
- A selected-track play count sync on Koito could report a track with a common title as not on the server. Koito's search only keeps the best 8 of the first 50 partial matches, so the exact title could be crowded out. When a search comes back full without it, those titles are now found through Koito's full play count list instead.

## 2.2.2
28/11/2026

### Changed
- Updated TagLib# to 2.3.0. Tracks with several artist MusicBrainz IDs in MP4 tags now send all of them, and MusicBrainz tags are read regardless of case.
- Updated the GitHub Actions used to build and release to their Node 24 versions, and build artifacts are no longer zipped twice.
- Tidied duplicated code: the Test button and the ListenBrainz play count sync share one token check, and error messages, skin colours and the data folder each have a single source.
- Full play count syncs normalise each server track's artist credit once, instead of once per candidate file.
- The README shows a screenshot of the settings.

### Removed
- Unused NuGet packages (Microsoft.Net.Http, Microsoft.Bcl, Microsoft.Bcl.Build), the unused x86 build configurations and leftover ClickOnce settings.
- Upstream's unused logo images.

## 2.2.1
28/11/2026

Includes the play count sync developed as 2.2.0, which wasn't released on its own.

### Added
- Play count sync from ListenBrainz (all-time recording statistics) or Koito (its web API) into MusicBee's library.
- Settings to sync when MusicBee starts (off by default), to only raise or to mirror play counts (only raise by default), and for tracks in several albums (update the first copy by default, or all copies, or skip them).
- *Tools->ScrobblerBrainz+: Sync play counts* (recent listens) and *Tools->ScrobblerBrainz+: Full play count resync*.
- Track right-click menu entries to sync just the selected tracks, or recent listens for the whole library.
- Hotkey-assignable commands for all three syncs.
- Progress and a summary of updated play counts in MusicBee's status bar, with how long the server and library steps took.
- A cached index of library titles, artists and albums, so syncs after the first only re-read files MusicBee reports as added or changed.
- Incremental Koito syncs that only fetch tracks played since the last sync.
- Selected-track syncs on Koito that look up just those tracks with its search, instead of fetching every play count.
- The plugin version and a link to the GitHub page in the settings.

### Changed
- Play count changes made by the sync are never scrobbled.

## 2.1.0
28/11/2026

First release of ScrobblerBrainz+, based on [ScrobblerBrainz](https://github.com/karaluh/ScrobblerBrainz) 2.0.1 by karaluh.

### Added
- Server URL setting, so listens can go to any ListenBrainz-compatible server (Koito, Maloja, multi-scrobbler). It's pre-filled with `https://api.listenbrainz.org/1/`, and a blank URL also means ListenBrainz. The URL is checked on save, and an invalid one is rejected with a message.
- Test button that checks the token with the server's `validate-token` endpoint.
- Settings for sending "now playing" updates, sending MusicBrainz IDs, a minimum track length, the number of retries, the request timeout, the offline cache and the error log. Every default matches 2.0.1's behaviour.
- `submission_client_version` in submitted listens.

### Changed
- Renamed to ScrobblerBrainz+ (`mb_ScrobblerBrainzPlus.dll`), with its own settings and its own `ScrobblerBrainzPlus` data folder, so it can't clash with the original plug-in.
- `submission_client` is now `ScrobblerBrainz+`.
- The user token is no longer limited to 36 characters.
- The settings panel lines up its fields and scales with MusicBee's font and the display's DPI.
- Targets .NET Framework 4.8.1 (was 4.6.2).

### Fixed
- Settings are no longer lost when MusicBee is updated.
