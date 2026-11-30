using Robust.Shared.Network;

namespace Content.Server._WG.Knotting.Components;

/// <summary>The player confirmed knotting for this body when it spawned. It holds only for that player.</summary>
[RegisterComponent, Access(typeof(WGKnottingSystem))]
public sealed partial class WGKnotConfirmedComponent : Component
{
    /// <summary>The player who said yes.</summary>
    [ViewVariables]
    public NetUserId User;
}
