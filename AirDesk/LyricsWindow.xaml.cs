using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AirDesk;

public partial class LyricsWindow : Window
{
    private readonly LyricsService service = new();
    private readonly PlaybackClock clock;
    private readonly DispatcherTimer timer;
    private CancellationTokenSource? lookup;
    private CancellationTokenSource? indexing;
    private TrackInfo? liveTrack, shownTrack;
    private LyricsResult? result;
    private LyricsResult? pinnedSelection;
    private TrackInfo? pinnedSource;
    private long pinnedAt;
    private byte[]? liveCover;
    private List<LyricLine> lines = new();
    private readonly List<TextBlock> blocks = new();
    private readonly List<IReadOnlyList<LyricWord>> timings = new();
    private int activeWord = -1, transportState;
    private static readonly System.Windows.Media.Effects.BlurEffect NearBlur = MakeBlur(.7);
    private static readonly System.Windows.Media.Effects.BlurEffect FarBlur = MakeBlur(1.5);
    private static System.Windows.Media.Effects.BlurEffect MakeBlur(double radius) {
        var effect = new System.Windows.Media.Effects.BlurEffect { Radius = radius }; effect.Freeze(); return effect;
    }
    private int active = -1;
    private double offset, manualPosition;
    private long manualStamp;
    private bool manualPlaying, updatingSlider;
    private bool missingMetadataShown;
    private bool fullscreen;
    private WindowState previousWindowState;
    private readonly bool reducedMotion = !SystemParameters.ClientAreaAnimation;

    private static readonly DependencyProperty ScrollOffsetProperty = DependencyProperty.Register(
        "ScrollOffset", typeof(double), typeof(LyricsWindow), new PropertyMetadata(0.0, (d, e) => {
            var window = (LyricsWindow)d;
            window.LyricsScroll?.ScrollToVerticalOffset((double)e.NewValue);
        }));

