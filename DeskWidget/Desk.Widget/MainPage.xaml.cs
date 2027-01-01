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
    bool _expanded, _settingsOpen, _hotkeysTaken;
    int? _error;
    double _fitted;
    string? _shownNotice;
    object? _confirming;      // μνήμη προς διαγραφή, ή HomeButton: περιμένει δεύτερο πάτημα

    public MainPage()
    {
        InitializeComponent();
        _settingsPath = Path.Combine(DataFolder, "settings.json");
        _settings = AppSettings.Load(_settingsPath);
        Greek = _settings.Language is { } chosen ? chosen == "el" : PrefersGreek;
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
        Localize();
        RenderMemories();
        Render();
        Loaded += OnLoaded;
    }

    void OnLoaded(object? sender, EventArgs e)
    {
        Loaded -= OnLoaded;
        SetExpanded(Docked);
#if WINDOWS
        if (DeskWindow.Current is { } shell)
        {
            shell.HookGrip(CompactGrip, () => SetExpanded(true));
            shell.HookGrip(HeightGrip, () => SetExpanded(false));
            shell.HookGrip(HeaderGrip, null);
            shell.Moved += (x, y) => { (_settings.X, _settings.Y) = (x, y); SaveSettings(); };
            shell.LostFocus += () => { foreach (var a in _arrows) a.End(); };
            shell.Hidden += () => { CancelConfirm(); ShowSettings(false); };
            shell.StopRequested += () => _ = _desk.StopAsync();
            shell.ExitRequested += () => OnExit(null, EventArgs.Empty);
            shell.HotkeyPressed += OnHotkey;
            _hotkeysTaken = _settings.Hotkeys && !shell.SetHotkeys(true);
            DeskWindow.UpdateAutostart();
            shell.Start(_settings.X, _settings.Y, CompactWidth, CompactHeightDip, Docked);
        }
#endif
        RenderSettings();
        _ = _desk.RunAsync(CancellationToken.None);
    }

    // ---------- γλώσσα ----------
    /// <summary>Ελληνικά και σε όποιον έχει τα Windows στα αγγλικά αλλά τα ελληνικά στις γλώσσες του.</summary>
    static bool PrefersGreek =>
#if WINDOWS
        global::Windows.System.UserProfile.GlobalizationPreferences.Languages.Any(l => l.StartsWith("el", StringComparison.OrdinalIgnoreCase));
#else
        System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "el";
#endif

    static string ResetText => T("Reset: βρες το μηδέν", "Reset: find the bottom");

    void Localize()
    {
        static void Explain(View view, string text, bool tooltip = false) { SemanticProperties.SetDescription(view, text); if (tooltip) ToolTipProperties.SetText(view, text); }
        Explain(CompactGrip, T("Ύψος γραφείου. Κλικ για άνοιγμα, σύρσιμο για μετακίνηση.", "Desk height. Click to open, drag to move."));
        foreach (var arrow in _arrows) Explain(arrow, arrow == CompactUp || arrow == Up ? T("Πάνω, όσο κρατάς", "Up, while you hold it") : T("Κάτω, όσο κρατάς", "Down, while you hold it"));
        Explain(CompactStop, T("Στοπ", "Stop"));
        Explain(SettingsButton, T("Ρυθμίσεις", "Settings"), true);
        Explain(CollapseButton, Docked ? T("Κρύψε το δίπλα στο ρολόι", "Hide it next to the clock") : T("Μάζεψε", "Collapse"), true);
        CollapseButton.Text = Docked ? "\uE921" : "\uE73F";
        StopButton.Text = T("Στοπ", "Stop");
        HomeButton.Text = ResetButton.Text = ResetText;
        NameEntry.Placeholder = T("Όνομα για το τωρινό ύψος", "Name for the current height");
        Explain(NameEntry, T("Όνομα νέας μνήμης", "Name of the new preset"));
        Explain(AddButton, T("Αποθήκευση του τωρινού ύψους", "Save the current height"), true);
        HostLabel.Text = T("Διεύθυνση γραφείου", "Desk address");
        Explain(HostEntry, HostLabel.Text);
        ExitButton.Text = T("Κλείσιμο του widget", "Quit the widget");
    }

    // ---------- εμφάνιση ----------
    bool Docked => !_settings.Bar;

    /// <summary>Όσο το παράθυρο είναι κρυμμένο, ό,τι θέλει προσοχή βγαίνει σαν ειδοποίηση των Windows.</summary>
    static void Alert(string text)
    {
#if WINDOWS
        if (DeskWindow.Current is { IsHidden: true } shell) shell.Notify(text);
#endif
    }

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
                if (_desk.NoticeIsWarning) Alert(_shownNotice);
            }
        }
        if (_desk.Status is { } now)
        {
            if (_error == 0 && now.Error != 0) Alert(state);      // π.χ. σύγκρουση ενώ πάει σε μνήμη
            _error = now.Error;
        }
        Message.Text = _desk.Notice ?? "";
        Message.IsVisible = _desk.Notice is not null;
        SetTone(Message, _desk.NoticeIsWarning);

        HomeButton.IsVisible = _desk.Status is { Homed: false, Moving: false } && _desk.Link == LinkState.Online && !_settingsOpen;
        LockButton.Text = _desk.Status is { Locked: true } ? T("Ξεκλείδωμα γραφείου", "Unlock the desk") : T("Κλείδωμα γραφείου", "Lock the desk");
