using Content.Shared.Weapons.Ranged.Components;

namespace Content.Shared.Weapons.Ranged.Systems;

public abstract partial class SharedGunSystem
{
    /// <summary>
    /// Ends the burst <see cref="AttemptShots"/> keeps firing, so a gun told to hold fire doesn't go on shooting at the
    /// aim it was last given.
    /// </summary>
    public void WgStopShots(EntityUid gun)
    {
        if (TryComp<AutoShootGunComponent>(gun, out var auto))
            auto.RemainingTime = TimeSpan.Zero;
    }
}
