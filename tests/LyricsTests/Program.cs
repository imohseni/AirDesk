using PopCornAirplay;

static void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); }
Check(ProductIdentity.ReceiverName(null) == "PopCornAirplay" &&
      ProductIdentity.ReceiverName(ProductIdentity.PreviousName) == "PopCornAirplay" &&
      ProductIdentity.ReceiverName(ProductIdentity.PreviousName + "230") == "PopCornAirplay230" &&
      ProductIdentity.ReceiverName("Living Room") == "Living Room", "Receiver default and custom names survive upgrades");
var profileRoot = Directory.CreateTempSubdirectory("popcornairplay-profile-");
try {
    var previous = profileRoot.CreateSubdirectory(ProductIdentity.PreviousName);
    File.WriteAllText(Path.Combine(previous.FullName, "settings.json"), "{}");
    File.WriteAllText(Path.Combine(previous.CreateSubdirectory("lyrics-cache").FullName, "sample"), "ok");
    ProductIdentity.MigrateProfile(profileRoot.FullName);
    ProductIdentity.MigrateProfile(profileRoot.FullName);
    var current = Path.Combine(profileRoot.FullName, ProductIdentity.Name);
    Check(File.Exists(Path.Combine(current, "settings.json")) &&
          File.ReadAllText(Path.Combine(current, "lyrics-cache", "sample")) == "ok", "Profile and cache migrate once");
} finally { profileRoot.Delete(true); }
Check(AirPlayStage.TryParse("POPCORNAIRPLAY_STAGE RECORD session 200", out var stage) &&
      stage.Method == "RECORD" && stage.Status == 200, "AirPlay negotiation stage parsed");
Check(!AirPlayStage.TryParse("POPCORNAIRPLAY_STAGE RECORD session 999", out _) &&
      !AirPlayStage.TryParse("POPCORNAIRPLAY_STAGE RECORD", out _), "Malformed AirPlay stages rejected");
Check(ReceiverRecoveryPolicy.DelayForAttempt(0) == TimeSpan.FromSeconds(2) &&
      ReceiverRecoveryPolicy.DelayForAttempt(1) == TimeSpan.FromSeconds(5) &&
      ReceiverRecoveryPolicy.DelayForAttempt(4) == TimeSpan.FromSeconds(30) &&
      ReceiverRecoveryPolicy.DelayForAttempt(20) == TimeSpan.FromSeconds(30),
      "Receiver recovery backoff grows and remains capped");
var networkA = ReceiverNetworkPolicy.Snapshot(new[] { new NetworkAddressEntry("wifi", "192.168.1.20", 24, "192.168.1.1") });
var networkASorted = ReceiverNetworkPolicy.Snapshot(new[] { new NetworkAddressEntry("wifi", "192.168.1.20", 24, "192.168.1.1") });
var networkB = ReceiverNetworkPolicy.Snapshot(new[] { new NetworkAddressEntry("wifi", "10.0.0.20", 24, "10.0.0.1") });
Check(networkA == networkASorted && !ReceiverNetworkPolicy.ShouldRestart(networkA, networkASorted, true) &&
      ReceiverNetworkPolicy.ShouldRestart(networkA, networkB, true) && !ReceiverNetworkPolicy.ShouldRestart(networkA, networkB, false),
    "Receiver restart is triggered only by a real active-network change");
static byte[] Tag(string name, byte[] value) {
    byte[] result = new byte[8 + value.Length]; System.Text.Encoding.ASCII.GetBytes(name).CopyTo(result, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4), value.Length); value.CopyTo(result, 8); return result;
}
static byte[] Number(int value) { byte[] b = new byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(b, value); return b; }
static byte[] TextBytes(string value) => System.Text.Encoding.UTF8.GetBytes(value);
var statusBytes = Tag("cmst", Tag("mstt", Number(200)).Concat(Tag("cann", TextBytes("Song")))
    .Concat(Tag("cana", TextBytes("Artist"))).Concat(Tag("canl", TextBytes("Album")))
    .Concat(Tag("cast", Number(180000))).Concat(Tag("cant", Number(125000))).Concat(Tag("caps", new byte[] { 4 })).ToArray());
