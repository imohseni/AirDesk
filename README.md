<img src="PopCornAirplay/Resources/PopCornAirplay.png" width="92" alt="PopCornAirplay">

# PopCornAirplay

[فارسی](README.fa.md) · [Development](DEVELOPMENT.md) · [Architecture](ARCHITECTURE.md) · [Contributing](CONTRIBUTING.md)

PopCornAirplay is an open-source Windows receiver for watching an iPhone or iPad screen over AirPlay and compatible Android phones over Windows Wireless Display (Miracast). It also includes Lyrics Play, a synchronized now-playing view with artwork and an audio visualizer. The current source version is 13.0.0.

PopCornAirplay opens in a fullscreen TV dashboard with large, high contrast cards and a visible focus glow for keyboard or remote navigation. The layout scales to fit the available display while preserving its proportions. Home, Settings, Activity and Lyrics Play are pages inside the same application window. Use the arrow keys to move between controls, Enter or Space to activate a focused control, F11 to toggle fullscreen and Escape or the Lyrics Play **Home** button to return to the home page.

Lyrics Play adjusts the cover, lyrics and icons as you resize the window or toggle fullscreen. The current line stays centered even when the words wrap differently.

## Getting started

[Download the Windows x64 offline ZIP](https://github.com/imohseni/PopCornAirplay/releases/download/v13.0.0/PopCornAirplay-v13.0.0-win-x64.zip) or [build it from source](DEVELOPMENT.md). Extract the entire archive and run `PopCornAirplay.exe`. The source repository does not include prebuilt binaries. The packaged application includes its runtime and media dependencies for offline use on Windows x64.

PopCornAirplay is an independent project and is not affiliated with Apple. AirPlay compatibility depends on the sender and network. Protected video may be unavailable. Online lyrics, artwork and optional recognition require internet access.

Windows x64 AirPlay receiver for iPhone and iPad screen mirroring with audio. PopCornAirplay can also open Windows Wireless Display to mirror compatible Android phones over Miracast. Android video appears in Windows' Wireless Display window. The separate AirPlay video window automatically enters fullscreen when decoded frames are wider than they are tall and returns to windowed mode for portrait frames.

## Use the offline package

Extract the complete offline ZIP and run `PopCornAirplay.exe`. Keep the extracted folder together. The package includes the .NET runtime, AirPlay receiver and media libraries. AirPlay mirroring works offline. Android mirroring uses Microsoft's Windows Wireless Display feature; if Windows does not already have it, install it once from Windows Settings, which may require Windows Update.

The compact build bundles the English .NET resources and runtime into the executable. Windows extracts bundled native runtime files to the user's temporary directory when needed. The media folder remains beside the executable.

1. Connect the phone and PC to the same local network.
2. Start the receiver. PopCornAirplay checks and configures a firewall rule for its receiver on private networks and the local subnet. Windows may show a one-time administrator prompt when that rule needs to be created or updated; PopCornAirplay does not show a separate confirmation dialog.
3. On the phone, open Control Center → Screen Mirroring, select **PopCornAirplay** (or your custom receiver name) and enter the PIN if requested.
4. Rotate the phone to landscape. Enable screen rotation on the phone if necessary.

For Android, click **Connect Android**, then choose **Cast**, **Smart View** or **Wireless display** on the phone and select this PC. This uses Miracast and requires a Miracast-capable Android phone and Wi-Fi adapter. Google Pixel phones do not support Miracast. Windows shows the Android mirror in its own Wireless Display window, separate from PopCornAirplay's AirPlay video window. If that window enters fullscreen, press **Win+Shift+Enter** to switch back to a window. If the phone receives the keyboard shortcut, move the pointer to the top edge of the screen and click **Restore** in the revealed title bar.

The default requests HEVC up to 4K and 60 fps. The sender chooses the actual resolution and frame rate. Select 1080p at 60 or 30 fps if the network or PC cannot sustain the default. The video renderer uses Direct3D 11 for display scaling. A wired PC connection or a strong 5 GHz Wi-Fi connection can help reduce stutter.

Choose Windows Audio, DirectSound or automatic audio output before starting the receiver. Audio output failures trigger timed pipeline retries while the receiver stays available. If the receiver process exits unexpectedly, PopCornAirplay restarts it with an increasing delay and keeps advertising. If AirPlay connects without negotiating a media stream, the activity log shows a diagnostic hint. For Documents playback, try connecting through Control Center → Screen Mirroring before playing the video. Direct playback depends on the sender's protocol.

During direct HLS playback, Space or the media Play/Pause key toggles playback. Left and Right seek by ten seconds when the stream is seekable. The PopCornAirplay or video window must be focused. Screen Mirroring playback remains controlled on the phone.

If the PC changes networks or receives a new local address, PopCornAirplay restarts receiver discovery automatically. Both devices still need to be on the same local network without guest or client isolation. UxPlay also supports direct HLS playback from the YouTube iOS app. This requires internet access on the PC. Other apps may support screen mirroring while restricting direct video playback or protected content. DRM-protected services may block mirroring.

## Lyrics Play

Open **Lyrics Play** to follow AirPlay metadata, view album artwork and display time-synchronized lyrics. Online lookup uses LRCLIB, MusicBrainz and Cover Art Archive, with Apple Music search as an artwork fallback. Apple artwork is not stored on disk. Lyrics and artwork availability varies by track.

Lyrics Play applies the best available local or online match automatically. The icon in the upper right opens other editions; its match list includes a preview and confirmed choices are saved locally. Saved and exact matches load from `%LocalAppData%\PopCornAirplay\lyrics-cache` without an online search. Album artwork keeps its full aspect ratio and source resolution. Lyrics lines are centered and use the bundled Vazirmatn Persian font. The animated background follows the cover colors, and the live spectrum uses decoded audio. Synced lines scroll as playback advances.

The two-pane Now Playing page is inspired by the [Vibecode Apple Music Lyrics reference](https://www.vibecodeapp.com/templates/apple-music-lyrics). It stays inside the main PopCornAirplay window; use the back icon or Escape to return to the dashboard. Enhanced LRC word timestamps are used when available. For line-only LRC, word highlighting is estimated across each line. Direct playback transport controls are available for supported HLS sessions. AirPlay audio playback remains controlled by the sending device.

PopCornAirplay retains the last received track across a brief audio-to-screen-mirroring handoff while audio continues. Some mirroring sessions provide no track metadata. Titles containing artist prefixes and common file quality tags are searched in cleaned form. The best local match is applied immediately while online lookup continues.

After confirming a different match, Lyrics Play keeps that choice attached to the current AirPlay session. When timestamped audio output is available, PopCornAirplay follows the position reported by the active Windows audio sink and re-aligns after an audio interruption. Sender progress and the RTP clock remain fallbacks. If no source supplies song position, the lyric view waits without inventing a playback time. Timed LRC remains preferred. Untimed lyrics use estimated line timing and may not follow the vocal precisely.

Previously cached lyrics remain available offline. Ordinary lyrics lookup sends track metadata to online providers and does not upload audio.

The activity log reports track names and playback times when available. Times are labeled by source. Screen mirroring may supply no track metadata or playback position. Local DACP status requires the sender to advertise its remote-control service and may be unavailable on some AirPlay 2 sessions. Its session token stays on the local connection and is never logged.

## Build

Development builds require .NET 8 SDK, Python 3.9 or newer and MSYS2. Run `./setup-engine.ps1` to build the native receiver. The script can download portable MSYS2 when needed and requires internet access. Then run `./package-offline.ps1` to publish and archive a new offline package. See the script parameters for custom paths.

The source included in the package is under `source/`. UxPlay is based on commit 026f9ba0a59d41002958e32f594c50d4be12c687 and includes PopCornAirplay logging and orientation changes. PopCornAirplay and UxPlay are GPLv3. Component notices are in `licenses/` and `media/licenses/`. The MSYS2 package versions and source archive links are in `media/packages.json`.
