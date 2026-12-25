using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
namespace PopCornAirplay;
public partial class MainWindow : Window
{
    private Process? receiver;
    private int playerState;
    private readonly PlaybackClock lyricsClock = new();
    private TrackInfo? lyricsTrack;
    private byte[]? lyricsCover;
    private LyricsPage? lyricsPage;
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
    private bool senderPositionSeen;
    private bool renderedPositionSeen;
    private string playbackPositionSource = "AirPlay RTP fallback";
    private readonly System.Windows.Threading.DispatcherTimer positionWatch = new() { Interval = TimeSpan.FromSeconds(12) };
    private int fingerprintGeneration, missedFingerprints;
    private readonly System.Windows.Threading.DispatcherTimer metadataGrace = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly System.Windows.Threading.DispatcherTimer metadataFallback = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly System.Windows.Threading.DispatcherTimer negotiationWatch = new() { Interval = TimeSpan.FromSeconds(10) };
    private readonly System.Windows.Threading.DispatcherTimer receiverRestart = new();
    private readonly System.Windows.Threading.DispatcherTimer networkChangeWatch = new() { Interval = TimeSpan.FromSeconds(2) };
    private string networkAddressSnapshot = "";
    private string receiverNetworkSnapshot = "";
    private bool keepReceiverRunning;
    private bool receiverStartPending, firewallSetupAttempted, networkRestartPending;
    private int receiverRestartAttempts;
    private DateTime receiverStartedAt;
    private bool mediaNegotiated;
    private long lastAudioStamp, endStamp;
    private long lastPlaybackLog;
    private double lastLoggedPosition;
    private bool readingMetadata;
    private string logTitle = "", logArtist = "", logAlbum = "", logGenre = "";
    private bool fullscreen = true;
    private WindowState stateBeforeFullscreen = WindowState.Normal;
    private static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PopCornAirplay", "settings.json");
    private record Settings(string Name, bool Pin, bool AutoFullscreen = true, int Quality = 0, int AudioOutput = 0);
    public MainWindow() {
        InitializeComponent();
        networkAddressSnapshot = ReadNetworkAddressSnapshot();
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        lyricsPage = new LyricsPage(lyricsClock);
        LyricsHost.Content = lyricsPage;
        lyricsPage.BackRequested += (_, _) => ReturnHomeFromLyrics();
        receiverRestart.Tick += (_, _) => {
            receiverRestart.Stop();
            if (keepReceiverRunning && receiver == null) _ = StartReceiverAsync(automaticRestart: true);
        };
        networkChangeWatch.Tick += (_, _) => {
            networkChangeWatch.Stop();
            _ = RestartReceiverAfterNetworkChangeAsync();
        };
        negotiationWatch.Tick += (_, _) => {
            negotiationWatch.Stop();
            if (receiver != null && !mediaNegotiated)
                Log($"AirPlay connected but no media stream was negotiated. For Documents, try Control Center → Screen Mirroring → {NameBox.Text}, then play the video.");
        };
        metadataGrace.Tick += (_, _) => FinishMetadataGrace();
        metadataFallback.Tick += (_, _) => FinishMetadataFallback();
        positionWatch.Tick += (_, _) => {
            positionWatch.Stop();
            if (!lyricsClock.HasPosition && lyricsClock.HasAudio)
                Log("Song position unavailable from this AirPlay session. Lyrics will wait for a reported position.");
        };
        try {
            if (File.Exists(SettingsFile)) {
                var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile));
                if (s != null) { NameBox.Text = ProductIdentity.ReceiverName(s.Name); PinCheck.IsChecked = s.Pin; AutoFullscreenCheck.IsChecked = s.AutoFullscreen; QualityBox.SelectedIndex = s.Quality is >= 0 and <= 2 ? s.Quality : 0; AudioOutputBox.SelectedIndex = s.AudioOutput is >= 0 and <= 2 ? s.AudioOutput : 0; }
            }
        } catch (Exception ex) { Log(ex.Message); }
        Log("Ready. Start the receiver to advertise on your local network.");
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, "media", "uxplay.exe"))) SetupButton.Visibility = Visibility.Collapsed;
    }
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (ShowActivated) WindowState = WindowState.Maximized;
        else { WindowStyle = WindowStyle.SingleBorderWindow; ResizeMode = ResizeMode.CanResize; fullscreen = false; }
        ApplyResponsiveLayout();
        StartButton.Focus();
    }
    private void OnResponsiveSizeChanged(object sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();
    private void ApplyResponsiveLayout()
    {
        if (!IsInitialized) return;
        double availableWidth = ResponsiveViewport.ActualWidth > 0 ? ResponsiveViewport.ActualWidth : ActualWidth;
        double availableHeight = ResponsiveViewport.ActualHeight > 0 ? ResponsiveViewport.ActualHeight : ActualHeight;
        bool compact = availableWidth < 1180 || availableHeight < 700;
        bool shortWindow = availableHeight < 850;
        bool lyricsOnly = LyricsHost.Visibility == Visibility.Visible;

        ShellFrame.Margin = compact ? new Thickness(16, 10, 16, 8) : shortWindow ? new Thickness(32, 16, 32, 12) : new Thickness(44, 24, 44, 20);
        HeaderRow.Height = lyricsOnly ? new GridLength(0) : new GridLength(compact ? 60 : shortWindow ? 72 : 82);
        FooterRow.Height = lyricsOnly || compact ? new GridLength(0) : new GridLength(shortWindow ? 26 : 34);
        TopRail.Visibility = lyricsOnly ? Visibility.Collapsed : Visibility.Visible;
        MainFooter.Visibility = lyricsOnly || compact ? Visibility.Collapsed : Visibility.Visible;

        BrandMark.Width = BrandMark.Height = compact ? 42 : 58;
        BrandMark.CornerRadius = new CornerRadius(compact ? 14 : 19);
        BrandMark.Margin = new Thickness(0, 0, compact ? 9 : 16, 0);
        BrandTagline.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        BrandTitle.FontSize = availableWidth < 950 ? 17 : compact ? 21 : 28;
        foreach (var button in new[] { HomeNavButton, SettingsNavButton, ActivityNavButton }) {
            button.MinWidth = compact ? 76 : 116;
            button.MinHeight = button.Height = compact ? 42 : 54;
            button.FontSize = compact ? 10 : 13;
            button.Padding = compact ? new Thickness(8, 6, 8, 6) : new Thickness(20, 10, 20, 10);
            button.Margin = compact ? new Thickness(2, 0, 2, 0) : new Thickness(5, 0, 5, 0);
        }
        StatusPill.Padding = compact ? new Thickness(10, 7, 10, 7) : new Thickness(18, 12, 18, 12);
        StatusPill.Margin = new Thickness(0, 0, compact ? 7 : 12, 0);
        StatusDot.Width = StatusDot.Height = compact ? 8 : 11;
        StatusDot.Margin = new Thickness(0, 0, compact ? 6 : 10, 0);
        StatusText.FontSize = compact ? 10 : 14;
        CloseButton.MinHeight = CloseButton.Width = CloseButton.Height = compact ? 40 : 54;
        CloseButton.FontSize = compact ? 23 : 30;

        HomeCardsRow.Height = compact ? new GridLength(112) : new GridLength(shortWindow ? 150 : 176);
        HeroContentGrid.Margin = compact ? new Thickness(24, 14, 24, 14) : shortWindow ? new Thickness(40, 24, 36, 24) : new Thickness(54, 40, 44, 40);
        HeroBadge.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        HeroQualityBadge.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        HeroTitle.FontSize = compact ? 34 : shortWindow ? 46 : 54;
        HeroTitle.LineHeight = compact ? 38 : shortWindow ? 52 : 61;
        HeroDescription.FontSize = compact ? 14 : shortWindow ? 18 : 20;
        HeroDescription.LineHeight = compact ? 19 : shortWindow ? 25 : 29;
        HeroDescription.Margin = compact ? new Thickness(0, 8, 8, 14) : shortWindow ? new Thickness(0, 10, 16, 16) : new Thickness(0, 15, 20, 25);
        HeroArtViewport.Width = compact ? 285 : shortWindow ? 440 : 535;
        HeroArtViewport.Height = compact ? 198 : shortWindow ? 305 : 370;
        StartButton.Width = compact ? 155 : shortWindow ? 230 : 248;
        StartButton.Height = compact ? 54 : shortWindow ? 66 : 76;
        StartButton.Padding = compact ? new Thickness(12, 6, 12, 6) : shortWindow ? new Thickness(16, 8, 16, 8) : new Thickness(20, 10, 20, 10);
        StartButtonLabel.FontSize = compact ? 13 : shortWindow ? 16 : 17;
        StartButtonIcon.Width = compact ? 14 : shortWindow ? 16 : 17;
        ConnectAndroidButton.Width = compact ? 190 : shortWindow ? 210 : 226;
        ConnectAndroidButton.Height = compact ? 54 : shortWindow ? 66 : 76;
        ConnectAndroidButton.Padding = compact ? new Thickness(10, 5, 10, 5) : shortWindow ? new Thickness(12, 7, 12, 7) : new Thickness(16, 9, 16, 9);
        ConnectAndroidButton.Margin = new Thickness(compact ? 8 : 14, 0, 0, 0);
        AndroidButtonCaption.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;

        LyricsCardTitle.FontSize = compact ? 18 : 19;
        LyricsCardDetail.Visibility = Visibility.Visible;
        PlayerStatus.FontSize = compact ? 12 : 15;
        PlayerHint.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SettingsCardDetail.Visibility = Visibility.Visible;
        BackButton.Width = PlayButton.Width = ForwardButton.Width = compact ? 40 : 70;
        BackButton.Height = PlayButton.Height = ForwardButton.Height = compact ? 42 : 58;
        PlayButton.Margin = compact ? new Thickness(4, 0, 4, 0) : new Thickness(9, 0, 9, 0);

        if (compact) {
            HomeCardsGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            HomeCardsGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            HomeCardsGrid.ColumnDefinitions[2].Width = new GridLength(0);
            HomeCardsGrid.ColumnDefinitions[3].Width = new GridLength(0);
            NowPlayingCard.Visibility = RemoteControlCard.Visibility = Visibility.Collapsed;
            Grid.SetColumn(LyricsCardButton, 0);
            Grid.SetColumn(SettingsCardButton, 1);
            LyricsCardButton.Padding = SettingsCardButton.Padding = new Thickness(14, 10, 14, 10);
            LyricsCardButton.Margin = new Thickness(0, 0, 8, 0);
        } else {
            HomeCardsGrid.ColumnDefinitions[0].Width = new GridLength(1.1, GridUnitType.Star);
            HomeCardsGrid.ColumnDefinitions[1].Width = new GridLength(1.2, GridUnitType.Star);
            HomeCardsGrid.ColumnDefinitions[2].Width = new GridLength(1.2, GridUnitType.Star);
            HomeCardsGrid.ColumnDefinitions[3].Width = new GridLength(1.2, GridUnitType.Star);
            NowPlayingCard.Visibility = RemoteControlCard.Visibility = Visibility.Visible;
            Grid.SetColumn(LyricsCardButton, 0);
            Grid.SetColumn(SettingsCardButton, 3);
            LyricsCardButton.Padding = SettingsCardButton.Padding = new Thickness(20, 14, 20, 14);
            LyricsCardButton.Margin = new Thickness(0, 0, 12, 0);
        }

        SettingsTitle.FontSize = ActivityTitle.FontSize = compact ? 30 : 42;
        SettingsSubtitle.FontSize = ActivitySubtitle.FontSize = compact ? 14 : 18;
        SettingsHeading.Margin = ActivityHeading.Margin = compact ? new Thickness(0, 0, 0, 12) : new Thickness(0, 0, 0, 18);
        ReceiverSettingsTitle.FontSize = compact ? 24 : 28;
        ConnectionsTitle.FontSize = compact ? 23 : 27;
        LogBox.FontSize = compact ? 13 : 15;
        LogBox.Padding = compact ? new Thickness(12) : new Thickness(18);
        SettingsCards.MinHeight = compact ? 0 : Math.Max(0, SettingsScroll.ViewportHeight);

        if (compact) {
            SettingsPrimaryColumn.Width = new GridLength(1, GridUnitType.Star);
            SettingsColumnGap.Width = new GridLength(0);
            SettingsSecondaryColumn.Width = new GridLength(0);
            SettingsMainRow.Height = GridLength.Auto;
            SettingsGapRow.Height = new GridLength(14);
            SettingsConnectionsRow.Height = GridLength.Auto;
            Grid.SetColumn(ConnectionsColumn, 0);
            Grid.SetRow(ConnectionsColumn, 2);
            Grid.SetRowSpan(ConnectionsColumn, 1);
        } else {
            SettingsPrimaryColumn.Width = new GridLength(1.08, GridUnitType.Star);
            SettingsColumnGap.Width = new GridLength(22);
            SettingsSecondaryColumn.Width = new GridLength(.92, GridUnitType.Star);
            SettingsMainRow.Height = new GridLength(1, GridUnitType.Star);
            SettingsGapRow.Height = new GridLength(18);
            SettingsConnectionsRow.Height = GridLength.Auto;
            Grid.SetColumn(ConnectionsColumn, 2);
            Grid.SetRow(ConnectionsColumn, 0);
            Grid.SetRowSpan(ConnectionsColumn, 3);
        }
    }
    private void ShowHome(object sender, RoutedEventArgs e) => SetPage(HomePage, HomeNavButton);
    private void ShowSettings(object sender, RoutedEventArgs e) => SetPage(SettingsPage, SettingsNavButton);
    private void ShowActivity(object sender, RoutedEventArgs e) => SetPage(ActivityPage, ActivityNavButton);
    internal void ReturnHomeFromLyrics() => SetPage(HomePage, HomeNavButton);
    private void SetPage(UIElement page, Button? nav)
    {
        HomePage.Visibility = SettingsPage.Visibility = ActivityPage.Visibility = LyricsHost.Visibility = Visibility.Collapsed;
        page.Visibility = Visibility.Visible;
        HomeNavButton.Background = nav == HomeNavButton ? new SolidColorBrush(Color.FromRgb(23, 63, 72)) : new SolidColorBrush(Color.FromRgb(17, 28, 43));
        SettingsNavButton.Background = nav == SettingsNavButton ? new SolidColorBrush(Color.FromRgb(23, 63, 72)) : new SolidColorBrush(Color.FromRgb(17, 28, 43));
        ActivityNavButton.Background = nav == ActivityNavButton ? new SolidColorBrush(Color.FromRgb(23, 63, 72)) : new SolidColorBrush(Color.FromRgb(17, 28, 43));
        ApplyResponsiveLayout();
        if (nav != null) nav.Focus();
    }
    private void CloseApp(object sender, RoutedEventArgs e) => Close();
    private string? FindFile(string relative) {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent) {
            var p = Path.Combine(d.FullName, relative); if (File.Exists(p)) return p;
        }
        return null;
    }
    private void ToggleReceiver(object sender, RoutedEventArgs e) {
        if (receiverStartPending) return;
        if (receiverRestart.IsEnabled) {
            receiverRestart.Stop();
            receiverRestartAttempts = 0;
            keepReceiverRunning = true;
            _ = StartReceiverAsync(automaticRestart: false);
            return;
        }
        if (receiver != null) { StopReceiver(); return; }
        receiverRestartAttempts = 0;
        keepReceiverRunning = true;
        _ = StartReceiverAsync(automaticRestart: false);
    }

    private async Task StartReceiverAsync(bool automaticRestart) {
        if (receiverStartPending || receiver != null) return;
        receiverStartPending = true;
        StartButton.IsEnabled = false;
        try {
            var portableEngine = Path.Combine(AppContext.BaseDirectory, "media", "uxplay.exe");
            var engine = File.Exists(portableEngine) ? portableEngine : FindFile(@"engine\current\uxplay.exe") ?? FindFile(@"engine\uxplay.exe") ?? FindFile(@"vendor\UxPlay\build\uxplay.exe");
            if (engine == null) {
                Log("Engine missing. Set up the engine first.");
                if (automaticRestart) ScheduleReceiverRestart(); else SetupEngine(this, new RoutedEventArgs());
                return;
            }
            var name = NameBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl)) { MessageBox.Show("Enter a valid receiver name."); return; }
            var availableNetwork = ReadNetworkAddressSnapshot();
            if (string.IsNullOrEmpty(availableNetwork)) {
                networkAddressSnapshot = availableNetwork;
                SetRunning(false);
                StatusText.Text = "WAITING FOR LOCAL NETWORK";
                Log("No active local IPv4 network. PopCornAirplay will start advertising when a network becomes available.");
                return;
            }
            StatusText.Text = "PREPARING LOCAL NETWORK";
            await EnsurePrivateFirewallRuleAsync(engine);
            if (!keepReceiverRunning) return;
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Settings(name, PinCheck.IsChecked == true, AutoFullscreenCheck.IsChecked == true, QualityBox.SelectedIndex, AudioOutputBox.SelectedIndex)));
            var info = new ProcessStartInfo(engine) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8, WorkingDirectory = Path.GetDirectoryName(engine)! };
            info.Environment["POPCORNAIRPLAY_PLAYER_CONTROL"] = "1";
            info.Environment["POPCORNAIRPLAY_HOST_WINDOW"] = "1";
            info.Environment["POPCORNAIRPLAY_LYRICS_EVENTS"] = "1";
            info.Environment["POPCORNAIRPLAY_DIAGNOSTICS"] = "1";
            info.Environment["POPCORNAIRPLAY_AUDIO_DIAGNOSTICS"] = "1";
            info.Environment["POPCORNAIRPLAY_VISUALIZER"] = "1";
            info.Environment["POPCORNAIRPLAY_FINGERPRINT"] = "1";
            info.Environment["POPCORNAIRPLAY_CLIPS"] = "1";
            ConfigureMediaEnvironment(info, engine);
            info.ArgumentList.Add("-n"); info.ArgumentList.Add(name); info.ArgumentList.Add("-nh");
            if (QualityBox.SelectedIndex == 0) info.ArgumentList.Add("-h265");
            else { info.ArgumentList.Add("-s"); info.ArgumentList.Add("1920x1080@60"); }
            info.ArgumentList.Add("-fps"); info.ArgumentList.Add(QualityBox.SelectedIndex == 2 ? "30" : "60");
            info.ArgumentList.Add("-hls");
            string audioSink = AudioOutputBox.SelectedIndex switch { 1 => "directsoundsink", 2 => "autoaudiosink", _ => "wasapisink" };
            info.ArgumentList.Add("-as"); info.ArgumentList.Add(audioSink);
            // Clock ALAC output from its sender timestamps so the native renderer can
            // report the position currently presented by the selected Windows sink.
            info.ArgumentList.Add("-async");
            info.ArgumentList.Add("-vs"); info.ArgumentList.Add("d3d11videosink");
            if (PinCheck.IsChecked == true) info.ArgumentList.Add("-pin");
            if (AutoFullscreenCheck.IsChecked == true) {
                info.Environment["POPCORNAIRPLAY_AUTO_FULLSCREEN"] = "1";
            } else info.Environment.Remove("POPCORNAIRPLAY_AUTO_FULLSCREEN");
            var p = new Process { StartInfo = info, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, a) => {
                if (a.Data != null) Dispatcher.BeginInvoke(() => {
                    if (receiver != p) return;
                    if (a.Data == "POPCORNAIRPLAY_WINDOW_CLOSED") { StopReceiver(); Log("Video window closed. Receiver stopped."); }
                    else if (a.Data.StartsWith("POPCORNAIRPLAY_PLAYER ", StringComparison.Ordinal) &&
                             int.TryParse(a.Data.AsSpan("POPCORNAIRPLAY_PLAYER ".Length), out var state)) SetPlayerState(state);
                    else if (HandleLyricsEvent(a.Data)) { }
                    else {
                        if (a.Data.StartsWith("PopCornAirplay setup: session", StringComparison.Ordinal)) {
                            mediaNegotiated = false; negotiationWatch.Stop();
                        } else if (a.Data.StartsWith("PopCornAirplay setup: stream=audio", StringComparison.Ordinal) ||
                                   a.Data.StartsWith("PopCornAirplay setup: stream=video", StringComparison.Ordinal)) {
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
            var startNetwork = ReadNetworkAddressSnapshot();
            if (string.IsNullOrEmpty(startNetwork)) {
                p.Dispose();
                SetRunning(false);
                StatusText.Text = "WAITING FOR LOCAL NETWORK";
                Log("The local network disconnected before the receiver could start. Waiting for it to return.");
                return;
            }
            if (!p.Start()) throw new InvalidOperationException("Could not start receiver.");
            receiver = p; receiverStartedAt = DateTime.UtcNow; receiverNetworkSnapshot = startNetwork;
            p.StandardInput.AutoFlush = true; p.BeginOutputReadLine(); p.BeginErrorReadLine();
            SetRunning(true); Log("Receiver started as " + name); Log("Audio output: " + audioSink);
            if (automaticRestart) Log("Receiver recovered and is advertising again. Reconnect from the phone if needed.");
        } catch (Exception ex) {
            Log(ex.Message);
            if (automaticRestart) ScheduleReceiverRestart();
            else MessageBox.Show(ex.Message, "Receiver error");
        } finally {
            receiverStartPending = false;
            if (StartButton != null) StartButton.IsEnabled = true;
            if (networkRestartPending) {
                networkRestartPending = false;
                networkChangeWatch.Stop();
                networkChangeWatch.Start();
            }
        }
    }

    private static string ReadNetworkAddressSnapshot() {
        try {
            var entries = new List<NetworkAddressEntry>();
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces()) {
                if (adapter.OperationalStatus != OperationalStatus.Up ||
                    adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ppp))
                    continue;
                var properties = adapter.GetIPProperties();
                var gateways = properties.GatewayAddresses
                    .Select(gateway => gateway.Address)
                    .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.Any.Equals(address))
                    .Select(address => address.ToString())
                    .OrderBy(address => address, StringComparer.OrdinalIgnoreCase);
                var gatewayList = string.Join(",", gateways);
                foreach (var unicast in properties.UnicastAddresses) {
                    var address = unicast.Address;
                    if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address) ||
                        address.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                        continue;
                    entries.Add(new NetworkAddressEntry(adapter.Id, address.ToString(), unicast.PrefixLength, gatewayList));
                }
            }
            return ReceiverNetworkPolicy.Snapshot(entries);
        } catch (NetworkInformationException) { return ""; }
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e) => QueueNetworkSnapshotCheck();
    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e) => QueueNetworkSnapshotCheck();

    private void QueueNetworkSnapshotCheck() {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(() => {
            if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
            var current = ReadNetworkAddressSnapshot();
            if (!ReceiverNetworkPolicy.ShouldRestart(networkAddressSnapshot, current, keepReceiverRunning)) {
                networkAddressSnapshot = current;
                return;
            }
            networkAddressSnapshot = current;
            networkChangeWatch.Stop();
            networkChangeWatch.Start();
        });
    }

    private async Task RestartReceiverAfterNetworkChangeAsync() {
        if (!keepReceiverRunning) return;
        var current = ReadNetworkAddressSnapshot();
        networkAddressSnapshot = current;
        if (receiverStartPending) {
            if (!StringComparer.Ordinal.Equals(current, receiverNetworkSnapshot)) networkRestartPending = true;
            return;
        }
        receiverRestart.Stop();
        receiverRestartAttempts = 0;
        if (string.IsNullOrEmpty(current)) {
            StopReceiverForNetworkChange();
            StatusText.Text = "WAITING FOR LOCAL NETWORK";
            Log("Local network disconnected. Receiver is waiting and will restart when an adapter gets a new address.");
            return;
        }
        if (StringComparer.Ordinal.Equals(current, receiverNetworkSnapshot) && receiver != null) return;
        if (receiver != null) {
            StopReceiverForNetworkChange();
            Log("Network address changed. Restarting AirPlay discovery on the current network.");
        } else {
            Log("Local network is available. Starting AirPlay discovery.");
        }
        await StartReceiverAsync(automaticRestart: true);
    }

    private void StopReceiverForNetworkChange() {
        var process = receiver;
        receiver = null;
        try { if (process != null && !process.HasExited) process.Kill(true); }
        catch (Exception ex) { Log("Could not stop the old receiver during network change: " + ex.Message); }
        SetRunning(false);
    }

    private async Task EnsurePrivateFirewallRuleAsync(string engine) {
        try {
            if (await HasMatchingPrivateFirewallRuleAsync(engine)) {
                Log("Private LAN firewall rule is ready.");
                return;
            }
        } catch (Exception ex) {
            Log("Could not inspect the private LAN firewall rule: " + ex.Message);
        }
        if (firewallSetupAttempted) {
            Log("Windows Firewall still needs a private-LAN rule. Receiver discovery may be blocked.");
            return;
        }
        firewallSetupAttempted = true;
        try {
            string path = engine.Replace("'", "''", StringComparison.Ordinal);
            string script = "$ErrorActionPreference='Stop'; Get-NetFirewallRule -DisplayName 'PopCornAirplay private LAN' -ErrorAction SilentlyContinue | Remove-NetFirewallRule; " +
                "New-NetFirewallRule -DisplayName 'PopCornAirplay private LAN' -Group 'PopCornAirplay' -Program '" + path +
                "' -Direction Inbound -Action Allow -Profile Private -RemoteAddress LocalSubnet -Enabled True | Out-Null";
            var info = new ProcessStartInfo("powershell.exe") {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-NonInteractive");
            info.ArgumentList.Add("-ExecutionPolicy");
            info.ArgumentList.Add("Bypass");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add(script);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start private LAN firewall setup.");
            await process.WaitForExitAsync();
            Log(process.ExitCode == 0
                ? "Private LAN firewall rule added for this receiver."
                : "Windows Firewall rule setup failed (" + process.ExitCode + "). Receiver discovery may be blocked.");
        } catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) {
            Log("Windows cancelled administrator elevation. PopCornAirplay will continue, but Firewall may block phone discovery.");
        } catch (Exception ex) {
            Log("Private LAN firewall setup failed: " + ex.Message);
        }
    }

    private static async Task<bool> HasMatchingPrivateFirewallRuleAsync(string engine) {
        string path = engine.Replace("'", "''", StringComparison.Ordinal);
        string script = "$r=Get-NetFirewallRule -DisplayName 'PopCornAirplay private LAN' -ErrorAction SilentlyContinue; " +
            "foreach($x in $r){$a=$x|Get-NetFirewallApplicationFilter; $f=$x|Get-NetFirewallAddressFilter; " +
            "if($x.Enabled -eq 'True' -and $x.Direction -eq 'Inbound' -and $x.Action -eq 'Allow' -and " +
            "($x.Profile.ToString() -match 'Private') -and $a.Program -ieq '" + path +
            "' -and @($f.RemoteAddress) -contains 'LocalSubnet'){exit 0}}; exit 1";
        var info = new ProcessStartInfo("powershell.exe") {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add("-NonInteractive");
        info.ArgumentList.Add("-ExecutionPolicy");
        info.ArgumentList.Add("Bypass");
        info.ArgumentList.Add("-Command");
        info.ArgumentList.Add(script);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Could not inspect Windows Firewall rules.");
        await process.WaitForExitAsync();
        return process.ExitCode == 0;
    }

    private void ScheduleReceiverRestart() {
        if (!keepReceiverRunning || receiverRestart.IsEnabled) return;
        var delay = ReceiverRecoveryPolicy.DelayForAttempt(receiverRestartAttempts++);
        receiverRestart.Interval = delay;
        SetRunning(false);
        StatusText.Text = "Receiver recovering";
        StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E8B75A"));
        StartButtonLabel.Text = "RETRY RECEIVER";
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
                var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PopCornAirplay", "gstreamer");
                Directory.CreateDirectory(cache);
                var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(media))).Substring(0, 16);
                info.Environment["GST_REGISTRY_1_0"] = Path.Combine(cache, "registry-" + key + ".bin");
            } else {
                var runtimeFile = Path.Combine(Path.GetDirectoryName(engine)!, "runtime.txt");
                var msys = File.Exists(runtimeFile) ? File.ReadAllText(runtimeFile).Trim() : Environment.GetEnvironmentVariable("POPCORNAIRPLAY_MSYS_ROOT") ?? @"C:\msys64";
                var bin = Path.Combine(Path.GetFullPath(msys, media), "ucrt64", "bin");
                if (Directory.Exists(bin)) info.Environment["PATH"] = bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            }
    }
    internal string? FingerprintHelper() {
        var portable = Path.Combine(AppContext.BaseDirectory, "media", "popcornairplay-fingerprint.exe");
        return File.Exists(portable) ? portable : FindFile(@"engine\current\popcornairplay-fingerprint.exe");
    }
    private void SetRunning(bool running) {
        StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(running ? "#63DDCA" : "#8296A9"));
        StartButtonLabel.Text = running ? "STOP AIRPLAY" : "START AIRPLAY";
        StatusText.Text = running ? "AIRPLAY IS LIVE" : "READY TO CONNECT";
        StartButtonIcon.Data = Geometry.Parse(running ? "M 3,3 L 17,3 L 17,17 L 3,17 Z" : "M 2,1 L 16,10 L 2,19 Z");
        StartButton.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(running ? "#EE887A" : "#72E6D6"));
        StartButton.BorderBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(running ? "#FFC0B4" : "#A5F5E9"));
        AutomationProperties.SetName(StartButton, running ? "Stop AirPlay receiver" : "Start AirPlay receiver");
        ToolTipService.SetToolTip(StartButton, running ? "Stop AirPlay receiver" : "Start AirPlay receiver");
        StatusPill.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(running ? "#12382F" : "#121F2C"));
        NameBox.IsEnabled = PinCheck.IsEnabled = AutoFullscreenCheck.IsEnabled = QualityBox.IsEnabled = AudioOutputBox.IsEnabled = !running;
        if (!running) SetPlayerState(0);
        if (!running) { negotiationWatch.Stop(); mediaNegotiated = false; metadataGrace.Stop(); metadataFallback.Stop(); readingMetadata = false; ClearLyricsSession(); }
    }
    private void ClearLyricsSession() {
        dacpSession?.Cancel(); dacpSession = null; dacpActive = false; dacpIdentity = null; positionWatch.Stop();
        senderPositionSeen = renderedPositionSeen = false; playbackPositionSource = "AirPlay RTP fallback";
        lastPlaybackLog = 0; lastLoggedPosition = 0;
        recognitionGeneration++; recognizedTrack = false; recognitionBusy = false; automaticRequests = 0;
        lastRecognitionStamp = clipStamp = pendingStamp = 0; pendingToken = null;
        if (latestClip != null) Array.Clear(latestClip); latestClip = null;
        latestFingerprint = null; fingerprintStamp = 0;
        fingerprintGeneration++; fingerprintTrack = false; missedFingerprints = 0; lastAudioStamp = endStamp = 0;
        lyricsClock.Stop(); lyricsTrack = null; lyricsCover = null; lyricsPage?.SetLiveTrack(null, null);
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
            lyricsTrack = track; lyricsPage?.SetLiveTrack(track, lyricsCover); recognizedTrack = false; return;
        }
        recognitionGeneration++; recognizedTrack = false;
        fingerprintGeneration++; fingerprintTrack = false; missedFingerprints = 0;
        if (lyricsTrack != null || lyricsClock.IsStopped) { lyricsCover = null; lyricsClock.Reset(); }
        lyricsTrack = track; lyricsPage?.SetLiveTrack(track, lyricsCover);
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
            : lyricsClock.IsReference ? "audio match" : lyricsClock.IsEstimated ? "manually aligned" : playbackPositionSource;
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
        if (!line.StartsWith("POPCORNAIRPLAY_", StringComparison.Ordinal)) return false;
        try {
            if (line.StartsWith("POPCORNAIRPLAY_REQUEST ", StringComparison.Ordinal)) {
                Log("AirPlay request: " + line["POPCORNAIRPLAY_REQUEST ".Length..]); return true;
            }
            if (line.StartsWith("POPCORNAIRPLAY_STAGE ", StringComparison.Ordinal)) {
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
            if (line.StartsWith("POPCORNAIRPLAY_DACP ", StringComparison.Ordinal)) {
                var session = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (session.Length == 4 && IPAddress.TryParse(session[1], out var peer)) StartDacp(peer, session[2], session[3]);
                return true; // Never write the session credential to the activity log.
            }
            if (line.StartsWith("POPCORNAIRPLAY_CLIP ", StringComparison.Ordinal)) {
                var clip = Convert.FromBase64String(line["POPCORNAIRPLAY_CLIP ".Length..]);
                if (clip.Length == MusicRecognition.ClipBytes) ReceiveClip(clip);
                else Array.Clear(clip);
                return true;
            }
            if (line == "POPCORNAIRPLAY_SIGNAL 1" || line == "POPCORNAIRPLAY_SIGNAL 0") {
                lyricsClock.SetSignal(line.EndsWith("1", StringComparison.Ordinal)); return true;
            }
            if (line == "POPCORNAIRPLAY_AUDIO_ACTIVE") {
                bool firstAudio = lastAudioStamp == 0;
                lastAudioStamp = Stopwatch.GetTimestamp(); lyricsClock.AudioActive();
                if (firstAudio) positionWatch.Start();
                if (firstAudio && lyricsTrack == null) Log("Audio is streaming. Track title and song position have not been supplied.");
                LogPlayback();
                if (lyricsTrack == null) lyricsPage?.SetAudioWithoutMetadata();
                return true;
            }
            if (line.StartsWith("POPCORNAIRPLAY_BANDS ", StringComparison.Ordinal)) {
                lyricsPage?.SetBands(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray());
                return true;
            }
            if (line == "POPCORNAIRPLAY_TRACK_END") {
                // AirPlay often closes the audio connection when switching to screen mirroring.
                // Keep the last metadata while the replacement stream starts.
                if (readingMetadata && logTitle.Length > 0) FinishMetadataFallback();
                endStamp = Stopwatch.GetTimestamp(); metadataGrace.Stop(); metadataGrace.Start(); return true;
            }
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 5 && parts[0] == "POPCORNAIRPLAY_TRACK") {
                readingMetadata = false; metadataFallback.Stop();
                var track = new TrackInfo(DecodeField(parts[1]), DecodeField(parts[2]), DecodeField(parts[3]), DecodeField(parts[4]));
                ApplyLiveTrack(track);
                return true;
            }
            if (parts.Length is 2 or 3 && parts[0] == "POPCORNAIRPLAY_FINGERPRINT") {
                var fp = Convert.FromBase64String(parts[1]);
                if (parts.Length == 3 && long.TryParse(parts[2], out long micros) && micros is > 0 and <= 1000000) {
                    latestFingerprint = fp; latestFingerprintStep = micros / 1000000.0; fingerprintStamp = Stopwatch.GetTimestamp();
                }
                if ((FingerprintLibrary.Shared.Exists || FingerprintLibrary.Recognized.Exists) &&
                    (lyricsTrack == null || fingerprintTrack || recognizedTrack || string.IsNullOrWhiteSpace(lyricsTrack.Artist)))
                    _ = IdentifyFingerprintAsync(fp, ++fingerprintGeneration);
                return true;
            }
            if (parts.Length == 2 && parts[0] == "POPCORNAIRPLAY_ART") {
                var art = Convert.FromBase64String(parts[1]);
                if (LyricsService.IsImage(art)) { lyricsCover = art; lyricsPage?.SetLiveCover(art); }
                return true;
            }
            if (parts.Length == 3 && parts[0] == "POPCORNAIRPLAY_RENDERED_POSITION" &&
                long.TryParse(parts[1], out var renderedMs) && long.TryParse(parts[2], out var renderedDuration)) {
                renderedPositionSeen = true;
                if (!dacpActive) {
                    playbackPositionSource = "AirPlay rendered output";
                    lyricsClock.SetReportedPosition(renderedMs / 1000.0, renderedDuration / 1000.0);
                }
                LogPlayback(); return true;
            }
            if (parts.Length == 3 && (parts[0] == "POPCORNAIRPLAY_CLOCK" || parts[0] == "POPCORNAIRPLAY_POSITION") &&
                long.TryParse(parts[1], out var ms) && long.TryParse(parts[2], out var duration)) {
                if (parts[0] == "POPCORNAIRPLAY_POSITION") {
                    // This is the sender's playback progress. Keep it as a fallback until
                    // the native renderer can report the active output sink's position.
                    senderPositionSeen = true;
                    if (!dacpActive && !renderedPositionSeen) {
                        playbackPositionSource = "AirPlay sender progress";
                        lyricsClock.SetReportedPosition(ms / 1000.0, duration / 1000.0);
                    }
                } else if (!dacpActive && !senderPositionSeen && !renderedPositionSeen) {
                    playbackPositionSource = "AirPlay RTP fallback";
                    lyricsClock.SetReportedPosition(ms / 1000.0, duration / 1000.0);
                }
                LogPlayback(parts[0] == "POPCORNAIRPLAY_POSITION"); return true;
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
    private void RecognitionStatus(string status) => lyricsPage?.SetRecognitionStatus(status);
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
                if (!requested) lyricsPage?.SetLiveTrack(lyricsTrack, null);
                LogTrack(match.Track, "online audio identification");
            } else recognizedTrack = true;
            if (requested) lyricsPage?.ShowIdentifiedTrack(match.Track);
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
                    lyricsPage?.SetLiveTrack(null, null);
                }
                return;
            }
            missedFingerprints = 0;
            if (lyricsTrack != match.Entry.Track) {
                lyricsTrack = match.Entry.Track; lyricsCover = null;
                lyricsPage?.SetLiveTrack(lyricsTrack, null);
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
        SetPage(LyricsHost, null);
        lyricsPage?.SetTransportState(playerState);
        lyricsPage?.SetLiveTrack(lyricsTrack, lyricsCover);
        if (lyricsTrack == null && lyricsClock.HasAudio) lyricsPage?.SetAudioWithoutMetadata();
        lyricsPage?.FocusBackButton();
    }
    private void SetPlayerState(int state) {
        playerState = state;
        lyricsPage?.SetTransportState(state);
        bool active = state is >= 1 and <= 3;
        BackButton.IsEnabled = PlayButton.IsEnabled = ForwardButton.IsEnabled = active;
        bool playing = state == 1;
        MainPlayIcon.Data = Geometry.Parse(playing
            ? "M 2,3 L 8,3 L 8,17 L 2,17 Z M 11,3 L 17,3 L 17,17 L 11,17 Z"
            : "M 2,1 L 16,10 L 2,19 Z");
        AutomationProperties.SetName(PlayButton, playing ? "Pause playback" : "Resume playback");
        ToolTipService.SetToolTip(PlayButton, playing ? "Pause playback" : "Resume playback");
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
        if (e.Key == Key.Enter && !e.IsRepeat && Keyboard.Modifiers == ModifierKeys.None) {
            if (Keyboard.FocusedElement is Button button && button.IsEnabled) {
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button)); e.Handled = true; return;
            }
            if (Keyboard.FocusedElement is CheckBox check && check.IsEnabled) {
                check.IsChecked = check.IsChecked != true; e.Handled = true; return;
            }
        }
        if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; return; }
        if (e.Key == Key.Escape) {
            if (SettingsPage.Visibility == Visibility.Visible || ActivityPage.Visibility == Visibility.Visible || LyricsHost.Visibility == Visibility.Visible) { SetPage(HomePage, HomeNavButton); e.Handled = true; }
            else if (fullscreen) { ToggleFullscreen(); e.Handled = true; }
            return;
        }
        if (playerState == 0 || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None ||
            Keyboard.FocusedElement is ButtonBase or TextBoxBase or ComboBox or ComboBoxItem or Slider or ListBoxItem) return;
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
    private void ToggleFullscreen()
    {
        if (fullscreen) {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = stateBeforeFullscreen;
            fullscreen = false;
        } else {
            stateBeforeFullscreen = WindowState;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            fullscreen = true;
        }
    }
    private void StopReceiver() {
        keepReceiverRunning = false;
        receiverRestart.Stop();
        networkChangeWatch.Stop();
        networkRestartPending = false;
        var p = receiver; receiver = null;
        try { if (p != null && !p.HasExited) p.Kill(true); } catch (Exception ex) { Log(ex.Message); }
        SetRunning(false);
    }
    private void ConnectAndroid(object sender, RoutedEventArgs e) {
        if (WirelessDisplayLauncher.TryLaunch(out var error)) {
            Log("Windows Wireless Display opened. On Android, choose Cast, Smart View or Wireless display. To leave its fullscreen mode, press Win+Shift+Enter; if keys go to the phone, move the pointer to the top edge and click Restore.");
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
    private void SetupEngine(object sender, RoutedEventArgs e) {
        var script = FindFile("setup-engine.ps1");
        if (script == null) { MessageBox.Show("Run setup-engine.ps1 from the project folder."); return; }
        if (MessageBox.Show("Setup downloads portable MSYS2 and the media packages needed to build the receiver. Continue?", "Set up engine", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        try { Process.Start(new ProcessStartInfo("powershell.exe") { UseShellExecute = true, ArgumentList = { "-NoExit", "-ExecutionPolicy", "Bypass", "-File", script } }); }
        catch (Exception ex) { Log(ex.Message); }
    }
    private void Log(string message) { LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {message}{Environment.NewLine}"); LogBox.ScrollToEnd(); }
    private void ClearLog(object sender, RoutedEventArgs e) => LogBox.Clear();
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e) {
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        networkChangeWatch.Stop();
        StopReceiver();
    }
}