var dacp = DacpProtocol.ParseStatus(statusBytes);
Check(dacp?.Track?.Title == "Song" && dacp.Track.Artist == "Artist" && dacp.Position == 55 && dacp.Duration == 180 && dacp.Playing == true,
    "DACP title and playback position parsed");
Check(DacpProtocol.ParseStatus(statusBytes[..^1]) == null, "Truncated DACP response rejected");
var dnsQuery = DacpProtocol.ServiceQuery("ABCD"); dnsQuery[2] = 0x84; dnsQuery[7] = 1;
var answer = dnsQuery.Concat(new byte[] { 0xc0, 0x0c, 0, 33, 0, 1, 0, 0, 0, 120, 0, 7, 0, 0, 0, 0, 0x12, 0x34, 0 }).ToArray();
Check(DacpProtocol.ServicePort(answer, "ABCD") == 0x1234 && DacpProtocol.ServicePort(answer, "FFFF") == null,
    "DACP service discovery checks the sender ID");
var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
listener.Start();
try {
    int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(8));
    var server = Task.Run(async () => {
        using var client = await listener.AcceptTcpClientAsync(cancel.Token);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        string request = "";
        while (await reader.ReadLineAsync(cancel.Token) is string line && line.Length > 0) request += line + "\n";
        byte[] header = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {statusBytes.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, cancel.Token); await stream.WriteAsync(statusBytes, cancel.Token);
        return request;
    });
    DacpStatus? received = null;
    try {
        await new DacpMonitor((_, _, _) => Task.FromResult<int?>(port)).RunAsync(System.Net.IPAddress.Loopback, "ABCD", "12345",
            s => { received = s; cancel.Cancel(); }, _ => { }, cancel.Token);
    } catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    string request = await server;
    Check(received?.Track?.Title == "Song" && received.Position == 55 && request.Contains("Active-Remote: 12345", StringComparison.OrdinalIgnoreCase),
        "Local DACP HTTP status reaches playback handler");
} finally { listener.Stop(); }
Check(MusicRecognition.ParseTimecode("03:42") == 222 && MusicRecognition.ParseTimecode("01:02:03") == 3723 &&
      MusicRecognition.ParseTimecode("03:99") == null && MusicRecognition.ParseTimecode("") == null, "Audio match timecodes");
var wave = MusicRecognition.Wave(new byte[MusicRecognition.ClipBytes]);
Check(System.Text.Encoding.ASCII.GetString(wave, 0, 4) == "RIFF" && wave.Length == 44 + MusicRecognition.ClipBytes &&
      System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(wave.AsSpan(24)) == 11025, "Recognition WAV header");
using (var mock = new HttpClient(new RecognitionReplyHandler("""{"status":"error","error":{"error_code":901}}"""))) {
    try {
        await new MusicRecognition(mock).IdentifyAsync(new byte[MusicRecognition.ClipBytes], "test", CancellationToken.None);
        throw new Exception("Recognition error was not reported");
    } catch (RecognitionServiceException ex) {
        Check(ex.Message.Contains("limit"), "Recognition quota errors are actionable");
    }
}
var random = new Random(42); var fingerprint = new byte[4 * 80]; random.NextBytes(fingerprint);
var excerpt = new FingerprintEntry(new TrackInfo("Song", "Artist"), 0, .124, fingerprint[..256], "", 0, 0, 30, true);
var excerptMatch = FingerprintLibrary.Match(new[] { excerpt }, fingerprint[48..]);
Check(excerptMatch != null && Math.Abs(excerptMatch.Position - (30 + 12 * .124 + 12)) < .01, "Saved audio excerpt matches at shifted position");
var lines = LrcParser.Parse("[offset:100]\n[00:01.25][00:03.5]سلام\n[00:05.000]<00:05.1>hello\n[00:61.00]invalid");
Check(lines.Count == 3 && Math.Abs(lines[0].Seconds - 1.15) < .001 && lines[1].Text == "سلام", "LRC timestamps and offset");
Check(lines[2].Text == "hello" && LrcParser.CurrentIndex(lines, 3.5) == 1 && LrcParser.CurrentIndex(lines, 0) == -1, "LRC lookup and word tags");
var enhanced = LrcParser.Parse("[00:01.00]Hi <00:01.50>there<00:02.00>");
Check(LrcParser.WordTiming(enhanced[0], 3).Count == 2 &&
      Math.Abs(LrcParser.WordTiming(enhanced[0], 3)[1].Seconds - 1.5) < .001, "Enhanced LRC word timing");
