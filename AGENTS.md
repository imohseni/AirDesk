# Development guidance

## Project

PopCornAirplay is a Windows x64 WPF application in C# with a modified native UxPlay receiver in `vendor/UxPlay`. Read [ARCHITECTURE.md](ARCHITECTURE.md) and [DEVELOPMENT.md](DEVELOPMENT.md) before changing integration boundaries.

## Working on changes

- Keep changes focused and preserve user data in LocalAppData.
- Keep the native event protocol and C# parser compatible. Add tests for changes to event handling, timing or metadata.
- Treat AirPlay metadata and DACP as optional. Do not infer song position from the start of an audio stream.
- Never log session tokens, recognition API keys, private audio or user library contents.
- Keep online recognition opt-in. Preserve offline mirroring and local cache behavior.
- Preserve upstream license notices and document modifications to vendored code.
- Do not commit generated binaries, build trees, downloaded toolchains, caches or user settings.

## Verification

Run `dotnet run --project tests/LyricsTests -c Release` and `dotnet build PopCornAirplay/PopCornAirplay.csproj -c Release` for managed changes. Use `tests/LyricsUiSmoke` on an interactive Windows desktop for UI changes. For native changes, rebuild with `setup-engine.ps1` or the existing MSYS2 build and run the relevant tests. See DEVELOPMENT.md for packaging and limitations.

Report commands actually run and any remaining device-dependent checks.
