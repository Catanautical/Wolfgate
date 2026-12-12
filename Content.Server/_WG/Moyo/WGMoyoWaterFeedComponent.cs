using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Server._WG.Moyo;

/// <summary>
/// The abyssal hardsuit's life support. It lets out only the heat its wearer has over normal. On a Moyo whose internals
/// draw on a tank of water vapour it also tops up the wearer's thirst and keeps the wearer cool, for as long as the
/// vapour lasts. Driven by WGMoyoWaterFeedSystem.
/// </summary>
[RegisterComponent, Access(typeof(WGMoyoWaterFeedSystem))]
public sealed partial class WGMoyoWaterFeedComponent : Component
{
    /// <summary>
    /// Thirst a mole of water vapour gives. A mole of water is 18 u, and a unit drunk is worth 8 thirst (Water's
    /// SatiateThirst gives 4 a metabolism tick, at the default 0.5 u a tick).
    /// </summary>
    [DataField]
    public float ThirstPerMole = 144f;

    /// <summary>The most thirst it gives a second, enough to outrun a sealed membrane's drain.</summary>
    [DataField]
    public float ThirstPerSecond = 2f;

    /// <summary>The share of outside heat that gets in while the water cools the suit: the basic hardsuit and helmet's.</summary>
    [DataField]
    public float CooledHeatShare = 0.001f;

    /// <summary>The share of the body's heat that leaks out once the body is no warmer than normal.</summary>
    [DataField]
    public float ColdLeakShare = 0.001f;

    /// <summary>
    /// Kelvin over normal the water cools the body down to: under the vent's own line, and where the body's regulation
    /// still carries nearly all of its heat, so in cool air the water does nothing.
    /// </summary>
    [DataField]
    public float CoolAbove = 1f;

    /// <summary>The most heat the water takes out of the body, in joules a second.</summary>
    [DataField]
    public float CoolingWatts = 6000f;

    /// <summary>Moles of vapour a kilojoule of cooling uses: the vent's 0.2 thirst a kilojoule, at ThirstPerMole.</summary>
    [DataField]
    public float MolesPerKilojoule = 0.0014f;

    /// <summary>Seconds for the water to close about two thirds of an overheated core's gap to the skin.</summary>
    [DataField]
    public float CoreCoolSeconds = 10f;

    /// <summary>Time between feeds.</summary>
    [DataField]
    public TimeSpan Interval = TimeSpan.FromSeconds(1);

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer))]
    public TimeSpan NextFeed;

    /// <summary>The water was flowing at the last feed. The popups come when this changes.</summary>
    [ViewVariables]
    public bool Flowing;
}
