
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using Content.Server._NF.Shipyard.Systems;
using Content.Server._WG.Contracts;
using Content.Server._WG.Dormancy;
using Content.Server._WG.Planets;
using Content.Server._WG.Planets.Hop;
using Content.Server._WG.Shipyard;
using Content.Server.Spawners.Components;
using Content.Server.Station.Components;
using Content.Server.Station.Systems;
using Content.Shared.Mind;
using Content.Shared.Mobs.Components;
using Prometheus;
using Robust.Shared.Audio.Components;
using Robust.Shared.Configuration;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Spawners;
using Robust.Shared.Timing;

namespace Content.Server._WG.ColdStorage;

/// <summary>
/// Unloads a planet nobody is on. The world's layers, its terrain and the hulls standing on it stay; what stands on
/// them is saved into one file for the world and deleted, and built back, a few milliseconds a tick, when someone
/// heads for it. Anything that will not save (a mob and what it carries, and whatever holds it) stays where it is,
/// asleep. One world is worked on at a time.
/// </summary>
public sealed partial class WGPlanetStoreSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ILogManager _logs = default!;
    [Dependency] private IDependencyCollection _dependencies = default!;
    [Dependency] private ISharedPlayerManager _players = default!;
    [Dependency] private MapLoaderSystem _loader = default!;
    [Dependency] private ShipyardSystem _shipyard = default!;
    [Dependency] private UsedShipReinitSystem _reinit = default!;
    [Dependency] private WGColdStoreSystem _coldStore = default!;
    [Dependency] private WGGridStasisSystem _stasis = default!;
    [Dependency] private WGSiteStashSystem _stash = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private WGCatchUpSystem _catchUp = default!;
    [Dependency] private WGContractSystem _contracts = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private StationJobsSystem _stationJobs = default!;

    private static readonly Gauge WorldsGauge = Metrics.CreateGauge("wg_planetstore_worlds", "Worlds by planet store state",
        new GaugeConfiguration { LabelNames = ["state"] });
    private static readonly Gauge EntitiesGauge = Metrics.CreateGauge("wg_planetstore_entities", "Entities out of the world in unloaded planets");
    private static readonly Gauge BytesGauge = Metrics.CreateGauge("wg_planetstore_bytes", "Compressed bytes held for unloaded planets");
    private static readonly Gauge WorstTickGauge = Metrics.CreateGauge("wg_planetstore_worst_tick_ms",
        "Longest single tick of planet store work since the last sample, by phase",
        new GaugeConfiguration { LabelNames = ["phase"] });
    private static readonly Counter UnloadsCounter = Metrics.CreateCounter("wg_planetstore_unloads_total", "Worlds unloaded");
    private static readonly Counter LoadsCounter = Metrics.CreateCounter("wg_planetstore_loads_total", "Worlds loaded back");
    private static readonly Counter CancelsCounter = Metrics.CreateCounter("wg_planetstore_cancels_total", "Unloads stopped before anything was deleted");
    private static readonly Counter FailuresCounter = Metrics.CreateCounter("wg_planetstore_failures_total", "Failed saves and loads",
        new CounterConfiguration { LabelNames = ["phase"] });

    private const int PhaseSave = 0, PhaseDelete = 1, PhaseLoad = 2, PhaseFinish = 3, PhaseWake = 4;
    private static readonly string[] PhaseNames = ["save", "delete", "load", "finish", "wake"];
    private readonly double[] _sampleWorst = new double[PhaseNames.Length];

    /// <summary>Entities this system put to sleep that are to wake, a slice a tick, and how far that has got.</summary>
    private readonly List<EntityUid> _wakeQueue = new();
    private int _wakeNext;

    /// <summary>For tests: the next save's file is treated as one that did not read back.</summary>
    public bool FailNextVerify;

    private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ArrivalHold = TimeSpan.FromSeconds(120);

    /// <summary>Loads tried before an unloaded world is left for an admin.</summary>
    public const int MaxFailures = 3;

    private readonly Dictionary<EntityUid, WGStoredPlanet> _planets = new();
    private readonly Dictionary<EntityUid, TimeSpan> _arriving = new();
    private readonly List<EntityUid> _walk = new();
    private readonly List<EntityUid> _newcomers = new();
    private readonly HashSet<EntityUid> _reserve = new();
    private readonly System.Diagnostics.Stopwatch _timer = new();
    private TimeSpan _gcAtStart;
    private ErrorCounter _serializerErrors = default!;

    private EntityQuery<MetaDataComponent> _metaQuery;
    private EntityQuery<MapGridComponent> _gridQuery;
    private EntityQuery<MobStateComponent> _mobQuery;

    private bool _enabled;
    private float _idle;
    private float _budgetMs;
    private float _urgentMs;
    private TimeSpan _nextLook;
    private WGStoredPlanet? _saving;

    /// <summary>The save whose slice is running on this thread, for the error counter.</summary>
    private WGStoredPlanet? _slicing;

    public IReadOnlyDictionary<EntityUid, WGStoredPlanet> Planets => _planets;

    private readonly HashSet<EntityUid> _away = new();

    /// <summary>
    /// Whether a layer map or a hull belongs to a world that is being unloaded, is unloaded or is being loaded.
    /// What stood on it is in the world's file, not gone: a system that would replace missing furniture waits.
    /// </summary>
    public bool Away(EntityUid mapOrHull) => _away.Contains(mapOrHull);

    /// <summary>Entities out of the world in unloaded planets.</summary>
    public int StoredEntities { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        _metaQuery = GetEntityQuery<MetaDataComponent>();
        _gridQuery = GetEntityQuery<MapGridComponent>();
        _mobQuery = GetEntityQuery<MobStateComponent>();

        Subs.CVar(_cfg, WGPlanetStoreCVars.Enabled, value => _enabled = value, true);
        Subs.CVar(_cfg, WGPlanetStoreCVars.Idle, value => _idle = value, true);
        // A budget of nothing would never write an entity and hold the one save slot for good.
        // Nor may a slice outrun the urgent ceiling, however it is set.
        Subs.CVar(_cfg, WGPlanetStoreCVars.BudgetMs, value => _budgetMs = Math.Clamp(value, MinBudgetMs, (float) WGGridStasisSystem.UrgentCeilingMs), true);
        Subs.CVar(_cfg, WGPlanetStoreCVars.UrgentMs, value => _urgentMs = Math.Clamp(value, MinBudgetMs, (float) WGGridStasisSystem.UrgentCeilingMs), true);

        _serializerErrors = new ErrorCounter(this);
        _logs.GetSawmill("entity_serializer").AddHandler(_serializerErrors);

        SubscribeLocalEvent<WGPlanetHopStartedEvent>(OnHopStarted);
        SubscribeLocalEvent<WGPlanetNetworkComponent, EntityTerminatingEvent>(OnNetworkTerminating);
        SubscribeLocalEvent<Content.Shared.GameTicking.RoundRestartCleanupEvent>(_ => Reset());
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _logs.GetSawmill("entity_serializer").RemoveHandler(_serializerErrors);
    }

    private void Reset()
    {
        foreach (var planet in _planets.Values)
        {
            if (planet.Load != null)
                _loader.AbortLoad(planet.Load);
        }

        _planets.Clear();
        _away.Clear();
        _arriving.Clear();
        _wakeQueue.Clear();
        _wakeNext = 0;
        _saving = null;
        StoredEntities = 0;
    }

    private void OnNetworkTerminating(Entity<WGPlanetNetworkComponent> ent, ref EntityTerminatingEvent args)
    {
        if (!_planets.Remove(ent.Owner, out var planet))
            return;

        if (planet.Load != null)
            _loader.AbortLoad(planet.Load);

        if (planet.State is WGPlanetStoreState.Unloaded or WGPlanetStoreState.Loading)
            StoredEntities -= planet.StoredEntities;

        // Its layers are maps of their own and may outlive it, as may a hull on them: none stays marked away or
        // hollow, and nothing this put to sleep stays asleep.
        if (planet.State == WGPlanetStoreState.Saving)
            CancelSave(planet);
        else
            Wake(planet);

        if (_saving == planet)
            _saving = null;

        _arriving.Remove(ent.Owner);
    }

    /// <summary>A hull hopping to a world is someone on their way: the world counts as occupied from now.</summary>
    private void OnHopStarted(ref WGPlanetHopStartedEvent args)
    {
        var target = args.Target.EntityId;
        var map = HasComp<MapComponent>(target) ? target : Transform(target).MapUid;
        var networks = AllEntityQuery<WGPlanetNetworkComponent>();
        while (networks.MoveNext(out var uid, out var net))
        {
            if (map != net.OrbitMap && !net.Layers.Contains(map ?? EntityUid.Invalid) && map != net.GroundMap)
                continue;

            _arriving[uid] = _timing.CurTime + ArrivalHold;
            _nextLook = TimeSpan.Zero;
        }
    }

    /// <summary>The least a slice may be given, in milliseconds.</summary>
    private const float MinBudgetMs = 0.1f;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        StepWakeQueue();

        var now = _timing.CurTime;
        if (now >= _nextLook)
        {
            _nextLook = now + LookEvery;
            Look(now);
            SampleGauges();
        }

        // Loads first: someone is waiting on them.
        var loading = false;
        foreach (var planet in _planets.Values)
        {
            if (planet.State != WGPlanetStoreState.Loading)
                continue;

            loading = true;
            StepLoading(planet);
            break;
        }

        if (!loading && _saving is { } saving)
            StepUnloading(saving);
    }

    /// <summary>Decides for every world whether it should be coming back, going away or staying as it is.</summary>
    private void Look(TimeSpan now)
    {
        var networks = AllEntityQuery<WGPlanetNetworkComponent>();
        while (networks.MoveNext(out var uid, out var net))
        {
            if (!_planets.TryGetValue(uid, out var planet))
                _planets[uid] = planet = new WGStoredPlanet { Network = uid, Name = net.Surface.Id };

            var occupied = Occupied(uid, net, out var why);
            var wanted = !_enabled || occupied;
            switch (planet.State)
            {
                case WGPlanetStoreState.Loaded:
                    if (wanted)
                    {
                        planet.EmptySince = null;
                        break;
                    }

                    planet.EmptySince ??= now;
                    if (_saving == null && _wakeQueue.Count == 0 && !planet.Never && (now - planet.EmptySince.Value).TotalSeconds >= _idle)
                        BeginUnload(planet, net);
                    break;

                case WGPlanetStoreState.Saving:
                case WGPlanetStoreState.Deleting:
                case WGPlanetStoreState.Unloaded:
                    if (!wanted || planet.Failures >= MaxFailures)
                        break;

                    if (planet.State == WGPlanetStoreState.Saving)
                        Log.Info($"Stopped unloading {planet.Name}, nothing deleted: {(occupied ? Loc.GetString(why) : "the planet store was turned off")}.");

                    Load(uid);
                    break;
            }
        }
    }

    /// <summary>
    /// Whether anyone is on a world or on the way: a player's body, ghost or camera on any layer or in orbit, a hull
    /// hopping in, a body with a mind, or something that points into it from outside (a spawn point a joining player
    /// may be sent to, a contract's wreck or cargo). Gives the Fluent id of the reason.
    /// </summary>
    public bool Occupied(EntityUid network, WGPlanetNetworkComponent net, out string reason)
    {
        var maps = Maps(net, true);
        if (_arriving.TryGetValue(network, out var until))
        {
            if (until > _timing.CurTime)
            {
                reason = "wg-planetstore-why-arriving";
                return true;
            }

            _arriving.Remove(network);
        }

        foreach (var session in _players.Sessions)
        {
            if (session.Status != SessionStatus.InGame)
                continue;

            if (session.AttachedEntity is { } body && OnAny(body, maps))
            {
                reason = "wg-planetstore-why-player";
                return true;
            }

            foreach (var eye in session.ViewSubscriptions)
            {
                if (OnAny(eye, maps))
                {
                    reason = "wg-planetstore-why-watching";
                    return true;
                }
            }
        }

        var minds = AllEntityQuery<MindComponent>();
        while (minds.MoveNext(out _, out var mind))
        {
            if (mind.OwnedEntity is { } owned && OnAny(owned, maps))
            {
                reason = "wg-planetstore-why-mind";
                return true;
            }
        }

        // A spawn point only matters if a joining player can be sent to it: one of a station with a job open.
        // The crew spawn points of a wreck's hull belong to no station.
        var spawns = AllEntityQuery<SpawnPointComponent, TransformComponent>();
        while (spawns.MoveNext(out var spawn, out _, out var xform))
        {
            if (xform.MapUid is not { } map || !maps.Contains(map))
                continue;

            if (_station.GetOwningStation(spawn, xform) is { } station && HasOpenJobs(station))
            {
                reason = "wg-planetstore-why-jobs";
                return true;
            }
        }

        foreach (var contract in _contracts.All)
        {
            if (contract.WreckGrid is { } wreck && OnAny(wreck, maps)
                || AnyOn(contract.ExtraWrecks, maps) || AnyOn(contract.Items, maps)
                || AnyOn(contract.Targets, maps) || AnyOn(contract.Anomalies, maps))
            {
                reason = "wg-planetstore-why-contract";
                return true;
            }
        }

        var ev = new WGPlanetStoreCheckEvent(network);
        RaiseLocalEvent(ref ev);
        reason = ev.Reason ?? string.Empty;
        return ev.Reason != null;
    }

    private bool HasOpenJobs(EntityUid station)
    {
        if (!HasComp<StationJobsComponent>(station))
            return false;

        foreach (var (_, slots) in _stationJobs.GetJobs(station))
        {
            if (slots is null or > 0)
                return true;
        }

        return false;
    }

    private bool OnAny(EntityUid uid, HashSet<EntityUid> maps)
    {
        return TryComp<TransformComponent>(uid, out var xform) && xform.MapUid is { } map && maps.Contains(map);
    }

    private bool AnyOn(IEnumerable<EntityUid> entities, HashSet<EntityUid> maps)
    {
        foreach (var uid in entities)
        {
            if (OnAny(uid, maps))
                return true;
        }

        return false;
    }

    /// <summary>A world's layer maps, with or without its orbit layer, which is never unloaded.</summary>
    private static HashSet<EntityUid> Maps(WGPlanetNetworkComponent net, bool orbit)
    {
        var maps = new HashSet<EntityUid>(net.Layers);
        maps.UnionWith(net.LowerLayers);
        maps.Add(net.GroundMap);
        if (orbit)
            maps.Add(net.OrbitMap);
        else
            maps.Remove(net.OrbitMap);

        return maps;
    }

    /// <summary>
    /// Starts unloading a world now, without waiting out <c>wg.planetstore.idle</c>; for admins and tests. False with
    /// the Fluent id of the reason if the store is off, another world is being saved, this one is not loaded, or
    /// anything keeps it loaded: an unload started then would only be stopped at the next look.
    /// </summary>
    public bool TryUnload(EntityUid network, out string? reason)
    {
        reason = null;
        if (!TryComp<WGPlanetNetworkComponent>(network, out var net))
        {
            reason = "wg-planetstore-why-not-planet";
            return false;
        }

        if (!_planets.TryGetValue(network, out var planet))
            _planets[network] = planet = new WGStoredPlanet { Network = network, Name = net.Surface.Id };

        if (!_enabled)
            reason = "wg-planetstore-why-disabled";
        else if (_saving != null || _wakeQueue.Count > 0)
            reason = "wg-planetstore-why-busy";
        else if (planet.State != WGPlanetStoreState.Loaded)
            reason = "wg-planetstore-why-not-loaded";
        else if (Occupied(network, net, out var why))
            reason = why.Length > 0 ? why : "wg-planetstore-why-vetoed";

        if (reason != null)
            return false;

        BeginUnload(planet, net);
        return true;
    }

    /// <summary>
    /// Brings an unloaded world back, or stops one that is being unloaded and puts back what was taken. Says what
    /// that came to.
    /// </summary>
    public WGPlanetLoadOutcome Load(EntityUid network)
    {
        if (!_planets.TryGetValue(network, out var planet))
            return WGPlanetLoadOutcome.Nothing;

        switch (planet.State)
        {
            case WGPlanetStoreState.Saving:
                // Nothing has been deleted yet: forget the save.
                CancelSave(planet);
                CancelsCounter.Inc();
                return WGPlanetLoadOutcome.SaveCancelled;

            case WGPlanetStoreState.Deleting:
                // The file is whole. The rest still goes a slice a tick, at the pace of a load someone waits on,
                // and the load starts when it has.
                planet.LoadWanted = true;
                return WGPlanetLoadOutcome.Loading;

            case WGPlanetStoreState.Unloaded:
                return BeginLoad(planet) ? WGPlanetLoadOutcome.Loading : WGPlanetLoadOutcome.Failed;

            case WGPlanetStoreState.Loading:
                return WGPlanetLoadOutcome.Loading;
        }

        return WGPlanetLoadOutcome.Nothing;
    }

    /// <summary>An unsaved entity a stored tree may lose: a sound, or an effect about to despawn that isn't a mob.</summary>
    private bool Harmless(EntityUid uid)
    {
        return HasComp<AudioComponent>(uid) || HasComp<TimedDespawnComponent>(uid) && !_mobQuery.HasComp(uid);
    }

    /// <summary>
    /// Counts errors the entity serializer logs while one of this system's save slices runs on the main thread, which
    /// fails the unload before anything is deleted.
    /// </summary>
    private sealed class ErrorCounter(WGPlanetStoreSystem system) : ILogHandler
    {
        private readonly int _thread = Environment.CurrentManagedThreadId;

        public void Log(string sawmillName, Serilog.Events.LogEvent message)
        {
            if (message.Level >= Serilog.Events.LogEventLevel.Error
                && Environment.CurrentManagedThreadId == _thread
                && system._slicing is { } planet)
                planet.Errors++;
        }
    }

    /// <summary>Records a tick's time for a phase against the worst since the last sample.</summary>
    private void NotePhase(int phase, double ms)
    {
        _sampleWorst[phase] = Math.Max(_sampleWorst[phase], ms);
    }

    private void SampleGauges()
    {
        Span<int> states = stackalloc int[5];
        long bytes = 0;
        foreach (var planet in _planets.Values)
        {
            states[(int) planet.State]++;
            if (planet.File != null)
                bytes += planet.File.Length;
        }

        foreach (var state in Enum.GetValues<WGPlanetStoreState>())
        {
            WorldsGauge.WithLabels(state.ToString().ToLowerInvariant()).Set(states[(int) state]);
        }

        EntitiesGauge.Set(StoredEntities);
        BytesGauge.Set(bytes);
        for (var i = 0; i < PhaseNames.Length; i++)
        {
            WorstTickGauge.WithLabels(PhaseNames[i]).Set(_sampleWorst[i]);
            _sampleWorst[i] = 0;
        }
    }

    private static byte[]? Compress(string? text)
    {
        if (text == null)
            return null;

        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, true))
        {
            var raw = Encoding.UTF8.GetBytes(text);
            gzip.Write(raw, 0, raw.Length);
        }

        return output.ToArray();
    }

    private static string Decompress(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}