#if WINDOWS
        DeskWindow.Current?.SetTooltip($"{T("Γραφείο", "Desk")}: {_desk.HeightText} {_desk.UnitText}\n{_desk.Notice ?? state}");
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
            SemanticProperties.SetDescription(go, $"{T("Πήγαινε", "Go to")}: {memory.Name}, {DeskController.Cm(memory.Mm)} cm");
            go.Clicked += (_, _) => { CancelConfirm(); _ = _desk.GoToAsync(memory.Mm); };
            var name = new Label { Text = memory.Name, LineBreakMode = LineBreakMode.TailTruncation, VerticalOptions = LayoutOptions.Center, FontSize = 14 };
            var height = new Label { Text = $"{DeskController.Cm(memory.Mm)} cm", VerticalOptions = LayoutOptions.Center };
            SetTone(height, false);
            var text = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 8, Padding = new(12, 0), InputTransparent = true, Children = { name, height } };
            Grid.SetColumn(height, 1);

            var delete = new Button { Text = asking ? T("Διαγραφή;", "Delete?") : "\uE74D", HeightRequest = 38, Padding = 0 };
            if (!asking) delete.Style = (Style)Application.Current!.Resources["Icon"];
            SemanticProperties.SetDescription(delete, $"{(asking ? T("Επιβεβαίωση διαγραφής", "Confirm delete") : T("Διαγραφή", "Delete"))}: {memory.Name}");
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
        static string Is(bool on) => on ? T("Ναι", "On") : T("Όχι", "Off");
#if WINDOWS
        AutostartButton.Text = $"{T("Άνοιγμα μαζί με τα Windows", "Start with Windows")}: {Is(DeskWindow.Autostart)}";
