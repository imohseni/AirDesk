# Architecture

## Components

- `AirDesk/` contains the .NET 8 WPF interface, receiver process lifecycle, lyrics view, timing, local caches and optional online services.
- `vendor/UxPlay/` contains the GPLv3 native AirPlay receiver and AirDesk-specific changes. Its C/C++ code uses GStreamer for media and platform integration.
- Android Miracast is delegated to the Windows Wireless Display app through Windows' application activation API. Windows owns Miracast discovery, decoding and the separate display window; AirDesk does not parse that media stream or provide its metadata to Lyrics Play.
- `scripts/` assembles media dependencies, license notices, source files and the offline ZIP.
- `tests/` contains managed console tests, a WPF smoke test and native or protocol probes.

## Data flow

The WPF app launches UxPlay as a child process and reads line-oriented `AIRDESK_*` events from stdout. Native code emits media metadata, timing, signal and session events where available. Standard output also carries diagnostic messages. Session credentials are consumed privately and must never be logged.

The **Connect Android** action activates the Windows Wireless Display optional feature. It is a Miracast handoff, not a Google Cast receiver. The OS feature must be installed and the Windows Wi-Fi adapter and Android phone must support Miracast.

`DacpMonitor` can discover a sender's local remote-control service and poll playback status when the sender provides the necessary session headers. Screen mirroring may omit both metadata and song position. `PlaybackClock` uses reported positions or explicit audio/manual alignment, and estimates playback rate from successive reported positions when available. Audio packet arrival alone does not establish a song position.

Lyrics lookup ranks candidates, saves confirmed results locally and optionally matches a local Chromaprint library. AudD recognition is a separate opt-in network operation. The lyrics view uses decoded audio for visualization.

## Extension points

Add protocol parsing and timing tests in `tests/LyricsTests`. Keep native event changes and managed parsing in sync. Put new network integrations behind explicit user consent when they transmit audio or credentials. Update both READMEs when user-visible behavior changes.
