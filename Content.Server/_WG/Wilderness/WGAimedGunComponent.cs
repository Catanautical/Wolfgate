namespace Content.Server._WG.Wilderness;

/// <summary>
/// On a ship gun a player has just ordered to fire from a gunnery console, so <see cref="WGZoneSystem"/> hears its next
/// shot. Ship shields already take <c>GunShotEvent</c> on <c>FireControllableComponent</c>, and only one system may.
/// </summary>
[RegisterComponent]
public sealed partial class WGAimedGunComponent : Component
{
}
