using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.Graphics;
using WinWindow = Microsoft.UI.Xaml.Window;

namespace Desk.Widget;

/// <summary>Ό,τι κάνει το παράθυρο widget: πάντα μπροστά, χωρίς πλαίσιο, εικονίδιο δίπλα στο ρολόι, συντομεύσεις, εκκίνηση με τα Windows.</summary>
internal sealed class DeskWindow
{
    const int Margin = 16, DragThreshold = 5;

    public static DeskWindow? Current { get; private set; }
    public static void Attach(WinWindow window) => Current ??= new DeskWindow(window);

    readonly WinWindow _window;
    readonly AppWindow _app;
    readonly nint _hwnd;
    readonly SubclassProc _proc;      // κρατιέται εδώ για να μη τη μαζέψει ο garbage collector όσο την καλούν τα Windows
    readonly nint _icon;
    double _compactWidth, _compactHeight, _width, _height;   // σε μονάδες ανεξάρτητες από την ανάλυση
    PointInt32? _compact;             // πάνω αριστερή γωνία της μαζεμένης μπάρας, σε pixel
    bool _growLeft, _growUp, _dragging, _started, _exiting, _trayShown;
    string _tooltip = "Γραφείο";

    public event Action<int, int>? Moved;
    public event Action? LostFocus, StopRequested, ExitRequested;
    public event Action<int>? HotkeyPressed;

    DeskWindow(WinWindow window)
    {
        _window = window;
        _hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        _app = window.AppWindow;
        RemoveTitleBar();
        _app.MoveAndResize(new RectInt32(-32000, -32000, 300, 60));      // κρυφό μέχρι να ξέρουμε θέση και μέγεθος
        _app.IsShownInSwitchers = false;
        _app.Closing += (_, e) => { if (_exiting) return; e.Cancel = true; Hide(); };   // Alt+F4: πάει δίπλα στο ρολόι
        window.Activated += (_, e) => { if (e.WindowActivationState == WindowActivationState.Deactivated) LostFocus?.Invoke(); };
        _icon = LoadImage(0, Path.Combine(AppContext.BaseDirectory, "appicon.ico"), ImageIcon, GetSystemMetrics(SmallIconWidth), GetSystemMetrics(SmallIconHeight), LoadFromFile);
        _proc = OnMessage;
        SetWindowSubclass(_hwnd, _proc, 1, 0);
        ShowTray();
    }

    void RemoveTitleBar()
    {
        _window.ExtendsContentIntoTitleBar = false;
        if (_app.Presenter is not OverlappedPresenter p) return;
        p.IsResizable = p.IsMaximizable = p.IsMinimizable = false;
        p.IsAlwaysOnTop = true;
        p.SetBorderAndTitleBar(true, false);
    }

