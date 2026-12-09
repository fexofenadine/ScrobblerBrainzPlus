# ScrobblerBrainz+
A MusicBee plug-in to scrobble tracks to ListenBrainz **or any ListenBrainz-compatible server**, such as [Koito](https://github.com/gabehf/Koito), [Maloja](https://github.com/krateng/maloja) or [multi-scrobbler](https://github.com/FoxxMD/multi-scrobbler).

ScrobblerBrainz+ is a fork of [ScrobblerBrainz](https://github.com/karaluh/ScrobblerBrainz) by karaluh, based on version 2.0.1. All the credit for the original plug-in goes to karaluh. Like the original, it's licensed under the GPL-3.0 (see [LICENSE](LICENSE)).

# Differences from ScrobblerBrainz
1. A configurable server URL, pre-filled with the official ListenBrainz API (`https://api.listenbrainz.org/1/`).
1. No 36-character limit on the user token, so longer API keys (e.g. Koito's) fit.
1. A **Test** button that checks the token against the server before you save.
1. Optional settings for "now playing" updates, MusicBrainz IDs, a minimum track length, retries, the request timeout, the offline cache and the error log. Every default matches the original plug-in's behaviour.
1. Play count sync from ListenBrainz or Koito into MusicBee, when MusicBee starts or on demand (see [Play count sync](#play-count-sync)).
1. Loved track sync with ListenBrainz, in either direction or both (see [Loved tracks](#loved-tracks)).
1. The settings open in a dialog of their own, in MusicBee's colours and font.
1. Settings are kept when MusicBee updates.
1. Listens are submitted with `submission_client` set to `ScrobblerBrainz+`, plus its version.
1. Requires .NET Framework 4.8.1 (the original targets 4.6.2).

See [CHANGELOG.md](CHANGELOG.md) for details.

# Restrictions
1. Scrobbles tracks shorter than 30 s by default (the Last.fm scrobbler doesn't). Set **Minimum track length** to 30 to match Last.fm.
1. Play counts are only synced from the server into MusicBee, and only from ListenBrainz and Koito. Loved tracks only sync with ListenBrainz.
1. Doesn't scrobble tracks played on portable devices.
1. No feature to disable podcast scrobbling.

# Requirements
1. MusicBee 3 https://getmusicbee.com/downloads/
1. .NET Framework 4.8.1. It's included with Windows 11, and Windows 10 22H2 gets it through Windows Update.

# Download
https://github.com/fexofenadine/ScrobblerBrainzPlus/releases/latest

# Usage
1. Get a ListenBrainz account (https://listenbrainz.org/login/), or set up your own compatible server.
1. Download the plug-in zip from the releases page.
1. Open MusicBee and go to *Edit->Edit Preferences->Plugins*.
1. Press the *Add plugin...* button, choose the downloaded zip and press *Open*. Alternatively, close MusicBee, unzip both DLLs into MusicBee's `Plugins` folder, then start MusicBee and enable ScrobblerBrainz+ under *Edit->Edit Preferences->Plugins*.
1. Select ScrobblerBrainz+ in the list and press **Configure** to open its settings.
1. Enter the **Server URL** (leave it as it is for ListenBrainz).
1. Enter your **User token**. For ListenBrainz it's on https://listenbrainz.org/settings/. For Koito, create an API key under *Settings->API Keys*.
1. Press **Test** to check the token, then press **OK** and you're good to go.

If you used the original ScrobblerBrainz, you need to enter your token again: the two plug-ins keep separate settings.

## Server URLs
The server URL is the base of the ListenBrainz API, i.e. the part before `submit-listens`. A trailing `/` is optional.

| Server | Server URL |
|---|---|
| ListenBrainz | `https://api.listenbrainz.org/1/` |
| Koito | `https://<host>/apis/listenbrainz/1/` |
| Maloja | `https://<host>/apis/listenbrainz/1/` |
| multi-scrobbler | `http://<host>:9078/1/` |

## Settings
The plugin's settings, opened with **Configure** under *Edit->Edit Preferences->Plugins*, set up for a Koito server (server name and API key hidden). They use MusicBee's skin colours and font, and scroll if they're taller than the screen:

![ScrobblerBrainz+ settings](docs/settings.png)

| Setting | Default | What it does |
|---|---|---|
| Server URL | `https://api.listenbrainz.org/1/` | Where listens are sent. Leaving it blank also means ListenBrainz. |
| User token | | The ListenBrainz user token or the server's API key. |
| Minimum track length (s) | 0 | Tracks shorter than this aren't scrobbled. 0 scrobbles every track. |
| Retries | 5 | How many times a failed submission is attempted (1–20). |
| Request timeout (s) | 100 | How long to wait for the server (1–600). A shorter timeout falls back to the offline cache sooner when the server is down. |
| Send "now playing" updates | On | Sends a `playing_now` listen when a track starts. |
| Send MusicBrainz IDs from file tags | On | Adds recording, release, release group and artist MBIDs from the file's tags. |
| Save failed scrobbles and re-send them at startup | On | Failed scrobbles go to the `ScrobblerBrainzPlus\scrobbles` folder in MusicBee's data folder (usually `%APPDATA%\MusicBee\`) and are re-sent the next time MusicBee starts. When off, failed scrobbles are dropped, but any already saved are still re-sent. |
| Write failed submissions to error.log | On | Logs failed submissions and the server's reply to `ScrobblerBrainzPlus\error.log` in the same folder. Failed play count syncs are logged there too. |
| Sync play counts from the server when MusicBee starts | Off | Runs the [play count sync](#play-count-sync) in the background each time MusicBee starts. |
| When play counts differ | Only raise MusicBee's count | *Only raise* changes a play count only when the server's is higher. *Mirror* sets it to the server's count, even if that's lower. |
| Tracks in several albums | Update the first copy | What to do when a server track matches several files and the album can't tell them apart: update the first copy found, update all copies, or skip them. Loved track syncs use it too. |
| Sync loved tracks from the server when MusicBee starts | Off | Runs the [loved track sync](#loved-tracks) in the background each time MusicBee starts. |
| Send loves and unloves to the server as they happen | Off | Sends a love or unlove made in MusicBee to ListenBrainz. |
| When syncing, clear loves in MusicBee that the server doesn't have | Off | Makes the loved track sync unlove tracks in MusicBee that aren't loved on ListenBrainz, with the safeguards under [Loved tracks](#loved-tracks). |

The bottom of the settings shows the plugin's version and a link to this page. The loved track options are greyed out for a Koito URL, which doesn't have loved tracks.

## Play count sync
ScrobblerBrainz+ can copy play counts from the server into MusicBee's library, so plays from your other devices and players show up in MusicBee.

- **When:**
  - When MusicBee starts, if enabled in the settings.
  - From *ScrobblerBrainz+: Sync play counts*, in the Tools menu and the track right-click menu. This syncs the whole library from recent listens.
  - From *Tools->ScrobblerBrainz+: Full play count resync*, which re-checks every play count on the server rather than only recently played tracks.
  - By right-clicking tracks and choosing *ScrobblerBrainz+: Sync play counts of selected tracks*, which checks and updates just those tracks.
  - All three can be given hotkeys under *Edit->Edit Preferences->Hotkeys*.
- **Progress:** the sync runs in the background and reports in MusicBee's status bar. It finishes with a summary such as *ScrobblerBrainz+: 214 play counts updated, 1830 unchanged, 37 server tracks not in the library (server 2.1 s, library 0.4 s)*.
- **Speed:**
  - **The first sync reads the title, artist and album of every file in your library**, which takes a while for a large library. These are cached in `ScrobblerBrainzPlus\library-index.dat` in MusicBee's data folder. Later syncs only re-read files MusicBee reports as added or changed, and deleting the file just makes the next sync read everything again.
  - With Koito, syncs after the first only fetch tracks played since the last sync.
- **Servers:**
  - **ListenBrainz** uses your all-time recording statistics. ListenBrainz recalculates these periodically rather than live, so recent plays can take a day or so to appear. Each sync fetches all of them, 1,000 per request.
  - **Koito** uses its own web API with the same API key, and is up to date. If more than 300 tracks have been played since the last sync, one full fetch is used instead. Selected tracks are looked up with Koito's search, a couple of quick requests per track, unless more than 100 different titles are selected. Koito's search only keeps the best 8 of the first 50 partial matches, so when a very common title fills it without the exact match, the full play count list is fetched once for those titles.
  - Maloja and multi-scrobbler aren't supported.
- **Matching:** server tracks are matched to library files by title and artist, ignoring case, accents and spacing. Any one of a track's artists is enough, so *A feat. B* matches a file tagged *A; B*. When several files match, the album decides, and then the *Tracks in several albums* setting.
- **Only matched files change.** Files the server has no plays for are never touched, even when mirroring.
- **Play counts only.** The sync changes MusicBee's library play counts and doesn't scrobble anything.
- **Don't combine it with MusicBee's own Last.fm play count sync.** The two would keep overwriting each other's counts.

## Loved tracks
ScrobblerBrainz+ can sync MusicBee's loved tracks with your ListenBrainz loved recordings. It works with ListenBrainz only: Koito, Maloja and multi-scrobbler have no loved tracks. Everything here is off until you turn it on in the settings, apart from the menu command.

- **Pull (server to MusicBee):** *Tools->ScrobblerBrainz+: Sync loved tracks* loves every library track that matches one of your loved recordings on ListenBrainz. It can be given a hotkey, and can run when MusicBee starts. Tracks are matched by title and artist like the play count sync, and the *Tracks in several albums* setting applies. It never loves a track twice.
- **Push (MusicBee to server):** with *Send loves and unloves to the server as they happen*, loving or unloving a track in MusicBee tells ListenBrainz. ListenBrainz needs a recording MusicBrainz ID for this, which the plugin reads from the file's tags (the same one sent with scrobbles), so tracks without one aren't sent. Changing a star rating doesn't send anything. Loves that can't be sent because the server is unreachable are kept in `ScrobblerBrainzPlus\pending-loves.dat` and sent at the next startup or loved track sync.
- **Clearing:** by default a sync only adds loves. With *clear loves in MusicBee that the server doesn't have*, a sync also unloves library tracks that aren't loved on ListenBrainz. Clearing is skipped, with a note in the status bar, when the server has no loved tracks or some of its loved tracks couldn't be identified, and it never touches another copy of a loved track, a love that's waiting to be sent, or a banned track.
- **Not scrobbled or echoed:** loves written by the sync aren't sent back to the server.
- **Slower with clearing:** clearing reads the love state of every library file, which takes a little longer on a big library.

# Notes
1. **Don't double scrobble.** Disable the original ScrobblerBrainz, and MusicBee's own Last.fm scrobbling if it also feeds the same server, before enabling ScrobblerBrainz+.
1. **Private certificate authorities.** If your server uses HTTPS with a certificate from a private CA, add that CA's root certificate to the Windows **Trusted Root Certification Authorities** store (*certlm.msc* for the whole machine). Otherwise every submission fails and ends up in the offline cache. The **Test** button reports certificate errors.

# Building
Requires Visual Studio 2022 or later (or its Build Tools) with the .NET Framework 4.8.1 targeting pack.

```powershell
msbuild ScrobblerBrainzPlus.sln -t:restore -p:RestorePackagesConfig=true
msbuild ScrobblerBrainzPlus.sln -p:Configuration=Release "-p:Platform=Any CPU"
```

The plug-in is `bin\Release\mb_ScrobblerBrainzPlus.dll`, and it needs `TagLibSharp.dll` next to it. GitHub Actions builds the release zip on every push, and attaches it to a release for `v*` tags.
