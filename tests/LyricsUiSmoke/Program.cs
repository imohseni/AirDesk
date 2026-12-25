using System.Reflection;
using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PopCornAirplay;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/PopCornAirplay;component/Theme.xaml", UriKind.Relative) });
        int code = 0;
        app.DispatcherUnhandledException += (_, e) => {
            Console.Error.WriteLine(e.Exception); code = 1; e.Handled = true; app.Shutdown(code);
        };
        var receiver = new MainWindow();
        if (receiver.Icon == null || !receiver.Title.StartsWith("PopCornAirplay", StringComparison.Ordinal) ||
            ((System.Windows.Controls.TextBlock)receiver.FindName("BrandTitle")).Text != "PopCornAirplay")
            throw new Exception("Window or logo did not use the packaged identity");
        if (receiver.FindName("NetworkButton") != null)
            throw new Exception("Network access should be handled automatically when the receiver starts");
        int requestedWidth = 0, requestedHeight = 0;
        bool hasRequestedSize = args.Length >= 3 &&
            int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out requestedWidth) &&
            int.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out requestedHeight);
        if (hasRequestedSize) {
            receiver.Width = Math.Max(800, requestedWidth);
            receiver.Height = Math.Max(480, requestedHeight);
        }
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var handle = typeof(MainWindow).GetMethod("HandleLyricsEvent", flags)!;
        var finish = typeof(MainWindow).GetMethod("FinishMetadataGrace", flags)!;
        var clear = typeof(MainWindow).GetMethod("ClearLyricsSession", flags)!;
        var trackField = typeof(MainWindow).GetField("lyricsTrack", flags)!;
        var playbackClock = (PlaybackClock)typeof(MainWindow).GetField("lyricsClock", flags)!.GetValue(receiver)!;
        static string B64(string s) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s));
        handle.Invoke(receiver, new object[] { $"POPCORNAIRPLAY_TRACK {B64("Nothing Else Matters")} {B64("Metallica")} - -" });
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_CLOCK 42000 180000" });
        var activity = (System.Windows.Controls.TextBox)receiver.FindName("LogBox");
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_REQUEST SETUP" });
        if (!activity.Text.Contains("AirPlay request: SETUP"))
            throw new Exception("Native request label was truncated");
        if (!activity.Text.Contains("Nothing Else Matters") || !activity.Text.Contains("Playback (AirPlay RTP fallback): 0:42 / 3:00"))
            throw new Exception("Track or playback time missing from activity log");
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_POSITION 40000 180000" });
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_CLOCK 42000 180000" });
        if (Math.Abs(playbackClock.Position - 40) > .2 || !activity.Text.Contains("Playback (AirPlay sender progress): 0:40 / 3:00"))
            throw new Exception("RTP packet time overrode sender playback progress");
        Console.WriteLine("PASS Sender playback progress stays authoritative over RTP packet time");
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_RENDERED_POSITION 41000 180000" });
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_POSITION 45000 180000" });
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_CLOCK 46000 180000" });
        if (Math.Abs(playbackClock.Position - 41) > .2 || !activity.Text.Contains("Playback (AirPlay rendered output): 0:41 / 3:00"))
            throw new Exception("Sender or RTP time overrode the rendered audio position");
        Console.WriteLine("PASS Rendered audio position remains authoritative through sender and RTP updates");
        var recognitionDialog = new RecognitionDialog("", false);
        if (recognitionDialog.Automatic || recognitionDialog.RequestNow) throw new Exception("Recognition must be opt-in");
        recognitionDialog.Close();
        Console.WriteLine("PASS Activity log and recognition opt-in");
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_TRACK_END" });
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_AUDIO_ACTIVE" });
        finish.Invoke(receiver, null);
        if (trackField.GetValue(receiver) is not TrackInfo retained || retained.Artist != "Metallica")
            throw new Exception("Metadata was lost during a mirroring handoff");
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_TRACK_END" });
        typeof(MainWindow).GetField("lastAudioStamp", flags)!.SetValue(receiver, 0L);
        finish.Invoke(receiver, null);
        if (trackField.GetValue(receiver) != null) throw new Exception("Disconnected metadata was not cleared");
        handle.Invoke(receiver, new object[] { "POPCORNAIRPLAY_CLOCK 7000 180000" });
        if (Math.Abs(playbackClock.Position - 7) > .2)
            throw new Exception("RTP packet time fallback did not resume after session reset");
        Console.WriteLine("PASS RTP packet time remains available as fallback");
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
        var selectionPage = new LyricsPage(playback);
        var windowFlags = BindingFlags.Instance | BindingFlags.NonPublic;
        var selectedTrack = new TrackInfo("Nothing Else Matters", "Metallica");
        var selected = new LyricsResult(selectedTrack, "[00:40.00]First\n[00:43.00]Second", Duration: 180);
        var identifiedPage = new LyricsPage(playback);
        var identifiedFollow = (System.Windows.Controls.CheckBox)identifiedPage.FindName("FollowCheck");
        ((System.Windows.Controls.CheckBox)identifiedPage.FindName("OnlineCheck")).IsChecked = false;
        identifiedFollow.IsChecked = false;
        identifiedPage.ShowIdentifiedTrack(selectedTrack);
        if (identifiedFollow.IsChecked != true || !Equals(
            typeof(LyricsPage).GetField("shownTrack", windowFlags)!.GetValue(identifiedPage), selectedTrack))
            throw new Exception("Explicit identification did not resume following");
        Console.WriteLine("PASS Explicit identification resumes following");
        typeof(LyricsPage).GetField("shownTrack", windowFlags)!.SetValue(selectionPage, selectedTrack);
        typeof(LyricsPage).GetMethod("DisplayResult", windowFlags)!.Invoke(selectionPage, new object[] { selected });
        typeof(LyricsPage).GetMethod("BindSelection", windowFlags)!.Invoke(selectionPage,
            new object[] { new LyricsCandidate(selected, 180, 1, true) });
        var follow = (System.Windows.Controls.CheckBox)selectionPage.FindName("FollowCheck");
        follow.IsChecked = false; follow.IsChecked = true;
        typeof(LyricsPage).GetMethod("FollowChanged", windowFlags)!.Invoke(selectionPage,
            new object[] { selectionPage, new RoutedEventArgs() });
        selectionPage.SetLiveTrack(null, null);
        typeof(LyricsPage).GetMethod("Tick", windowFlags)!.Invoke(selectionPage, null);
        var shown = typeof(LyricsPage).GetField("shownTrack", windowFlags)!;
        var activeLine = typeof(LyricsPage).GetField("active", windowFlags)!;
        if (!Equals(shown.GetValue(selectionPage), selectedTrack) || (int)activeLine.GetValue(selectionPage)! != 0)
            throw new Exception("Manual selection or playback synchronization was lost");
        playback.SetPosition(45, 180); playback.AudioActive();
        typeof(LyricsPage).GetMethod("Tick", windowFlags)!.Invoke(selectionPage, null);
        if ((int)activeLine.GetValue(selectionPage)! != 1) throw new Exception("Selected lyrics did not follow playback");
        Console.WriteLine("PASS Manual selection survives Follow and synchronizes to playback");
        var clock = new PlaybackClock(); clock.SetPosition(4, 120); clock.AudioActive();
        receiver.ShowActivated = false; receiver.ShowInTaskbar = false; receiver.Left = -10000; receiver.Top = -10000;
        receiver.Show();
        receiver.UpdateLayout();
        var applicationToolTipStyle = app.TryFindResource(typeof(System.Windows.Controls.ToolTip)) as System.Windows.Style;
        var applicationScrollBarStyle = app.TryFindResource(typeof(System.Windows.Controls.Primitives.ScrollBar)) as System.Windows.Style;
        if (applicationToolTipStyle == null || applicationScrollBarStyle == null)
            throw new Exception("App-wide tooltip and scrollbar styles are missing");
        var themedTip = new System.Windows.Controls.ToolTip { Style = applicationToolTipStyle, Content = "Close dialog" };
        themedTip.ApplyTemplate();
        if (themedTip.Background is not SolidColorBrush { Color: var tipColor } || tipColor != Color.FromRgb(16, 27, 41))
            throw new Exception("App-wide tooltips are not using the dark surface style");
        var themedRecognition = new RecognitionDialog("", false) { Owner = receiver };
        var tokenBox = (System.Windows.Controls.PasswordBox)themedRecognition.FindName("TokenBox")!;
        tokenBox.ApplyTemplate();
        if (themedRecognition.WindowStyle != WindowStyle.None || !themedRecognition.AllowsTransparency ||
            tokenBox.Background is not SolidColorBrush { Color: var passwordColor } || passwordColor != Color.FromRgb(16, 27, 41))
            throw new Exception("Recognition dialog does not use the shared dark dialog styling");
        themedRecognition.Close();
        var themedAlignment = new AlignTimeDialog { Owner = receiver };
        if (themedAlignment.WindowStyle != WindowStyle.None || !themedAlignment.AllowsTransparency)
            throw new Exception("Playback alignment dialog still uses a classic window frame");
        themedAlignment.Close();
        var viewport = (System.Windows.Controls.Grid)receiver.FindName("ResponsiveViewport");
        var design = (FrameworkElement)receiver.FindName("ShellFrame");
        if (viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0 || design.ActualWidth <= 0 ||
            design.ActualWidth > viewport.ActualWidth + 1 || design.LayoutTransform.Value.IsIdentity == false)
            throw new Exception("Responsive shell did not measure at native size");
        var homePage = (FrameworkElement)receiver.FindName("HomePage");
        if (requestedWidth >= 2400 && (design.ActualWidth < receiver.ActualWidth * .9 || homePage.ActualWidth < design.ActualWidth - 2))
            throw new Exception($"Main shell or home page stayed constrained on a large display: window={receiver.ActualWidth:F1}, shell={design.ActualWidth:F1}, home={homePage.ActualWidth:F1}");
        var mainFooter = (FrameworkElement)receiver.FindName("MainFooter");
        var homeBottom = homePage.TransformToAncestor(design).Transform(new System.Windows.Point(0, homePage.ActualHeight)).Y;
        if (mainFooter.Visibility == Visibility.Visible) {
            var footerTop = mainFooter.TransformToAncestor(design).Transform(new System.Windows.Point(0, 0)).Y;
            if (homeBottom > footerTop + 1) throw new Exception("Home cards extend beneath the footer at this display size");
        } else if (homeBottom > design.ActualHeight + 1) {
            throw new Exception("Compact home cards exceed the available screen height");
        }
        var hero = (FrameworkElement)receiver.FindName("HeroCard");
        var start = (FrameworkElement)receiver.FindName("StartButton");
        var android = (FrameworkElement)receiver.FindName("ConnectAndroidButton");
        var heroStart = start.TransformToAncestor(hero).Transform(new System.Windows.Point(start.ActualWidth, start.ActualHeight));
        var heroAndroid = android.TransformToAncestor(hero).Transform(new System.Windows.Point(android.ActualWidth, android.ActualHeight));
        if (heroStart.X > hero.ActualWidth + 1 || heroAndroid.X > hero.ActualWidth + 1 ||
            heroStart.Y > hero.ActualHeight + 1 || heroAndroid.Y > hero.ActualHeight + 1)
            throw new Exception("Home hero actions are clipped by the hero card");
        if (args.Length > 3 && receiver.Content is FrameworkElement homeContent) {
            var homeImage = new RenderTargetBitmap((int)homeContent.ActualWidth, (int)homeContent.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            homeImage.Render(homeContent);
            var homeEncoder = new PngBitmapEncoder(); homeEncoder.Frames.Add(BitmapFrame.Create(homeImage));
            using var homeOutput = File.Create(args[3]); homeEncoder.Save(homeOutput);
        }
        var topLeft = design.TransformToAncestor(viewport).Transform(new System.Windows.Point(0, 0));
        var bottomRight = design.TransformToAncestor(viewport).Transform(new System.Windows.Point(design.ActualWidth, design.ActualHeight));
        if (bottomRight.X - topLeft.X > viewport.ActualWidth + 1 || bottomRight.Y - topLeft.Y > viewport.ActualHeight + 1)
            throw new Exception("Responsive layout exceeded the available window size");
        var navigate = typeof(MainWindow).GetMethod("SetPage", windowFlags)!;
        var settingsPage = (FrameworkElement)receiver.FindName("SettingsPage");
        navigate.Invoke(receiver, new object[] { settingsPage, receiver.FindName("SettingsNavButton")! });
        receiver.UpdateLayout();
        var settingsScroll = (System.Windows.Controls.ScrollViewer)receiver.FindName("SettingsScroll");
        var connections = (FrameworkElement)receiver.FindName("ConnectionsColumn");
        bool compactLayout = receiver.ActualWidth < 1180 || receiver.ActualHeight < 700;
        var secondaryColumn = (System.Windows.Controls.ColumnDefinition)receiver.FindName("SettingsSecondaryColumn");
        if (settingsPage.Visibility != Visibility.Visible || settingsScroll.ActualWidth <= 0 ||
            compactLayout != (secondaryColumn.ActualWidth < 1) ||
            (compactLayout && (System.Windows.Controls.Grid.GetRow(connections) != 2 || System.Windows.Controls.Grid.GetColumn(connections) != 0)))
            throw new Exception("Settings page did not adapt to the available screen width");
        if (requestedWidth >= 2400 && settingsPage.ActualWidth < design.ActualWidth - 2)
            throw new Exception("Settings page stayed inside a centered width cap on a large display");
        if (args.Length > 4) {
            var settingsContent = (FrameworkElement)receiver.Content;
            var settingsImage = new RenderTargetBitmap((int)settingsContent.ActualWidth, (int)settingsContent.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            settingsImage.Render(settingsContent);
            var settingsEncoder = new PngBitmapEncoder(); settingsEncoder.Frames.Add(BitmapFrame.Create(settingsImage));
            using var settingsOutput = File.Create(args[4]); settingsEncoder.Save(settingsOutput);
        }
        navigate.Invoke(receiver, new object[] { receiver.FindName("ActivityPage")!, receiver.FindName("ActivityNavButton")! });
        receiver.UpdateLayout();
        var activityPage = (FrameworkElement)receiver.FindName("ActivityPage");
        if (activityPage.Visibility != Visibility.Visible ||
            ((System.Windows.Controls.TextBox)receiver.FindName("LogBox")!).ActualHeight <= 0)
            throw new Exception("Activity page did not occupy its content area");
        if (requestedWidth >= 2400 && activityPage.ActualWidth < design.ActualWidth - 2)
            throw new Exception("Activity page stayed inside a centered width cap on a large display");
        if (args.Length > 5) {
            var activityContent = (FrameworkElement)receiver.Content;
            var activityImage = new RenderTargetBitmap((int)activityContent.ActualWidth, (int)activityContent.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            activityImage.Render(activityContent);
            var activityEncoder = new PngBitmapEncoder(); activityEncoder.Frames.Add(BitmapFrame.Create(activityImage));
            using var activityOutput = File.Create(args[5]); activityEncoder.Save(activityOutput);
        }
        navigate.Invoke(receiver, new object[] { homePage, receiver.FindName("HomeNavButton")! });
        receiver.UpdateLayout();
        typeof(MainWindow).GetMethod("OpenLyrics", windowFlags)!.Invoke(receiver, new object[] { receiver, new RoutedEventArgs() });
        var lyricsHost = (System.Windows.Controls.ContentControl)receiver.FindName("LyricsHost");
        receiver.UpdateLayout();
        var page = (LyricsPage)lyricsHost.Content;
        var lyricsRoot = (FrameworkElement)page.FindName("LyricsRoot");
        if (requestedWidth >= 2400 && lyricsRoot.ActualWidth < design.ActualWidth - 2)
            throw new Exception($"Lyrics Play stayed inside a centered width cap on a large display: window={receiver.ActualWidth:F1}, shell={design.ActualWidth:F1}, host={lyricsHost.ActualWidth:F1}, page={page.ActualWidth:F1}, root={lyricsRoot.ActualWidth:F1}");
        if (lyricsHost.Visibility != Visibility.Visible || ((System.Windows.Controls.Grid)receiver.FindName("HomePage")).Visibility != Visibility.Collapsed)
            throw new Exception("Lyrics Play did not open inside the main application window");
        if (((FrameworkElement)receiver.FindName("TopRail")).Visibility != Visibility.Collapsed || mainFooter.Visibility != Visibility.Collapsed ||
            ((System.Windows.Controls.RowDefinition)receiver.FindName("HeaderRow")).Height.Value != 0 ||
            ((System.Windows.Controls.RowDefinition)receiver.FindName("FooterRow")).Height.Value != 0)
            throw new Exception("Main window navigation and footer remain visible in Lyrics Play");
        var iconButtons = new[] { "BackButton", "MatchesButton", "PreviousControl", "PlayControl", "NextControl", "AlbumLink", "ConfirmCandidateButton" }
            .Select(name => (System.Windows.Controls.Button)page.FindName(name)).ToArray();
        if (iconButtons.Any(button => button.Content is not (System.Windows.Shapes.Path or System.Windows.Controls.Grid) ||
            button.ToolTip is not System.Windows.Controls.ToolTip { Style: not null } ||
            string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(button))))
            throw new Exception("Lyrics Play icon buttons must use vector icons and accessible names");
        var tipStyle = (System.Windows.Style)page.FindResource("LyricsToolTip");
        var styledTip = new System.Windows.Controls.ToolTip { Style = tipStyle };
        styledTip.ApplyTemplate();
        if (styledTip.Background is not SolidColorBrush tipBackground || tipBackground.Color != Color.FromRgb(16, 27, 41))
            throw new Exception("Lyrics Play tooltips are not using the dark surface style");
        var removedControls = new[] { "OnlineCheck", "FollowCheck", "ManualClockCheck", "AlignButton", "ManualPlay", "OffsetLabel", "StatusLabel" }
            .Select(name => (FrameworkElement)page.FindName(name));
        if (removedControls.Any(element => element.IsVisible) || page.FindName("TimingLabel") != null || page.FindName("TransportLabel") != null)
            throw new Exception("Removed lyrics controls or explanatory text remain visible");
        Console.WriteLine("PASS Clean lyrics page with accessible icon-only actions");
        var candidate = new LyricsCandidate(new LyricsResult(new TrackInfo("Enter Sandman", "Metallica"), "", "Sample preview"), 120, .9, false);
        typeof(LyricsPage).GetMethod("ShowChoices", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, new object[] { new List<LyricsCandidate> { candidate }, "Select a match" });
        if (((System.Windows.Controls.Border)page.FindName("CandidatesPanel")).Visibility != Visibility.Visible ||
            ((System.Windows.Controls.TextBlock)page.FindName("CandidatePreview")).Text != "Sample preview")
            throw new Exception("Candidate selection or preview was not displayed");
        Console.WriteLine("PASS Candidate list and preview");
        var display = typeof(LyricsPage).GetMethod("DisplayResult", BindingFlags.Instance | BindingFlags.NonPublic)!;
        display.Invoke(page, new object[] { new LyricsResult(new TrackInfo("Sample track", "Sample artist", "Sample album"),
            "[00:01.00]درود بر تو\n[00:03.00]Second line\n[00:06.00]Third line") });
        var coverImage = (System.Windows.Controls.Image)page.FindName("CoverImage");
        if (coverImage.Stretch != System.Windows.Media.Stretch.Uniform)
            throw new Exception("Album artwork must preserve its source aspect ratio");
        var lyricLines = (System.Windows.Controls.StackPanel)page.FindName("LyricsLines");
        var lyricText = (System.Windows.Controls.TextBlock)lyricLines.Children[0];
        if (lyricText.TextAlignment != System.Windows.TextAlignment.Center ||
            !lyricText.FontFamily.Source.Contains("Vazirmatn", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Lyrics are not centered with the bundled Persian font");
        if (requestedWidth >= 2400 && lyricText.FontSize <= 40)
            throw new Exception($"Lyrics did not scale with the large viewport: font={lyricText.FontSize:F1}");
        var backIconButton = (System.Windows.Controls.Button)page.FindName("BackButton");
        var backGlyph = (System.Windows.Shapes.Path)backIconButton.Content;
        if (backGlyph.ActualWidth < backIconButton.ActualWidth * .45 || backGlyph.ActualHeight < backIconButton.ActualHeight * .45)
            throw new Exception($"Lyrics header icon did not scale inside its button: icon={backGlyph.ActualWidth:F1}, button={backIconButton.ActualWidth:F1}");
        if (((System.Windows.Controls.Border)page.FindName("CandidatesPanel")).Visibility != Visibility.Collapsed)
            throw new Exception("Automatic lyrics display must not open the alternatives panel");
        Console.WriteLine("PASS Centered Vazirmatn lyrics, full artwork aspect ratio and automatic selection UI");
        display.Invoke(page, new object[] { new LyricsResult(new TrackInfo("Instrumental sample", "PopCornAirplay"),
            "[00:01.00]درود\n[00:03.00]♪♫\n[00:06.00]ادامه") });
        lyricLines = (System.Windows.Controls.StackPanel)page.FindName("LyricsLines");
        var musicMarker = (System.Windows.Controls.TextBlock)lyricLines.Children[1];
        string markerText = string.Concat(musicMarker.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text));
        if (markerText != "♪♫" || !musicMarker.FontFamily.Source.Contains("Segoe UI Symbol", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Instrumental lyric markers are missing or use the Persian text font");
        Console.WriteLine("PASS Instrumental markers remain visible with a music symbol font");
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen()) {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(235, 84, 32), Color.FromRgb(101, 34, 71), 35),
                null, new Rect(0, 0, 256, 256));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(247, 173, 91)), null, new Point(108, 100), 55, 68);
        }
        var cover = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32); cover.Render(drawing);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(cover));
        using var coverBytes = new MemoryStream(); png.Save(coverBytes);
        typeof(LyricsPage).GetMethod("SetCover", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(page, new object[] { coverBytes.ToArray() });
        page.SetBands(new[] { "20", "40", "65", "80", "55", "35", "25", "40", "30", "20", "15", "8" });
        var spectrumTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        spectrumTimer.Tick += (_, _) => page.SetBands(new[] { "20", "40", "65", "80", "55", "35", "25", "40", "30", "20", "15", "8" });
        spectrumTimer.Start();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        timer.Tick += async (_, _) => {
            timer.Stop(); spectrumTimer.Stop();
            try {
                var artFrame = (System.Windows.Controls.Border)page.FindName("ArtFrame");
                var artArea = (FrameworkElement)page.FindName("ArtArea");
                if (Math.Abs(artFrame.ActualWidth - artFrame.ActualHeight) > 1)
                    throw new Exception("Album artwork area is not square at the current display size");
                if (artFrame.ActualWidth > artArea.ActualWidth * .94 + 1 || artFrame.ActualHeight > artArea.ActualHeight * .90 + 1)
                    throw new Exception("Album artwork did not stay proportional to its available area");
                if (requestedWidth >= 2400 && artArea.ActualWidth * .92 >= artArea.ActualHeight * .88 &&
                    artFrame.ActualHeight < artArea.ActualHeight * .82)
                    throw new Exception($"Album artwork did not use the available height on a large display: frame={artFrame.ActualHeight:F1}, area={artArea.ActualHeight:F1}");
                if (args.Length > 0 && receiver.Content is FrameworkElement content) {
                    var image = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    image.Render(content);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                    using var output = File.Create(args[0]); encoder.Save(output);
                }
                Console.WriteLine("PASS Lyrics Play page rendered in the main window");
                await CheckLiveResize(receiver, page, playbackClock);
            } catch (Exception ex) {
                Console.Error.WriteLine(ex);
                code = 1;
                receiver.Close();
                app.Shutdown(code);
                return;
            }
            var backButton = (System.Windows.Controls.Button)page.FindName("BackButton");
            backButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, backButton));
            if (lyricsHost.Visibility != Visibility.Collapsed || ((System.Windows.Controls.Grid)receiver.FindName("HomePage")).Visibility != Visibility.Visible)
                throw new Exception("Lyrics Back did not return to the home page");
            if (((FrameworkElement)receiver.FindName("TopRail")).Visibility != Visibility.Visible ||
                (compactLayout ? mainFooter.Visibility != Visibility.Collapsed : mainFooter.Visibility != Visibility.Visible))
                throw new Exception("Main navigation and footer were not restored after leaving Lyrics Play");
            Console.WriteLine("PASS Lyrics Back returns home");
            receiver.Close(); app.Shutdown(code);
        };
        timer.Start(); app.Run(); return code;
    }

    private static async Task CheckLiveResize(MainWindow window, LyricsPage page, PlaybackClock clock)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var toggle = typeof(MainWindow).GetMethod("ToggleFullscreen", flags)!;
        var tick = typeof(LyricsPage).GetMethod("Tick", flags)!;
        var active = typeof(LyricsPage).GetField("active", flags)!;
        var panel = (System.Windows.Controls.StackPanel)page.FindName("LyricsLines");
        var scroll = (System.Windows.Controls.ScrollViewer)page.FindName("LyricsScroll");
        var heading = (System.Windows.Controls.TextBlock)page.FindName("PageTitle");
        var original = new Size(window.Width, window.Height);
        async Task Layout() {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        async Task Resize(double width, double height) {
            window.Width = width;
            window.Height = height;
            await Layout();
        }
        await Resize(3840, 2160);
        page.SetLiveTrack(null, null);
        var sample = string.Join("\n", Enumerable.Range(0, 30).Select(i =>
            $"[00:{i:00}.00]" + (i == 6 ? "♪♫" : i == 15 ? "این یک سطر آزمایشی بلند برای بررسی نمایش متن در چند خط است" : "سطر آزمایشی")));
        var setLyrics = typeof(LyricsPage).GetMethod("SetLyrics", flags)!;
        setLyrics.Invoke(page, new object[] { sample, "" });
        var line = (System.Windows.Controls.TextBlock)panel.Children[15];
        var note = (System.Windows.Controls.TextBlock)panel.Children[6];
        var firstRun = line.Inlines.FirstInline;
        await Layout();
        clock.SetPosition(15.25, 180);
        tick.Invoke(page, null);
        double largeFont = line.FontSize;
        void Check(string state) {
            if (panel.Children[15] != line || line.Inlines.FirstInline != firstRun || (int)active.GetValue(page)! != 15)
                throw new Exception($"Active lyric or highlighted runs changed on {state}");
            if (Math.Abs(line.FontSize - 1.5 * heading.FontSize) > .1 ||
                Math.Abs(line.LineHeight - 2 * heading.FontSize) > .1 ||
                Math.Abs(note.FontSize - 1.8 * heading.FontSize) > .1 ||
                Math.Abs(line.Margin.Top - heading.FontSize / 2) > .1)
                throw new Exception($"Stale lyrics on {state}: font={line.FontSize:F1}, expected={1.5 * heading.FontSize:F1}");
            double y = line.TranslatePoint(new Point(0, line.ActualHeight / 2), scroll).Y;
            if (Math.Abs(y - scroll.ViewportHeight / 2) > 3)
                throw new Exception($"Active line off center on {state}: y={y:F1}, viewport={scroll.ViewportHeight:F1}");
            foreach (var name in new[] { "BackButton", "MatchesButton", "PlayControl", "NextControl", "PreviousControl" }) {
                var button = (System.Windows.Controls.Button)page.FindName(name);
                var glyph = (FrameworkElement)button.Content;
                var ratio = glyph.ActualWidth / button.ActualWidth;
                if (ratio < .4 || ratio > .7) throw new Exception($"{name} glyph ratio {ratio:F2} on {state}");
            }
            Console.WriteLine($"PASS {state} {page.ActualWidth:F0}x{page.ActualHeight:F0} font={line.FontSize:F1} center={y:F1}");
        }
        await Resize(960, 600);
        Check("4K to compact during scroll");
        if (line.FontSize >= largeFont / 2) throw new Exception("Window did not shrink lyrics");
        toggle.Invoke(window, null);
        await Layout();
        Check("Fullscreen");
        toggle.Invoke(window, null);
        await Layout();
        Check("Exit fullscreen");
        if (Math.Abs(window.Width - 960) > 2 || Math.Abs(window.Height - 600) > 2)
            throw new Exception("Fullscreen did not restore the previous window size");
        await Resize(3440, 1440);
        Check("Ultrawide");
        await Resize(1280, 760);
        Check("Windowed");
        page.SetTransportState(1);
        var navigate = typeof(MainWindow).GetMethod("SetPage", flags)!;
        navigate.Invoke(window, new object[] { window.FindName("HomePage")!, window.FindName("HomeNavButton")! });
        await Resize(3840, 2160);
        navigate.Invoke(window, new object?[] { window.FindName("LyricsHost"), null });
        await Layout();
        Check("Return to 4K after hidden resize");
        if (Math.Abs(line.FontSize - largeFont) > .1) throw new Exception("Scaling accumulated across resizes");
        await Resize(800, 480);
        Check("Minimum window");
        setLyrics.Invoke(page, new object[] { "", "متن بدون زمان" });
        var plain = (System.Windows.Controls.TextBlock)panel.Children[0];
        await Resize(1920, 1080);
        if (plain != panel.Children[0] || Math.Abs(plain.FontSize - 1.5 * heading.FontSize) > .1)
            throw new Exception("Untimed lyrics kept their old size");
        Console.WriteLine("PASS Untimed lyrics resize in place");
        await Resize(original.Width, original.Height);
    }
}
