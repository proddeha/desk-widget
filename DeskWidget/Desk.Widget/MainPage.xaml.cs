using Desk.Core;

namespace Desk.Widget;

public partial class MainPage : ContentPage
{
    const double CompactWidth = 268, CompactHeightDip = 50, ExpandedWidth = 300;
    static readonly TimeSpan ConfirmFor = TimeSpan.FromSeconds(4);

    // Οι μεταβλητές DESKWIDGET_DATA και DESKWIDGET_HOST υπάρχουν μόνο για δοκιμές με εικονικό γραφείο
    public static string DataFolder { get; } = Environment.GetEnvironmentVariable("DESKWIDGET_DATA") is { Length: > 0 } test ? test
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskWidget");

    readonly string _settingsPath;
    readonly AppSettings _settings;
    readonly MemoryStore _memories;
    readonly DeskClient _client;
    readonly DeskController _desk;
    readonly IDispatcherTimer _noticeTimer, _confirmTimer;
    readonly HoldButton[] _arrows;
    bool _expanded, _settingsOpen;
    double _fitted;
    string? _shownNotice;
    object? _confirming;      // μνήμη προς διαγραφή, ή HomeButton: περιμένει δεύτερο πάτημα

    public MainPage()
    {
        InitializeComponent();
        _settingsPath = Path.Combine(DataFolder, "settings.json");
        _settings = AppSettings.Load(_settingsPath);
        _memories = new MemoryStore(Path.Combine(DataFolder, "memories.json"));
        _client = new DeskClient(Environment.GetEnvironmentVariable("DESKWIDGET_HOST") is { Length: > 0 } host ? host : _settings.Host);
        _desk = new DeskController(_client);
        _desk.Changed += Render;

        _arrows = [CompactUp, CompactDown, Up, Down];
        foreach (var arrow in _arrows)
        {
            var direction = arrow == CompactUp || arrow == Up ? 1 : -1;
            arrow.HoldStarted += () => { CancelConfirm(); _desk.StartHold(direction); };
            arrow.HoldEnded += () => _ = _desk.EndHoldAsync();
        }

        _noticeTimer = Dispatcher.CreateTimer();
        _noticeTimer.IsRepeating = false;
        _noticeTimer.Tick += (_, _) => _desk.ClearNotice();
        _confirmTimer = Dispatcher.CreateTimer();
        _confirmTimer.IsRepeating = false;
        _confirmTimer.Interval = ConfirmFor;
        _confirmTimer.Tick += (_, _) => CancelConfirm();

        HostEntry.Text = _client.Host;
        RenderMemories();
        Render();
        Loaded += OnLoaded;
    }

    void OnLoaded(object? sender, EventArgs e)
    {
        Loaded -= OnLoaded;
#if WINDOWS
        if (DeskWindow.Current is { } shell)
        {
            shell.Start(_settings.X, _settings.Y, CompactWidth, CompactHeightDip);
            shell.HookGrip(CompactGrip, () => SetExpanded(true));
            shell.HookGrip(HeightGrip, () => SetExpanded(false));
            shell.HookGrip(HeaderGrip, null);
            shell.Moved += (x, y) => { (_settings.X, _settings.Y) = (x, y); SaveSettings(); };
            shell.LostFocus += () => { foreach (var a in _arrows) a.End(); };
            shell.StopRequested += () => _ = _desk.StopAsync();
            shell.ExitRequested += () => OnExit(null, EventArgs.Empty);
            shell.HotkeyPressed += OnHotkey;
            if (_settings.Hotkeys && !shell.SetHotkeys(true)) _desk.Say("Κάποια συντόμευση τη χρησιμοποιεί άλλο πρόγραμμα", true);
        }
#endif
        RenderSettings();
        Fit();
        _ = _desk.RunAsync(CancellationToken.None);
    }

