using System.Numerics;
using Content.Server._NF.Station.Components;
using Content.Server._WG.DroneRings;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Company;
using Content.Shared._WG.Underground;
using Content.Shared.Buckle.Components;
using Content.Shared.GameTicking;
using Content.Shared.Roles;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._WG.Underground;

public sealed partial class WGUndergroundBaseSystem
{
    [Dependency] private StationSpawningSystem _spawning = default!;
    [Dependency] private WGDroneRingSystem _droneRings = default!;

    private const int SafehouseTries = 40;

    /// <summary>Metres between the places tried on the way in, when nowhere at the usual distance is clear of drones.</summary>
    private const float SafehouseStep = 500f;

    /// <summary>Players who picked a safehouse in the join menu, and the ship they picked.</summary>
    private readonly Dictionary<NetUserId, EntityUid> _safehouseChoice = new();

    /// <summary>
    /// Parks one of the Underground's ships well away from the station and clear of drones, as part of the station.
    /// It is listed in the join menu as a place of its own, so a raid on the station can't hold everyone who joins.
    /// </summary>
    private void ParkSafehouse(EntityUid home, EntityUid station, WGUndergroundBaseComponent component)
    {
        if (_cfg.GetCVar(WGUndergroundCVars.SafehouseMin) <= 0 || !_proto.TryIndex(component.SafehouseVessel, out var vessel))
            return;

        var xform = Transform(home);
        if (xform.MapUid is not { } map || !TrySafehouseSpot(map, _transform.GetWorldPosition(xform), out var spot))
        {
            Log.Warning("Found nowhere clear of drones to park the Underground safehouse");
            return;
        }

        if (!_mapLoader.TryLoadGrid(xform.MapID, vessel.ShuttlePath, out var grid, offset: spot))
        {
            Log.Error($"Failed to load the Underground safehouse {vessel.ShuttlePath}");
            return;
        }

        var ship = grid.Value.Owner;
        component.Safehouse = ship;
        _station.AddGridToStation(station, ship, name: Loc.GetString("wg-underground-safehouse-name"));
        var company = EnsureComp<CompanyComponent>(ship);
        company.CompanyName = WGUndergroundHeatSystem.Company;
        Dirty(ship, company);
        _shuttle.AddIFFFlag(ship, IFFFlags.HideLabel);

        if (Seats(ship).Count == 0)
            Log.Warning($"The Underground safehouse {vessel.ShuttlePath} has no seats to wake up on");

        _jobs.UpdateJobsAvailable();
    }

    /// <summary>
    /// Finds a place for the safehouse at its usual distance from the station where no drones spawn. When there is
    /// none, it looks further in towards the middle of the sector. False when even that turns nothing up.
    /// </summary>
    public bool TrySafehouseSpot(EntityUid map, Vector2 station, out Vector2 spot)
    {
        var min = _cfg.GetCVar(WGUndergroundCVars.SafehouseMin);
        var max = Math.Max(min, _cfg.GetCVar(WGUndergroundCVars.SafehouseMax));
        for (var i = 0; i < SafehouseTries; i++)
        {
            spot = station + _random.NextAngle().ToVec() * _random.NextFloat(min, max);
            if (ClearOfDrones(map, spot))
                return true;
        }

        var length = station.Length();
        if (length > 1f)
        {
            var inward = -station / length;
            for (var reach = min; reach <= length; reach += SafehouseStep)
            {
                spot = station + inward * reach;
                if (ClearOfDrones(map, spot))
                    return true;
            }
        }

        spot = default;
        return false;
    }

