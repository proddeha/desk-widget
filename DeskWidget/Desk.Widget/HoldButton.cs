namespace Desk.Widget;

/// <summary>Κουμπί που ισχύει όσο το κρατάς. Το τέλος έρχεται πάντα, ακόμα κι αν ο δείκτης φύγει ή χαθεί η εστίαση.</summary>
public sealed partial class HoldButton : Button
{
    bool _held;

    public event Action? HoldStarted;
    public event Action? HoldEnded;

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        AttachPlatform();
    }

    partial void AttachPlatform();

    void Begin() { if (_held) return; _held = true; HoldStarted?.Invoke(); }
    public void End() { if (!_held) return; _held = false; HoldEnded?.Invoke(); }
}
