namespace Desk.Widget.WinUI;

public partial class App : MauiWinUIApplication
{
    static Mutex? _single;

    public App()
    {
        // Οι δοκιμές με δικό τους φάκελο δεδομένων δεν μπερδεύονται με το κανονικό widget
        var test = Environment.GetEnvironmentVariable("DESKWIDGET_DATA") is { Length: > 0 };
        _single = new Mutex(initiallyOwned: true, test ? @"Local\DeskWidget.Test" : @"Local\DeskWidget", out var first);
        if (!first)
        {
            if (!DeskWindow.StartsQuiet) DeskWindow.ShowRunningInstance();   // τρέχει ήδη: φέρε εκείνο μπροστά
            Environment.Exit(0);
        }
        InitializeComponent();
        UnhandledException += (_, e) => Report(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report(e.ExceptionObject as Exception);
    }

    /// <summary>Αν κλείσει απότομα, αφήνει τον λόγο δίπλα στις ρυθμίσεις.</summary>
    static void Report(Exception? e)
    {
        try { File.WriteAllText(Path.Combine(Directory.CreateDirectory(MainPage.DataFolder).FullName, "error.log"), $"{DateTime.Now:s}\n{e}"); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
