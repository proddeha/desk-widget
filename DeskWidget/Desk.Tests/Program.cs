// Desk.Tests <διαδρομή του vdesk.exe>: δοκιμές με εικονικό γραφείο που τρέχει τον πραγματικό κώδικα του ESP32.
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Desk.Core;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("el-GR");
Greek = true;
var vdesk = args[0];
var failed = 0;
void Check(string what, bool ok, object? got = null) { if (!ok) Interlocked.Increment(ref failed); Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(ok ? "" : $"   got: {got}")}"); }

Status(); Hosts(); Memories(); Settings();
var port = 8800;
await Task.WhenAll(new (string Name, Func<World, Task> Test, double Mm, bool Homed)[]
{
    ("hold", Hold, 900, true), ("hold on obstacle", Obstacle, 920, true), ("memory", GoTo, 900, true), ("double click", DoubleClick, 900, true),
    ("not homed", NotHomed, 760, false), ("locked", Locked, 900, true), ("lost while holding", LostHold, 900, true), ("lost while going", LostGoTo, 900, true),
    ("limit", Limit, 1185, true), ("rapid presses", Rapid, 900, true),
}.Select(t => Task.Run(() => Pump.Run(async () =>
{
    using var w = new World(vdesk, Interlocked.Increment(ref port), t.Mm, t.Homed);
    try { await w.Until(() => w.C.Link == LinkState.Online, 5); await t.Test(w); }
    catch (Exception e) { Check(t.Name + " finished", false, e.Message); }
}))));
Console.WriteLine(failed == 0 ? "ALL OK" : $"{failed} FAILED");
return failed == 0 ? 0 : 1;

