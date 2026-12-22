using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AirDesk;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/AirDesk;component/Theme.xaml", UriKind.Relative) });
        int code = 0;
        app.DispatcherUnhandledException += (_, e) => {
            Console.Error.WriteLine(e.Exception); code = 1; e.Handled = true; app.Shutdown(code);
        };
        var receiver = new MainWindow();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var handle = typeof(MainWindow).GetMethod("HandleLyricsEvent", flags)!;
        var finish = typeof(MainWindow).GetMethod("FinishMetadataGrace", flags)!;
        var trackField = typeof(MainWindow).GetField("lyricsTrack", flags)!;
        static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s));
        handle.Invoke(receiver, new object[] { $"AIRDESK_TRACK {B64("Nothing Else Matters")} {B64("Metallica")} - -" });
        handle.Invoke(receiver, new object[] { "AIRDESK_CLOCK 42000 180000" });
        var activity = (System.Windows.Controls.TextBox)receiver.FindName("LogBox");
        if (!activity.Text.Contains("Nothing Else Matters") || !activity.Text.Contains("Playback (AirPlay): 0:42 / 3:00"))
            throw new Exception("Track or playback time missing from activity log");
        var recognitionDialog = new RecognitionDialog("", false);
        if (recognitionDialog.Automatic || recognitionDialog.RequestNow) throw new Exception("Recognition must be opt-in");
        recognitionDialog.Close();
        Console.WriteLine("PASS Activity log and recognition opt-in");
        handle.Invoke(receiver, new object[] { "AIRDESK_TRACK_END" });
        handle.Invoke(receiver, new object[] { "AIRDESK_AUDIO_ACTIVE" });
        finish.Invoke(receiver, null);
        if (trackField.GetValue(receiver) is not TrackInfo retained || retained.Artist != "Metallica")
            throw new Exception("Metadata was lost during a mirroring handoff");
        handle.Invoke(receiver, new object[] { "AIRDESK_TRACK_END" });
        typeof(MainWindow).GetField("lastAudioStamp", flags)!.SetValue(receiver, 0L);
        finish.Invoke(receiver, null);
        if (trackField.GetValue(receiver) != null) throw new Exception("Disconnected metadata was not cleared");
        var log = typeof(MainWindow).GetMethod("HandleMetadataLog", flags)!;
        foreach (string line in new[] { "====Audio Metadata====", "Album: Test", "Artist: Metallica", "Title: Enter Sandman" })
            log.Invoke(receiver, new object[] { line });
        typeof(MainWindow).GetMethod("FinishMetadataFallback", flags)!.Invoke(receiver, null);
        if (trackField.GetValue(receiver) is not TrackInfo fallback || fallback.Title != "Enter Sandman" || fallback.Artist != "Metallica")
            throw new Exception("Readable metadata fallback failed");
        Console.WriteLine("PASS AirPlay handoff and metadata fallback");
        long tick = 1000;
        var playback = new PlaybackClock(() => tick, 1000);
        playback.SetPosition(42, 180); playback.AudioActive();
        var selectionWindow = new LyricsWindow(playback);
        var windowFlags = BindingFlags.Instance | BindingFlags.NonPublic;
        var selectedTrack = new TrackInfo("Nothing Else Matters", "Metallica");
        var selected = new LyricsResult(selectedTrack, "[00:40.00]First\n[00:43.00]Second", Duration: 180);
        var identifiedWindow = new LyricsWindow(playback);
        var identifiedFollow = (System.Windows.Controls.CheckBox)identifiedWindow.FindName("FollowCheck");
        ((System.Windows.Controls.CheckBox)identifiedWindow.FindName("OnlineCheck")).IsChecked = false;
        identifiedFollow.IsChecked = false;
        identifiedWindow.ShowIdentifiedTrack(selectedTrack);
        if (identifiedFollow.IsChecked != true || !Equals(
            typeof(LyricsWindow).GetField("shownTrack", windowFlags)!.GetValue(identifiedWindow), selectedTrack))
            throw new Exception("Explicit identification did not resume following");
        identifiedWindow.Close();
        Console.WriteLine("PASS Explicit identification resumes following");
        typeof(LyricsWindow).GetField("shownTrack", windowFlags)!.SetValue(selectionWindow, selectedTrack);
        typeof(LyricsWindow).GetMethod("DisplayResult", windowFlags)!.Invoke(selectionWindow, new object[] { selected });
        typeof(LyricsWindow).GetMethod("BindSelection", windowFlags)!.Invoke(selectionWindow,
            new object[] { new LyricsCandidate(selected, 180, 1, true) });
        var follow = (System.Windows.Controls.CheckBox)selectionWindow.FindName("FollowCheck");
        follow.IsChecked = false; follow.IsChecked = true;
        typeof(LyricsWindow).GetMethod("FollowChanged", windowFlags)!.Invoke(selectionWindow,
            new object[] { selectionWindow, new RoutedEventArgs() });
        selectionWindow.SetLiveTrack(null, null);
        typeof(LyricsWindow).GetMethod("Tick", windowFlags)!.Invoke(selectionWindow, null);
        var shown = typeof(LyricsWindow).GetField("shownTrack", windowFlags)!;
        var activeLine = typeof(LyricsWindow).GetField("active", windowFlags)!;
        if (!Equals(shown.GetValue(selectionWindow), selectedTrack) || (int)activeLine.GetValue(selectionWindow)! != 0)
            throw new Exception("Manual selection or playback synchronization was lost");
        playback.SetPosition(45, 180); playback.AudioActive();
        typeof(LyricsWindow).GetMethod("Tick", windowFlags)!.Invoke(selectionWindow, null);
        if ((int)activeLine.GetValue(selectionWindow)! != 1) throw new Exception("Selected lyrics did not follow playback");
        selectionWindow.Close();
        Console.WriteLine("PASS Manual selection survives Follow and synchronizes to playback");
        var clock = new PlaybackClock(); clock.SetPosition(4, 120); clock.AudioActive();
        var window = new LyricsWindow(clock) { ShowActivated = false, ShowInTaskbar = false, Left = -10000, Top = -10000 };
        window.Show();
        var candidate = new LyricsCandidate(new LyricsResult(new TrackInfo("Enter Sandman", "Metallica"), "", "Sample preview"), 120, .9, false);
        typeof(LyricsWindow).GetMethod("ShowChoices", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, new object[] { new List<LyricsCandidate> { candidate }, "Select a match" });
        if (((System.Windows.Controls.Border)window.FindName("CandidatesPanel")).Visibility != Visibility.Visible ||
            ((System.Windows.Controls.TextBlock)window.FindName("CandidatePreview")).Text != "Sample preview")
            throw new Exception("Candidate selection or preview was not displayed");
        Console.WriteLine("PASS Candidate list and preview");
        var display = typeof(LyricsWindow).GetMethod("DisplayResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
        display.Invoke(window, new object[] { new LyricsResult(new TrackInfo("Sample track", "Sample artist", "Sample album"),
            "[00:01.00]First line\n[00:03.00]Second line\n[00:06.00]Third line") });
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen()) {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(235, 84, 32), Color.FromRgb(101, 34, 71), 35),
                null, new Rect(0, 0, 256, 256));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(247, 173, 91)), null, new Point(108, 100), 55, 68);
        }
        var cover = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32); cover.Render(drawing);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(cover));
        using var coverBytes = new MemoryStream(); png.Save(coverBytes);
        typeof(LyricsWindow).GetMethod("SetCover", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, new object[] { coverBytes.ToArray() });
        window.SetBands(new[] { "20", "40", "65", "80", "55", "35", "25", "40", "30", "20", "15", "8" });
        var spectrumTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        spectrumTimer.Tick += (_, _) => window.SetBands(new[] { "20", "40", "65", "80", "55", "35", "25", "40", "30", "20", "15", "8" });
        spectrumTimer.Start();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        timer.Tick += (_, _) => {
            timer.Stop(); spectrumTimer.Stop();
            try {
                if (args.Length > 0 && window.Content is FrameworkElement content) {
                    var image = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    image.Render(content);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                    using var output = File.Create(args[0]); encoder.Save(output);
                }
                Console.WriteLine("PASS Lyrics Play window rendered");
            } catch (Exception ex) { Console.Error.WriteLine(ex); code = 1; }
            window.Close(); app.Shutdown(code);
        };
        timer.Start(); app.Run(); return code;
    }
}