    // ---------- εμφάνιση ----------
    void Render()
    {
        var (state, warning) = _desk.Describe();
        CompactHeight.Text = HeightLabel.Text = _desk.HeightText;
        CompactUnit.Text = UnitLabel.Text = _desk.UnitText;
        StateLabel.Text = state;
        SetTone(StateLabel, warning);

        // Στη μαζεμένη μορφή δεύτερη γραμμή μόνο όταν υπάρχει κάτι να πει
        var quiet = _desk.Notice is null && _desk.Link == LinkState.Online && !warning && !_desk.IsMoving && _desk.Status is { Locked: false };
        CompactState.IsVisible = !quiet;
        CompactState.Text = _desk.Notice ?? state;
        SetTone(CompactState, _desk.Notice is null ? warning : _desk.NoticeIsWarning);

        if (_shownNotice != _desk.Notice)
        {
            _shownNotice = _desk.Notice;
            _noticeTimer.Stop();
            if (_shownNotice is not null)
            {
                _noticeTimer.Interval = TimeSpan.FromSeconds(_desk.NoticeIsWarning ? 8 : 4);
                _noticeTimer.Start();
            }
        }
        Message.Text = _desk.Notice ?? "";
        Message.IsVisible = _desk.Notice is not null;
        SetTone(Message, _desk.NoticeIsWarning);

        HomeButton.IsVisible = _desk.Status is { Homed: false, Moving: false } && _desk.Link == LinkState.Online && !_settingsOpen;
        LockButton.Text = _desk.Status is { Locked: true } ? "Ξεκλείδωμα γραφείου" : "Κλείδωμα γραφείου";
#if WINDOWS
        DeskWindow.Current?.SetTooltip($"Γραφείο: {_desk.HeightText} {_desk.UnitText}\n{_desk.Notice ?? state}");
#endif
        Fit();
    }

    static void SetTone(Label label, bool warning) => label.SetAppThemeColor(Label.TextColorProperty,
        Shade(warning ? "WarnL" : "SoftL"), Shade(warning ? "WarnD" : "SoftD"));
    static Color Shade(string key) => (Color)Application.Current!.Resources[key];

    void RenderMemories()
    {
        MemoryList.Clear();
        foreach (var memory in _memories.Items)
        {
            var asking = Equals(_confirming, memory);
            var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(asking ? 84 : 36)], ColumnSpacing = 4, HeightRequest = 38 };

