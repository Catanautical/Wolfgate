namespace Content.Server._WG.Knotting.Components;

/// <summary>The player in this body has been offered the confirmation, so it isn't offered again until the mind changes.</summary>
[RegisterComponent, Access(typeof(WGKnottingSystem))]
public sealed partial class WGKnotAskedComponent : Component;