var instrumental = LrcParser.Parse("[00:12.00]♪♫\n[00:20.00]♬");
Check(instrumental.Count == 2 && instrumental[0].Text == "♪♫" && instrumental[1].Text == "♬" &&
      LrcParser.IsMusicOnlyMarker(instrumental[0].Text) && LrcParser.IsMusicOnlyMarker("  𝄞 ♩  ") &&
      !LrcParser.IsMusicOnlyMarker("♪ singing") && !LrcParser.IsMusicOnlyMarker(" ") &&
      LrcParser.CurrentIndex(instrumental, 15) == 0 && LrcParser.CurrentIndex(instrumental, 20) == 1,
    "Instrumental note markers survive LRC parsing and are distinguished from lyric text");
Check(LrcParser.WordTiming(new LyricLine(2, "one two"), 4)[1].Seconds == 3, "Line-only word timing estimate");
var estimated = LrcParser.Estimate("[Verse 1]\nFirst line\nSecond longer line\nThird line", 120);
Check(estimated.Count == 3 && estimated[0].Seconds > 0 && estimated[1].Seconds > estimated[0].Seconds &&
      estimated[^1].Seconds < 120, "Untimed lyrics receive display-only estimated line timing");
var clock = new PlaybackClock(); clock.SetPosition(10, 100); clock.AudioActive(); Thread.Sleep(120);
Check(clock.Position > 10.05 && clock.Position < 11, "Playback clock advances");
Thread.Sleep(850); double stopped = clock.Position; Thread.Sleep(150);
Check(Math.Abs(clock.Position - stopped) < .02, "Playback clock freezes without audio");
clock.SetPosition(3, 100); clock.AudioActive(); Check(clock.Position < 3.2, "Seek resets clock");
long now = 1000;
var liveClock = new PlaybackClock(() => now, 1000);
liveClock.AudioActive(); now += 500; liveClock.AudioActive(); now += 500; liveClock.AudioActive();
Check(!liveClock.HasPosition && liveClock.HasAudio, "Audio packets do not establish a song position");
liveClock.SetEstimatedPosition(1);
now += 5000; double paused = liveClock.Position;
now += 1000; Check(Math.Abs(liveClock.Position - paused) < .001, "Estimated playback freezes during silence");
liveClock.AudioActive(); now += 500;
Check(Math.Abs(liveClock.Position - paused - .5) < .001, "Playback resumes without jumping over silence");
liveClock.SetEstimatedPosition(42); now += 250;
Check(Math.Abs(liveClock.Position - 42.25) < .001, "Manual alignment follows audio time");
liveClock.SetPosition(73, 240); liveClock.AudioActive(); now += 250;
Check(!liveClock.IsEstimated && Math.Abs(liveClock.Position - 73.25) < .001, "AirPlay time replaces estimated time");
liveClock.Stop(); now += 5000; Check(Math.Abs(liveClock.Position - 73.25) < .001, "Stopped session keeps last position");
liveClock.AudioActive(); Check(!liveClock.HasPosition && liveClock.Position == 0, "New audio session resets stale time");
liveClock.SetRemotePosition(25, 180, false); now += 3000;
Check(liveClock.IsRemotePaused && liveClock.Position == 25, "Remote pause freezes song time despite packets");
liveClock.SetRemotePosition(30, 180, true); now += 2000;
Check(liveClock.IsRemote && Math.Abs(liveClock.Position - 32) < .001, "Remote playback advances from its reported position");
liveClock.SetRemotePosition(33, 180, true); now += 500;
Check(Math.Abs(liveClock.PlaybackRate - 1.25) < .001 && Math.Abs(liveClock.Position - 33.625) < .001,
    "Remote clock follows measured playback rate between polls");