            var go = new Button { HeightRequest = 38 };
            SemanticProperties.SetDescription(go, $"Πήγαινε: {memory.Name}, {DeskController.Cm(memory.Mm)} cm");
            go.Clicked += (_, _) => { CancelConfirm(); _ = _desk.GoToAsync(memory.Mm); };
            var name = new Label { Text = memory.Name, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center, FontSize = 14 };
            var height = new Label { Text = $"{DeskController.Cm(memory.Mm)} cm", VerticalOptions = LayoutOptions.Center };
            SetTone(height, false);
            var text = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8, Padding = new(12, 0), InputTransparent = true, Children = { name, height } };
            Grid.SetColumn(height, 1);

            var delete = new Button { Text = asking ? "Διαγραφή;" : "\uE74D", HeightRequest = 38, Padding = 0 };
            if (!asking) delete.Style = (Style)Application.Current!.Resources["Icon"];
            SemanticProperties.SetDescription(delete, asking ? $"Επιβεβαίωση διαγραφής: {memory.Name}" : $"Διαγραφή: {memory.Name}");
            delete.Clicked += (_, _) => OnDelete(memory);
            Grid.SetColumn(delete, 1);

            row.Children.Add(go);
            row.Children.Add(text);
            row.Children.Add(delete);
            MemoryList.Add(row);
        }
        MemoryScroll.IsVisible = _memories.Items.Count > 0;
        Fit();
    }

    void RenderSettings()
    {
#if WINDOWS
        AutostartButton.Text = $"Άνοιγμα μαζί με τα Windows: {(DeskWindow.Autostart ? "Ναι" : "Όχι")}";
#endif
        HotkeysButton.Text = $"Συντομεύσεις πληκτρολογίου: {(_settings.Hotkeys ? "Ναι" : "Όχι")}";
    }

    void SetExpanded(bool expanded)
    {
        foreach (var a in _arrows) a.End();
        CancelConfirm();
        _expanded = expanded;
        Compact.IsVisible = !expanded;
        Expanded.IsVisible = expanded;
        if (!expanded) ShowSettings(false);
        Fit();
    }

    void ShowSettings(bool open)
    {
        _settingsOpen = open;
        SettingsPane.IsVisible = open;
        MemoryPane.IsVisible = !open;
        if (open) RenderSettings();
        Render();
    }

    /// <summary>Το παράθυρο παίρνει ακριβώς το ύψος του περιεχομένου.</summary>
    void Fit()
    {
#if WINDOWS
        if (Expanded.Handler is null || DeskWindow.Current is not { } shell) return;
        var height = _expanded ? Math.Ceiling(Expanded.Measure(ExpandedWidth, double.PositiveInfinity).Height) : CompactHeightDip;
        if (height == _fitted || height < 1) return;
        _fitted = height;
        shell.Resize(_expanded ? ExpandedWidth : CompactWidth, height);
#endif
    }

    // ---------- πατήματα ----------
    void OnStop(object? sender, EventArgs e) { CancelConfirm(); _ = _desk.StopAsync(); }
    void OnCollapse(object? sender, EventArgs e) => SetExpanded(false);
    void OnToggleSettings(object? sender, EventArgs e) { CancelConfirm(); ShowSettings(!_settingsOpen); }

    void OnHome(object? sender, EventArgs e)
    {
        if (_desk.IsMoving) { _ = _desk.StopAsync(); return; }
        if (!Equals(_confirming, HomeButton))
        {
            AskConfirm(HomeButton);
            HomeButton.Text = ResetButton.Text = "Κατεβαίνει μέχρι κάτω. Ξαναπάτα";
            return;
        }
        CancelConfirm();
        _ = _desk.HomeAsync();
    }

    void OnAddMemory(object? sender, EventArgs e)
    {
        CancelConfirm();
        if (_desk.Link != LinkState.Online || _desk.Status is not { } s) { _desk.Say("Δεν βρίσκω το γραφείο", true); return; }
        if (!s.Homed) { _desk.Say("Χρειάζεται πρώτα reset", true); return; }
        if (_desk.IsMoving) { _desk.Say("Περίμενε να σταματήσει", true); return; }
        if (s.Mm is not { } mm) { _desk.Say("Οι μνήμες θέλουν τον νέο κώδικα στο ESP32", true); return; }
        if (_memories.Add(NameEntry.Text, mm) is { } problem) { _desk.Say(problem, true); return; }
        NameEntry.Text = "";
        _desk.ClearNotice();
        RenderMemories();
    }

    void OnNameChanged(object? sender, TextChangedEventArgs e) { if (e.NewTextValue?.Length > 0) _desk.ClearNotice(); }

    void OnDelete(DeskMemory memory)
    {
        if (!Equals(_confirming, memory)) { AskConfirm(memory); RenderMemories(); return; }
        CancelConfirm();
        if (!_memories.Remove(memory)) _desk.Say("Δεν μπόρεσα να αποθηκεύσω", true);
        RenderMemories();
    }

    void AskConfirm(object what) { CancelConfirm(); _confirming = what; _confirmTimer.Start(); }
    void CancelConfirm()
    {
        _confirmTimer.Stop();
        if (_confirming is null) return;
        var wasMemory = _confirming is DeskMemory;
        _confirming = null;
        HomeButton.Text = ResetButton.Text = "Reset: βρες το μηδέν";
        if (wasMemory) RenderMemories();
    }

    async void OnLock(object? sender, EventArgs e)
    {
        if (_desk.Status is { } s) await _desk.SetLockedAsync(!s.Locked);
        else _desk.Say("Δεν βρίσκω το γραφείο", true);
    }

    void OnHostChanged(object? sender, EventArgs e)
    {
        if (DeskClient.NormalizeHost(HostEntry.Text) is not { } host) { _desk.Say("Γράψε όνομα ή IP, π.χ. grafeio.local", true); HostEntry.Text = _client.Host; return; }
        if (host == _client.Host) return;
        _client.TrySetHost(host);
        HostEntry.Text = _settings.Host = host;
        SaveSettings();
        _desk.Refresh();
    }

    void SaveSettings() { if (!_settings.Save(_settingsPath)) _desk.Say("Δεν μπόρεσα να αποθηκεύσω τις ρυθμίσεις", true); }

    void OnAutostart(object? sender, EventArgs e)
    {
#if WINDOWS
        if (!DeskWindow.SetAutostart(!DeskWindow.Autostart)) _desk.Say("Τα Windows δεν δέχτηκαν την αλλαγή", true);
        RenderSettings();
#endif
    }

    void OnHotkeys(object? sender, EventArgs e)
    {
        _settings.Hotkeys = !_settings.Hotkeys;
#if WINDOWS
        if (DeskWindow.Current?.SetHotkeys(_settings.Hotkeys) == false) _desk.Say("Κάποια συντόμευση τη χρησιμοποιεί άλλο πρόγραμμα", true);
#endif
        SaveSettings();
        RenderSettings();
    }

    void OnHotkey(int number)
    {
        CancelConfirm();
        if (number == 0) _ = _desk.StopAsync();
        else if (number <= _memories.Items.Count) _ = _desk.GoToAsync(_memories.Items[number - 1].Mm);
        else _desk.Say($"Δεν υπάρχει {number}η μνήμη", true);
    }

    async void OnExit(object? sender, EventArgs e)
    {
        // Χωρίς το widget δεν υπάρχει στοπ στην οθόνη, οπότε δεν αφήνουμε το γραφείο να κινείται
        if (_desk.IsMoving && !await _desk.StopAsync()) return;
#if WINDOWS
        DeskWindow.Current?.Exit();
#endif
    }
}