    /// <summary>Το MAUI ζωγραφίζει και δική του γραμμή τίτλου μέσα στο παράθυρο και αφήνει χώρο γι' αυτήν. Δεν έχει ρύθμιση που να τη βγάζει.</summary>
    void RemoveMauiTitle()
    {
        // Η περιοχή της έμενε «τίτλος» και για τα Windows: έκλεβαν το πάτημα από τα βελάκια για να σύρουν το παράθυρο
        _window.SetTitleBar(null);
        var regions = InputNonClientPointerSource.GetForWindowId(_app.Id);
        regions.ClearAllRegionRects();
        regions.RegionsChanged += (r, _) =>      // το MAUI την ξαναβάζει όταν αλλάζει μέγεθος το παράθυρο
        {
            if (r.GetRegionRects(NonClientRegionKind.Caption) is { Length: > 0 }) r.ClearRegionRects(NonClientRegionKind.Caption);
        };

        if (Find(_window.Content, "AppTitleBarContainer") is { } title) title.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
        if (Find(_window.Content, "ContentGrid") is not { } content || VisualTreeHelper.GetParent(content) is not FrameworkElement around) return;
        // Το κενό του ContentGrid το ξαναβάζει το ίδιο το MAUI, οπότε το ακυρώνουμε από το στοιχείο που το περιέχει
        void Cancel() => around.Margin = new Microsoft.UI.Xaml.Thickness(0, -content.Margin.Top, 0, 0);
        content.RegisterPropertyChangedCallback(FrameworkElement.MarginProperty, (_, _) => Cancel());
        Cancel();
    }
    static FrameworkElement? Find(DependencyObject? from, string name)
    {
        if (from is null) return null;
        if (from is FrameworkElement f && f.Name == name) return f;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(from); i++)
            if (Find(VisualTreeHelper.GetChild(from, i), name) is { } found) return found;
        return null;
    }

    // ---------- θέση και μέγεθος ----------
    public void Start(int? x, int? y, double compactWidth, double compactHeight)
    {
        (_compactWidth, _compactHeight) = (compactWidth, compactHeight);
        _compact = x is { } px && y is { } py ? new PointInt32(px, py) : null;
        _started = true;
        RemoveTitleBar();
        RemoveMauiTitle();
        Resize(compactWidth, compactHeight);
    }

    public void Resize(double width, double height)
    {
        (_width, _height) = (width, height);
        if (_started && !_dragging) Place();
    }

    void Place()
    {
        var scale = GetDpiForWindow(_hwnd) / 96.0;
        var small = Pixels(_compactWidth, _compactHeight, scale);
        var size = Pixels(_width, _height, scale);

        var area = _compact is { } c
            ? DisplayArea.GetFromPoint(new PointInt32(c.X + small.Width / 2, c.Y + small.Height / 2), DisplayAreaFallback.Nearest).WorkArea
            : DisplayArea.Primary.WorkArea;
        var at = _compact ?? new PointInt32(area.X + area.Width - small.Width - Margin, area.Y + area.Height - small.Height - Margin);
        at = Inside(at, small, area);      // μπορεί να αποσυνδέθηκε οθόνη ή να άλλαξε ανάλυση
        _compact = at;

        // Ανοίγει προς το κέντρο της οθόνης, με την κοντινή γωνία ακίνητη
        _growLeft = at.X + small.Width / 2 > area.X + area.Width / 2;
        _growUp = at.Y + small.Height / 2 > area.Y + area.Height / 2;
        var to = Inside(new PointInt32(_growLeft ? at.X + small.Width - size.Width : at.X, _growUp ? at.Y + small.Height - size.Height : at.Y), size, area);
        _app.MoveAndResize(new RectInt32(to.X, to.Y, size.Width, size.Height));
    }

    static PointInt32 Inside(PointInt32 p, SizeInt32 size, RectInt32 area) => new(
        Math.Max(area.X, Math.Min(p.X, area.X + area.Width - size.Width)),
        Math.Max(area.Y, Math.Min(p.Y, area.Y + area.Height - size.Height)));

    /// <summary>Από αυτό το σημείο σέρνεται το παράθυρο. Αν δεν συρθεί, είναι κλικ.</summary>
    public void HookGrip(VisualElement grip, Action? clicked)
    {
        if (grip.Handler?.PlatformView is not UIElement view) return;
        CursorPoint from = default;
        PointInt32 start = default;
        var pressed = false;

        if (clicked is not null)
        {
            view.IsTabStop = view.UseSystemFocusVisuals = true;      // ανοίγει και με το πληκτρολόγιο
            view.KeyDown += (_, e) => { if (e.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space) { e.Handled = true; clicked(); } };
        }
        view.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(view).Properties.IsLeftButtonPressed || !GetCursorPos(out from)) return;
            start = _app.Position;
            pressed = view.CapturePointer(e.Pointer);
        };
        view.PointerMoved += (_, _) =>
        {
            if (!pressed || !GetCursorPos(out var now)) return;
            if (!_dragging && Math.Abs(now.X - from.X) < DragThreshold && Math.Abs(now.Y - from.Y) < DragThreshold) return;
            _dragging = true;
            _app.Move(new PointInt32(start.X + now.X - from.X, start.Y + now.Y - from.Y));
        };
        void Finish(bool released)
        {
            if (!pressed) return;
            pressed = false;
            view.ReleasePointerCaptures();
            if (_dragging) Drop();
            else if (released) clicked?.Invoke();
        }
        view.PointerReleased += (_, _) => Finish(true);
        view.PointerCanceled += (_, _) => Finish(false);
        view.PointerCaptureLost += (_, _) => Finish(false);
    }

    void Drop()
    {
        _dragging = false;
        var (at, size) = (_app.Position, _app.Size);
        var small = Pixels(_compactWidth, _compactHeight, GetDpiForWindow(_hwnd) / 96.0);
        _compact = new PointInt32(_growLeft ? at.X + size.Width - small.Width : at.X, _growUp ? at.Y + size.Height - small.Height : at.Y);
        Place();
        Moved?.Invoke(_compact.Value.X, _compact.Value.Y);
    }

    SizeInt32 Pixels(double width, double height, double scale) => new(
        (int)Math.Ceiling(width * scale) + _app.Size.Width - _app.ClientSize.Width,
        (int)Math.Ceiling(height * scale) + _app.Size.Height - _app.ClientSize.Height);

    // ---------- εμφάνιση ----------
    void Show() { _app.Show(true); _window.Activate(); SetForegroundWindow(_hwnd); }
    void Hide() { LostFocus?.Invoke(); _app.Hide(); }

    public static void ShowRunningInstance()
    {
        AllowSetForegroundWindow(AnyProcess);
        PostMessage(Broadcast, ShowMessage, 0, 0);
    }

    public void Exit()
    {
        _exiting = true;
        SetHotkeys(false);
        if (_trayShown) { var data = TrayData(); ShellNotifyIcon(TrayDelete, ref data); }
        Microsoft.Maui.Controls.Application.Current?.Quit();
    }

    // ---------- συντομεύσεις: Ctrl+Alt+Shift+0..9 ----------
    public bool SetHotkeys(bool on)
    {
        var all = true;
        for (var n = 0; n <= 9; n++)
        {
            UnregisterHotKey(_hwnd, n);
            if (on) all &= RegisterHotKey(_hwnd, n, HotkeyCtrlAltShiftNoRepeat, (uint)('0' + n));
        }
        return all;
    }

    // ---------- εκκίνηση με τα Windows ----------
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "DeskWidget";
    static string RunValue => $"\"{Environment.ProcessPath}\"";
    public static bool Autostart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(RunName) is string v && v.Equals(RunValue, StringComparison.OrdinalIgnoreCase); }
    }
    public static bool SetAutostart(bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) k.SetValue(RunName, RunValue); else k.DeleteValue(RunName, throwOnMissingValue: false);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return false; }
    }

    // ---------- εικονίδιο δίπλα στο ρολόι ----------
    void ShowTray() { var data = TrayData(); _trayShown = ShellNotifyIcon(TrayAdd, ref data); }

    public void SetTooltip(string text)
    {
        if (text.Length > 127) text = text[..127];
        if (text == _tooltip) return;
        _tooltip = text;
        var data = TrayData();
        if (_trayShown) ShellNotifyIcon(TrayModify, ref data);
    }

    NotifyIconData TrayData() => new()
    {
        Size = Marshal.SizeOf<NotifyIconData>(), Window = _hwnd, Id = 1, Flags = TrayMessageIconTip,
        CallbackMessage = TrayCallback, Icon = _icon, Tip = _tooltip, Info = "", InfoTitle = "",
    };

    void ShowMenu()
    {
        var menu = CreatePopupMenu();
        AppendMenu(menu, 0, 1, _app.IsVisible ? "Απόκρυψη" : "Εμφάνιση");
        AppendMenu(menu, 0, 2, "Στοπ");
        AppendMenu(menu, MenuSeparator, 0, null);
        AppendMenu(menu, 0, 3, "Κλείσιμο");
        GetCursorPos(out var at);
        SetForegroundWindow(_hwnd);      // αλλιώς το μενού δεν κλείνει όταν κάνεις κλικ αλλού
        var choice = TrackPopupMenu(menu, MenuReturnCommand, at.X, at.Y, 0, _hwnd, 0);
        DestroyMenu(menu);
        if (choice == 1) Toggle();
        else if (choice == 2) StopRequested?.Invoke();
        else if (choice == 3) ExitRequested?.Invoke();
    }
    void Toggle() { if (_app.IsVisible) Hide(); else Show(); }

    nint OnMessage(nint hwnd, uint message, nint w, nint l, nuint id, nuint data)
    {
        if (message == HotkeyMessage) HotkeyPressed?.Invoke((int)w);
        else if (message == TrayCallback)
        {
            if ((l & 0xFFFF) == LeftButtonUp) Toggle();
            else if ((l & 0xFFFF) == RightButtonUp) ShowMenu();
        }
        else if (message == ShowMessage) Show();
        else if (message == TaskbarCreated) ShowTray();       // ξεκίνησε ξανά ο Explorer
        else if (message is DpiChanged or DisplayChanged && _started && !_dragging)
            _window.DispatcherQueue.TryEnqueue(() => { if (!_dragging) Place(); });
        return DefSubclassProc(hwnd, message, w, l);
    }

    // ---------- Win32 ----------
    const uint HotkeyMessage = 0x0312, DpiChanged = 0x02E0, DisplayChanged = 0x007E, TrayCallback = 0x8001, HotkeyCtrlAltShiftNoRepeat = 0x4007;
    const uint TrayAdd = 0, TrayModify = 1, TrayDelete = 2, TrayMessageIconTip = 7, MenuSeparator = 0x800, MenuReturnCommand = 0x100, ImageIcon = 1, LoadFromFile = 0x10;
    const int LeftButtonUp = 0x0202, RightButtonUp = 0x0205, SmallIconWidth = 49, SmallIconHeight = 50, AnyProcess = -1;
    const nint Broadcast = 0xFFFF;
    static readonly uint ShowMessage = RegisterWindowMessage("DeskWidget.Show"), TaskbarCreated = RegisterWindowMessage("TaskbarCreated");

    delegate nint SubclassProc(nint hwnd, uint message, nint w, nint l, nuint id, nuint data);
    [StructLayout(LayoutKind.Sequential)] struct CursorPoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NotifyIconData
    {
        public int Size; public nint Window; public uint Id, Flags, CallbackMessage; public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags; public Guid Item; public nint BalloonIcon;
    }
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)] static extern bool ShellNotifyIcon(uint what, ref NotifyIconData data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint hwnd, SubclassProc proc, nuint id, nuint data);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint hwnd, uint message, nint w, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(nint hwnd, uint message, nint w, nint l);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out CursorPoint point);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll", EntryPoint = "LoadImageW", CharSet = CharSet.Unicode)] static extern nint LoadImage(nint module, string name, uint type, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", EntryPoint = "AppendMenuW", CharSet = CharSet.Unicode)] static extern bool AppendMenu(nint menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint hwnd, nint rect);
}
