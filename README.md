# ScrobblerBrainz+
A MusicBee plug-in to scrobble tracks to ListenBrainz **or any ListenBrainz-compatible server**, such as [Koito](https://github.com/gabehf/Koito), [Maloja](https://github.com/krateng/maloja) or [multi-scrobbler](https://github.com/FoxxMD/multi-scrobbler).

ScrobblerBrainz+ is a fork of [ScrobblerBrainz](https://github.com/karaluh/ScrobblerBrainz) by karaluh, based on version 2.0.1. All the credit for the original plug-in goes to karaluh. Like the original, it's licensed under the GPL-3.0 (see [LICENSE](LICENSE)).

# Differences from ScrobblerBrainz
1. A configurable server URL, pre-filled with the official ListenBrainz API (`https://api.listenbrainz.org/1/`).
1. No 36-character limit on the user token, so longer API keys (e.g. Koito's) fit.
1. A **Test** button that checks the token against the server before you save.
1. Optional settings for "now playing" updates, MusicBrainz IDs, a minimum track length, retries, the request timeout, the offline cache and the error log. Every default matches the original plug-in's behaviour.
1. Settings are kept when MusicBee updates.
1. Listens are submitted with `submission_client` set to `ScrobblerBrainz+`, plus its version.
1. Requires .NET Framework 4.8.1 (the original targets 4.6.2).

See [CHANGELOG.md](CHANGELOG.md) for details.

# Restrictions
1. Scrobbles tracks shorter than 30 s by default (the Last.fm scrobbler doesn't). Set **Minimum track length** to 30 to match Last.fm.
1. No loved tracks/playcount sync.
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
1. Enter the **Server URL** (leave it as it is for ListenBrainz).
1. Enter your **User token**. For ListenBrainz it's on https://listenbrainz.org/settings/. For Koito, create an API key under *Settings->API Keys*.
1. Press **Test** to check the token, then save the settings and you're good to go.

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
| Write failed submissions to error.log | On | Logs failed submissions and the server's reply to `ScrobblerBrainzPlus\error.log` in the same folder. |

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
