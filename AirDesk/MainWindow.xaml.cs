using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Text.Json;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
namespace AirDesk;
public partial class MainWindow : Window
{
    private Process? receiver;
    private int playerState;
    private readonly PlaybackClock lyricsClock = new();
    private TrackInfo? lyricsTrack;
    private byte[]? lyricsCover;
    private LyricsWindow? lyricsWindow;
    private bool fingerprintTrack;
    private bool recognizedTrack, recognitionBusy, automaticRecognition;
    private string recognitionToken = "";
    private byte[]? latestClip;
    private byte[]? latestFingerprint;
    private double latestFingerprintStep;
    private long fingerprintStamp;
    private long clipStamp, lastRecognitionStamp, pendingStamp;
    private string? pendingToken;
    private int recognitionGeneration, automaticRequests;
    private readonly MusicRecognition recognition = new();
    private CancellationTokenSource? dacpSession;
    private bool dacpActive;
    private string? dacpIdentity;
    private readonly System.Windows.Threading.DispatcherTimer positionWatch = new() { Interval = TimeSpan.FromSeconds(12) };
    private int fingerprintGeneration, missedFingerprints;
    private readonly System.Windows.Threading.DispatcherTimer metadataGrace = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly System.Windows.Threading.DispatcherTimer metadataFallback = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly System.Windows.Threading.DispatcherTimer negotiationWatch = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly System.Windows.Threading.DispatcherTimer receiverRestart = new();
    private bool keepReceiverRunning;
    private int receiverRestartAttempts;
    private DateTime receiverStartedAt;
    private bool mediaNegotiated;
    private long lastAudioStamp, endStamp;
    private long lastPlaybackLog;
    private double lastLoggedPosition;
    private bool readingMetadata;
    private string logTitle = "", logArtist = "", logAlbum = "", logGenre = "";
    private static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirDesk", "settings.json");
    private record Settings(string Name, bool Pin, bool AutoFullscreen = true, int Quality = 0, int AudioOutput = 0);
    public MainWindow() {
        InitializeComponent();
        receiverRestart.Tick += (_, _) => {
            receiverRestart.Stop();
            if (keepReceiverRunning && receiver == null) StartReceiver(automaticRestart: true);
        };
        negotiationWatch.Tick += (_, _) => {
            negotiationWatch.Stop();
            if (receiver != null && !mediaNegotiated)
                Log("AirPlay connected but no media stream was negotiated. For Documents, try Control Center → Screen Mirroring → AirDesk, then play the video.");
        };
        metadataGrace.Tick += (_, _) => FinishMetadataGrace();
        metadataFallback.Tick += (_, _) => FinishMetadataFallback();
        positionWatch.Tick += (_, _) => {
            positionWatch.Stop();
            if (!lyricsClock.HasPosition && lyricsClock.HasAudio)
                Log("Song position unavailable from this AirPlay session. Use Lyrics Play → Align time to enter the phone's elapsed time.");
        };
        try {
            if (File.Exists(SettingsFile)) {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile));
                if (s != null) { NameBox.Text = s.Name; PinCheck.IsChecked = s.Pin; AutoFullscreenCheck.IsChecked = s.AutoFullscreen; QualityBox.SelectedIndex = s.Quality is >= 0 and <= 2 ? s.Quality : 0; AudioOutputBox.SelectedIndex = s.AudioOutput is >= 0 and <= 2 ? s.AudioOutput : 0; }
            }
        } catch (Exception ex) { Log(ex.Message); }
        Log("Ready. Start the receiver to advertise on your local network.");
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "media", "uxplay.exe"))) SetupButton.Visibility = Visibility.Collapsed;
    }
    private string? FindFile(string relative) {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) {
            var p = Path.Combine(d.FullName, relative); if (File.Exists(p)) return p;
        }
        return null;
    }
    private void ToggleReceiver(object sender, RoutedEventArgs e) {
        if (receiverRestart.IsEnabled) {
            receiverRestart.Stop();
            receiverRestartAttempts = 0;
            keepReceiverRunning = true;
            StartReceiver(automaticRestart: false);
            return;
        }
        if (receiver != null) { StopReceiver(); return; }
        receiverRestartAttempts = 0;
        keepReceiverRunning = true;
        StartReceiver(automaticRestart: false);
    }

    private void StartReceiver(bool automaticRestart) {
        var portableEngine = Path.Combine(AppContext.BaseDirectory, "media", "uxplay.exe");
        var engine = File.Exists(portableEngine) ? portableEngine : FindFile(@"engine\current\uxplay.exe") ?? FindFile(@"engine\uxplay.exe") ?? FindFile(@"vendor\UxPlay\build\uxplay.exe");
        if (engine == null) {
            Log("Engine missing. Set up the engine first.");
            if (automaticRestart) ScheduleReceiverRestart(); else SetupEngine(this, new RoutedEventArgs());
            return;
        }
        var name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)) { MessageBox.Show("Enter a valid receiver name."); return; }
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Settings(name, PinCheck.IsChecked == true, AutoFullscreenCheck.IsChecked == true, QualityBox.SelectedIndex, AudioOutputBox.SelectedIndex)));
            var info = new ProcessStartInfo(engine) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(engine)! };
            info.Environment["AIRDESK_PLAYER_CONTROL"] = "1";
            info.Environment["AIRDESK_HOST_WINDOW"] = "1";
            info.Environment["AIRDESK_LYRICS_EVENTS"] = "1";
            info.Environment["AIRDESK_DIAGNOSTICS"] = "1";
            info.Environment["AIRDESK_AUDIO_DIAGNOSTICS"] = "1";
            info.Environment["AIRDESK_VISUALIZER"] = "1";
            info.Environment["AIRDESK_FINGERPRINT"] = "1";
            info.Environment["AIRDESK_CLIPS"] = "1";
            ConfigureMediaEnvironment(info, engine);
            info.ArgumentList.Add("-n"); info.ArgumentList.Add(name); info.ArgumentList.Add("-nh");
            if (QualityBox.SelectedIndex == 0) info.ArgumentList.Add("-h265");
            else { info.ArgumentList.Add("-s"); info.ArgumentList.Add("1920x1080@60"); }
            info.ArgumentList.Add("-fps"); info.ArgumentList.Add(QualityBox.SelectedIndex == 2 ? "30" : "60");
            info.ArgumentList.Add("-hls");
            string audioSink = AudioOutputBox.SelectedIndex switch { 1 => "directsoundsink", 2 => "autoaudiosink", _ => "wasapisink" };
            info.ArgumentList.Add("-as"); info.ArgumentList.Add(audioSink);
            info.ArgumentList.Add("-vs"); info.ArgumentList.Add("d3d11videosink");
            if (PinCheck.IsChecked == true) info.ArgumentList.Add("-pin");
            if (AutoFullscreenCheck.IsChecked == true) {
                info.Environment["AIRDESK_AUTO_FULLSCREEN"] = "1";
            } else info.Environment.Remove("AIRDESK_AUTO_FULLSCREEN");
            var p = new Process { StartInfo = info, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, a) => {
                if (a.Data != null) Dispatcher.BeginInvoke(() => {
                    if (receiver != p) return;
                    if (a.Data == "AIRDESK_WINDOW_CLOSED") { StopReceiver(); Log("Video window closed. Receiver stopped."); }
                    else if (a.Data.StartsWith("AIRDESK_PLAYER ") && int.TryParse(a.Data.Substring(15), out var state)) SetPlayerState(state);
                    else if (HandleLyricsEvent(a.Data)) { }
                    else {
                        if (a.Data.StartsWith("AirDesk setup: session", StringComparison.Ordinal)) {
                            mediaNegotiated = false; negotiationWatch.Stop();
                        } else if (a.Data.StartsWith("AirDesk setup: stream=audio", StringComparison.Ordinal) ||
                                   a.Data.StartsWith("AirDesk setup: stream=video", StringComparison.Ordinal)) {
                            mediaNegotiated = true; negotiationWatch.Stop();
                        }
                        HandleMetadataLog(a.Data); Log(a.Data);
                    }
                });
            };
            p.ErrorDataReceived += (_, a) => { if (a.Data != null) Dispatcher.BeginInvoke(() => Log(a.Data)); };
            p.Exited += (_, _) => Dispatcher.BeginInvoke(() => {
                if (receiver == p) {
                    receiver = null; SetRunning(false); Log("Receiver exited.");
                    if (keepReceiverRunning) {
                        if (DateTime.UtcNow - receiverStartedAt > TimeSpan.FromMinutes(3)) receiverRestartAttempts = 0;
                        ScheduleReceiverRestart();
                    }
                }
                p.Dispose();
            });
            if (!p.Start()) throw new InvalidOperationException("Could not start receiver.");
            receiver = p; receiverStartedAt = DateTime.UtcNow;
            p.StandardInput.AutoFlush = true; p.BeginOutputReadLine(); p.BeginErrorReadLine();
            SetRunning(true); Log("Receiver started as " + name); Log("Audio output: " + audioSink);
            if (automaticRestart) Log("Receiver recovered and is advertising again. Reconnect from the phone if needed.");
        } catch (Exception ex) {
            Log(ex.Message);
            if (automaticRestart) ScheduleReceiverRestart();
            else MessageBox.Show(ex.Message, "Receiver error");
        }
    }

    private void ScheduleReceiverRestart() {
        if (!keepReceiverRunning || receiverRestart.IsEnabled) return;
        var delay = ReceiverRecoveryPolicy.DelayForAttempt(receiverRestartAttempts++);
        receiverRestart.Interval = delay;
        SetRunning(false);
        StatusText.Text = "Receiver recovering";
        StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E8B75A"));
        StartButton.Content = "Retry receiver now";
        Log($"Receiver will retry in {delay.TotalSeconds:0} seconds (attempt {receiverRestartAttempts}).");
        receiverRestart.Start();
    }
    internal static void ConfigureMediaEnvironment(ProcessStartInfo info, string engine) {
            var media = Path.GetDirectoryName(engine)!;
            if (Directory.Exists(Path.Combine(media, "lib", "gstreamer-1.0"))) {
                var bin = Path.Combine(media, "bin");
                info.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
                info.Environment["GST_PLUGIN_SYSTEM_PATH_1_0"] = Path.Combine(media, "lib", "gstreamer-1.0");
                info.Environment["GST_PLUGIN_PATH_1_0"] = "";
                info.Environment["GST_PLUGIN_SCANNER_1_0"] = Path.Combine(bin, "gst-plugin-scanner.exe");
                info.Environment["GIO_EXTRA_MODULES"] = Path.Combine(media, "lib", "gio", "modules");
                info.Environment["SSL_CERT_FILE"] = Path.Combine(media, "etc", "ssl", "certs", "ca-bundle.crt");
                var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirDesk", "gstreamer");
                Directory.CreateDirectory(cache);
                var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(media))).Substring(0, 16);
                info.Environment["GST_REGISTRY_1_0"] = Path.Combine(cache, "registry-" + key + ".bin");
            } else {
                var runtimeFile = Path.Combine(Path.GetDirectoryName(engine)!, "runtime.txt");
                var msys = File.Exists(runtimeFile) ? File.ReadAllText(runtimeFile).Trim() : Environment.GetEnvironmentVariable("AIRDESK_MSYS_ROOT") ?? @"C:\msys64";
                var bin = Path.Combine(msys, "ucrt64", "bin");
                if (Directory.Exists(bin)) info.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            }
    }
    internal string? FingerprintHelper() {
        var portable = Path.Combine(AppContext.BaseDirectory, "media", "airdesk-fingerprint.exe");
        return File.Exists(portable) ? portable : FindFile(@"engine\current\airdesk-fingerprint.exe");
    }
    private void SetRunning(bool running) {
        StatusText.Text = running ? "Receiver running" : "Receiver stopped";
        StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(running ? "#63DDCA" : "#8296A9"));
        StartButton.Content = running ? "Stop receiver" : "Start receiver";
        NameBox.IsEnabled = PinCheck.IsEnabled = AutoFullscreenCheck.IsEnabled = QualityBox.IsEnabled = AudioOutputBox.IsEnabled = !running;
        if (!running) SetPlayerState(0);
        if (!running) { negotiationWatch.Stop(); mediaNegotiated = false; metadataGrace.Stop(); metadataFallback.Stop(); readingMetadata = false; ClearLyricsSession(); }
    }
    private void ClearLyricsSession() {
        dacpSession?.Cancel(); dacpSession = null; dacpActive = false; dacpIdentity = null; positionWatch.Stop();
        lastPlaybackLog = 0; lastLoggedPosition = 0;
        recognitionGeneration++; recognizedTrack = false; recognitionBusy = false; automaticRequests = 0;
        lastRecognitionStamp = clipStamp = pendingStamp = 0; pendingToken = null;
        if (latestClip != null) Array.Clear(latestClip); latestClip = null;
        latestFingerprint = null; fingerprintStamp = 0;
        fingerprintGeneration++; fingerprintTrack = false; missedFingerprints = 0; lastAudioStamp = endStamp = 0;
        lyricsClock.Stop(); lyricsTrack = null; lyricsCover = null; lyricsWindow?.SetLiveTrack(null, null);
    }
    private void FinishMetadataGrace() {
        metadataGrace.Stop();
        if (lastAudioStamp > endStamp && Stopwatch.GetElapsedTime(lastAudioStamp).TotalSeconds < 3) return;
        ClearLyricsSession();
    }
    private void FinishMetadataFallback() {
        metadataFallback.Stop(); readingMetadata = false;
        if (logTitle.Length > 0) ApplyLiveTrack(new TrackInfo(logTitle, logArtist, logAlbum, logGenre));
    }
    private void ApplyLiveTrack(TrackInfo track, string source = "AirPlay") {
        if (string.IsNullOrWhiteSpace(track.Title)) return;
        metadataGrace.Stop();
        if (lyricsTrack is TrackInfo old && string.Equals(old.Title, track.Title, StringComparison.OrdinalIgnoreCase) &&
            (string.IsNullOrWhiteSpace(old.Artist) || string.IsNullOrWhiteSpace(track.Artist) ||
             string.Equals(old.Artist, track.Artist, StringComparison.OrdinalIgnoreCase))) {
            track = track with { Artist = string.IsNullOrWhiteSpace(track.Artist) ? old.Artist : track.Artist,
                Album = string.IsNullOrWhiteSpace(track.Album) ? old.Album : track.Album,
                Genre = string.IsNullOrWhiteSpace(track.Genre) ? old.Genre : track.Genre };
            if (track == old) { recognizedTrack = false; return; }
            lyricsTrack = track; lyricsWindow?.SetLiveTrack(track, lyricsCover); recognizedTrack = false; return;
        }
        recognitionGeneration++; recognizedTrack = false;
        fingerprintGeneration++; fingerprintTrack = false; missedFingerprints = 0;
        if (lyricsTrack != null || lyricsClock.IsStopped) { lyricsCover = null; lyricsClock.Reset(); }
        lyricsTrack = track; lyricsWindow?.SetLiveTrack(track, lyricsCover);
        LogTrack(track, source);
    }
    internal void LogTrack(TrackInfo track, string source) {
        string Clean(string value) => new(value.Where(c => !char.IsControl(c)).Take(200).ToArray());
        Log($"Track ({source}): {Clean(track.Title)}" + (string.IsNullOrWhiteSpace(track.Artist) ? "" : $" · {Clean(track.Artist)}"));
    }
    internal void LogTrackAlignment(double seconds) {
        Log($"Playback (manually aligned): {(int)seconds / 60}:{(int)seconds % 60:00}");
    }
    private void LogPlayback(bool force = false) {
        if (!lyricsClock.HasPosition) return;
        double position = lyricsClock.Position;
        long now = Stopwatch.GetTimestamp();
        bool seek = lastPlaybackLog != 0 && Math.Abs(position - lastLoggedPosition - Stopwatch.GetElapsedTime(lastPlaybackLog).TotalSeconds) > 3;
        if (!force && lastPlaybackLog != 0 && !seek && Stopwatch.GetElapsedTime(lastPlaybackLog).TotalSeconds < 5) return;
        string source = lyricsClock.IsRemote ? (lyricsClock.IsRemotePaused ? "AirPlay remote, paused" : "AirPlay remote")
            : lyricsClock.IsReference ? "audio match" : lyricsClock.IsEstimated ? "manually aligned" : "AirPlay";
        string Format(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";
        string length = lyricsClock.Duration > 0 ? " / " + Format(lyricsClock.Duration) : "";
        Log($"Playback ({source}): {Format(position)}{length}");
        lastPlaybackLog = now; lastLoggedPosition = position;
    }
    // Older receivers can emit the readable metadata block without a structured event.
    private void HandleMetadataLog(string line) {
        if (line.Contains("Audio Metadata", StringComparison.Ordinal)) {
            readingMetadata = true; logTitle = logArtist = logAlbum = logGenre = ""; metadataFallback.Stop(); return;
        }
        if (!readingMetadata) return;
        string value = line.Trim();
        if (value.StartsWith("Title:", StringComparison.OrdinalIgnoreCase)) logTitle = value[6..].Trim();
        else if (value.StartsWith("Artist:", StringComparison.OrdinalIgnoreCase)) logArtist = value[7..].Trim();
        else if (value.StartsWith("Album:", StringComparison.OrdinalIgnoreCase)) logAlbum = value[6..].Trim();
        else if (value.StartsWith("Genre:", StringComparison.OrdinalIgnoreCase)) logGenre = value[6..].Trim();
        if (logTitle.Length > 0) { metadataFallback.Stop(); metadataFallback.Start(); }
    }
    private static string DecodeField(string value) => value == "-" ? "" : Encoding.UTF8.GetString(Convert.FromBase64String(value));
    private bool HandleLyricsEvent(string line) {
        if (!line.StartsWith("AIRDESK_", StringComparison.Ordinal)) return false;
        try {
            if (line.StartsWith("AIRDESK_REQUEST ", StringComparison.Ordinal)) {
                Log("AirPlay request: " + line[16..]); return true;
            }
            if (line.StartsWith("AIRDESK_STAGE ", StringComparison.Ordinal)) {
                if (AirPlayStage.TryParse(line, out var stage)) {
                    Log($"AirPlay negotiation: {stage.Method} {stage.Route} → {stage.Status}");
                    if (stage.Method == "RECORD" && stage.Status == 200 && !mediaNegotiated) {
                        negotiationWatch.Stop(); negotiationWatch.Start();
                    } else if (stage.Method == "POST" && stage.Route == "/play" && stage.Status == 200) {
                        mediaNegotiated = true; negotiationWatch.Stop();
                    } else if (stage.Method == "TEARDOWN") {
                        mediaNegotiated = false; negotiationWatch.Stop();
                    }
                }
                return true;
            }
            if (line.StartsWith("AIRDESK_DACP ", StringComparison.Ordinal)) {
                var session = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (session.Length == 4 && IPAddress.TryParse(session[1], out var peer)) StartDacp(peer, session[2], session[3]);
                return true; // Never write the session credential to the activity log.
            }
            if (line.StartsWith("AIRDESK_CLIP ", StringComparison.Ordinal)) {
                var clip = Convert.FromBase64String(line[13..]);
                if (clip.Length == MusicRecognition.ClipBytes) ReceiveClip(clip);
                else Array.Clear(clip);
                return true;
            }
            if (line == "AIRDESK_SIGNAL 1" || line == "AIRDESK_SIGNAL 0") {
                lyricsClock.SetSignal(line.EndsWith("1", StringComparison.Ordinal)); return true;
            }
            if (line == "AIRDESK_AUDIO_ACTIVE") {
                bool firstAudio = lastAudioStamp == 0;
                lastAudioStamp = Stopwatch.GetTimestamp(); lyricsClock.AudioActive();
                if (firstAudio) positionWatch.Start();
                if (firstAudio && lyricsTrack == null) Log("Audio is streaming. Track title and song position have not been supplied.");
                LogPlayback();
                if (lyricsTrack == null) lyricsWindow?.SetAudioWithoutMetadata();
                return true;
            }
            if (line.StartsWith("AIRDESK_BANDS ", StringComparison.Ordinal)) {
                if (lyricsWindow != null) lyricsWindow.SetBands(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray());
                return true;
            }
            if (line == "AIRDESK_TRACK_END") {
                // AirPlay often closes the audio connection when switching to screen mirroring.
                // Keep the last metadata while the replacement stream starts.
                if (readingMetadata && logTitle.Length > 0) FinishMetadataFallback();
                endStamp = Stopwatch.GetTimestamp(); metadataGrace.Stop(); metadataGrace.Start(); return true;
            }
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 5 && parts[0] == "AIRDESK_TRACK") {
                readingMetadata = false; metadataFallback.Stop();
                var track = new TrackInfo(DecodeField(parts[1]), DecodeField(parts[2]), DecodeField(parts[3]), DecodeField(parts[4]));
                ApplyLiveTrack(track);
                return true;
            }
            if (parts.Length is 2 or 3 && parts[0] == "AIRDESK_FINGERPRINT") {
                var fp = Convert.FromBase64String(parts[1]);
                if (parts.Length == 3 && long.TryParse(parts[2], out long micros) && micros is > 0 and <= 1000000) {
                    latestFingerprint = fp; latestFingerprintStep = micros / 1000000.0; fingerprintStamp = Stopwatch.GetTimestamp();
                }
                if ((FingerprintLibrary.Shared.Exists || FingerprintLibrary.Recognized.Exists) &&
                    (lyricsTrack == null || fingerprintTrack || recognizedTrack || string.IsNullOrWhiteSpace(lyricsTrack.Artist)))
                    _ = IdentifyFingerprintAsync(fp, ++fingerprintGeneration);
                return true;
            }
            if (parts.Length == 2 && parts[0] == "AIRDESK_ART") {
                var art = Convert.FromBase64String(parts[1]);
                if (LyricsService.IsImage(art)) { lyricsCover = art; lyricsWindow?.SetLiveCover(art); }
                return true;
            }
            if (parts.Length == 3 && (parts[0] == "AIRDESK_CLOCK" || parts[0] == "AIRDESK_POSITION") &&
                long.TryParse(parts[1], out var ms) && long.TryParse(parts[2], out var duration)) {
                if (!dacpActive) {
                    if (parts[0] == "AIRDESK_CLOCK") lyricsClock.SetReportedPosition(ms / 1000.0, duration / 1000.0);
                    else lyricsClock.SetPosition(ms / 1000.0, duration / 1000.0);
                }
                LogPlayback(parts[0] == "AIRDESK_POSITION"); return true;
            }
        } catch (FormatException) { return true; }
        return false;
    }
    private void StartDacp(IPAddress peer, string id, string token) {
        string identity = $"{peer}|{id}|{token}";
        if (dacpIdentity == identity && dacpSession != null) return;
        dacpSession?.Cancel();
        dacpIdentity = identity;
        var session = dacpSession = new CancellationTokenSource();
        var ct = session.Token;
        _ = MonitorDacpAsync(peer, id, token, session, ct);
    }
    private async Task MonitorDacpAsync(IPAddress peer, string id, string token, CancellationTokenSource session, CancellationToken ct) {
        try {
            await new DacpMonitor().RunAsync(peer, id, token, status => {
                if (dacpSession != session) return;
                if (status.Track is TrackInfo track && track != lyricsTrack) ApplyLiveTrack(track, "AirPlay remote");
                if (status.Position is double pos && status.Duration is double length && status.Playing is bool playing) {
                    dacpActive = true; lyricsClock.SetRemotePosition(pos, length, playing); LogPlayback();
                } else if (dacpActive) { dacpActive = false; lyricsClock.InvalidateRemotePosition(); }
            }, available => {
                if (dacpSession != session) return;
                if (!available && dacpActive) { dacpActive = false; lyricsClock.InvalidateRemotePosition(); }
                Log(available ? "AirPlay remote status connected." : "AirPlay remote status unavailable; using received metadata when available.");
            }, ct);
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { if (dacpSession == session) { dacpSession = null; dacpIdentity = null; } session.Dispose(); }
    }
    internal void ConfigureRecognition(Window owner) {
        var dialog = new RecognitionDialog(recognitionToken, automaticRecognition) { Owner = owner };
        if (dialog.ShowDialog() != true) return;
        recognitionToken = dialog.Token; automaticRecognition = dialog.Automatic;
        pendingToken = null;
        if (dialog.RequestNow) {
            if (receiver == null) { RecognitionStatus("Start the receiver and play audio first."); return; }
            string token = recognitionToken.Length == 0 ? "test" : recognitionToken;
            if (latestClip != null && Stopwatch.GetElapsedTime(clipStamp).TotalSeconds < 20)
                _ = RecognizeAsync(latestClip, clipStamp, token, requested: true);
            else {
                pendingToken = token; pendingStamp = Stopwatch.GetTimestamp();
                RecognitionStatus("Waiting for a 12-second audio sample. Keep the phone playing.");
                _ = WaitForRecognitionClipAsync(pendingStamp);
            }
        } else RecognitionStatus(automaticRecognition ? "Automatic identification enabled for this session." : "Online audio identification is off.");
    }
    private async Task WaitForRecognitionClipAsync(long stamp) {
        await Task.Delay(TimeSpan.FromSeconds(35));
        if (pendingToken == null || pendingStamp != stamp) return;
        pendingToken = null;
        RecognitionStatus("No complete audio sample received. Check that AirPlay audio is playing and try Identify again.");
    }
    private void RecognitionStatus(string status) => lyricsWindow?.SetRecognitionStatus(status);
    private void ReceiveClip(byte[] clip) {
        if (latestClip != null) Array.Clear(latestClip);
        latestClip = clip; clipStamp = Stopwatch.GetTimestamp();
        if (pendingToken != null) {
            string token = pendingToken; pendingToken = null;
            if (Stopwatch.GetElapsedTime(pendingStamp).TotalSeconds < 35) { _ = RecognizeAsync(clip, clipStamp, token, requested: true); return; }
        }
        if (automaticRecognition && recognitionToken.Length > 0 && (lyricsTrack == null || recognizedTrack) &&
            automaticRequests < 10 && !recognitionBusy &&
            (lastRecognitionStamp == 0 || Stopwatch.GetElapsedTime(lastRecognitionStamp).TotalSeconds >= 90)) {
            automaticRequests++; _ = RecognizeAsync(clip, clipStamp, recognitionToken);
        }
    }
    private async Task RecognizeAsync(byte[] clip, long stamp, string token, bool requested = false) {
        if (recognitionBusy) { RecognitionStatus("An identification request is already running."); return; }
        var currentReceiver = receiver; int generation = recognitionGeneration;
        byte[]? sampleFingerprint = latestFingerprint; double sampleStep = latestFingerprintStep; long sampleStamp = fingerprintStamp;
        recognitionBusy = true; lastRecognitionStamp = Stopwatch.GetTimestamp();
        RecognitionStatus("Identifying the current audio sample…");
        try {
            var match = await recognition.IdentifyAsync(clip, token, CancellationToken.None);
            if (receiver != currentReceiver || generation != recognitionGeneration) return;
            if (match == null) { RecognitionStatus("No audio match. Try again during a clear part of the song."); return; }
            double elapsed = Stopwatch.GetElapsedTime(stamp).TotalSeconds;
            if (elapsed > 35 || !lyricsClock.HasAudio) { RecognitionStatus("Audio changed or stopped. Identify again during playback."); return; }
            if (lyricsTrack != match.Track) {
                lyricsTrack = match.Track; lyricsCover = null; recognizedTrack = true;
                if (!requested) lyricsWindow?.SetLiveTrack(lyricsTrack, null);
                LogTrack(match.Track, "online audio identification");
            } else recognizedTrack = true;
            if (requested) lyricsWindow?.ShowIdentifiedTrack(match.Track);
            if (match.Position is double position) lyricsClock.SetReferencePosition(position + MusicRecognition.ClipSeconds + elapsed);
            LogPlayback(true);
            if (sampleFingerprint == null || Math.Abs((sampleStamp - stamp) / (double)Stopwatch.Frequency) >= 2) {
                sampleFingerprint = latestFingerprint; sampleStep = latestFingerprintStep; sampleStamp = fingerprintStamp;
            }
            if (match.Position is double start && sampleFingerprint != null &&
                Math.Abs((sampleStamp - stamp) / (double)Stopwatch.Frequency) < 2) {
                try { await FingerprintLibrary.Recognized.RememberAsync(match.Track, start, sampleStep, sampleFingerprint); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log("Could not save the local audio match."); }
            }
            RecognitionStatus(match.Position.HasValue ? "Audio identified. Lyrics will follow the matched playback time."
                : "Audio identified. Use Align time to set the phone's elapsed time.");
        } catch (RecognitionServiceException ex) {
            if (receiver == currentReceiver && generation == recognitionGeneration) RecognitionStatus(ex.Message);
        } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException) {
            if (receiver == currentReceiver && generation == recognitionGeneration)
                RecognitionStatus("Identification unavailable. Check the token, connection and AudD limits.");
        } finally { if (receiver == currentReceiver) recognitionBusy = false; }
    }
    private async Task IdentifyFingerprintAsync(byte[] fingerprint, int generation) {
        try {
            var match = await FingerprintLibrary.Shared.MatchAsync(fingerprint, CancellationToken.None);
            if (match == null && FingerprintLibrary.Recognized.Exists)
                match = await FingerprintLibrary.Recognized.MatchAsync(fingerprint, CancellationToken.None);
            if (generation != fingerprintGeneration || receiver == null) return;
            if (match == null) {
                if (fingerprintTrack && !recognizedTrack && ++missedFingerprints >= 2) {
                    fingerprintTrack = false; lyricsTrack = null; lyricsCover = null; lyricsClock.Reset();
                    lyricsWindow?.SetLiveTrack(null, null);
                }
                return;
            }
            missedFingerprints = 0;
            if (lyricsTrack != match.Entry.Track) {
                lyricsTrack = match.Entry.Track; lyricsCover = null;
                lyricsWindow?.SetLiveTrack(lyricsTrack, null);
                LogTrack(match.Entry.Track, "local audio match");
            }
            fingerprintTrack = true; recognizedTrack = match.Entry.Excerpt;
            if (match.Entry.Excerpt) lyricsClock.SetReferencePosition(match.Position);
            else lyricsClock.SetPosition(match.Position, match.Entry.Duration);
            lyricsClock.AudioActive();
            LogPlayback();
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { Log("Local music identification unavailable."); }
    }
    private void OpenLyrics(object sender, RoutedEventArgs e) {
        if (lyricsWindow != null) { lyricsWindow.Activate(); return; }
        lyricsWindow = new LyricsWindow(lyricsClock) { Owner = this };
        lyricsWindow.SetTransportState(playerState);
        lyricsWindow.Closed += (_, _) => lyricsWindow = null;
        lyricsWindow.SetLiveTrack(lyricsTrack, lyricsCover);
        lyricsWindow.Show();
        if (lyricsTrack == null && lyricsClock.HasAudio) lyricsWindow.SetAudioWithoutMetadata();
    }
    private void SetPlayerState(int state) {
        playerState = state;
        lyricsWindow?.SetTransportState(state);
        bool active = state is >= 1 and <= 3;
        BackButton.IsEnabled = PlayButton.IsEnabled = ForwardButton.IsEnabled = active;
        PlayerStatus.Text = state switch {
            1 => "Playing · Space to pause · ← / → to seek",
            2 => "Paused · Space to resume · ← / → to seek",
            3 => "Loading direct video…",
            _ => "Direct HLS only. Mirroring is controlled on the phone."
        };
    }
    private void PlayerCommand(string command) {
        if (playerState == 0 || receiver == null) return;
        try {
            if (!receiver.HasExited) receiver.StandardInput.WriteLine(command);
        } catch (Exception ex) { Log(ex.Message); }
    }
    internal void LyricsTransport(string command) => PlayerCommand(command);
    private void TogglePlayback(object sender, RoutedEventArgs e) => PlayerCommand("toggle");
    private void SeekBackward(object sender, RoutedEventArgs e) => PlayerCommand("back");
    private void SeekForward(object sender, RoutedEventArgs e) => PlayerCommand("forward");
    private void OnPreviewKeyDown(object sender, KeyEventArgs e) {
        if (playerState == 0 || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None ||
            Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem) return;
        string? command = e.Key switch {
            Key.Space or Key.MediaPlayPause => "toggle",
            Key.Left => "back",
            Key.Right => "forward",
            _ => null
        };
        if (command == null) return;
        e.Handled = true;
        PlayerCommand(command);
    }
    private void StopReceiver() {
        keepReceiverRunning = false;
        receiverRestart.Stop();
        var p = receiver; receiver = null;
        try { if (p != null && !p.HasExited) p.Kill(true); } catch (Exception ex) { Log(ex.Message); }
        SetRunning(false);
    }
    private void ConnectAndroid(object sender, RoutedEventArgs e) {
        if (WirelessDisplayLauncher.TryLaunch(out var error)) {
            Log("Windows Wireless Display opened. On Android, choose Cast, Smart View or Wireless display; the mirrored screen appears in the Windows receiver window.");
            return;
        }

        Log("Windows Wireless Display could not start: " + error);
        var choice = MessageBox.Show(
            "Windows Wireless Display is not installed or could not start. Install the Wireless Display optional feature in Windows Settings, then try again. Installation may require Windows Update. The PC Wi-Fi adapter and Android phone must support Miracast.\n\nOpen Windows Optional Features now?",
            "Android Miracast setup", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (choice != MessageBoxResult.Yes) return;
        try {
            Process.Start(new ProcessStartInfo("ms-settings:optionalfeatures") { UseShellExecute = true });
        } catch (Exception ex) { Log("Could not open Windows Optional Features: " + ex.Message); }
    }
    internal void StopForConflictingVersion() => StopReceiver();
    private async void AllowNetworkAccess(object sender, RoutedEventArgs e) {
        var engine = Path.Combine(AppContext.BaseDirectory, "media", "uxplay.exe");
        if (!File.Exists(engine)) {
            MessageBox.Show("The portable receiver was not found beside AirDesk.");
            return;
        }
        if (MessageBox.Show("Allow this receiver through Windows Firewall on private networks for devices on the local subnet? Windows will request administrator approval.",
            "Network access", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "netsh.exe")) {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden
            };
            foreach (var arg in new[] { "advfirewall", "firewall", "add", "rule", "name=AirDesk private LAN",
                "dir=in", "action=allow", "enable=yes", "profile=private", "remoteip=localsubnet", "program=" + engine })
                info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start firewall configuration.");
            await process.WaitForExitAsync();
            Log(process.ExitCode == 0 ? "Private LAN firewall rule added for this receiver." : "Firewall configuration failed (" + process.ExitCode + ").");
        } catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) {
            Log("Firewall configuration cancelled.");
        } catch (Exception ex) { Log(ex.Message); }
    }
    private void SetupEngine(object sender, RoutedEventArgs e) {
        var script = FindFile("setup-engine.ps1");
        if (script == null) { MessageBox.Show("Run setup-engine.ps1 from the project folder."); return; }
        if (MessageBox.Show("Setup downloads portable MSYS2 and the media packages needed to build the receiver. Continue?", "Set up engine", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try { Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true, ArgumentList = { "-NoExit", "-ExecutionPolicy", "Bypass", "-File", script } }); }
        catch (Exception ex) { Log(ex.Message); }
    }
    private void Log(string message) { LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {message}{Environment.NewLine}"); LogBox.ScrollToEnd(); }
    private void ClearLog(object sender, RoutedEventArgs e) => LogBox.Clear();
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e) => StopReceiver();
}
