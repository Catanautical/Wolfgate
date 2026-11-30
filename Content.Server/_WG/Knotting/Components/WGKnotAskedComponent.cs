using Robust.Shared.Network;

namespace Content.Server._WG.Knotting.Components;

/// <summary>A player in this body has been offered the confirmation, so that player isn't offered it again.</summary>
[RegisterComponent, Access(typeof(WGKnottingSystem))]
public sealed partial class WGKnotAskedComponent : Component
{
    /// <summary>The player who was asked.</summary>
    [ViewVariables]
    public NetUserId User;
}
