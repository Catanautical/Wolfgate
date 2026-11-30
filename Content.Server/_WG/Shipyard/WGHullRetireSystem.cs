using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using Content.Server._NF.Shipyard.Systems;
using Content.Server._WG.ColdStorage;
using Content.Server.Shuttles.Systems;
using Content.Shared.GameTicking;
using Robust.Server.Player;
using Robust.Shared.Containers;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Map;
using Robust.Shared.Map.Events;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Shipyard;

/// <summary>
/// Copies and deletes a sold hull a few milliseconds per tick, since doing it at once stalled the server for most of a
/// second. The hull waits on a paused map, which keeps it still between ticks and out of everyone's sight.
/// </summary>
public sealed partial class WGHullRetireSystem : EntitySystem
{
    [Dependency] private IDependencyCollection _dependencies = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private DockingSystem _docking = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private ShipyardSystem _shipyard = default!;
    [Dependency] private WGGridStasisSystem _stasis = default!;

    /// <summary>Held until the hull is deleted.</summary>
    private const string StasisPin = "hull-retire";

    private const double TickBudgetMs = 4;

    /// <summary>Space between parked hulls, so they can't overlap.</summary>
    private const float ParkSpacing = 2000f;

    private readonly Queue<RetiringHull> _hulls = new();
    private readonly Stopwatch _timer = new();
    private EntityUid? _parkMap;
    private float _parkOffset;

    /// <summary>
    /// The last hull finished, for logs and tests: time spent, ticks taken, the longest tick, how often the copy started
    /// over for deleted entities and whether it stripped what wouldn't save.
    /// </summary>
    public (string Name, double CopyMs, int CopyTicks, double DeleteMs, int DeleteTicks, double WorstMs, int Restarts, bool Stripped) Last { get; private set; }

    /// <summary>Makes the next kept copy throw, for tests of what a failed save leaves.</summary>
    internal bool FailNextKeptCopy;

    /// <summary>The kept copy whose slice is running on the main thread right now, so errors logged meanwhile are its own.</summary>
    public WGParkedCopy? Slicing { get; private set; }

    /// <summary>The thread running <see cref="Slicing"/>; 0 when none is.</summary>
    public int SlicingThread { get; private set; }

    private sealed class RetiringHull
    {
        public EntityUid Grid;
        public string Name = string.Empty;
        public HullCopy? Copy;

        /// <summary>Copied only: the hull stays parked afterwards until <see cref="Retire"/> or <see cref="ReleaseParked"/>.</summary>
        public bool Keep;

        /// <summary>Only what is on the grid is deleted; the grid itself stays parked for whoever asked.</summary>
        public bool KeepGrid;

        /// <summary>Children of the grid that are neither copied nor deleted, with everything in them.</summary>
        public HashSet<EntityUid>? Kept;
        public List<EntityUid>? Children;
        public int NextChild;
        public double CopyMs;
        public int CopyTicks;
        public double DeleteMs;
        public int DeleteTicks;
        public double WorstMs;
    }

    private sealed class HullCopy
    {
        public readonly TaskCompletionSource<string?> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<EntityUid> Carry = new();
        public EntitySerializer? Serializer;
        public HashSet<EntityUid> Roots = new();
        public List<EntityUid> Entities = new();
        public int Next;
        public bool Retried;

        /// <summary>Set for a kept copy, which is never stripped: a throw fails it.</summary>
        public WGParkedCopy? Parked;

        /// <summary>Times the copy started over because something aboard was deleted mid-copy.</summary>
        public int Restarts;
    }