    public LyricsWindow(PlaybackClock clock)
    {
        this.clock = clock;
        InitializeComponent();
        ShowTrack(null, null);
        SetTransportState(0);
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (reducedMotion) return;
        var drift = new DoubleAnimation(-0.12, 0.12, TimeSpan.FromSeconds(18)) {
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        AmbientDrift.BeginAnimation(TranslateTransform.XProperty, drift);
    }
    public void SetBands(string[] values) => Spectrum.SetBands(values);
    public void SetAudioWithoutMetadata()
    {
        if (FollowCheck.IsChecked == true && shownTrack == null && !missingMetadataShown) {
            missingMetadataShown = true;
            StatusLabel.Text = "Screen Mirroring may omit track details. Use Identify for audio lookup, or Search and Align time.";
        }
    }
    public void ShowIdentifiedTrack(TrackInfo track) {
        liveTrack = track; liveCover = null; pinnedSelection = null; pinnedSource = null;
        FollowCheck.IsChecked = true;
        ShowTrack(track, null);
    }
    public void SetRecognitionStatus(string status) => StatusLabel.Text = status;
    private void IdentifyMusic(object sender, RoutedEventArgs e) => (Owner as MainWindow)?.ConfigureRecognition(this);
    private void AlignTime(object sender, RoutedEventArgs e) {
        if (!clock.HasAudio) { StatusLabel.Text = "Play audio on the phone before aligning."; return; }
        var dialog = new AlignTimeDialog { Owner = this };
        if (dialog.ShowDialog() != true) return;
        clock.SetEstimatedPosition(dialog.Position);
        StatusLabel.Text = "Time aligned manually. Timing follows the audio signal when available.";
        (Owner as MainWindow)?.LogTrackAlignment(dialog.Position);
    }
    private void ArtAreaChanged(object sender, SizeChangedEventArgs e)
    {
        double width = Math.Max(1, e.NewSize.Width - 2), height = Math.Max(1, e.NewSize.Height - 2);
        ArtFrame.Width = width; ArtFrame.Height = height;
        CoverImage.Clip = new RectangleGeometry(new Rect(0, 0, width, height), 14, 14);
        ArtFadeLayer.Clip = new RectangleGeometry(new Rect(0, 0, width, height), 14, 14);
    }
    public void SetTransportState(int state)
    {
        transportState = state;
        if (PlayControl == null) return;
        bool manual = ManualClockCheck?.IsChecked == true;
        PreviousControl.IsEnabled = PlayControl.IsEnabled = NextControl.IsEnabled = manual || state > 0;
        PlayControl.Content = (manual ? manualPlaying : state == 1) ? "Ⅱ" : "▶";
        TransportLabel.Text = manual ? "Manual timing" : state > 0 ? "Direct playback · seek 10 seconds" : "Playback is controlled on your device";
    }
    private void TransportClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string command }) return;
        if (ManualClockCheck.IsChecked == true) {
            if (command == "toggle") ManualPlayClick(this, new RoutedEventArgs());
            else {
                manualPosition = Math.Clamp(ManualPosition() + (command == "back" ? -10 : 10), 0, PositionSlider.Maximum);
                manualStamp = Stopwatch.GetTimestamp();
            }
            SetTransportState(transportState);
        } else (Owner as MainWindow)?.LyricsTransport(command);
    }
    private void ToggleFullscreen(object sender, RoutedEventArgs e)
    {
        if (!fullscreen) {
            previousWindowState = WindowState;
            WindowState = WindowState.Normal; WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized; fullscreen = true;
        } else {
            WindowState = WindowState.Normal; WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = previousWindowState; fullscreen = false;
        }
        FullscreenButton.Content = fullscreen ? "Exit full screen" : "Full screen";
    }
    private void OnLyricsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11 || (e.Key == Key.Escape && fullscreen)) {
            ToggleFullscreen(this, new RoutedEventArgs()); e.Handled = true; return;
        }
        if (Keyboard.FocusedElement is TextBoxBase || Keyboard.Modifiers != ModifierKeys.None || e.IsRepeat) return;
        if (transportState == 0 && ManualClockCheck.IsChecked != true) return;
        Button? button = e.Key switch {
            Key.Space or Key.MediaPlayPause => PlayControl, Key.Left => PreviousControl, Key.Right => NextControl, _ => null
        };
        if (button != null && button.IsEnabled) { TransportClick(button, new RoutedEventArgs()); e.Handled = true; }
    }

    public void SetLiveTrack(TrackInfo? track, byte[]? cover)
    {
        bool changed = liveTrack != track;
        liveTrack = track; liveCover = cover;
        if (FollowCheck.IsChecked != true) return;
        if (KeepSelectionFor(track)) {
            if (cover != null) SetCover(cover);
            return;
        }
        if (pinnedSelection != null) { pinnedSelection = null; pinnedSource = null; changed = true; }
        if (changed) ShowTrack(track, cover);
        else if (cover != null) SetCover(cover);
    }
    private bool KeepSelectionFor(TrackInfo? track)
    {
        if (pinnedSelection == null) return false;
        if (track == null || track == pinnedSource) return true;
        // Metadata may arrive shortly after a manual choice or after a mirroring handoff.
        if ((pinnedSource == null && Stopwatch.GetElapsedTime(pinnedAt).TotalSeconds < 10) ||
            LyricsMatching.Score(track, pinnedSelection.Track, 0, 0) >= .85) {
            pinnedSource = track; return true;
        }
        return false;
    }
    private void BindSelection(LyricsCandidate choice)
    {
        pinnedSelection = choice.Result; pinnedSource = liveTrack; pinnedAt = Stopwatch.GetTimestamp();
        (Owner as MainWindow)?.LogTrack(choice.Result.Track, "confirmed lyrics");
        FollowCheck.IsChecked = true;
        if (ManualClockCheck.IsChecked == true) {
            ManualClockCheck.IsChecked = false; ManualClockChanged(this, new RoutedEventArgs());
        }
    }

    public void SetLiveCover(byte[] cover)
    {
        liveCover = cover;
        if (FollowCheck.IsChecked == true) {
            SetCover(cover);
            if (shownTrack != null && result != null) _ = SaveCoverAsync(shownTrack, result, cover);
        }
    }
    private async Task SaveCoverAsync(TrackInfo track, LyricsResult data, byte[] cover)
    {
        try { await service.SaveResolvedAsync(track, data with { Cover = cover, CoverSource = "AirPlay" }, CancellationToken.None); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void ShowTrack(TrackInfo? track, byte[]? cover, bool showChoices = false)
    {
        lookup?.Cancel(); lookup?.Dispose(); lookup = null;
        shownTrack = track; result = null; lines.Clear(); blocks.Clear(); timings.Clear(); LyricsLines.Children.Clear(); active = activeWord = -1;
        missingMetadataShown = false;
        offset = 0; OffsetLabel.Text = "0.0s";
        BeginAnimation(ScrollOffsetProperty, null); SetValue(ScrollOffsetProperty, 0.0);
        LyricsScroll.ScrollToVerticalOffset(0); UpdateLyricsPadding();
        CandidatesPanel.Visibility = Visibility.Collapsed; CandidateList.ItemsSource = null;
        manualPlaying = false; manualPosition = 0; manualStamp = 0; ManualPlay.Content = "Play";
        CoverImage.Source = null; AmbientCover.Source = null; ArtFadeLayer.Visibility = Visibility.Collapsed;
        var defaultTint = Color.FromArgb(181, 53, 93, 121);
        var defaultField = Color.FromArgb(197, 38, 56, 74);
        AmbientTint.BeginAnimation(GradientStop.ColorProperty, null); AmbientTint.Color = defaultTint;
        FieldTint.BeginAnimation(GradientStop.ColorProperty, null); FieldTint.Color = defaultField;
        if (cover != null) SetCover(cover);
        UpdateHeader(track, null);
        if (track == null || string.IsNullOrWhiteSpace(track.Title))
        { StatusLabel.Text = "Waiting for AirPlay metadata. Use Search for other tracks."; return; }
        _ = LoadAsync(track, showChoices);
    }

    private async Task LoadAsync(TrackInfo track, bool showAlternatives = false)
    {
        lookup?.Cancel(); lookup?.Dispose();
        var current = lookup = new CancellationTokenSource();
        var ct = current.Token;
        StatusLabel.Text = "Looking for lyrics and album information…";
        try
        {
            var found = await service.ReadCacheAsync(track, ct);
            ct.ThrowIfCancellationRequested();
            if (lookup != current || shownTrack != track) return;
            if (!showAlternatives && found != null && (found.Synced.Length > 0 || found.Plain.Length > 0)) {
                DisplayResult(found);
                StatusLabel.Text += " · Loaded locally.";
                return;
            }
            var local = await service.LocalCandidatesAsync(track, clock.Duration, ct);
            if (showAlternatives && found != null && (found.Synced.Length > 0 || found.Plain.Length > 0))
                local.Insert(0, new LyricsCandidate(found, clock.Duration, 1, true, true));
            if (lookup != current || shownTrack != track) return;
            if (local.Count > 0) ShowChoices(local, "Local matches · select one to confirm.");
            var online = OnlineCheck.IsChecked == true
                ? await service.SearchAsync(track, clock.Duration, ct) : new List<LyricsCandidate>();
            ct.ThrowIfCancellationRequested();
            if (lookup != current || shownTrack != track) return;
            var exact = LyricsService.AutomaticMatch(online, clock.Duration);
            if (!showAlternatives && exact != null) {
                await ResolveAsync(track, exact, current);
                return;
            }
            var choices = local.Concat(online).OrderByDescending(c => c.Score).ThenByDescending(c => c.Local)
                .DistinctBy(c => (c.Result.Track, c.Duration, c.Result.Synced, c.Result.Plain)).Take(12).ToList();
            if (choices.Count > 0) {
                CandidateList.ItemsSource = choices; CandidateList.SelectedIndex = 0;
                CandidatesPanel.Visibility = Visibility.Visible;
                StatusLabel.Text = service.LastSearchUnavailable && OnlineCheck.IsChecked == true
                    ? "Online search unavailable. Select a local match or try again."
                    : "Select the matching lyrics and confirm to save them locally.";
            } else StatusLabel.Text = OnlineCheck.IsChecked == true
                ? service.LastSearchUnavailable ? "Online search unavailable. Check the connection and try Search again."
                    : "No likely matches found. Try Search with the official title or import an LRC file."
                : "No local match. Enable online lookup or import an LRC file.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException or System.Net.Http.HttpRequestException)
        { if (lookup == current) StatusLabel.Text = "Lookup unavailable. Try Search or import an LRC file."; }
    }
    private void ShowAlternatives(object sender, RoutedEventArgs e)
    {
        if (shownTrack == null) { ToggleSearch(sender, e); return; }
        _ = LoadAsync(shownTrack, true);
    }
    private void ShowChoices(List<LyricsCandidate> choices, string status)
    {
        CandidateList.ItemsSource = choices; CandidateList.SelectedIndex = 0;
        CandidatesPanel.Visibility = Visibility.Visible; StatusLabel.Text = status;
    }

    private void DisplayResult(LyricsResult data)
    {
        result = data;
        CandidatesPanel.Visibility = Visibility.Collapsed;
        UpdateHeader(data.Track, data);
        if (FollowCheck.IsChecked != true || liveCover == null)
            if (data.Cover != null) SetCover(data.Cover);
        SetLyrics(data.Synced, data.Plain);
    }

    private async Task ResolveAsync(TrackInfo input, LyricsCandidate choice, CancellationTokenSource current)
    {
        var ct = current.Token;
        var data = choice.Result;
        if (choice.Duration > 0) data = data with { Duration = choice.Duration };
        if (choice.Exact && !string.IsNullOrWhiteSpace(input.Album))
            data = data with { Track = data.Track with { Album = input.Album, Genre = input.Genre } };
        CandidatesPanel.Visibility = Visibility.Collapsed;
        ct.ThrowIfCancellationRequested();
        if (lookup != current || shownTrack != input) return;
        DisplayResult(data);
        var saved = FollowCheck.IsChecked == true && liveCover != null
            ? data with { Cover = liveCover, CoverSource = "AirPlay" } : data;
        await service.SaveResolvedAsync(input, saved, ct);
        if (lookup == current) StatusLabel.Text += " · Saved locally.";
        if (!choice.Local && OnlineCheck.IsChecked == true) {
            var enriched = await service.CompleteAsync(saved, ct);
            ct.ThrowIfCancellationRequested();
            if (lookup != current || shownTrack != input) return;
            result = enriched; UpdateHeader(enriched.Track, enriched);
            if (liveCover == null && enriched.Cover != null) SetCover(enriched.Cover);
            await service.SaveResolvedAsync(input, enriched, ct);
        }
    }

    private void CandidateChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CandidateList?.SelectedItem is LyricsCandidate candidate) CandidatePreview.Text = candidate.Preview;
    }
    private async void ConfirmCandidate(object sender, RoutedEventArgs e)
    {
        if (CandidateList.SelectedItem is not LyricsCandidate candidate || shownTrack == null) return;
        BindSelection(candidate);
        lookup?.Cancel(); lookup?.Dispose();
        var current = lookup = new CancellationTokenSource();
        try { await ResolveAsync(shownTrack, candidate, current); }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Net.Http.HttpRequestException)
        { if (lookup == current) StatusLabel.Text = "Could not load the selection. Try Search again."; }
    }

    private void UpdateHeader(TrackInfo? track, LyricsResult? details)
    {
        TrackTitle.Text = track?.Title ?? "Track not identified";
        TrackArtist.Text = track?.Artist ?? "";
        var info = new List<string>();
        if (!string.IsNullOrWhiteSpace(track?.Album)) info.Add(track.Album);
        if (!string.IsNullOrWhiteSpace(details?.ReleaseDate)) info.Add(details.ReleaseDate);
        if (!string.IsNullOrWhiteSpace(details?.Country)) info.Add(details.Country);
        if (details?.TrackCount is int count) info.Add($"{count} tracks");
        if (!string.IsNullOrWhiteSpace(track?.Genre)) info.Add(track.Genre);
        AlbumInfo.Text = string.Join("  ·  ", info);
        AlbumLink.Visibility = ValidAlbumUrl(details?.AlbumUrl) ? Visibility.Visible : Visibility.Collapsed;
        AlbumLink.Content = details?.AlbumUrl.Contains("musicbrainz.org", StringComparison.OrdinalIgnoreCase) == true
            ? "View album on MusicBrainz" : "View album on Apple Music";
    }
    private static bool ValidAlbumUrl(string? text) => Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        (uri.Host.Equals("music.apple.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("itunes.apple.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("musicbrainz.org", StringComparison.OrdinalIgnoreCase));
    private void OpenAlbum(object sender, RoutedEventArgs e)
    {
        if (result == null || !ValidAlbumUrl(result.AlbumUrl)) return;
        try { Process.Start(new ProcessStartInfo(result.AlbumUrl) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception) { StatusLabel.Text = "Could not open the album link."; }
    }

    private void SetCover(byte[] bytes)
    {
        if (!LyricsService.IsImage(bytes)) return;
        try
        {
            using var stream = new MemoryStream(bytes, false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = 1024;
            bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); CoverImage.Source = bitmap;
            ArtFadeLayer.Visibility = Visibility.Visible;
            UpdateAmbient(bitmap);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or System.Runtime.InteropServices.COMException) { }
    }

    private void UpdateAmbient(BitmapSource source)
    {
        try {
            var scaled = new TransformedBitmap(source, new ScaleTransform(32.0 / source.PixelWidth, 32.0 / source.PixelHeight));
            var pixels = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
            int stride = pixels.PixelWidth * 4;
            byte[] bytes = new byte[stride * pixels.PixelHeight]; pixels.CopyPixels(bytes, stride, 0);
            double r = 0, g = 0, b = 0, weight = 0;
            for (int i = 0; i + 3 < bytes.Length; i += 4) {
                double w = .15 + (Math.Max(bytes[i], Math.Max(bytes[i+1], bytes[i+2])) -
                    Math.Min(bytes[i], Math.Min(bytes[i+1], bytes[i+2]))) / 255.0;
                b += bytes[i] * w; g += bytes[i+1] * w; r += bytes[i+2] * w; weight += w;
            }
            if (weight == 0) return;
            // Blur the small copy once when the cover changes.
            int width = pixels.PixelWidth, height = pixels.PixelHeight;
            for (int pass = 0; pass < 3; pass++) {
                var next = new byte[bytes.Length];
                for (int y = 0; y < height; y++) for (int x = 0; x < width; x++) {
                    int[] sum = new int[4]; int count = 0;
                    for (int yy = Math.Max(0, y-3); yy <= Math.Min(height-1, y+3); yy++)
                        for (int xx = Math.Max(0, x-3); xx <= Math.Min(width-1, x+3); xx++) {
                            int p = yy * stride + xx * 4; count++;
                            for (int c = 0; c < 4; c++) sum[c] += bytes[p+c];
                        }
                    int dest = y * stride + x * 4;
                    for (int c = 0; c < 4; c++) next[dest+c] = (byte)(sum[c] / count);
                }
                bytes = next;
            }
            var ambient = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bytes, stride);
            ambient.Freeze(); AmbientCover.Source = ambient;
            byte Shade(double v, double scale) => (byte)Math.Clamp(12 + v / weight * scale, 0, 255);
            var color = Color.FromArgb(175, Shade(r, .75), Shade(g, .75), Shade(b, .75));
            var field = Color.FromArgb(215, Shade(r, .37), Shade(g, .37), Shade(b, .37));
            var fade = Color.FromArgb(128, field.R, field.G, field.B);
            if (reducedMotion) { AmbientTint.Color = color; FieldTint.Color = field; }
            else {
                AmbientTint.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(color, TimeSpan.FromSeconds(.8)));
                FieldTint.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(field, TimeSpan.FromSeconds(.8)));
            }
            ArtFade.Color = fade;
        } catch (Exception ex) when (ex is ArgumentException or NotSupportedException or InvalidOperationException) { }
    }

    private static bool Rtl(string text) => text.FirstOrDefault(c => char.IsLetter(c)) is char c && c >= '\u0590' && c <= '\u08ff';
    private void SetLyrics(string synced, string plain)
    {
        lines = LrcParser.Parse(synced); blocks.Clear(); timings.Clear(); LyricsLines.Children.Clear(); active = activeWord = -1;
        bool estimatedLines = false;
        if (lines.Count == 0 && !string.IsNullOrWhiteSpace(plain)) {
            lines = LrcParser.Estimate(plain, clock.Duration > 0 ? clock.Duration : result?.Duration ?? 0);
            estimatedLines = lines.Count > 0;
        }
        UpdateLyricsPadding();
        if (lines.Count > 0)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var block = MakeLine(line.Text.Length == 0 ? "♪" : line.Text);
                double end = i + 1 < lines.Count ? lines[i+1].Seconds : line.Seconds + 4;
                var words = LrcParser.WordTiming(line, end);
                timings.Add(words);
                if (words.Count > 0) {
                    block.Text = "";
                    foreach (var word in words) block.Inlines.Add(new Run(word.Text));
                }
                block.Opacity = .26; blocks.Add(block); LyricsLines.Children.Add(block);
            }
            StatusLabel.Text = estimatedLines ? "Estimated line timing · adjust offset or import a timed LRC."
                : lines.All(l => l.Words != null) ? "Word-timed lyrics · adjust offset if needed."
                : "Line-synced lyrics · word highlighting is estimated.";
            if (!clock.HasPosition) StatusLabel.Text += " · Use Align time when the phone is playing.";
            PositionSlider.Maximum = Math.Max(30, Math.Max(Math.Max(clock.Duration, result?.Duration ?? 0), lines[^1].Seconds + 10));
        }
        else if (!string.IsNullOrWhiteSpace(plain))
        {
            LyricsLines.Children.Add(MakeLine(plain));
            StatusLabel.Text = "Only untimed lyrics are available.";
        }
        else StatusLabel.Text = "No matching lyrics found. Search or import an LRC file.";
    }
    private void LyricsViewportChanged(object sender, SizeChangedEventArgs e) => UpdateLyricsPadding();
    private void UpdateLyricsPadding()
    {
        if (LyricsLines == null || LyricsScroll == null) return;
        double padding = lines.Count > 0 ? Math.Max(0, LyricsScroll.ActualHeight / 2 - 20) : 0;
        LyricsLines.Margin = new Thickness(10, padding, 14, padding);
    }

    private static TextBlock MakeLine(string text) => new()
    {
        Text = text, FontSize = 30, FontWeight = FontWeights.Bold, LineHeight = 40,
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 10, 8, 10),
        Foreground = Brushes.White,
        FlowDirection = Rtl(text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
    };

    private void Tick()
    {
        double pos = ManualClockCheck.IsChecked == true ? ManualPosition() : clock.Position;
        TimeLabel.Text = !clock.HasPosition && ManualClockCheck.IsChecked != true ? "—:—" : $"{(int)pos / 60}:{(int)pos % 60:00}";
        bool manual = ManualClockCheck.IsChecked == true;
        double duration = manual ? PositionSlider.Maximum : clock.Duration > 0 ? clock.Duration
            : result?.Duration > 0 ? result.Duration : clock.HasPosition ? PositionSlider.Maximum : 0;
        DurationLabel.Text = $"{(int)duration / 60}:{(int)duration % 60:00}";
        PositionSlider.IsHitTestVisible = manual || (clock.IsEstimated && clock.HasAudio);
        AlignButton.IsEnabled = clock.HasAudio && !clock.IsRemote && (!clock.HasPosition || clock.IsEstimated);
        TimingLabel.Text = manual ? "Manual timing" : !clock.HasPosition ? "Song position unavailable"
            : clock.IsRemote ? (clock.IsRemotePaused ? "AirPlay remote · paused" : "AirPlay remote time")
            : clock.IsReference ? (clock.HasAudio ? "Audio match time" : "Audio match · paused")
            : clock.IsEstimated ? (clock.HasAudio && !clock.IsSignalPaused ? "Manually aligned" : "Aligned · paused")
            : clock.HasAudio ? "AirPlay time" : "AirPlay time · paused";
        if (duration > 0) {
            updatingSlider = true;
            if (!manual) PositionSlider.Maximum = Math.Max(duration, pos + (clock.IsEstimated || clock.IsReference ? 1 : 0));
            PositionSlider.Value = Math.Min(PositionSlider.Maximum, pos); updatingSlider = false;
        }
        if (lines.Count == 0) return;
        if (!manual && !clock.HasPosition) return;
        int index = LrcParser.CurrentIndex(lines, Math.Max(0, pos + offset));
        if (index == active) { UpdateWord(index, Math.Max(0, pos + offset)); return; }
        int previous = active;
        if (active >= 0 && active < blocks.Count) {
            foreach (var run in blocks[active].Inlines.OfType<Run>()) run.ClearValue(TextElement.ForegroundProperty);
        }
        active = index; activeWord = -1;
        var nearby = new HashSet<int>();
        foreach (int center in new[] { previous, index })
            for (int i = Math.Max(0, center - 3); i < Math.Min(blocks.Count, center + 4); i++) nearby.Add(i);
        foreach (int i in nearby) {
            int distance = index < 0 ? 9 : Math.Abs(i - index);
            double opacity = i < index ? (distance == 1 ? .32 : .18)
                : distance == 0 ? 1 : distance == 1 ? .55 : distance == 2 ? .36 : .24;
            SetLineOpacity(blocks[i], opacity);
            blocks[i].Effect = reducedMotion || distance < 2 ? null : distance == 2 ? NearBlur : FarBlur;
        }
        if (active < 0 || active >= blocks.Count) return;
        var block = blocks[active];
        UpdateWord(index, Math.Max(0, pos + offset));
        if (block.IsLoaded)
        {
            var point = block.TransformToAncestor(LyricsScroll).Transform(new Point(0, 0));
            double destination = Math.Clamp(LyricsScroll.VerticalOffset + point.Y - LyricsScroll.ViewportHeight / 2,
                0, LyricsScroll.ScrollableHeight);
            double from = LyricsScroll.VerticalOffset;
            if (reducedMotion) LyricsScroll.ScrollToVerticalOffset(destination);
            else {
                BeginAnimation(ScrollOffsetProperty, null);
                SetValue(ScrollOffsetProperty, destination);
                BeginAnimation(ScrollOffsetProperty, new DoubleAnimation(from, destination, TimeSpan.FromSeconds(.55)) {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                });
            }
        }
    }
    private void UpdateWord(int index, double position)
    {
        if (index < 0 || index >= timings.Count) return;
        var words = timings[index]; int word = -1;
        for (int i = 0; i < words.Count && words[i].Seconds <= position; i++) word = i;
        if (word == activeWord) return;
        activeWord = word; int n = 0;
        foreach (var run in blocks[index].Inlines.OfType<Run>()) {
            run.Foreground = n++ <= word ? Brushes.White : new SolidColorBrush(Color.FromArgb(155, 255, 255, 255));
        }
    }
    private void SetLineOpacity(TextBlock block, double value)
    {
        if (reducedMotion) block.Opacity = value;
        else block.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(value, TimeSpan.FromSeconds(.28)));
    }

    private double ManualPosition() => manualPlaying
        ? Math.Min(PositionSlider.Maximum, manualPosition + Stopwatch.GetElapsedTime(manualStamp).TotalSeconds) : manualPosition;
    private void ManualClockChanged(object sender, RoutedEventArgs e)
    {
        bool enabled = ManualClockCheck.IsChecked == true;
        manualPosition = enabled ? clock.Position : 0; manualPlaying = false; ManualPlay.Content = "Play";
        ManualPlay.IsEnabled = enabled; PositionSlider.IsHitTestVisible = enabled;
        SetTransportState(transportState);
        updatingSlider = true; PositionSlider.Value = manualPosition; updatingSlider = false;
    }
    private void ManualPlayClick(object sender, RoutedEventArgs e)
    {
        manualPosition = ManualPosition();
        if (manualPosition >= PositionSlider.Maximum) manualPosition = 0;
        manualPlaying = !manualPlaying; manualStamp = Stopwatch.GetTimestamp();
        ManualPlay.Content = manualPlaying ? "Pause" : "Play";
        SetTransportState(transportState);
    }
    private void PositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingSlider) return;
        if (ManualClockCheck.IsChecked != true) {
            if (clock.IsEstimated && clock.HasAudio) clock.SetEstimatedPosition(e.NewValue);
            return;
        }
        manualPosition = e.NewValue; manualStamp = Stopwatch.GetTimestamp();
    }
    private void OffsetMinus(object sender, RoutedEventArgs e) { offset = Math.Max(-30, offset - 0.1); OffsetLabel.Text = $"{offset:0.0}s"; }
    private void OffsetPlus(object sender, RoutedEventArgs e) { offset = Math.Min(30, offset + 0.1); OffsetLabel.Text = $"{offset:0.0}s"; }
    private void ToggleSearch(object sender, RoutedEventArgs e)
    {
        SearchPanel.Visibility = SearchPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (SearchPanel.Visibility == Visibility.Visible) { SearchTitle.Text = shownTrack?.Title ?? ""; SearchArtist.Text = shownTrack?.Artist ?? ""; SearchTitle.Focus(); }
    }
    private void LibraryMenu(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        if (indexing != null) {
            var cancel = new MenuItem { Header = "Cancel indexing" };
            cancel.Click += (_, _) => indexing?.Cancel(); menu.Items.Add(cancel);
        } else {
            var add = new MenuItem { Header = "Index music folder…" };
            add.Click += async (_, _) => await IndexFolderAsync(); menu.Items.Add(add);
            var clear = new MenuItem { Header = "Clear local fingerprint library" };
            clear.Click += async (_, _) => {
                if (MessageBox.Show(this, "Remove the local fingerprint index? Your music files will be kept.", "Music library",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                try { await FingerprintLibrary.Shared.ClearAsync(); StatusLabel.Text = "Local fingerprint library cleared."; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusLabel.Text = "Could not clear the library."; }
            };
            menu.Items.Add(clear);
            var clearRecognized = new MenuItem { Header = "Clear saved audio matches" };
            clearRecognized.Click += async (_, _) => {
                if (MessageBox.Show(this, "Remove saved audio identification fingerprints?", "Music library",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                try { await FingerprintLibrary.Recognized.ClearAsync(); StatusLabel.Text = "Saved audio matches cleared."; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusLabel.Text = "Could not clear saved audio matches."; }
            };
            menu.Items.Add(clearRecognized);
        }
        menu.PlacementTarget = (System.Windows.UIElement)sender; menu.IsOpen = true;
    }
    private async Task IndexFolderAsync()
    {
        if (indexing != null) return;
        var helper = (Owner as MainWindow)?.FingerprintHelper();
        if (helper == null) { StatusLabel.Text = "The fingerprint helper is missing from this build."; return; }
        var dialog = new OpenFolderDialog { Title = "Choose a local music folder" };
        if (dialog.ShowDialog(this) != true) return;
        var source = indexing = new CancellationTokenSource();
        var progress = new Progress<string>(s => StatusLabel.Text = s);
        try {
            int count = await Task.Run(() => FingerprintLibrary.Shared.IndexFolderAsync(dialog.FolderName, helper,
                info => MainWindow.ConfigureMediaEnvironment(info, helper), progress, source.Token), source.Token);
            StatusLabel.Text = $"Indexed {count} new tracks. Local audio matching is ready.";
        } catch (OperationCanceledException) { StatusLabel.Text = "Indexing cancelled. Completed entries were saved."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { StatusLabel.Text = "Indexing failed: " + ex.Message; }
        finally { indexing = null; source.Dispose(); }
    }
    private void SearchTrack(object sender, RoutedEventArgs e)
    {
        string title = SearchTitle.Text.Trim(), artist = SearchArtist.Text.Trim();
        if (title.Length == 0) { StatusLabel.Text = "Enter a title or a title and artist."; return; }
        pinnedSelection = null; pinnedSource = null;
        FollowCheck.IsChecked = false; SearchPanel.Visibility = Visibility.Collapsed;
        ShowTrack(new TrackInfo(title, artist), null, true);
    }
    private void FollowChanged(object sender, RoutedEventArgs e)
    {
        if (FollowCheck.IsChecked == true)
        {
            if (ManualClockCheck.IsChecked == true) { ManualClockCheck.IsChecked = false; ManualClockChanged(this, new RoutedEventArgs()); }
            if (KeepSelectionFor(liveTrack)) return;
            if (liveTrack == null && shownTrack != null) return;
            pinnedSelection = null; pinnedSource = null; ShowTrack(liveTrack, liveCover);
        }
    }
    private void OnlineChanged(object sender, RoutedEventArgs e) { if (shownTrack != null) ShowTrack(shownTrack, FollowCheck.IsChecked == true ? liveCover : null); }
    private void ImportLrc(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "LRC lyrics (*.lrc)|*.lrc|Text files (*.txt)|*.txt", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 2 * 1024 * 1024) { StatusLabel.Text = "LRC file is too large."; return; }
            string text = File.ReadAllText(dialog.FileName, Encoding.UTF8);
            if (LrcParser.Parse(text).Count == 0) { StatusLabel.Text = "No LRC timestamps found."; return; }
            lookup?.Cancel(); SetLyrics(text, "");
            if (!clock.HasPosition && ManualClockCheck.IsChecked != true)
            { ManualClockCheck.IsChecked = true; ManualClockChanged(this, new RoutedEventArgs()); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { StatusLabel.Text = "Could not read the LRC file."; }
    }
    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    { timer.Stop(); AmbientDrift.BeginAnimation(TranslateTransform.XProperty, null); BeginAnimation(ScrollOffsetProperty, null);
      lookup?.Cancel(); lookup?.Dispose(); indexing?.Cancel(); }
}
