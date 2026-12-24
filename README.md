# AirDesk

[فارسی](README.fa.md) · [Development](DEVELOPMENT.md) · [Architecture](ARCHITECTURE.md) · [Contributing](CONTRIBUTING.md)

AirDesk is an open-source Windows receiver for watching an iPhone or iPad screen over AirPlay and compatible Android phones over Windows Wireless Display (Miracast). It also includes Lyrics Play, a synchronized now-playing view with artwork and an audio visualizer. The current source version is 12.7.0.

## Getting started

For a portable installation, build the offline ZIP using the instructions in [Development](DEVELOPMENT.md). Extract the entire archive and run `AirDesk.exe`. The source repository does not include prebuilt binaries. The packaged application includes its runtime and media dependencies for offline use on Windows x64.

AirDesk is an independent project and is not affiliated with Apple. AirPlay compatibility depends on the sender and network. Protected video may be unavailable. Online lyrics, artwork and optional recognition require internet access.

Windows x64 AirPlay receiver for iPhone and iPad screen mirroring with audio. AirDesk can also open Windows Wireless Display to mirror compatible Android phones over Miracast. Android video appears in Windows' Wireless Display window. The separate AirPlay video window automatically enters fullscreen when decoded frames are wider than they are tall and returns to windowed mode for portrait frames.

## Use the offline package

Extract the complete offline ZIP and run `AirDesk.exe`. Keep the extracted folder together. The package includes the .NET runtime, AirPlay receiver and media libraries. AirPlay mirroring works offline. Android mirroring uses Microsoft's Windows Wireless Display feature; if Windows does not already have it, install it once from Windows Settings, which may require Windows Update.

The compact build bundles the English .NET resources and runtime into the executable. Windows extracts bundled native runtime files to the user's temporary directory when needed. The media folder remains beside the executable.

1. Connect the phone and PC to the same local network.
2. Start the receiver and allow the Windows firewall prompt for the private network if shown.
3. On the phone, open Control Center → Screen Mirroring, select the receiver and enter the PIN if requested.
4. Rotate the phone to landscape. Enable screen rotation on the phone if necessary.

For Android, click **Connect Android**, then choose **Cast**, **Smart View** or **Wireless display** on the phone and select this PC. This uses Miracast and requires a Miracast-capable Android phone and Wi-Fi adapter. Google Pixel phones do not support Miracast. Windows shows the Android mirror in its own Wireless Display window, separate from AirDesk's AirPlay video window.

The default requests HEVC up to 4K and 60 fps. The sender chooses the actual resolution and frame rate. Select 1080p at 60 or 30 fps if the network or PC cannot sustain the default. The video renderer uses Direct3D 11 for display scaling. A wired PC connection or a strong 5 GHz Wi-Fi connection can help reduce stutter.

Choose Windows Audio, DirectSound or automatic audio output before starting the receiver. Audio output failures trigger timed pipeline retries while the receiver stays available. If the receiver process exits unexpectedly, AirDesk restarts it with an increasing delay and keeps advertising. If AirPlay connects without negotiating a media stream, the activity log shows a diagnostic hint. For Documents playback, try connecting through Control Center → Screen Mirroring before playing the video. Direct playback depends on the sender's protocol.

During direct HLS playback, Space or the media Play/Pause key toggles playback. Left and Right seek by ten seconds when the stream is seekable. The AirDesk or video window must be focused. Screen Mirroring playback remains controlled on the phone.

UxPlay also supports direct HLS playback from the YouTube iOS app. This requires internet access on the PC. Other apps may support screen mirroring while restricting direct video playback or protected content. DRM-protected services may block mirroring. Guest network isolation can prevent discovery.

## Lyrics Play

Open **Lyrics Play** to follow AirPlay metadata, view album artwork and display time-synchronized lyrics. Online lookup uses LRCLIB, MusicBrainz and Cover Art Archive, with Apple Music search as an artwork fallback. Apple artwork is not stored on disk. Lyrics and artwork availability varies by track.

Lyrics Play ranks possible matches when a title contains an artist name or promotional text. Select a result, review its preview and press **Confirm and save**. Exact, unambiguous matches are saved automatically. Confirmed names and official names share a local lyrics cache in `%LocalAppData%\AirDesk\lyrics-cache` and load without an online search. Album artwork supplied by AirPlay or Cover Art Archive can also be cached. The animated background follows the cover colors, and the live spectrum uses decoded audio. Synced lines scroll smoothly as playback advances.

The two-pane Now Playing view is inspired by the [Vibecode Apple Music Lyrics reference](https://www.vibecodeapp.com/templates/apple-music-lyrics). Press F11 for full screen and Escape to leave it. Enhanced LRC word timestamps are used when available. For line-only LRC, word highlighting is estimated across each line. Direct playback transport controls are available for supported HLS sessions. AirPlay audio playback remains controlled by the sending device.

AirDesk retains the last received track across a brief audio-to-screen-mirroring handoff while audio continues. Some mirroring sessions provide no track metadata. Use **Search** to enter a title, or index local music for audio fingerprint matching. **Matches** opens alternatives for the current title. Titles containing artist prefixes and common file quality tags are searched in cleaned form. The interface reports online search failures and displays local candidates immediately.

After confirming a manual match, Lyrics Play keeps the selection attached to the current AirPlay session. AirDesk uses AirPlay progress or the connected sender's local DACP playback status when available. It estimates the reported playback rate between position updates, so the displayed clock can follow supported non-1× playback speeds. If neither source supplies a song position, **Align time** lets you enter the elapsed time shown on the phone. The aligned clock follows audible signal and can pause during sustained silence. Timed LRC remains preferred. Untimed lyrics use estimated line timing for display and may not follow the vocal precisely.

For tracks without AirPlay metadata, **Library** can index a local music folder while the receiver is running. Chromaprint matches audio against that private index. Search, local LRC import, manual timing and a sync offset are also available. Previously cached lyrics remain available offline.

**Identify** optionally sends a 12-second audio sample to AudD after approval. The one-time demo uses a shared limited token. Automatic identification requires your own AudD token and explicit opt-in. It is limited to 10 requests per receiver session, at least 90 seconds apart. Provider charges may apply. Tokens are held in memory only. Successful matches with a timecode are saved as local fingerprints for later offline matching. Use **Library → Clear saved audio matches** to remove them. Audio samples can contain speech or other sounds. No audio is uploaded by the local library or by ordinary lyrics lookup.

The activity log reports track names and playback times when available. Times are labeled by source. Screen mirroring may supply no track metadata or playback position. Local DACP status requires the sender to advertise its remote-control service and may be unavailable on some AirPlay 2 sessions. Its session token stays on the local connection and is never logged.

## Build

Development builds require .NET 8 SDK, Python 3.9 or newer and MSYS2. Run `./setup-engine.ps1` to build the native receiver. The script can download portable MSYS2 when needed and requires internet access. Then run `./package-offline.ps1` to publish and archive a new offline package. See the script parameters for custom paths.

The source included in the package is under `source/`. UxPlay is based on commit 026f9ba0a59d41002958e32f594c50d4be12c687 and includes AirDesk logging and orientation changes. AirDesk and UxPlay are GPLv3. Component notices are in `licenses/` and `media/licenses/`. The MSYS2 package versions and source archive links are in `media/packages.json`.
