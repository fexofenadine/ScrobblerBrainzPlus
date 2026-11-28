# Changelog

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