async Task Hold(World w)
{
    w.C.StartHold(1); await Task.Delay(1500);
    Check("hold: shows moving", w.C.IsMoving && w.C.Status!.Moving, w.C.Status);
    var sw = Stopwatch.StartNew(); var ok = await w.C.EndHoldAsync2(); var mm = await w.True();
    Check("hold: went up", mm.Mm > 915, mm.Mm); Check("hold: stop confirmed fast", ok && sw.ElapsedMilliseconds < 700, sw.ElapsedMilliseconds);
    await Task.Delay(700); var later = await w.True(); Check("hold: stays still", later.Mode == 0 && Math.Abs(later.Mm - mm.Mm) < 1, later);
    Check("hold: height matches", Math.Abs(w.C.Status!.Mm!.Value - later.Mm) < 2, w.C.Status.Mm);
}
async Task Obstacle(World w)
{
    await w.Sim("block=1"); w.C.StartHold(1); double max = 0; var backs = 0; var last = 0;
    for (var i = 0; i < 80; i++) { await Task.Delay(100); var t = await w.True(); max = Math.Max(max, t.Mm); if (t.Mode == 4 && last != 4) backs++; last = t.Mode; }
    Check("obstacle: touched once while still holding", backs == 1, backs); Check("obstacle: error shown", w.C.Describe().Warning && w.C.Status!.Error == 5, w.C.Status);
    await w.C.EndHoldAsync(); w.C.StartHold(-1); await Task.Delay(900); await w.C.EndHoldAsync(); Check("obstacle: new press works", w.C.Status!.Error == 0, w.C.Status);
}
async Task GoTo(World w)
{
    await w.C.GoToAsync(960); Check("memory: started", w.C.IsMoving && w.C.TargetMm == 960); Check("memory: text", w.C.Describe().Text == "Πάει στα 96,0 cm", w.C.Describe());
    await w.Until(() => !w.C.IsMoving, 8); var t = await w.True(); Check("memory: arrived", Math.Abs(t.Mm - 960) < 3, t);
    await w.C.GoToAsync(960); Check("memory: already there", w.C.Notice == "Είναι ήδη εκεί", w.C.Notice);
    await w.C.GoToAsync(1300); Check("memory: outside limits refused", w.C.Notice!.StartsWith("Έξω από τα όρια") && !w.C.IsMoving, w.C.Notice);
    await w.C.GoToAsync(1100); await Task.Delay(900); await w.C.GoToAsync(800); t = await w.True();
    Check("memory: other memory while moving = stop", !w.C.IsMoving && t.Mode == 0, t);
    await w.C.GoToAsync(1100); await Task.Delay(900); Check("memory: stop button", await w.C.StopAsync() && (await w.True()).Mode == 0);
    await w.C.GoToAsync(1100); await Task.Delay(900); w.C.StartHold(-1); await Task.Delay(500); Check("memory: arrow while moving = stop", (await w.True()).Mode == 0 && w.C.HoldDirection == 0);
}
async Task DoubleClick(World w)
{
    var a = w.C.GoToAsync(1000); await Task.Delay(120); var b = w.C.GoToAsync(1000); await a; await b; await Task.Delay(300);
    Check("double click: still going", w.C.IsMoving && (await w.True()).Mode != 0); await Task.Delay(400); await w.C.GoToAsync(1000); Check("double click: later click stops", (await w.True()).Mode == 0);
}
async Task NotHomed(World w)
{
    Check("not homed: text", w.C.Describe() == ("Χρειάζεται reset", true) && w.C.HeightText == "--", w.C.Describe());
    w.C.StartHold(1); await w.C.GoToAsync(900); await Task.Delay(300); Check("not homed: refuses to move", (await w.True()).Mode == 0 && w.C.HoldDirection == 0);
    await w.C.HomeAsync(); Check("not homed: reset started", w.C.IsMoving, w.C.Status); await w.Until(() => w.C.Status is { Homed: true, Moving: false }, 12); Check("not homed: height known", Math.Abs(w.C.Status!.Mm!.Value - (await w.True()).Mm) < 3, w.C.Status);
}
async Task Locked(World w)
{
    await w.C.SetLockedAsync(true); Check("locked", w.C.Status!.Locked); await w.C.SetLockedAsync(true); Check("locked: twice stays locked", w.C.Status!.Locked);
    w.C.StartHold(1); await w.C.GoToAsync(1000); await Task.Delay(300); Check("locked: refuses to move", (await w.True()).Mode == 0 && w.C.Notice == "Είναι κλειδωμένο", w.C.Notice);
    await w.C.SetLockedAsync(false); Check("locked: unlocked", !w.C.Status!.Locked);
}
async Task LostHold(World w)
{
    w.C.StartHold(1); await Task.Delay(1200); await w.Sim("mute=1"); await Task.Delay(1000); Check("lost hold: desk stopped by itself", (await w.True()).Mode == 0);
    await w.Until(() => w.C.Link == LinkState.Offline, 4); Check("lost hold: says offline", w.C.Describe() == ("Δεν βρίσκω το γραφείο", true), w.C.Describe()); await w.C.EndHoldAsync();
    await w.Sim("mute=0"); await w.Until(() => w.C.Link == LinkState.Online, 5); Check("lost hold: comes back", w.C.Link == LinkState.Online);
}
async Task LostGoTo(World w)
{
    await w.C.GoToAsync(1150); await Task.Delay(500); await w.Sim("mute=1"); var stop = w.C.StopAsync(); await Task.Delay(300); await w.Sim("mute=0");
    Check("lost going: stop is retried until it lands", await stop && (await w.True()).Mode == 0);
    await w.C.GoToAsync(1150); await Task.Delay(500); await w.Sim("mute=1"); Check("lost going: warns if stop never lands", !await w.C.StopAsync() && w.C.Notice!.StartsWith("Το στοπ δεν έφτασε"), w.C.Notice);
}
async Task Limit(World w)
{
    w.C.StartHold(1); await Task.Delay(3500); var t = await w.True(); Check("limit: stops at the top", t.Mode == 0 && Math.Abs(t.Mm - 1200) < 3, t); await w.C.EndHoldAsync(); Check("limit: no error", w.C.Status!.Error == 0);
}
async Task Rapid(World w)
{
    for (var i = 0; i < 12; i++) { w.C.StartHold(i % 2 == 0 ? 1 : -1); await Task.Delay(60 + i * 25); _ = w.C.EndHoldAsync(); await Task.Delay(i * 10); }
    await w.C.StopAsync(); await Task.Delay(900); var t = await w.True(); Check("rapid: ends still", t.Mode == 0 && !w.C.IsMoving, t);
    w.C.StartHold(1); await Task.Delay(900); Check("rapid: works after", (await w.True()).Mode != 0); await w.C.EndHoldAsync();
}

