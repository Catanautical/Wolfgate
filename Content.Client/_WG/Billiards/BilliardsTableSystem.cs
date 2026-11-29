using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Client._WG.Billiards.UI;
using Content.Shared._WG.Billiards;
using Content.Shared.Popups;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Client._WG.Billiards;

/// <summary>
/// Replays shots on every billiards table and draws the balls: on the table's own sprite when it has a balls layer,
/// and in the game window.
/// </summary>
public sealed class BilliardsTableSystem : SharedBilliardsTableSystem
{
    public const float Apron = 0.175f;

    private const float Rail = 0.2f;
    private const float TableLength = BilliardsSimulation.Length + Rail * 2f;
    private const float ContactSoundInterval = 0.08f;
    private const float SpriteMargin = 1.35f;

    public static readonly Vector2 SpriteSize = new(TableLength, TableLength + Apron);

    private static readonly ProtoId<ShaderPrototype> Shader = "WGBilliardsBalls";
    private static readonly Vector2 Hidden = new(-10f, -10f);
    private static readonly Vector2 Felt = new(BilliardsSimulation.Length, BilliardsSimulation.Width);
    private static readonly Vector2 SpriteExtent = Felt + new Vector2(SpriteMargin * 2f);
    private static readonly Vector2 BallLayerScale = SpriteExtent / SpriteSize;
    private static readonly AudioParams ContactAudio = AudioParams.Default.WithVolume(-6f).WithVariation(0.15f);

    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private IPlayerManager _player = default!;