#endif
        BarButton.Text = $"{T("Μπάρα πάντα πάνω στην οθόνη", "Always-visible bar")}: {Is(_settings.Bar)}";
        HotkeysButton.Text = $"{T("Συντομεύσεις πληκτρολογίου", "Keyboard shortcuts")}: {Is(_settings.Hotkeys)}";
        HotkeysNote.Text = T("Ctrl+Alt+Shift+1 έως 9: μνήμες. Ctrl+Alt+Shift+0: στοπ.", "Ctrl+Alt+Shift+1 to 9: presets. Ctrl+Alt+Shift+0: stop.")
            + (_hotkeysTaken ? T(" Κάποια τη χρησιμοποιεί άλλο πρόγραμμα.", " Another app is using one of them.") : "");
        SetTone(HotkeysNote, _hotkeysTaken);
        LanguageButton.Text = $"Γλώσσα / Language: {T("Ελληνικά", "English")}";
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
    void OnCollapse(object? sender, EventArgs e)
    {
#if WINDOWS
        if (Docked) { DeskWindow.Current?.Hide(); return; }
#endif
        SetExpanded(false);
    }
    void OnToggleSettings(object? sender, EventArgs e) { CancelConfirm(); ShowSettings(!_settingsOpen); }

    void OnHome(object? sender, EventArgs e)
    {
        if (_desk.IsMoving) { _ = _desk.StopAsync(); return; }
        if (!Equals(_confirming, HomeButton))
        {
            AskConfirm(HomeButton);
            HomeButton.Text = ResetButton.Text = T("Κατεβαίνει μέχρι κάτω. Ξαναπάτα", "It goes all the way down. Press again");
            return;
        }
        CancelConfirm();
        _ = _desk.HomeAsync();
    }

    void OnAddMemory(object? sender, EventArgs e)
    {
        CancelConfirm();
        if (_desk.Link != LinkState.Online || _desk.Status is not { } s) { _desk.Say(T("Δεν βρίσκω το γραφείο", "Can't find the desk"), true); return; }
        if (!s.Homed) { _desk.Say(T("Χρειάζεται πρώτα reset", "Needs a reset first"), true); return; }
        if (_desk.IsMoving) { _desk.Say(T("Περίμενε να σταματήσει", "Wait until it stops"), true); return; }
        if (s.Mm is not { } mm) { _desk.Say(T("Οι μνήμες θέλουν τον νέο κώδικα στο ESP32", "Presets need the newer ESP32 firmware"), true); return; }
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
        if (!_memories.Remove(memory)) _desk.Say(T("Δεν μπόρεσα να αποθηκεύσω", "Couldn't save"), true);
        RenderMemories();
    }

    void AskConfirm(object what) { CancelConfirm(); _confirming = what; _confirmTimer.Start(); }
    void CancelConfirm()
    {
        _confirmTimer.Stop();
        if (_confirming is null) return;
        var wasMemory = _confirming is DeskMemory;
        _confirming = null;
        HomeButton.Text = ResetButton.Text = ResetText;
        if (wasMemory) RenderMemories();
    }

    async void OnLock(object? sender, EventArgs e)
    {
        if (_desk.Status is { } s) await _desk.SetLockedAsync(!s.Locked);
        else _desk.Say(T("Δεν βρίσκω το γραφείο", "Can't find the desk"), true);
    }

    void OnHostChanged(object? sender, EventArgs e)
    {
        if (DeskClient.NormalizeHost(HostEntry.Text) is not { } host) { _desk.Say(T("Γράψε όνομα ή IP, π.χ. grafeio.local", "Type a name or IP, e.g. grafeio.local"), true); HostEntry.Text = _client.Host; return; }
        if (host == _client.Host) return;
        _client.TrySetHost(host);
        HostEntry.Text = _settings.Host = host;
        SaveSettings();
        _desk.Refresh();
    }

    void SaveSettings() { if (!_settings.Save(_settingsPath)) _desk.Say(T("Δεν μπόρεσα να αποθηκεύσω τις ρυθμίσεις", "Couldn't save the settings"), true); }

    void OnAutostart(object? sender, EventArgs e)
    {
#if WINDOWS
        if (!DeskWindow.SetAutostart(!DeskWindow.Autostart)) _desk.Say(T("Τα Windows δεν δέχτηκαν την αλλαγή", "Windows didn't accept the change"), true);
        RenderSettings();
#endif
    }

    void OnHotkeys(object? sender, EventArgs e)
    {
        _settings.Hotkeys = !_settings.Hotkeys;
#if WINDOWS
        _hotkeysTaken = DeskWindow.Current?.SetHotkeys(_settings.Hotkeys) == false;
#endif
        SaveSettings();
        RenderSettings();
    }

    void OnBar(object? sender, EventArgs e)
    {
        _settings.Bar = !_settings.Bar;
        SaveSettings();
        Localize();
        RenderSettings();
#if WINDOWS
        DeskWindow.Current?.SetDocked(Docked);
#endif
    }

    void OnLanguage(object? sender, EventArgs e)
    {
        Greek = !Greek;
        _settings.Language = Greek ? "el" : "en";
        CancelConfirm();
        _desk.ClearNotice();
        Localize();
        RenderMemories();
        RenderSettings();
        Render();
        SaveSettings();
    }

    void OnHotkey(int number)
    {
        CancelConfirm();
        if (number == 0) _ = _desk.StopAsync();
        else if (number <= _memories.Items.Count) _ = _desk.GoToAsync(_memories.Items[number - 1].Mm);
        else _desk.Say(T($"Δεν υπάρχει {number}η μνήμη", $"There is no preset {number}"), true);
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
