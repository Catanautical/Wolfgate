using Content.Server._WG.Drones;
using Robust.Shared.Map;

namespace Content.Server._Mono.NPC.HTN;

public sealed partial class ShipTargetingSystem
{
    [Dependency] private WGDroneFireGuardSystem _wgDroneFire = default!;

    /// <summary>Whether a drone's gun holds fire because its line to the aim point crosses its own side.</summary>
    private bool WGDroneHoldsFire(EntityUid? user, EntityUid gun, MapCoordinates aim)
    {
        return _wgDroneFire.HoldsFire(user, gun, aim);
    }
}
