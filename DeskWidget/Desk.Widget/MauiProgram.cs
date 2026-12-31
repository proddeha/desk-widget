using Microsoft.Maui.LifecycleEvents;

namespace Desk.Widget;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
#if WINDOWS
        builder.ConfigureLifecycleEvents(e => e.AddWindows(w => w.OnWindowCreated(DeskWindow.Attach)));
#endif
        return builder.Build();
    }
}