    /// <summary>Whether no drones spawn at a place, nor within the safehouse's margin of it.</summary>
    public bool ClearOfDrones(EntityUid map, Vector2 spot)
    {
        if (_droneRings.HasDrones(map, spot))
            return false;

        var margin = _cfg.GetCVar(WGUndergroundCVars.SafehouseDroneMargin);
        if (margin <= 0)
            return true;

        for (var i = 0; i < 8; i++)
        {
            if (_droneRings.HasDrones(map, spot + new Angle(i * Math.PI / 4).ToVec() * margin))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Lists each parked safehouse in the join menu as a place of its own, with the station's open slots for the
    /// jobs that may start there. Picking it is the only way to wake up aboard.
    /// </summary>
    public void AddJoinEntries(Dictionary<NetEntity, StationJobInformation> entries)
    {
        var bases = EntityQueryEnumerator<WGUndergroundBaseComponent>();
        while (bases.MoveNext(out var uid, out var home))
        {
            if (home.Safehouse is not { } ship
                || TerminatingOrDeleted(ship)
                || _station.GetOwningStation(uid) is not { } station
                || !entries.ContainsKey(GetNetEntity(station)))
                continue;

            var open = new Dictionary<ProtoId<JobPrototype>, int?>();
            foreach (var job in home.SafehouseJobs)
            {
                if (_jobs.TryGetJobSlot(station, job.Id, out var slots))
                    open[job] = slots;
            }

            if (open.Count == 0)
                continue;

            var extra = CompOrNull<ExtraStationInformationComponent>(station);
            entries[GetNetEntity(ship)] = new StationJobInformation(
                Loc.GetString("wg-underground-safehouse-name"),
                open,
                true,
                new StationDisplayInformation(
                    (LocId) "wg-underground-safehouse-subtext",
                    (LocId) "wg-underground-safehouse-description",
                    extra?.Icon,
                    extra?.LobbySortOrder ?? 0),
                null);
        }
    }

    /// <summary>
    /// Turns a join request aimed at a safehouse into one for its station, and remembers the choice for the spawn.
    /// Any other request forgets it.
    /// </summary>
    public EntityUid ResolveJoin(NetUserId user, EntityUid target)
    {
        _safehouseChoice.Remove(user);
        var bases = EntityQueryEnumerator<WGUndergroundBaseComponent>();
        while (bases.MoveNext(out var uid, out var home))
        {
            if (home.Safehouse != target || _station.GetOwningStation(uid) is not { } station)
                continue;

            _safehouseChoice[user] = target;
            return station;
        }

        return target;
    }

    /// <summary>Whether a player's next spawn is set for a safehouse.</summary>
    public bool ChoseSafehouse(NetUserId user)
    {
        return _safehouseChoice.ContainsKey(user);
    }

    /// <summary>Wakes a player who picked the safehouse on one of its seats. Everyone else is left to the station.</summary>
    private void OnPlayerSpawning(PlayerSpawningEvent args)
    {
        if (args.Session is not { } session || !_safehouseChoice.Remove(session.UserId, out var ship))
            return;

        if (args.SpawnResult != null
            || args.Job is not { } job
            || args.Station is not { } station
            || !TrySafehouseSeat(ship, station, job, out var seat))
            return;

        args.SpawnResult = _spawning.SpawnPlayerMob(seat, job, args.HumanoidCharacterProfile, station, session: session);
    }

    /// <summary>A seat aboard a station's safehouse for someone in one of the jobs that may start there.</summary>
    public bool TrySafehouseSeat(EntityUid ship, EntityUid station, ProtoId<JobPrototype> job, out EntityCoordinates seat)
    {
        seat = default;
        var bases = EntityQueryEnumerator<WGUndergroundBaseComponent>();
        while (bases.MoveNext(out var uid, out var home))
        {
            if (home.Safehouse != ship)
                continue;

            if (TerminatingOrDeleted(ship) || _station.GetOwningStation(uid) != station || !home.SafehouseJobs.Contains(job))
                return false;

            var seats = Seats(ship);
            if (seats.Count == 0)
                return false;

            seat = _random.Pick(seats);
            return true;
        }

        return false;
    }

    private List<EntityCoordinates> Seats(EntityUid ship)
    {
        var found = new List<EntityCoordinates>();
        var seats = EntityQueryEnumerator<StrapComponent, TransformComponent>();
        while (seats.MoveNext(out _, out var seat))
        {
            if (seat.GridUid == ship)
                found.Add(seat.Coordinates);
        }

        return found;
    }
}
