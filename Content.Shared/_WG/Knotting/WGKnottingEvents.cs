using Content.Shared.DoAfter;
using Content.Shared.Eui;
using Robust.Shared.Serialization;

namespace Content.Shared._WG.Knotting;

/// <summary>Finishes a participant pulling a knot apart early.</summary>
[Serializable, NetSerializable]
public sealed partial class WGKnotPullApartDoAfterEvent : DoAfterEvent
{
    /// <summary>The knot being pulled apart, so a later knot between the same pair is left alone.</summary>
    [DataField]
    public int KnotId;

    public WGKnotPullApartDoAfterEvent()
    {
    }

    public WGKnotPullApartDoAfterEvent(int knotId)
    {
        KnotId = knotId;
    }

    public override DoAfterEvent Clone() => new WGKnotPullApartDoAfterEvent(KnotId);
}

/// <summary>The spawned player's answer to the knotting confirmation for this round.</summary>
[Serializable, NetSerializable]
public sealed class WGKnotConsentMessage : EuiMessageBase
{
    public readonly bool Accepted;

    public WGKnotConsentMessage(bool accepted)
    {
        Accepted = accepted;
    }
}
