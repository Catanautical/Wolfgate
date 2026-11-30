namespace Content.Server._WG.Knotting.Components;

/// <summary>The player confirmed knotting for this body when it spawned.</summary>
[RegisterComponent, Access(typeof(WGKnottingSystem))]
public sealed partial class WGKnotConfirmedComponent : Component;