liveClock.InvalidateRemotePosition(); Check(!liveClock.HasPosition, "Lost remote status invalidates stale time");
long reportNow = 5000;
var reportClock = new PlaybackClock(() => reportNow, 1000);
reportClock.SetReportedPosition(10, 180); reportClock.AudioActive(); reportNow += 500;
reportClock.SetReportedPosition(10.75, 180); reportClock.AudioActive(); reportNow += 250;
Check(Math.Abs(reportClock.PlaybackRate - 1.25) < .001 && Math.Abs(reportClock.Position - 11.0625) < .001,
    "AirPlay clock follows measured media rate between reports");
reportClock.SetPosition(12, 180);
Check(reportClock.PlaybackRate == 1, "Explicit position resets the playback rate after a seek");
liveClock.SetEstimatedPosition(10); liveClock.AudioActive(); liveClock.SetSignal(true); now += 200;
liveClock.SetSignal(false); double signalPause = liveClock.Position; now += 3000;
Check(liveClock.IsSignalPaused && liveClock.Position == signalPause, "Silent audio pauses manual alignment");
liveClock.AudioActive(); liveClock.SetSignal(true); now += 200;
Check(Math.Abs(liveClock.Position - signalPause - .2) < .001, "Audible signal resumes manual alignment");
var official = new TrackInfo("Yellow", "Coldplay", "Parachutes");
var noisy = new TrackInfo("Coldplay - Yellow (Official Video)", "Coldplay");
Check(LyricsMatching.Score(noisy, official, 266, 266) > .85, "Filename containing artist and title ranks highly");
Check(!LyricsMatching.Exact(noisy, official) && LyricsMatching.SearchTitle(noisy) == "Yellow", "Noisy title requires confirmation");
var metal = new TrackInfo("Metallica - Nothing Else Matters [320].mp3", "Metallica");
var metalOfficial = new TrackInfo("Nothing Else Matters", "Metallica");
Check(LyricsMatching.SearchTitle(metal) == "Nothing Else Matters" &&
      LyricsMatching.Score(metal, metalOfficial, 0, 0) > .85 &&
      !LyricsMatching.Exact(metal, metalOfficial), "Metallica filename cleaned and ranked for confirmation");
Check(LyricsMatching.Score(new TrackInfo("Nothng Else Matters", "Metallica"), metalOfficial, 0, 0) > .7,
    "Minor title typos ranked");
Check(LyricsMatching.Fold("مي‌كند") == LyricsMatching.Fold("می‌کند"), "Persian character normalization");
Check(LyricsMatching.Score(noisy, new TrackInfo("Someone Else", "Coldplay"), 266, 266) == 0, "Unrelated title rejected");
var one = new LyricsCandidate(new LyricsResult(official, "[00:01.00]one", "one"), 266, 1, true);
var two = one with { Result = one.Result with { Plain = "different" } };
Check(LyricsService.AutomaticMatch(new[] { one }, 266) == one &&
      LyricsService.AutomaticMatch(new[] { one, two }, 266) == null &&
      LyricsService.AutomaticMatch(new[] { one }, 310) == null, "Automatic selection rejects ambiguous or different edits");
var fuzzyBest = new LyricsCandidate(new LyricsResult(new TrackInfo("Nothing Else Matters", "Metallica"),
    "[00:01.00]best", "best"), 266, .94, false);
var fuzzyBackup = new LyricsCandidate(new LyricsResult(new TrackInfo("Nothing Else Matters", "Metallica"),
    "[00:01.00]backup", "backup"), 266, .72, false);
Check(LyricsService.BestAvailableMatch(new[] { fuzzyBackup, fuzzyBest }, 266) == fuzzyBest &&
      LyricsService.BestAvailableMatch(Array.Empty<LyricsCandidate>(), 266) == null,
    "Best available lyrics apply without opening the alternatives panel");
