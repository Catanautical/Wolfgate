using System.Linq;
using System.Numerics;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.SSDIndicator;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Shared._WG.Billiards;

/// <summary>
/// Opens billiards tables, seats players and takes their shots. The server works each shot out to its end; clients
/// replay it with the same <see cref="BilliardsSimulation"/>.
/// </summary>
public abstract class SharedBilliardsTableSystem : EntitySystem
{
    [Dependency] protected IGameTiming Timing = default!;
    [Dependency] protected SharedUserInterfaceSystem UserInterface = default!;
    [Dependency] protected SharedPopupSystem Popup = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MobStateSystem _mobState = default!;

    public const float MinShotPower = 0.03f;

    private const float MinAimLength = 0.001f;
    private const int MaxPieces = 12;

    private static readonly Vector2i[] Neighbours = { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };

    private readonly List<(EntityUid Uid, Vector2i Tile)> _pieces = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<WGBilliardsTableComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<WGBilliardsTableComponent, ActivateInWorldEvent>(OnActivate);
        SubscribeLocalEvent<WGBilliardsTableComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<WGBilliardsTableComponent, BoundUserInterfaceCheckRangeEvent>(OnRangeCheck);

        Subs.BuiEvents<WGBilliardsTableComponent>(WGBilliardsUiKey.Key, subs =>
        {
            subs.Event<BoundUIClosedEvent>(OnUiClosed);
            subs.Event<BilliardsAimMessage>(OnAim);
            subs.Event<BilliardsShootMessage>(OnShoot);
            subs.Event<BilliardsPlaceCueMessage>(OnPlaceCue);
            subs.Event<BilliardsNewGameMessage>(OnNewGame);
            subs.Event<BilliardsJoinMessage>(OnJoin);
            subs.Event<BilliardsLeaveMessage>(OnLeave);
            subs.Event<BilliardsSkipMessage>(OnSkip);
        });
    }

    public static int ObjectBallsLeft(WGBilliardsTableComponent table)
    {
        return table.Balls.Skip(1).Count(ball => !ball.Pocketed);
    }

    /// <summary>How many players a mode seats; 0 means anyone can shoot.</summary>
    public static int PlayerLimit(BilliardsMode mode)
    {
        return mode switch
        {
            BilliardsMode.Casual or BilliardsMode.Killer => 8,
            BilliardsMode.SolidsStripes => 2,
            BilliardsMode.FewestShots => 1,
            _ => 0,
        };
    }

    /// <summary>The piece that holds the game: the lowest, then leftmost, of the table's pieces.</summary>
    public EntityUid GetRoot(Entity<WGBilliardsTableComponent> ent)
    {
        CollectPieces(ent);
        var root = _pieces[0];
        foreach (var piece in _pieces)
        {
            if (piece.Tile.Y < root.Tile.Y || piece.Tile.Y == root.Tile.Y && piece.Tile.X < root.Tile.X)
                root = piece;
        }

        return root.Uid;
    }

    public string FinishMessage(WGBilliardsTableComponent table)
    {
        if (table.Winner < 0 || table.Winner >= table.Players.Count)
        {
            return Loc.GetString(table.Mode switch
            {
                BilliardsMode.Casual => "wg-billiards-finish-tie",
                BilliardsMode.FewestShots => "wg-billiards-finish-scratched",
                _ => "wg-billiards-finish-game-over",
            });
        }

        var winner = table.Players[table.Winner];
        return table.Mode switch
        {
            BilliardsMode.Casual =>
                Loc.GetString("wg-billiards-finish-casual", ("player", winner.Name), ("score", winner.Score)),
            BilliardsMode.SolidsStripes => Loc.GetString("wg-billiards-finish-rack", ("player", winner.Name)),
            BilliardsMode.Killer => Loc.GetString("wg-billiards-finish-killer", ("player", winner.Name)),
            _ => Loc.GetString("wg-billiards-finish-cleared", ("shots", winner.Score)),
        };
    }

    public bool HoldsCue(EntityUid user)
    {
        return _hands.EnumerateHeld(user).Any(HasComp<WGBilliardsCueComponent>);
    }

    public bool CanShoot(Entity<WGBilliardsTableComponent> ent, EntityUid user)
    {
        var table = ent.Comp;
        if (table.ShotEnd != null || table.Balls.Count != BilliardsSimulation.BallCount || !HoldsCue(user))
            return false;

        if (table.Mode == BilliardsMode.Freeplay)
            return true;

        return table.Mode != BilliardsMode.Unselected
               && !table.Finished && PlayerIndex(table, user) == table.Turn;
    }

    public bool IsAiming(Entity<WGBilliardsTableComponent> ent)
    {
        return ent.Comp.Aimer is { } aimer && CanShoot(ent, aimer);
    }

    public bool CanStartGame(Entity<WGBilliardsTableComponent> ent, EntityUid user)
    {
        var table = ent.Comp;
        return table.ShotEnd == null
               && HoldsCue(user)
               && (table.Players.Count == 0 || IsPlaying(table, user) || IsIdle(table));
    }

    public bool IsIdle(WGBilliardsTableComponent table)
    {
        return Timing.CurTime - table.LastActivity >= table.IdleReset;
    }

    public bool CanJoin(Entity<WGBilliardsTableComponent> ent, EntityUid user)
    {
        var table = ent.Comp;
        return table.Players.Count < PlayerLimit(table.Mode) && HoldsCue(user) && !IsPlaying(table, user);
    }

    public bool CanLeave(Entity<WGBilliardsTableComponent> ent, EntityUid user)
    {
        return ent.Comp.ShotEnd == null && IsPlaying(ent.Comp, user);
    }

    /// <summary>A seated player may pass the turn of one who has walked off, gone down or gone SSD.</summary>
    public bool CanSkip(Entity<WGBilliardsTableComponent> ent, EntityUid user)
    {
        var table = ent.Comp;
        var index = PlayerIndex(table, user);
        if (table.ShotEnd != null || index < 0 || index == table.Turn || table.Turn >= table.Players.Count)
            return false;

        if (!TryGetEntity(table.Players[table.Turn].Entity, out var current))
            return true;

        return !_transform.InRange(ent.Owner, current.Value, table.AbsentRange)
               || _mobState.IsIncapacitated(current.Value)
               || (TryComp<SSDIndicatorComponent>(current.Value, out var ssd) && ssd.IsSSD);
    }

    protected static void AdvanceTurn(WGBilliardsTableComponent table)
    {
        for (var step = 0; step < table.Players.Count; step++)
        {
            table.Turn = (table.Turn + 1) % table.Players.Count;
            if (table.Mode != BilliardsMode.Killer || table.Players[table.Turn].Score > 0)
                return;
        }
    }

    protected void Finish(Entity<WGBilliardsTableComponent> ent, int winner, EntityUid? user = null)
    {
        ent.Comp.Finished = true;
        ent.Comp.Winner = winner;
        Popup.PopupPredicted(FinishMessage(ent.Comp), ent, user);
    }

    protected bool TryFinishKiller(Entity<WGBilliardsTableComponent> ent, EntityUid? user = null)
    {
        var players = ent.Comp.Players;
        var alive = players.Count(player => player.Score > 0);
        if (alive > 1 || (alive == 1 && players.Count == 1))
            return false;

        Finish(ent, players.FindIndex(player => player.Score > 0), user);
        return true;
    }

    protected virtual void UpdateUi(Entity<WGBilliardsTableComponent> ent)
    {
    }

    protected virtual float ShotSeconds(WGBilliardsTableComponent table)
    {
        return BilliardsSimulation.MaxSeconds;
    }

    private static bool TryReadAim(Vector2 direction, float power, out Vector2 aim, out float strength)
    {
        var length = direction.Length();
        aim = direction / length;
        strength = Math.Clamp(power, 0f, 1f);
        return float.IsFinite(length) && length >= MinAimLength && float.IsFinite(strength);
    }

    private static int StartingScore(WGBilliardsTableComponent table, BilliardsMode mode)
    {
        return mode == BilliardsMode.Killer ? table.KillerLives : 0;
    }

    private int PlayerIndex(WGBilliardsTableComponent table, EntityUid user)
    {
        var netUser = GetNetEntity(user);
        return table.Players.FindIndex(player => player.Entity == netUser);
    }

    private bool IsPlaying(WGBilliardsTableComponent table, EntityUid user)
    {
        return PlayerIndex(table, user) >= 0;
    }

    /// <summary>Fills the piece list with this piece and every table piece joined to it.</summary>
    private void CollectPieces(Entity<WGBilliardsTableComponent> ent)
    {
        _pieces.Clear();
        var xform = Transform(ent);
        if (!ent.Comp.MultiTile || !xform.Anchored || !TryComp(xform.GridUid, out MapGridComponent? grid))
        {
            _pieces.Add((ent, Vector2i.Zero));
            return;
        }

        var gridUid = xform.GridUid.Value;
        _pieces.Add((ent, _map.TileIndicesFor(gridUid, grid, xform.Coordinates)));
        for (var i = 0; i < _pieces.Count && _pieces.Count < MaxPieces; i++)
        {
            foreach (var offset in Neighbours)
            {
                var tile = _pieces[i].Tile + offset;
                foreach (var other in _map.GetAnchoredEntities(gridUid, grid, tile))
                {
                    if (!TryComp(other, out WGBilliardsTableComponent? table) || !table.MultiTile || Known(other))
                        continue;

                    _pieces.Add((other, tile));
                }
            }
        }
    }

    private bool Known(EntityUid uid)
    {
        foreach (var piece in _pieces)
        {
            if (piece.Uid == uid)
                return true;
        }

        return false;
    }

    private void Open(Entity<WGBilliardsTableComponent> ent, EntityUid user)
    {
        UserInterface.TryOpenUi(GetRoot(ent), WGBilliardsUiKey.Key, user, predicted: true);
    }

    private void OnMapInit(Entity<WGBilliardsTableComponent> ent, ref MapInitEvent args)
    {
        if (ent.Comp.Balls.Count == BilliardsSimulation.BallCount)
            return;

        ent.Comp.Balls = BilliardsSimulation.Rack();
        Dirty(ent);
    }

    private void OnActivate(Entity<WGBilliardsTableComponent> ent, ref ActivateInWorldEvent args)
    {
        if (args.Handled || !args.Complex)
            return;

        Open(ent, args.User);
        args.Handled = true;
    }

    private void OnInteractUsing(Entity<WGBilliardsTableComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !HasComp<WGBilliardsCueComponent>(args.Used))
            return;

        Open(ent, args.User);
        args.Handled = true;
    }

    /// <summary>
    /// On a multi-piece table the interface's own range is measured from the root piece and set wide enough to span
    /// the table; this narrows it to players standing at one of the pieces.
    /// </summary>
    private void OnRangeCheck(Entity<WGBilliardsTableComponent> ent, ref BoundUserInterfaceCheckRangeEvent args)
    {
        if (!ent.Comp.MultiTile || args.Result == BoundUserInterfaceRangeResult.Fail)
            return;

        var actor = _transform.GetMapCoordinates(args.Actor);
        CollectPieces(ent);
        foreach (var piece in _pieces)
        {
            if (_transform.GetMapCoordinates(piece.Uid).InRange(actor, ent.Comp.Range))
                return;
        }

        args.Result = BoundUserInterfaceRangeResult.Fail;
    }

    private void OnUiClosed(Entity<WGBilliardsTableComponent> ent, ref BoundUIClosedEvent args)
    {
        if (ent.Comp.Aimer != args.Actor)
            return;

        ent.Comp.Aimer = null;
        DirtyField(ent.Owner, ent.Comp, nameof(WGBilliardsTableComponent.Aimer));
    }

    private void OnAim(Entity<WGBilliardsTableComponent> ent, ref BilliardsAimMessage args)
    {
        if (!CanShoot(ent, args.Actor) || !TryReadAim(args.Direction, args.Power, out var direction, out var power))
            return;

        ent.Comp.Aimer = args.Actor;
        ent.Comp.AimDirection = direction;
        ent.Comp.AimPower = power;
        ent.Comp.LastActivity = Timing.CurTime;
        DirtyFields(ent.Owner,
            ent.Comp,
            null,
            nameof(WGBilliardsTableComponent.Aimer),
            nameof(WGBilliardsTableComponent.AimDirection),
            nameof(WGBilliardsTableComponent.AimPower),
            nameof(WGBilliardsTableComponent.LastActivity));
        UpdateUi(ent);
    }

    private void OnPlaceCue(Entity<WGBilliardsTableComponent> ent, ref BilliardsPlaceCueMessage args)
    {
        var table = ent.Comp;
        if (!table.BallInHand
            || !CanShoot(ent, args.Actor)
            || !float.IsFinite(args.Position.X)
            || !float.IsFinite(args.Position.Y)
            || !BilliardsSimulation.CanPlace(table.Balls, args.Position))
        {
            return;
        }

        table.Balls[BilliardsSimulation.CueBall] = new BilliardsBall(args.Position, false);
        table.LastActivity = Timing.CurTime;
        DirtyFields(ent.Owner,
            table,
            null,
            nameof(WGBilliardsTableComponent.Balls),
            nameof(WGBilliardsTableComponent.LastActivity));
        UpdateUi(ent);
    }

    private void OnShoot(Entity<WGBilliardsTableComponent> ent, ref BilliardsShootMessage args)
    {
        if (!CanShoot(ent, args.Actor)
            || !TryReadAim(args.Direction, args.Power, out var direction, out var power)
            || power < MinShotPower)
        {
            return;
        }

        var table = ent.Comp;
        table.ShotVelocity = direction * (power * BilliardsSimulation.MaxSpeed);
        table.Shots++;
        table.Aimer = null;
        table.AimPower = 0f;
        table.BallInHand = false;
        table.ShotStart = Timing.CurTime;
        table.LastActivity = Timing.CurTime;
        table.ShotEnd = Timing.CurTime + TimeSpan.FromSeconds(ShotSeconds(table));
        Dirty(ent);

        _audio.PlayPredicted(table.StrikeSound, ent, args.Actor);
        UpdateUi(ent);
    }

    private void OnNewGame(Entity<WGBilliardsTableComponent> ent, ref BilliardsNewGameMessage args)
    {
        if (!CanStartGame(ent, args.Actor) || !Enum.IsDefined(args.Mode) || args.Mode == BilliardsMode.Unselected)
            return;

        var table = ent.Comp;
        var limit = PlayerLimit(args.Mode);
        var starter = PlayerIndex(table, args.Actor);
        if (starter < 0)
            table.Players.Clear();
        else if (limit > 0 && starter >= limit)
        {
            var player = table.Players[starter];
            table.Players.RemoveAt(starter);
            table.Players.Insert(limit - 1, player);
        }

        if (table.Players.Count > limit)
            table.Players.RemoveRange(limit, table.Players.Count - limit);

        for (var index = 0; index < table.Players.Count; index++)
        {
            table.Players[index] = table.Players[index] with { Score = StartingScore(table, args.Mode) };
        }

        table.Mode = args.Mode;
        table.Turn = 0;
        table.Aimer = null;
        table.BallInHand = false;
        table.SolidsPlayer = -1;
        table.Finished = false;
        table.Winner = -1;
        table.LastActivity = Timing.CurTime;
        table.Balls = BilliardsSimulation.Rack();
        table.AwaitingBreak = true;
        Dirty(ent);
        UpdateUi(ent);
    }

    private void OnJoin(Entity<WGBilliardsTableComponent> ent, ref BilliardsJoinMessage args)
    {
        if (!CanJoin(ent, args.Actor))
            return;

        var table = ent.Comp;
        var name = Identity.Name(args.Actor, EntityManager);
        table.Players.Add(new BilliardsPlayer(GetNetEntity(args.Actor), name, StartingScore(table, table.Mode)));
        table.LastActivity = Timing.CurTime;
        Dirty(ent);
        UpdateUi(ent);
    }

    private void OnLeave(Entity<WGBilliardsTableComponent> ent, ref BilliardsLeaveMessage args)
    {
        if (!CanLeave(ent, args.Actor))
            return;

        var table = ent.Comp;
        var index = PlayerIndex(table, args.Actor);
        table.Players.RemoveAt(index);
        table.LastActivity = Timing.CurTime;

        if (index < table.Turn)
            table.Turn--;

        if (table.Turn >= table.Players.Count)
            table.Turn = 0;

        if (index < table.Winner)
            table.Winner--;
        else if (index == table.Winner)
            table.Winner = -1;

        if (index < table.SolidsPlayer)
            table.SolidsPlayer--;
        else if (index == table.SolidsPlayer)
            table.SolidsPlayer = table.Players.Count;

        if (table.Mode == BilliardsMode.Killer
            && !table.Finished
            && table.Players.Count > 0
            && !TryFinishKiller(ent, args.Actor)
            && table.Players[table.Turn].Score <= 0)
        {
            AdvanceTurn(table);
        }

        Dirty(ent);
        UpdateUi(ent);
    }

    private void OnSkip(Entity<WGBilliardsTableComponent> ent, ref BilliardsSkipMessage args)
    {
        if (!CanSkip(ent, args.Actor))
            return;

        AdvanceTurn(ent.Comp);
        ent.Comp.LastActivity = Timing.CurTime;
        Dirty(ent);
        UpdateUi(ent);
    }
}
