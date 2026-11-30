using Content.Server.EUI;
using Content.Shared._WG.Knotting;
using Content.Shared.Eui;

namespace Content.Server._WG.Knotting;

/// <summary>Asks a freshly spawned player to confirm knotting for this body.</summary>
public sealed class WGKnotConsentEui : BaseEui
{
    private readonly WGKnottingSystem _knotting;
    private readonly EntityUid _body;

    public WGKnotConsentEui(WGKnottingSystem knotting, EntityUid body)
    {
        _knotting = knotting;
        _body = body;
    }

    public override void HandleMessage(EuiMessageBase msg)
    {
        base.HandleMessage(msg);

        if (msg is WGKnotConsentMessage { Accepted: true })
            _knotting.Confirm(_body, Player);

        Close();
    }
}
