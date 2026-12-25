# Development

## Prerequisites

Use Windows x64, the .NET 8 SDK, Python 3.9 or newer and MSYS2 for native builds. The setup script can download a portable MSYS2 toolchain and install packages, requiring internet access. Review the script before running it.

## Build and run

The version 13 client and native helper use matching event names. Rebuild both before packaging. The icon is checked in. Run `./scripts/build-icon.ps1` on Windows to regenerate it after changing the vector artwork.

From the repository root in PowerShell

```powershell
.\setup-engine.ps1
dotnet build PopCornAirplay/PopCornAirplay.csproj -c Release
dotnet run --project PopCornAirplay/PopCornAirplay.csproj -c Release
```

The native build writes `engine/current` and records the MSYS2 root for development. Pass `-MsysRoot` to setup when using an existing installation. The app locates the development engine by walking up from its output directory.

## Tests

```powershell
dotnet run --project tests/LyricsTests -c Release
dotnet run --project tests/LyricsUiSmoke -c Release
```

The UI smoke test needs an interactive Windows desktop. Native probes require a built receiver and its runtime dependencies. `tests/dacp_receiver_probe.py` accepts the receiver executable and media directory as arguments and starts an isolated local test session. Do not run it while another receiver is active.

## Offline packaging

```powershell
.\package-offline.ps1
```

This publishes a self-contained Windows x64 executable, collects media dependencies and notices, includes source and creates a verified ZIP in `dist/`. Existing output paths are never overwritten. Use `-Output`, `-Archive` and `-MsysRoot` for custom paths. Packaging requires the native build and .NET runtime packs.

## Troubleshooting

Check Activity log for receiver errors and timing sources. PopCornAirplay checks the receiver's private-network firewall rule on start and restarts discovery when an active local address changes. Windows can still require administrator elevation the first time a rule is created or updated. Verify that both devices share a network without client isolation. If metadata is absent, use Search or a local music library. If song time is unavailable, use Align time. Physical AirPlay and network-switch compatibility require testing with a real sender and adapter.

For playback negotiation issues, the Activity log shows fixed AirPlay request labels and response codes. These diagnostics omit request URLs, headers and bodies. Direct AirPlay video depends on the sender's playback protocol. Screen Mirroring is an alternative when the sender does not provide a compatible direct stream.

Android mirroring uses the Windows Wireless Display optional feature. `Connect Android` activates the Windows Connect app; video is rendered in its separate OS window. If that window enters fullscreen, press **Win+Shift+Enter** to toggle it back to a window. If the Miracast session forwards keyboard input to the phone, move the pointer to the top edge to reveal the title bar and choose **Restore**. Install **Wireless Display** from Windows Settings if it is missing. This may require Windows Update. Miracast requires a supported Wi-Fi Direct adapter and a phone that still supports Miracast. Validate Android compatibility on physical hardware; this path does not feed media metadata into Lyrics Play.

PopCornAirplay's vendored UxPlay changes add fixed negotiation diagnostics, optional audio decode diagnostics and a Windows ALAC arrival-clock fallback when sender synchronization is delayed. A later sender clock replaces the temporary anchor. The PopCornAirplay ALAC path enables timestamped GStreamer output and emits a rendered position by comparing the active audio sink's playback-position query with the current packet PTS. The managed app prefers this output position so lyric timing follows queue and device latency changes through a transport interruption; sender progress and packet time remain fallbacks. Media pipeline errors keep the receiver event loop alive. Audio output retries use bounded exponential delays, and the managed app restarts an unexpectedly exited receiver with a capped delay. The managed app also selects the audio sink and displays a hint when a session records without a negotiated stream. These paths require physical sender testing for end-to-end validation.
