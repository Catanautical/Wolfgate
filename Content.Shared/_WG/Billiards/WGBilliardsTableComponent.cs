using System.Numerics;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Shared._WG.Billiards;

/// <summary>A billiards table. On a table built from several pieces, the game lives on the root piece.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true, fieldDeltas: true)]
[AutoGenerateComponentPause]
public sealed partial class WGBilliardsTableComponent : Component
{
    /// <summary>The table is built from several of these side by side, which share one game.</summary>
    [DataField]
    public bool MultiTile;

    /// <summary>How far from any piece of a multi-piece table a player may stand.</summary>
    [DataField]
    public float Range = 2f;

    [DataField, AutoNetworkedField]
    public BilliardsMode Mode = BilliardsMode.Unselected;

    [DataField, AutoNetworkedField]
    public List<BilliardsBall> Balls = new();

    [ViewVariables, AutoNetworkedField]
    public List<BilliardsPlayer> Players = new();

    /// <summary>Scores of players who left this rack, given back if they rejoin it.</summary>
    [ViewVariables, AutoNetworkedField]
    public Dictionary<NetEntity, int> LeftScores = new();

    [DataField, AutoNetworkedField]
    public int Turn;

    [DataField, AutoNetworkedField]
    public bool BallInHand;

    [DataField, AutoNetworkedField]
    public int SolidsPlayer = -1;

    [DataField, AutoNetworkedField]
    public bool Finished;

    [DataField, AutoNetworkedField]
    public int Winner = -1;

    [DataField, AutoNetworkedField]
    public EntityUid? Aimer;

    [DataField, AutoNetworkedField]
    public Vector2 AimDirection = Vector2.UnitX;

    [DataField, AutoNetworkedField]
    public float AimPower;

    [DataField, AutoNetworkedField]
    public int Shots;

    [DataField, AutoNetworkedField]
    public Vector2 ShotVelocity;

    /// <summary>Velocity given to every ball by a jolt of the grid, in table space. Zero for a normal shot.</summary>
    [DataField, AutoNetworkedField]
    public Vector2 Jolt;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField, AutoNetworkedField]
    public TimeSpan? ShotStart;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField, AutoNetworkedField]
    public TimeSpan? ShotEnd;

    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField, AutoNetworkedField]
    public TimeSpan LastActivity;

    /// <summary>How long a table sits untouched before anyone may start a new game on it.</summary>
    [DataField]
    public TimeSpan IdleReset = TimeSpan.FromMinutes(2);

    [DataField]
    public bool AwaitingBreak;

    [DataField]
    public int KillerLives = 3;

    /// <summary>A player whose turn it is and who is further than this can be skipped.</summary>
    [DataField]
    public float AbsentRange = 4f;

    [DataField]
    public SoundSpecifier StrikeSound = new SoundCollectionSpecifier("Dice");

    [DataField]
    public SoundSpecifier ContactSound = new SoundCollectionSpecifier("Dice");
}

/// <summary>A billiards cue. One must be in hand to play.</summary>
[RegisterComponent]
public sealed partial class WGBilliardsCueComponent : Component;