void Status()
{
    Check("json: old firmware", DeskStatus.TryParse("{\"h\":\"72\",\"homed\":false,\"inch\":false,\"err\":0,\"hot\":false,\"locked\":false,\"moving\":false,\"sens\":5,\"ip\":\"1.2.3.4\",\"mem\":[]}") is { Mm: null, ShortHeight: "72" });
    foreach (var bad in new[] { null, "", "x", "[]", "1", "{}", "{\"homed\":1,\"moving\":false}", "{\"homed\":true" }) Check($"json: rejects {bad ?? "null"}", DeskStatus.TryParse(bad) is null);
    Check("json: odd types survive", DeskStatus.TryParse("{\"homed\":true,\"moving\":false,\"mm\":\"9\",\"err\":1e99,\"ip\":5}") is { Mm: null, Error: 0, Ip: "" });
}
void Settings()
{
    var f = Path.Combine(Directory.CreateTempSubdirectory("desk").FullName, "settings.json");
    File.WriteAllText(f, "{\"Host\":\"192.168.2.31\",\"Hotkeys\":false,\"X\":10,\"Y\":20}");      // όπως το άφηνε η έκδοση 1.0
    var s = AppSettings.Load(f); Check("settings: 1.0 file opens in the tray", s is { Host: "192.168.2.31", Hotkeys: false, X: 10, Bar: false, Language: null });
    s.Bar = true; s.Language = "en"; Check("settings: saved", s.Save(f) && AppSettings.Load(f) is { Bar: true, Language: "en", Y: 20 });
    Check("language: greek", T("α", "a") == "α"); Greek = false; Check("language: english", T("α", "a") == "a"); Greek = true;
    Directory.Delete(Path.GetDirectoryName(f)!, true);
}
void Hosts()
{
    foreach (var (i, o) in new (string?, string?)[] { ("grafeio.local", "grafeio.local"), (" http://192.168.2.31/ ", "192.168.2.31"), ("localhost:8800", "localhost:8800"), ("", null), (null, null), ("a b", null), ("x/y", null), ("u:p@x", null), ("x?c=1", null), ("::1", null) })
        Check($"host: '{i}'", DeskClient.NormalizeHost(i) == o, DeskClient.NormalizeHost(i));
}
void Memories()
{
    var dir = Directory.CreateTempSubdirectory("desk"); var f = Path.Combine(dir.FullName, "sub", "m.json");
    var m = new MemoryStore(f); Check("mem: starts empty", m.Items.Count == 0);
    Check("mem: add", m.Add(" Όρθιος ", 1100) is null && m.Add("Καθιστός \"1\"", 740) is null); Check("mem: duplicate", m.Add("ΌΡΘΙΟΣ", 900) is not null); Check("mem: empty name", m.Add("  ", 900) is not null); Check("mem: long name", m.Add(new string('α', 21), 900) is not null); Check("mem: bad height", m.Add("x", 0) is not null);
    var again = new MemoryStore(f); Check("mem: survives restart", again.Items.SequenceEqual(m.Items) && again.Items[0] == new DeskMemory("Όρθιος", 1100), string.Join(",", again.Items));
    Check("mem: remove", again.Remove(again.Items[0]) && new MemoryStore(f).Items.Count == 1); Check("mem: remove missing", !again.Remove(new DeskMemory("x", 900)));
    File.WriteAllText(f, "{broken"); Check("mem: broken file", new MemoryStore(f).Items.Count == 0 && File.Exists(f + ".bad"));
    File.WriteAllText(f, "[null,{\"Name\":null,\"Mm\":900},{\"Name\":\"a\",\"Mm\":-5},{\"Name\":\"b\",\"Mm\":900},{\"Name\":\"B\",\"Mm\":901}]"); Check("mem: skips bad rows", new MemoryStore(f).Items is [{ Name: "b" }]);
    for (var i = 0; i < 30; i++) m.Add("n" + i, 900); Check("mem: max", m.Items.Count == MemoryStore.MaxCount); dir.Delete(true);
}

sealed class World : IDisposable
{
    readonly Process _p; readonly DeskClient _client; readonly HttpClient _sim = new() { Timeout = TimeSpan.FromSeconds(3) }; readonly CancellationTokenSource _cts = new(); readonly int _port;
    public DeskController C { get; }
    public World(string exe, int port, double mm, bool homed)
    {
        _port = port; _p = Process.Start(new ProcessStartInfo(exe, FormattableString.Invariant($"{port} {mm} {(homed ? 1 : 0)}")) { RedirectStandardOutput = true })!; _p.StandardOutput.ReadLine();
        _client = new DeskClient($"127.0.0.1:{port}"); C = new DeskController(_client); _ = C.RunAsync(_cts.Token);
    }
    public Task<string> Sim(string q) => _sim.GetStringAsync($"http://127.0.0.1:{_port}/sim?{q}");
    public async Task<(double Mm, int Mode)> True() { var p = (await Sim("x=1")).Split(' '); return (double.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1])); }
    public async Task Until(Func<bool> f, double sec) { var sw = Stopwatch.StartNew(); while (!f()) { if (sw.Elapsed.TotalSeconds > sec) throw new TimeoutException($"waited {sec} s, {C.Describe()} {C.Status}"); await Task.Delay(30); } }
    public void Dispose() { _cts.Cancel(); _client.Dispose(); _sim.Dispose(); _p.Kill(); _p.Dispose(); }
}
static class Ext { public static async Task<bool> EndHoldAsync2(this DeskController c) { await c.EndHoldAsync(); return c.Status is { Moving: false }; } }
/// <summary>Ένα νήμα για όλα, όπως το νήμα της οθόνης στην εφαρμογή.</summary>
sealed class Pump : SynchronizationContext
{
    readonly BlockingCollection<(SendOrPostCallback, object?)> _q = [];
    public override void Post(SendOrPostCallback d, object? state) { try { _q.Add((d, state)); } catch (InvalidOperationException) { } }
    public static void Run(Func<Task> f) { var p = new Pump(); SetSynchronizationContext(p); var t = f(); t.ContinueWith(_ => p._q.CompleteAdding(), TaskScheduler.Default); foreach (var (d, s) in p._q.GetConsumingEnumerable()) d(s); SetSynchronizationContext(null); t.GetAwaiter().GetResult(); }
}
