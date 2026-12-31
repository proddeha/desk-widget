using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Desk.Widget;

public sealed partial class HoldButton
{
    partial void AttachPlatform()
    {
        if (Handler?.PlatformView is not UIElement view) { End(); return; }
        // Το κουμπί των Windows «καταπίνει» αυτά τα γεγονότα, γι' αυτό handledEventsToo
        view.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (e.GetCurrentPoint(view).Properties is { IsRightButtonPressed: false, IsMiddleButtonPressed: false }) Begin();
        }), true);
        view.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => End()), true);
        view.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => End()), true);
        view.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => End()), true);
        view.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) => { if (e.Key is VirtualKey.Space or VirtualKey.Enter) Begin(); }), true);
        view.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) => { if (e.Key is VirtualKey.Space or VirtualKey.Enter) End(); }), true);
        view.LostFocus += (_, _) => End();
    }
}