public enum WGPlanetStoreState : byte
{
    Loaded,

    /// <summary>Being written to its file; everything is still there.</summary>
    Saving,

    /// <summary>The file is whole and what it holds is being deleted.</summary>
    Deleting,
    Unloaded,
    Loading,
}

/// <summary>Raised to ask whether a world may be unloaded; set a Fluent id as the reason to keep it loaded.</summary>
[ByRefEvent]
public record struct WGPlanetStoreCheckEvent(EntityUid Network)
{
    public string? Reason;
}

/// <summary>
/// Raised when an unloaded world is whole again, with what each stored entity became. Whatever stayed on the world
/// and pointed at something stored holds a dead id until it looks it up here.
/// </summary>
[ByRefEvent]
public readonly record struct WGPlanetRestoredEvent(EntityUid Network, IReadOnlyDictionary<EntityUid, EntityUid> Became);

/// <summary>What asking for a world to be loaded came to.</summary>
public enum WGPlanetLoadOutcome : byte
{
    /// <summary>It is loaded already, or is no world this system knows.</summary>
    Nothing,

    /// <summary>It was being saved with nothing deleted yet; the save was dropped.</summary>
    SaveCancelled,

    /// <summary>It is coming back from its file.</summary>
    Loading,

    /// <summary>It could not start coming back (its file is missing); <see cref="WGStoredPlanet.LastError"/> says why.</summary>
    Failed,
}

