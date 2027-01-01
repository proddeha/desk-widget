using System.Diagnostics;

namespace Desk.Core;

public enum LinkState { Connecting, Online, Offline }

/// <summary>
/// Η λογική του χειριστηρίου. Όλες οι κλήσεις γίνονται από το ίδιο νήμα (της οθόνης), οπότε δεν χρειάζονται locks.
/// Το ESP32 κρατάει τα όρια και τις προστασίες· εδώ φροντίζουμε να φτάνει πάντα το στοπ.
/// </summary>
public sealed class DeskController(IDeskLink link)
{
    static readonly TimeSpan HoldEvery = TimeSpan.FromMilliseconds(150);   // το ESP32 σταματάει μόνο του στα 450 ms
    static readonly TimeSpan HoldTimeout = TimeSpan.FromMilliseconds(700);
    static readonly TimeSpan StopTimeout = TimeSpan.FromMilliseconds(800);
    static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(2);
    static readonly TimeSpan FirstTimeout = TimeSpan.FromSeconds(5);       // η πρώτη αναζήτηση του grafeio.local αργεί
    const int StopAttempts = 6;
    const int AlreadyThereMm = 3;

    CancellationTokenSource? _hold;
    CancellationTokenSource _wake = new();
    int _action;                 // αυξάνει με κάθε εντολή του χρήστη, για να ξέρει η παλιά ότι ξεπεράστηκε
    long _sent, _shown;          // σειρά αιτημάτων: παλιά απάντηση δεν σβήνει νεότερη
    int _failures;
    long _goToAt;

    public DeskStatus? Status { get; private set; }
    public LinkState Link { get; private set; } = LinkState.Connecting;
    public int HoldDirection { get; private set; }
    public int? TargetMm { get; private set; }
    /// <summary>Προσωρινό μήνυμα για τον χρήστη (π.χ. «Είναι ήδη εκεί»).</summary>
    public string? Notice { get; private set; }
    public bool NoticeIsWarning { get; private set; }

    public bool IsMoving => HoldDirection != 0 || TargetMm is not null || Status is { Moving: true };
    public event Action? Changed;