    /// <summary>Most times a copy starts over for entities deleted mid-copy before it is left to the strip and retry.</summary>
    private const int MaxRestarts = 3;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
    }

    /// <summary>Parks the hull, and deletes it once any copy of it is done.</summary>
    public void Retire(EntityUid grid)
    {
        GetOrPark(grid);
    }

    /// <summary>
    /// Parks the hull and deletes everything on it in slices, leaving the grid itself parked and empty. The grid is
    /// in <see cref="Emptied"/> once that is done.
    /// </summary>
    public void RetireContents(EntityUid grid, HashSet<EntityUid>? keep = null)
    {
        var hull = GetOrPark(grid);
        hull.KeepGrid = true;
        hull.Kept = keep;
    }

    /// <summary>Grids <see cref="RetireContents"/> has finished with; whoever asked takes theirs out.</summary>
    public readonly HashSet<EntityUid> Emptied = new();

    /// <summary>
    /// Retires the hull and copies it first. The task gives its YAML, or null if the copy failed.
    /// </summary>
    public Task<string?> RetireWithCopy(EntityUid grid, List<EntityUid> carry)
    {
        var hull = GetOrPark(grid);
        hull.Copy ??= new HullCopy { Carry = carry };
        return hull.Copy.Result.Task;
    }

    /// <summary>
    /// Parks the hull and copies it in slices as it stands, without deleting it or stripping anything. It stays parked
    /// and pinned until <see cref="Retire"/> deletes it or <see cref="ReleaseParked"/> lets it go.
    /// </summary>
    /// <param name="leaveOut">Children of the grid left out of the copy with everything in them; they stay alive on it.</param>
    public WGParkedCopy CopyParked(EntityUid grid, HashSet<EntityUid>? leaveOut = null)
    {
        var hull = GetOrPark(grid);
        hull.Keep = true;
        hull.Kept = leaveOut;
        hull.Copy ??= new HullCopy();
        hull.Copy.Parked ??= new WGParkedCopy { Text = hull.Copy.Result.Task };
        return hull.Copy.Parked;
    }

    /// <summary>Drops the park pin of a hull from <see cref="CopyParked"/>: one put back, or one already deleted.</summary>
    public void ReleaseParked(EntityUid grid)
    {
        _stasis.Unpin(grid, StasisPin);
    }

    /// <summary>For tests: the entities a copy in progress has yet to write, in order, or none if it isn't copying.</summary>
    internal IReadOnlyList<EntityUid> Unwritten(EntityUid grid)
    {
        foreach (var hull in _hulls)
        {
            if (hull.Grid == grid && hull.Copy is { Serializer: not null, Next: >= 0 } copy)
                return copy.Entities.GetRange(copy.Next, copy.Entities.Count - copy.Next);
        }

        return Array.Empty<EntityUid>();
    }

    private RetiringHull GetOrPark(EntityUid grid)
    {
        foreach (var existing in _hulls)
        {
            if (existing.Grid == grid)
                return existing;
        }

        var hull = new RetiringHull { Grid = grid, Name = ToPrettyString(grid).ToString() };
        _stasis.Pin(grid, StasisPin);
        Park(grid);
        _hulls.Enqueue(hull);
        return hull;
    }

    private void Park(EntityUid grid)
    {
        // Copied and kept earlier: already parked.
        if (_parkMap != null && Transform(grid).MapUid == _parkMap)
            return;

        _docking.UndockDocks(grid);
        KeepPlayersBehind(grid);

        if (!Exists(_parkMap))
        {
            _parkMap = _maps.CreateMap(out var mapId);
            _maps.SetPaused(mapId, true);
            _parkOffset = 0;
        }

        _parkOffset += ParkSpacing;
        _transform.SetCoordinates(grid, new EntityCoordinates(_parkMap.Value, new Vector2(_parkOffset, 0f)));
    }

    /// <summary>Ghosts can drift over a hull being sold; they stay where they are when it goes.</summary>
    private void KeepPlayersBehind(EntityUid grid)
    {
        if (Transform(grid).MapUid is not { } map)
            return;

        foreach (var session in _players.Sessions)
        {
            if (session.AttachedEntity is not { } player
                || Transform(player).GridUid != grid
                || _containers.IsEntityOrParentInContainer(player))
            {
                continue;
            }

            var position = _transform.GetWorldPosition(player);
            _transform.SetCoordinates(player, new EntityCoordinates(map, position));
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_hulls.Count == 0)
            return;

        _timer.Restart();
        while (_timer.Elapsed.TotalMilliseconds < TickBudgetMs && _hulls.TryPeek(out var hull))
        {
            if (Deleted(hull.Grid))
            {
                hull.Copy?.Result.TrySetResult(null);
                FinishKept(hull, "deleted");
                _hulls.Dequeue();
                continue;
            }

            if (hull.Copy is { Next: >= 0 } copy)
            {
                var start = _timer.Elapsed.TotalMilliseconds;
                CopySlice(hull, copy);
                var spent = _timer.Elapsed.TotalMilliseconds - start;
                hull.CopyMs += spent;
                hull.CopyTicks++;
                hull.WorstMs = Math.Max(hull.WorstMs, spent);

                if (copy.Next >= 0)
                    continue;
            }

            if (hull.Keep)
            {
                FinishKept(hull, null);
                _hulls.Dequeue();
                continue;
            }

            var deleteStart = _timer.Elapsed.TotalMilliseconds;
            var deleted = DeleteSlice(hull);
            var deleteSpent = _timer.Elapsed.TotalMilliseconds - deleteStart;
            hull.DeleteMs += deleteSpent;
            hull.DeleteTicks++;
            hull.WorstMs = Math.Max(hull.WorstMs, deleteSpent);

            if (!deleted)
                continue;

            _hulls.Dequeue();
            if (hull.KeepGrid)
                Emptied.Add(hull.Grid);
            else
                _stasis.Unpin(hull.Grid, StasisPin);

            Last = (hull.Name, hull.CopyMs, hull.CopyTicks, hull.DeleteMs, hull.DeleteTicks, hull.WorstMs,
                hull.Copy?.Restarts ?? 0, hull.Copy?.Retried ?? false);
            Log.Info($"Retired {hull.Name}: copy {hull.CopyMs:0} ms over {hull.CopyTicks} ticks, delete {hull.DeleteMs:0} ms over {hull.DeleteTicks} ticks, longest {hull.WorstMs:0} ms.");
        }
    }

    /// <summary>Marks a kept copy finished with its timings, or with why it failed.</summary>
    private static void FinishKept(RetiringHull hull, string? error)
    {
        if (hull.Copy?.Parked is not { } parked || parked.Done)
            return;

        parked.Error ??= error;
        parked.CopyMs = hull.CopyMs;
        parked.CopyTicks = hull.CopyTicks;
        parked.WorstMs = hull.WorstMs;
        parked.Done = true;
    }

    /// <summary>Serialises entities until the tick's budget is gone. Sets <see cref="HullCopy.Next"/> to -1 when finished.</summary>
    private void CopySlice(RetiringHull hull, HullCopy copy)
    {
        var lifted = LiftCarried(copy);
        Slicing = copy.Parked;
        SlicingThread = Environment.CurrentManagedThreadId;
        try
        {
            copy.Serializer ??= BeginCopy(hull, copy);

            if (copy.Parked != null && FailNextKeptCopy)
            {
                FailNextKeptCopy = false;
                throw new InvalidOperationException("Failure forced by a test.");
            }

            while (copy.Next < copy.Entities.Count)
            {
                if (_timer.Elapsed.TotalMilliseconds >= TickBudgetMs)
                    return;

                // The copy spans ticks; an entity deleted before its turn can't be written, and whatever pointed at it
                // would save as "invalid". Start over, collecting the hull again without it. One deleted after it was
                // written isn't noticed and stays in the copy as it was then.
                if (TerminatingOrDeleted(copy.Entities[copy.Next]))
                {
                    // Its components were fine, so stripping would only lose them; a hull that keeps changing fails instead.
                    if (copy.Restarts >= MaxRestarts)
                    {
                        var why = $"entities aboard were deleted mid-copy {copy.Restarts + 1} times";
                        // A kept copy's failure is its caller's to report: the cold store puts the hull back.
                        if (copy.Parked != null)
                            Log.Warning($"Failed to copy {hull.Name} for the cold store: {why}.");
                        else
                            Log.Error($"Failed to copy {hull.Name} for resale: {why}.");

                        Fail(copy, why);
                        return;
                    }

                    copy.Restarts++;
                    copy.Serializer = null;
                    copy.Next = 0;
                    return;
                }

                copy.Serializer.SerializeEntity(copy.Entities[copy.Next]);
                copy.Next++;
            }

            FinishCopy(hull, copy);
        }
        catch (Exception e)
        {
            // A kept copy is never stripped: whoever asked decides what a failure means.
            if (copy.Parked != null)
            {
                Fail(copy, $"{e.GetType().Name}: {e.Message}");
                return;
            }

            // Stripping is for components that won't save, not for an entity that went while it was being written.
            if (copy.Retried || (copy.Next < copy.Entities.Count && TerminatingOrDeleted(copy.Entities[copy.Next])))
            {
                Log.Error($"Failed to copy {hull.Name} for resale: {e}");
                Fail(copy);
                return;
            }

            // One bad component shouldn't lose the ship: take off what won't save and start over.
            Log.Warning($"Copying {hull.Name} for resale failed, so looking for what won't save: {e.Message}");
            copy.Retried = true;
            copy.Serializer = null;
            copy.Next = 0;
            _shipyard.WGStripUnsavable(hull.Grid, CopyOptions());
        }
        finally
        {
            Slicing = null;
            SlicingThread = 0;
            foreach (var proto in lifted)
            {
                proto.MapSavable = false;
            }
        }
    }

    /// <summary>Ends a copy without a result; a kept copy keeps the first reason it failed.</summary>
    private static void Fail(HullCopy copy, string? why = null)
    {
        if (copy.Parked != null)
            copy.Parked.Error ??= why ?? "the copy failed";

        copy.Result.TrySetResult(null);
        copy.Next = -1;
    }

    private EntitySerializer BeginCopy(RetiringHull hull, HullCopy copy)
    {
        // The event can add entities to save, such as a grid's chunk entities, and its handlers can delete some, so
        // dead keys are pruned after it. A kept hull may come back, so it is never changed: dead keys that break the
        // save fail the copy instead.
        copy.Roots = new HashSet<EntityUid> { hull.Grid };
        var maps = new HashSet<MapId> { Transform(hull.Grid).MapID };
        RaiseLocalEvent(new BeforeSerializationEvent(copy.Roots, maps, FileCategory.Grid));
        if (copy.Parked == null)
            _shipyard.WGPruneDeadKeys(hull.Grid);

        // A kept copy is read back by this server in the same round, so what it points at off the hull (a station
        // record on a door's reader, a card) is still there. A resale copy outlives all of that.
        var serializer = new EntitySerializer(_dependencies, CopyOptions() with { KeepExternalReferences = copy.Parked != null });
        var entities = new HashSet<EntityUid>();
        foreach (var root in copy.Roots)
        {
            Include(serializer, root, entities, hull.Kept);
        }

        copy.Entities = new List<EntityUid>(entities);
        serializer.ReserveYamlIds(entities);
        return serializer;
    }

    private void Include(EntitySerializer serializer, EntityUid uid, HashSet<EntityUid> entities, HashSet<EntityUid>? leaveOut)
    {
        if (!serializer.IsSerializable(uid) || leaveOut != null && leaveOut.Contains(uid))
            return;

        entities.Add(uid);
        var children = Transform(uid).ChildEnumerator;
        while (children.MoveNext(out var child))
        {
            Include(serializer, child, entities, leaveOut);
        }
    }

    private void FinishCopy(RetiringHull hull, HullCopy copy)
    {
        var serializer = copy.Serializer!;

        // Only the parked hull is paused. The copy would otherwise load frozen.
        foreach (var (_, entity) in serializer.EntityData)
        {
            entity.Node.Remove("paused");
        }

        var node = serializer.Write();
        var category = serializer.GetCategory();
        RaiseLocalEvent(new AfterSerializationEvent(copy.Roots, node, category));

        if (category != FileCategory.Grid)
            throw new InvalidOperationException($"Saved as {category}, not as a grid.");

        var name = hull.Name;
        var result = copy.Result;
        Task.Run(() => result.TrySetResult(_shipyard.WGWriteCopy(node, name)));
        copy.Next = -1;
    }

    /// <summary>Deletes the hull's contents until the tick's budget is gone, then the hull. True when it's gone.</summary>
    private bool DeleteSlice(RetiringHull hull)
    {
        if (hull.Children == null)
        {
            hull.Children = new List<EntityUid>();
            var children = Transform(hull.Grid).ChildEnumerator;
            while (children.MoveNext(out var child))
            {
                hull.Children.Add(child);
            }
        }

        while (hull.NextChild < hull.Children.Count)
        {
            if (_timer.Elapsed.TotalMilliseconds >= TickBudgetMs)
                return false;

            var child = hull.Children[hull.NextChild++];
            if (!Deleted(child) && hull.Kept?.Contains(child) != true)
                Del(child);
        }

        if (!hull.KeepGrid)
            Del(hull.Grid);

        return true;
    }

    /// <summary>Makes carried prototypes savable for one tick. Other saves can run between ticks and must not include them.</summary>
    private List<EntityPrototype> LiftCarried(HullCopy copy)
    {
        var lifted = new List<EntityPrototype>();
        foreach (var uid in copy.Carry)
        {
            if (!TryComp(uid, out MetaDataComponent? meta) || meta.EntityPrototype is not { MapSavable: false } proto)
                continue;

            proto.MapSavable = true;
            lifted.Add(proto);
        }

        return lifted;
    }

    private static SerializationOptions CopyOptions()
    {
        // Ignore: a docked ship points at the station's docks, and none of that comes with it.
        // No orphan error: the hull's map is left out on purpose.
        return SerializationOptions.Default with
        {
            MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
            LogAutoInclude = null,
            Category = FileCategory.Grid,
            ErrorOnOrphan = false,
        };
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        foreach (var hull in _hulls)
        {
            hull.Copy?.Result.TrySetResult(null);
            FinishKept(hull, "round restart");
        }

        _hulls.Clear();
        _parkMap = null;
    }
}

/// <summary>A copy of a parked hull that is kept: its YAML, written on a worker, and what the copy cost.</summary>
public sealed class WGParkedCopy
{
    /// <summary>The YAML, or null if the copy failed.</summary>
    public Task<string?> Text = default!;

    /// <summary>Why the copy failed, if it did.</summary>
    public string? Error;

    /// <summary>Set once serialising is over; <see cref="Text"/> may still be being written.</summary>
    public bool Done;

    /// <summary>Errors the serializer logged while this copy's own slices ran.</summary>
    public int Errors;

    public double CopyMs;
    public int CopyTicks;
    public double WorstMs;
}