/// <summary>What the planet store knows about one world.</summary>
public sealed class WGStoredPlanet
{
    /// <summary>Someone wants the world back while the last of it is still being deleted; it loads once that is done.</summary>
    public bool LoadWanted;

    /// <summary>How many of <see cref="Entities"/> have been put to sleep ahead of the save.</summary>
    public int Frozen;

    /// <summary>The stored entities this put to sleep ahead of the save, to wake when they come back.</summary>
    public readonly List<EntityUid> Froze = new();

    public EntityUid Network;
    public string Name = string.Empty;
    public WGPlanetStoreState State;

    /// <summary>Since when nobody has been on it; null while someone is.</summary>
    public TimeSpan? EmptySince;

    /// <summary>A save of it failed, so it is left loaded for the round.</summary>
    public bool Never;

    public int Failures;
    public string? LastError;

    /// <summary>Layer maps and hulls marked hollow for atmos while their walls are away.</summary>
    public readonly List<EntityUid> Hollow = new();

    /// <summary>Children of a layer or a hull that go into the file, each with everything in it.</summary>
    public readonly List<EntityUid> Tops = new();

    /// <summary>Everything that stayed and that this system put to sleep.</summary>
    public readonly List<EntityUid> Slept = new();

    /// <summary>Every entity that is written, in order.</summary>
    public readonly List<EntityUid> Entities = new();