string temp = Path.Combine(Path.GetTempPath(), "popcornairplay-lyrics-test-" + Guid.NewGuid().ToString("N"));
try {
    var service = new LyricsService(temp);
    await service.SaveResolvedAsync(noisy, one.Result, CancellationToken.None);
    var alias = await service.ReadCacheAsync(noisy, CancellationToken.None);
    var canonical = await service.ReadCacheAsync(official with { Album = "" }, CancellationToken.None);
    Check(alias?.Synced == one.Result.Synced && canonical?.Track == official, "Confirmed alias and official title load locally");
    Check(Directory.GetFiles(temp, "*.json").Length == 1, "Aliases share one cached lyrics file");
} finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
if (args.Length == 2) {
    var entry = FingerprintLibrary.ParseIndex(File.ReadAllText(args[0]), "Artist - Test.wav", 1, 1);
    var query = FingerprintLibrary.ParseIndex(File.ReadAllText(args[1]), "query.wav", 1, 1);
    Check(entry != null && query != null, "Native fingerprint outputs parsed");
    var match = FingerprintLibrary.Match(new[] { entry! }, query!.Fingerprint);
    Check(match != null && match.Score >= .83 && match.Position > 12 && match.Position < 28, "Local audio excerpt matched");
    Console.WriteLine($"Match score {match!.Score:F3}, position {match.Position:F2}s");
}
if (args.Length == 3) {
    var entry = FingerprintLibrary.ParseIndex(File.ReadAllText(args[0]), "Artist - Test.wav", 1, 1);
    var live = File.ReadAllText(args[2]).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    Check(entry != null && live.Length is 2 or 3 && live[0] == "POPCORNAIRPLAY_FINGERPRINT", "Live audio branch emitted a fingerprint");
    var match = FingerprintLibrary.Match(new[] { entry! }, Convert.FromBase64String(live[1]));
    Check(match != null && match.Score >= .83 && match.Position > 12 && match.Position < 30, "Live fingerprint matched local reference");
    Console.WriteLine($"Live match score {match!.Score:F3}, position {match.Position:F2}s");
}
if (args.Length == 1 && args[0] == "--online") {
    var data = await new LyricsService().LookupAsync(new TrackInfo("Yellow", "Coldplay", "Parachutes"), 266, CancellationToken.None);
    Console.WriteLine($"Online lookup: synced={data.Synced.Length > 0}, plain={data.Plain.Length > 0}, cover={data.Cover != null}, date={data.ReleaseDate}");
    Check(data.Synced.Length > 0 || data.Plain.Length > 0, "Online lyrics lookup");
    var choices = await new LyricsService().SearchAsync(new TrackInfo("Coldplay - Yellow (Official Video)", "Coldplay"), 266, CancellationToken.None);
    Check(choices.Any(c => LyricsMatching.Exact(c.Result.Track, new TrackInfo("Yellow", "Coldplay")) && !c.Exact),
        "Online search finds a confirmable filename match");
}
if (args.Length == 1 && args[0] == "--diagnose") {
    try {
        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        string raw = await http.GetStringAsync("https://lrclib.net/api/search?track_name=Yellow&artist_name=Coldplay");
        using var json = System.Text.Json.JsonDocument.Parse(raw);
        Console.WriteLine($"Raw results={json.RootElement.GetArrayLength()} duration kind={json.RootElement[0].GetProperty("duration").ValueKind}");
    } catch (Exception ex) { Console.WriteLine(ex.ToString()); }
    var rows = await new LyricsService().SearchAsync(new TrackInfo("Yellow", "Coldplay", "Parachutes"), 266, CancellationToken.None);
    Console.WriteLine($"Candidates={rows.Count}, exact={rows.Count(r => r.Exact)}, auto={LyricsService.AutomaticMatch(rows, 266) != null}");
}
if (args.Length == 1 && args[0] == "--metallica") {
    var service = new LyricsService();
    var choices = await service.SearchAsync(metal, 0, CancellationToken.None);
    Console.WriteLine($"Metallica candidates={choices.Count}, unavailable={service.LastSearchUnavailable}");
    Check(choices.Any(c => LyricsMatching.Exact(c.Result.Track, metalOfficial) && !c.Exact),
        "Metallica filename produces a confirmable online candidate");
}

sealed class RecognitionReplyHandler(string json) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) });
}
