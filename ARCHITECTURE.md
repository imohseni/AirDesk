# Architecture

## Components

- `PopCornAirplay/` contains the .NET 8 WPF interface, receiver process lifecycle, lyrics view, timing, local caches and optional online services.
- `vendor/UxPlay/` contains the GPLv3 native AirPlay receiver and PopCornAirplay-specific changes. Its C/C++ code uses GStreamer for media and platform integration.
- Android Miracast is delegated to the Windows Wireless Display app through Windows' application activation API. Windows owns Miracast discovery, decoding and the separate display window; PopCornAirplay does not parse that media stream or provide its metadata to Lyrics Play.
- `scripts/` assembles media dependencies, license notices, source files and the offline ZIP.
- `tests/` contains managed console tests, a WPF smoke test and native or protocol probes.

## Data flow

Version 13 uses the same POPCORNAIRPLAY_ event prefix in the Windows client, the modified UxPlay renderer and the fingerprint helper. Ship these binaries together. The Windows build also adds the receiver name and application icon to the native video host. The original UxPlay copyright and licenses remain in the vendor tree.

On upgrade the app acquires the pre-v13 session lock and moves the previous local profile only if the new folder does not exist. Custom receiver names are preserved, with the original product prefix updated when present.

The WPF app launches UxPlay as a child process and reads line-oriented `POPCORNAIRPLAY_*` events from stdout. Native code emits media metadata, timing, signal and session events where available. Standard output also carries diagnostic messages. Session credentials are consumed privately and must never be logged.

`NetworkChange` monitors active Ethernet, Wi-Fi and PPP IPv4 addresses. PopCornAirplay restarts UxPlay after a debounced address or gateway change so mDNS discovery is recreated on the current network. At receiver start, it checks for a firewall rule scoped to the UxPlay executable, Private profile and local subnet; creating or updating that Windows rule can require one-time administrator elevation.

The **Connect Android** action activates the Windows Wireless Display optional feature. It is a Miracast handoff, not a Google Cast receiver. The OS feature must be installed and the Windows Wi-Fi adapter and Android phone must support Miracast.

`DacpMonitor` can discover a sender's local remote-control service and poll playback status when the sender provides the necessary session headers. Screen mirroring may omit both metadata and song position. `PlaybackClock` prefers DACP status, then a native position mapped from the active GStreamer audio sink, followed by AirPlay sender progress and the RTP clock. The native sink position is calculated by comparing the current packet timestamp with the sink's playback-position query, so queue and device latency changes are reflected after an interruption. Reported rates are estimated between updates. Audio packet arrival alone does not establish a song position.

Lyrics lookup ranks candidates, applies the best available result automatically, and saves it locally. The Matches action opens alternatives for an explicit user choice. It optionally matches a local Chromaprint library. AudD recognition is a separate opt-in network operation. The lyrics view uses decoded audio for visualization and embeds the Vazirmatn font under its OFL license.

## Extension points

Add protocol parsing and timing tests in `tests/LyricsTests`. Keep native event changes and managed parsing in sync. Put new network integrations behind explicit user consent when they transmit audio or credentials. Update both READMEs when user-visible behavior changes.