    private readonly Dictionary<EntityUid, Display> _displays = new();
    private readonly HashSet<EntityUid> _rolling = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<WGBilliardsTableComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<WGBilliardsTableComponent, AfterAutoHandleStateEvent>(OnState);
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        using var query = EntityQueryEnumerator<WGBilliardsTableComponent, SpriteComponent>();
        while (query.MoveNext(out var uid, out var table, out var sprite))
        {
            if (!_displays.TryGetValue(uid, out var display))
            {
                display = new Display(table.Shots);
                _displays.Add(uid, display);

                // Tables without a balls layer still replay shots for the window, but need no shader of their own.
                if (_sprite.LayerMapTryGet((uid, sprite), WGBilliardsTableLayers.Balls, out var layer, false))
                {
                    var shader = _prototype.Index(Shader).InstanceUnique();
                    shader.SetParameter("extent", SpriteExtent);
                    shader.SetParameter("flipped", 0f);
                    shader.SetParameter("stage", 0f);
                    shader.SetParameter("background", 0f);
                    shader.SetParameter("guideNormal", Vector2.Zero);
                    display.Shader = shader;
                    sprite.LayerSetShader(layer, shader);
                    _sprite.LayerSetScale((uid, sprite), layer, BallLayerScale);
                }
            }

            Animate((uid, table), display, frameTime);

            if (display.Shader is not { } layerShader)
                continue;

            // Only push uniforms while something on the table changes: balls rolling, a cue drawn, the view turned.
            var aiming = IsAiming((uid, table));
            var facing = (_transform.GetWorldRotation(uid) + _eye.CurrentEye.Rotation).GetCardinalDir();
            if (!display.Changed && display.Simulation == null && !aiming && !display.WasAiming
                && facing == display.Facing)
            {
                continue;
            }

            display.Changed = false;
            display.WasAiming = aiming;
            display.Facing = facing;

            var feltShift = (-facing.ToAngle()).RotateVec(new Vector2(0f, Apron / 2f));
            layerShader.SetParameter("origin", new Vector2(-SpriteMargin) - feltShift);

            var pull = aiming ? table.AimPower : -1f;
            ApplyShader(display, layerShader, display.Balls, table.AimDirection, pull, 0f);
        }
    }

    public bool TryGetBalls(EntityUid uid, [NotNullWhen(true)] out Vector2[]? balls)
    {
        balls = _displays.GetValueOrDefault(uid)?.Balls;
        return balls != null;
    }

    public bool TryApplyShader(EntityUid uid,
        ShaderInstance shader,
        Vector2[] balls,
        Vector2 direction,
        float pull,
        float guide)
    {
        if (!_displays.TryGetValue(uid, out var display))
            return false;

        ApplyShader(display, shader, balls, direction, pull, guide);
        return true;
    }

    protected override void UpdateUi(Entity<WGBilliardsTableComponent> ent)
    {
        if (UserInterface.TryGetOpenUi(ent.Owner, WGBilliardsUiKey.Key, out var bui))
            bui.Update();
    }

    private static void ApplyShader(Display display,
        ShaderInstance shader,
        Vector2[] balls,
        Vector2 direction,
        float pull,
        float guide)
    {
        shader.SetParameter("balls", balls);
        shader.SetParameter("spinAxis", display.SpinAxis);
        shader.SetParameter("spinTurn", display.SpinTurn);
        shader.SetParameter("cueDirection", direction);
        shader.SetParameter("cuePull", pull);
        shader.SetParameter("guideLength", guide);
    }

    private static void Roll(Display display, int ball, Vector2 travel)
    {
        var distance = travel.Length();
        if (distance <= 0f)
            return;

        var axis = new Vector3(-travel.Y, travel.X, 0f) / distance;
        var turn = Quaternion.CreateFromAxisAngle(axis, distance / BilliardsSimulation.BallRadius);
        var spin = Quaternion.Normalize(turn * display.Spins[ball]);

        display.Spins[ball] = spin;
        display.SpinAxis[ball] = new Vector2(spin.X, spin.Y);
        display.SpinTurn[ball] = new Vector2(spin.Z, spin.W);
    }

    private void OnShutdown(Entity<WGBilliardsTableComponent> ent, ref ComponentShutdown args)
    {
        _rolling.Remove(ent);
        if (_displays.Remove(ent, out var display))
            display.Shader?.Dispose();
    }

    private void OnState(Entity<WGBilliardsTableComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (_displays.TryGetValue(ent, out var display))
            display.Changed = true;

        var settled = false;
        if (ent.Comp.ShotEnd != null)
            _rolling.Add(ent);
        else
            settled = _rolling.Remove(ent);

        UpdateUi(ent);

        if (settled)
            AnnounceTurn(ent);
    }

    private void AnnounceTurn(Entity<WGBilliardsTableComponent> ent)
    {
        var table = ent.Comp;
        UserInterface.TryGetOpenUi<BilliardsBoundUserInterface>(ent.Owner, WGBilliardsUiKey.Key, out var bui);

        if (table.Mode == BilliardsMode.Freeplay)
        {
            if (table.BallInHand)
                bui?.ShowTurnCallout(true);

            return;
        }

        if (_player.LocalEntity is not { } user
            || table.Finished
            || table.Turn >= table.Players.Count
            || table.Players[table.Turn].Entity != GetNetEntity(user)
            || (table.Players.Count == 1 && !table.BallInHand))
        {
            return;
        }

        if (bui != null)
            bui.ShowTurnCallout(table.BallInHand);
        else
            Popup.PopupEntity(Loc.GetString("wg-billiards-popup-your-turn"), user, user, PopupType.Large);
    }

    private void Animate(Entity<WGBilliardsTableComponent> ent, Display display, float frameTime)
    {
        var table = ent.Comp;
        if (table.Balls.Count != BilliardsSimulation.BallCount)
        {
            Array.Fill(display.Balls, Hidden);
            return;
        }

        if (table.ShotEnd == null)
        {
            display.Simulation = null;
            display.Shots = table.Shots;

            for (var ball = 0; ball < BilliardsSimulation.BallCount; ball++)
            {
                display.Balls[ball] = table.Balls[ball].Pocketed ? Hidden : table.Balls[ball].Position;
            }

            return;
        }

        if (display.Simulation is not { } simulation || display.Shots != table.Shots)
        {
            var seenFromStart = display.Shots != table.Shots;
            simulation = new BilliardsSimulation(table.Balls, table.ShotVelocity, table.Jolt);
            display.Simulation = simulation;
            display.Shots = table.Shots;
            display.Contacts = 0;
            display.NextContactSound = 0f;
            display.Elapsed = seenFromStart || table.ShotStart is not { } start
                ? 0f
                : (float) (Timing.CurTime - start).TotalSeconds;
        }

        display.Elapsed += frameTime;
        simulation.AdvanceTo(display.Elapsed);

        for (var ball = 0; ball < BilliardsSimulation.BallCount; ball++)
        {
            if (simulation.Pocketed[ball])
            {
                display.Balls[ball] = Hidden;
                continue;
            }

            if (display.Balls[ball] != Hidden)
                Roll(display, ball, simulation.Positions[ball] - display.Balls[ball]);

            display.Balls[ball] = simulation.Positions[ball];
        }

        if (simulation.Contacts == display.Contacts)
            return;

        display.Contacts = simulation.Contacts;
        if (display.Elapsed < display.NextContactSound)
            return;

        display.NextContactSound = display.Elapsed + ContactSoundInterval;
        _audio.PlayEntity(table.ContactSound, Filter.Local(), ent, false, ContactAudio);
    }

    /// <summary>One table's replayed balls and their spin, and the shader that draws them on its sprite, if it has one.</summary>
    private sealed class Display
    {
        public readonly Vector2[] Balls = new Vector2[BilliardsSimulation.BallCount];
        public readonly Quaternion[] Spins = new Quaternion[BilliardsSimulation.BallCount];
        public readonly Vector2[] SpinAxis = new Vector2[BilliardsSimulation.BallCount];
        public readonly Vector2[] SpinTurn = new Vector2[BilliardsSimulation.BallCount];
        public ShaderInstance? Shader;
        public BilliardsSimulation? Simulation;
        public bool Changed = true;
        public bool WasAiming;
        public Direction Facing = Direction.Invalid;
        public int Shots;
        public int Contacts;
        public float Elapsed;
        public float NextContactSound;

        public Display(int shots)
        {
            Shots = shots;
            Array.Fill(Spins, Quaternion.Identity);
            Array.Fill(SpinTurn, Vector2.UnitY);
        }
    }
}