    /// <summary>The file's id of each stored entity, to say what it became when it is back.</summary>
    public Dictionary<EntityUid, int>? Ids;

    public int Next;

    /// <summary>How far the delete has got through <see cref="Entities"/> left outside their trees.</summary>
    public int SweepNext;
    public int Errors;
    public int StoredEntities;
    public int KeptEntities;
    public int Bytes;
    public TimeSpan UnloadedAt;
    public double SaveMs;
    public double DeleteMs;
    public double LoadMs;
    public int LoadTicks;
    public double WorstMs;

    /// <summary>Everything that stands on the world has been sorted and the serializer is made.</summary>
    public bool Sorted;

    public int SaveTicks;
    public int DeleteTicks;
    public int FinishTicks;

    /// <summary>The longest single tick of each phase of the last unload or load, in milliseconds.</summary>
    public double SaveWorstMs, DeleteWorstMs, FinishWorstMs;

    /// <summary>Which step of the save its slowest tick was in, and how much of that tick the garbage collector held.</summary>
    public string SaveWorstStep = string.Empty;
    public double SaveWorstGcMs;

    /// <summary>What a load leaves to do, while it is being done; null otherwise.</summary>
    internal WGPlanetFinish? Finish;

    /// <summary>What stood on the layers and hulls when the unload began, still to be sorted.</summary>
    internal readonly List<EntityUid> Pending = new();
    internal int SortNext;

