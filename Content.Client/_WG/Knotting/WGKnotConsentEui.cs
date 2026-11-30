using Content.Client.Eui;
using Content.Shared._WG.Knotting;
using JetBrains.Annotations;
using Robust.Client.Graphics;

namespace Content.Client._WG.Knotting;

/// <summary>Client side of the spawn-time knotting confirmation. Closing the window counts as no.</summary>
[UsedImplicitly]
public sealed class WGKnotConsentEui : BaseEui
{
    private readonly WGKnotConsentWindow _window;
    private bool _answered;

    public WGKnotConsentEui()
    {
        _window = new WGKnotConsentWindow();
        _window.AcceptButton.OnPressed += _ => Answer(true);
        _window.DenyButton.OnPressed += _ => Answer(false);
        _window.OnClose += () => Answer(false);
    }

    /// <summary>Sends the first answer only; closing after a button press sends nothing more.</summary>
    private void Answer(bool accepted)
    {
        if (_answered)
            return;

        _answered = true;
        SendMessage(new WGKnotConsentMessage(accepted));
        _window.Close();
    }

    public override void Opened()
    {
        IoCManager.Resolve<IClyde>().RequestWindowAttention();
        _window.OpenCentered();
    }

    public override void Closed()
    {
        base.Closed();
        _answered = true;
        _window.Close();
    }
}