    /// <summary>Ρωτάει το γραφείο για το ύψος του μέχρι να ακυρωθεί.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            if (HoldDirection == 0) await AskAsync("ping", Link == LinkState.Online ? CommandTimeout : FirstTimeout, ct);
            var wait = Link != LinkState.Online ? 2000 : IsMoving ? 250 : 1000;
            using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, _wake.Token);
            try { await Task.Delay(wait, either.Token); }
            catch (OperationCanceledException) { if (_wake.IsCancellationRequested) { _wake.Dispose(); _wake = new(); } }
        }
    }

    /// <summary>Ρώτα αμέσως, χωρίς να περιμένεις τον επόμενο γύρο.</summary>
    public void Refresh() => _wake.Cancel();

    // ---------- κίνηση όσο κρατάς ----------
    public void StartHold(int direction)
    {
        if (direction is not (1 or -1)) throw new ArgumentOutOfRangeException(nameof(direction));
        if (HoldDirection != 0) return;
        if (Refusal(needsHeight: true) is { } why) { Say(why, true); return; }
        if (IsMoving) { _ = StopAsync(); return; }   // πάει ήδη σε μνήμη: το πάτημα σημαίνει στοπ, όπως στα κουμπιά του γραφείου
        _action++;
        HoldDirection = direction;
        Notice = null;
        _hold = new CancellationTokenSource();
        _ = HoldLoopAsync(direction, _hold.Token);
        Changed?.Invoke();
    }

    async Task HoldLoopAsync(int direction, CancellationToken ct)
    {
        var moved = false;
        try
        {
            while (true)
            {
                var started = Stopwatch.GetTimestamp();
                var s = await AskAsync($"hold&d={direction}", HoldTimeout, ct);
                if (s is { Moving: true, Error: 0 }) moved = true;
                else if (s is not null && (moved || s.Error != 0)) return;   // όριο, σύγκρουση ή στοπ από αλλού: θέλει νέο πάτημα
                var rest = HoldEvery - Stopwatch.GetElapsedTime(started);
                if (rest > TimeSpan.Zero) await Task.Delay(rest, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    public Task EndHoldAsync() => HoldDirection == 0 ? Task.CompletedTask : StopAsync();

    // ---------- στοπ ----------
    /// <summary>Ξαναστέλνει το στοπ μέχρι το γραφείο να απαντήσει ότι σταμάτησε. False αν δεν τα κατάφερε.</summary>
    public async Task<bool> StopAsync()
    {
        var stopsByItself = HoldDirection != 0;      // το ESP32 σταματάει μόνο του όταν χαθούν τα «κρατάω»
        var mine = ++_action;
        _hold?.Cancel();
        _hold = null;
        HoldDirection = 0;
        TargetMm = null;
        Changed?.Invoke();
        for (var i = 0; i < StopAttempts; i++)
        {
            var s = await AskAsync("stop", StopTimeout, CancellationToken.None);
            if (mine != _action) return true;        // ο χρήστης έδωσε νεότερη εντολή
            if (s is { Moving: false }) return true;
            await Task.Delay(120);
            if (mine != _action) return true;
        }
        if (!stopsByItself) Say(T("Το στοπ δεν έφτασε! Πάτα ένα κουμπί πάνω στο γραφείο.", "The stop didn't get through! Press a button on the desk."), true);
        return false;
    }

    // ---------- μνήμες ----------
    public async Task GoToAsync(int mm)
    {
        if (IsMoving)
        {
            // Το δεύτερο κλικ ενός διπλού κλικ δεν είναι στοπ· οτιδήποτε αργότερα είναι
            if (TargetMm == mm && Stopwatch.GetElapsedTime(_goToAt) < TimeSpan.FromMilliseconds(500)) return;
            await StopAsync();
            return;
        }
        if (Refusal(needsHeight: true) is { } why) { Say(why, true); return; }
        if (Status is not { Mm: not null } now) { Say(T("Οι μνήμες θέλουν τον νέο κώδικα στο ESP32", "Presets need the newer ESP32 firmware"), true); return; }
        if (mm < now.LowMm || mm > now.HighMm) { Say(T($"Έξω από τα όρια ({Cm(now.LowMm)}–{Cm(now.HighMm)} cm)", $"Outside the limits ({Cm(now.LowMm)}–{Cm(now.HighMm)} cm)"), true); return; }

        var mine = ++_action;
        _goToAt = Stopwatch.GetTimestamp();
        TargetMm = mm;
        Notice = null;
        Changed?.Invoke();
        var s = await AskAsync($"goto&mm={mm}", CommandTimeout, CancellationToken.None);
        if (mine != _action) return;
        if (s is { Moving: true }) { Refresh(); return; }
        TargetMm = null;
        if (s is null) Say(T("Δεν απάντησε το γραφείο, ξαναπάτα", "The desk didn't answer, try again"), true);
        else if (s.Mm is { } at && Math.Abs(at - mm) <= AlreadyThereMm) Say(T("Είναι ήδη εκεί", "Already there"), false);
        else Say(Refusal(needsHeight: true) ?? T("Δεν ξεκίνησε, ξαναπάτα", "It didn't start, try again"), true);
    }

    // ---------- reset και κλείδωμα ----------
    /// <summary>Κατεβάζει το γραφείο μέχρι κάτω για να βρει το μηδέν.</summary>
    public async Task HomeAsync()
    {
        if (IsMoving) { await StopAsync(); return; }
        if (Refusal(needsHeight: false) is { } why) { Say(why, true); return; }
        _action++;
        Notice = null;
        if (await AskAsync("home", CommandTimeout, CancellationToken.None) is not { Moving: true }) Say(T("Το reset δεν ξεκίνησε, ξαναπάτα", "The reset didn't start, try again"), true);
        Refresh();
    }

    public async Task SetLockedAsync(bool locked)
    {
        // Το ESP32 έχει μόνο «άλλαξε», οπότε ρωτάμε πρώτα πώς είναι τώρα
        if (await AskAsync("ping", CommandTimeout, CancellationToken.None) is not { } s) { Say(T("Δεν απάντησε το γραφείο, ξαναπάτα", "The desk didn't answer, try again"), true); return; }
        if (s.Locked != locked && await AskAsync("lock", CommandTimeout, CancellationToken.None) is null) Say(T("Δεν απάντησε το γραφείο, ξαναπάτα", "The desk didn't answer, try again"), true);
    }

    // ---------- μηνύματα ----------
    public void Say(string text, bool warning) { Notice = text; NoticeIsWarning = warning; Changed?.Invoke(); }
    public void ClearNotice() { if (Notice is null) return; Notice = null; Changed?.Invoke(); }

    public static string Cm(int mm) => (mm / 10.0).ToString("0.0");

    public string HeightText => Status switch
    {
        null or { Homed: false } => "--",
        { Mm: { } mm } => Cm(mm),
        var s => s.ShortHeight,
    };
    public string UnitText => Status is { Mm: null, Inches: true } ? "in" : "cm";

    /// <summary>Η μόνιμη κατάσταση του γραφείου σε μία γραμμή, και αν είναι κάτι που θέλει προσοχή.</summary>
    public (string Text, bool Warning) Describe() => (Link, Status) switch
    {
        (LinkState.Connecting, _) or (_, null) when Link != LinkState.Offline => (T("Σύνδεση…", "Connecting…"), false),
        (LinkState.Offline, _) or (_, null) => (T("Δεν βρίσκω το γραφείο", "Can't find the desk"), true),
        (_, { Error: DeskStatus.ErrorCollision }) => (T("Σύγκρουση, σταμάτησε (E05)", "Collision, stopped (E05)"), true),
        (_, { Error: DeskStatus.ErrorStall }) => (T("Το μοτέρ δεν γύρισε (E15)", "The motor didn't turn (E15)"), true),
        (_, { Error: not 0 } s) => (T($"Σφάλμα E{s.Error:00}", $"Error E{s.Error:00}"), true),
        (_, { Hot: true }) => (T("Το μοτέρ ξεκουράζεται", "The motor is cooling down"), true),
        (_, { Locked: true }) => (T("Κλειδωμένο", "Locked"), false),
        (_, { Moving: true, Homed: false }) => (T("Κατεβαίνει για reset", "Going down to reset"), false),
        (_, { Homed: false }) => (T("Χρειάζεται reset", "Needs a reset"), true),
        _ when TargetMm is { } t => (T($"Πάει στα {Cm(t)} cm", $"Going to {Cm(t)} cm"), false),
        (_, { Moving: true }) => (T("Κινείται", "Moving"), false),
        _ => (T("Συνδεδεμένο", "Connected"), false),
    };

    string? Refusal(bool needsHeight) => this switch
    {
        { Link: not LinkState.Online } or { Status: null } => T("Δεν βρίσκω το γραφείο", "Can't find the desk"),
        { Status.Locked: true } => T("Είναι κλειδωμένο", "It is locked"),
        { Status.Hot: true } => T("Το μοτέρ ξεκουράζεται", "The motor is cooling down"),
        { Status.Homed: false } when needsHeight => T("Χρειάζεται πρώτα reset", "Needs a reset first"),
        _ => null,
    };

    async Task<DeskStatus?> AskAsync(string command, TimeSpan timeout, CancellationToken ct)
    {
        var order = ++_sent;
        DeskStatus? s;
        try { s = await link.SendAsync(command, timeout, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && command == "ping") { return null; }
        if (s is not null)
        {
            _failures = 0;
            if (order < _shown) return s;
            _shown = order;
            Status = s;
            Link = LinkState.Online;
            // «goto» που μόλις στάλθηκε: μέχρι να απαντηθεί, μια παλιότερη απάντηση δεν σημαίνει ότι έφτασε
            if (!s.Moving && !command.StartsWith("goto", StringComparison.Ordinal) && Stopwatch.GetElapsedTime(_goToAt) > CommandTimeout) TargetMm = null;
        }
        else if (++_failures >= 2) Link = LinkState.Offline;   // μία χαμένη απάντηση στο WiFi δεν είναι βλάβη
        Changed?.Invoke();
        return s;
    }
}