    /// <summary>How far sorting has got putting kept trees to sleep, and filtering and reserving what is written.</summary>
    internal int KeptNext, FilterNext;

    /// <summary>What passed the filter so far; becomes <see cref="Entities"/> once sorting is done.</summary>
    internal readonly List<EntityUid> Written = new();

    /// <summary>
    /// Written entities that left the world's stored trees before the delete (picked up, carried off), and their file
    /// ids: they were left where they are, and the load drops their copies.
    /// </summary>
    internal readonly HashSet<EntityUid> EscapedUids = new();
    public readonly HashSet<int> EscapedIds = new();

    /// <summary><see cref="Froze"/> as a set, for the delete.</summary>
    internal readonly HashSet<EntityUid> FrozeSet = new();

    /// <summary>Trees that stay, sorted so far; they are put to sleep once sorting is done.</summary>
    internal readonly List<EntityUid> Kept = new();

    /// <summary>Entities sorted into the file so far.</summary>
    internal readonly HashSet<EntityUid> StoredSet = new();

    internal EntitySerializer? Serializer;
    internal Task<byte[]?>? Zip;
    internal byte[]? File;
    internal Task? Parse;
    internal MappingDataNode? Data;
    internal StagedGridLoad? Load;
}

/// <summary>What is left of a world's load once the engine has built it: re-init, waking and catch-up.</summary>
internal sealed class WGPlanetFinish
{
    public List<EntityUid> Loaded = default!;
    public TimeSpan Away;
    public IReadOnlyDictionary<int, EntityUid>? UidMap;
    public int Phase;
    public int Next;
    public readonly List<EntityUid> Clients = new();
    public readonly List<EntityUid> Servers = new();
    public readonly Dictionary<EntityUid, EntityUid> Became = new();
}