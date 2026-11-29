using System.Linq;
using Content.Server._WG.PlanetPois;
using Content.Server.Parallax;
using Content.Server.Storage.Components;
using Content.Shared._WG.Blueprints;
using Content.Shared.Database;
using Content.Shared.Mobs.Components;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Salvage;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._WG.Blueprints;

public sealed partial class WGBlueprintSystem
{
    public static readonly EntProtoId ShardProto = "WGBlueprintShard";

    private void OnLocate(Entity<WGBlueprintLocatorComponent> ent, ref WGBlueprintLocateMessage args)
    {
        var user = args.Actor;
        if (TryLocate(ent, user, args.Patterns, out var error))
            return;

        _popup.PopupEntity(Loc.GetString(error), ent, user, PopupType.MediumCaution);
    }

    /// <summary>Validates a request, takes the fee, claims a site and hides the shards; error is a loc id.</summary>
    public bool TryLocate(Entity<WGBlueprintLocatorComponent> ent, EntityUid user, List<string> ids, out string error)
    {
        error = string.Empty;
        if (ent.Comp.Hunt != null)
        {
            error = "wg-blueprint-locator-busy";
            return false;
        }

        if (_timing.CurTime < ent.Comp.NextHunt)
        {
            error = "wg-blueprint-locator-cooldown";
            return false;
        }

        if (!_power.IsPowered(ent))
        {
            error = "wg-blueprint-locator-unpowered";
            return false;
        }

        if (!TryGetDatabase(ent, out _, out _))
        {
            error = "wg-blueprint-locator-unlinked";
            return false;
        }

        var patterns = new List<WGBlueprintPatternPrototype>();
        foreach (var id in ids.Distinct())
        {
            if (!_proto.TryIndex<WGBlueprintPatternPrototype>(id, out var pattern) || IsOwned(ent, pattern) || !Fits(ent, pattern))
            {
                error = "wg-blueprint-locator-invalid";
                return false;
            }

            patterns.Add(pattern);
        }

        if (patterns.Count == 0 || patterns.Count > ent.Comp.MaxPatterns || patterns.Any(p => p.Tier != patterns[0].Tier))
        {
            error = "wg-blueprint-locator-invalid";
            return false;
        }

        if (patterns.Any(p => !PrerequisitesKnown(ent, p)))
        {
            error = "wg-blueprint-locator-prerequisites";
            return false;
        }

        var tier = patterns[0].Tier;
        if (!TryPickSite(tier, out var ground, out var index))
        {
            error = "wg-blueprint-locator-no-site";
            return false;
        }

        var fee = ByTier(ent.Comp.Fees, tier);
        var fromPoints = 0;
        if (_research.TryGetClientServer(ent, out var serverUid, out var server))
            fromPoints = Math.Clamp(server.Points, 0, fee);

        if (fee > fromPoints && !_bank.TryBankWithdraw(user, fee - fromPoints))
        {
            error = "wg-blueprint-locator-no-funds";
            return false;
        }

        if (fromPoints > 0)
            _research.ModifyServerPoints(serverUid!.Value, -fromPoints, server);

        var site = Comp<WGPlanetPoiComponent>(ground).Sites[index];
        var hunt = new WGBlueprintHunt
        {
            Ground = ground,
            SiteIndex = index,
            Tier = tier,
            Patterns = patterns.Select(p => new ProtoId<WGBlueprintPatternPrototype>(p.ID)).ToList(),
        };

        site.BlueprintClaim = ent;
        ent.Comp.Hunt = hunt;
        PlaceShards(ent, hunt, site, patterns);

        if (TryComp<WGPoiSignalComponent>(site.Signal, out var signal) && !signal.Revealed)
            _pois.Reveal((site.Signal, signal), null);

        _popup.PopupEntity(Loc.GetString("wg-blueprint-locator-started",
            ("site", Loc.GetString(site.Name)), ("world", Name(ground))), ent, user);
        _adminLog.Add(LogType.Action, LogImpact.Low,
            $"{ToPrettyString(user):player} started a tier {tier} blueprint hunt at {ToPrettyString(ent)} for {string.Join(", ", hunt.Patterns)}");
        UpdateUi(ent);
        return true;
    }

    /// <summary>
    /// Picks a free planet site whose rating suits the tier, among those expeditions use: no city, depot, camp, wreck,
    /// operation or cleared site.
    /// </summary>
    private bool TryPickSite(int tier, out EntityUid ground, out int index)
    {
        var free = new List<(EntityUid Ground, int Index)>();
        var query = EntityQueryEnumerator<WGPlanetPoiComponent>();
        while (query.MoveNext(out var uid, out var record))
        {
            if (!record.NetworkReady)
                continue;

            for (var i = 0; i < record.Sites.Count; i++)
            {
                var site = record.Sites[i];
                if (site is { Expeditions: true, City: false, Cleared: false, BlueprintClaim: null, ExpeditionClaim: null, ContractClaim: null }
                    && TierOf(site.Difficulty) == tier)
                    free.Add((uid, i));
            }
        }

        ground = default;
        index = -1;
        if (free.Count == 0)
            return false;

        (ground, index) = _random.Pick(free);
        return true;
    }

    /// <summary>A per-tier value, the last one standing in for higher tiers; default when the list is empty.</summary>
    public static T ByTier<T>(T[] values, int tier) where T : struct
    {
        return values.Length == 0 ? default : values[Math.Clamp(tier - 1, 0, values.Length - 1)];
    }

    /// <summary>The hunt tier a site's rating belongs to.</summary>
    public static int TierOf(DifficultyRating rating)
    {
        return rating switch
        {
            DifficultyRating.Extreme => 3,
            DifficultyRating.Hazardous => 2,
            _ => 1,
        };
    }

    /// <summary>One shard a pattern: inside the site's crates and lockers first, then on its open floor.</summary>
    private void PlaceShards(Entity<WGBlueprintLocatorComponent> ent, WGBlueprintHunt hunt, WGPlanetPoiSite site, List<WGBlueprintPatternPrototype> patterns)
    {
        if (!TryComp<MapGridComponent>(hunt.Ground, out var grid))
            return;

        // With nobody near, the site's terrain may not be laid yet; a shard would find no floor, or rock laid over it later.
        if (TryComp<BiomeComponent>(hunt.Ground, out var biome))
            _biome.WgLoadArea((hunt.Ground, biome, grid), site.Bounds);

        bool InSite(Vector2i tile) => tile.X >= site.Bounds.Left && tile.X < site.Bounds.Right
            && tile.Y >= site.Bounds.Bottom && tile.Y < site.Bounds.Top;

        var storages = new List<EntityUid>();
        var query = EntityQueryEnumerator<EntityStorageComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (xform.ParentUid == hunt.Ground && !HasComp<MobStateComponent>(uid)
                && InSite(_map.LocalToTile(hunt.Ground, grid, xform.Coordinates)))
                storages.Add(uid);
        }

        var floor = site.Tiles.Where(tile => InSite(tile)
            && !_map.GetTileRef(hunt.Ground, grid, tile).Tile.IsEmpty
            && !_turf.IsTileBlocked(hunt.Ground, tile, CollisionGroup.Impassable, grid)).ToList();

        _random.Shuffle(storages);
        _random.Shuffle(floor);

        var nextStorage = 0;
        var nextFloor = 0;
        foreach (var pattern in patterns)
        {
            EntityUid shard;
            if (nextStorage < storages.Count)
            {
                var storage = storages[nextStorage++];
                shard = SpawnFor(ShardProto, pattern, Transform(storage).Coordinates, "wg-blueprint-shard-name");
                _entityStorage.Insert(shard, storage);
            }
            else if (nextFloor < floor.Count)
            {
                shard = SpawnFor(ShardProto, pattern, _map.GridTileToLocal(hunt.Ground, grid, floor[nextFloor++]), "wg-blueprint-shard-name");
            }
            else
            {
                // A site with no free floor: the shard lies at its middle.
                var centre = new Vector2i((site.Bounds.Left + site.Bounds.Right) / 2, (site.Bounds.Bottom + site.Bounds.Top) / 2);
                shard = SpawnFor(ShardProto, pattern, _map.GridTileToLocal(hunt.Ground, grid, centre), "wg-blueprint-shard-name");
            }

            Comp<WGBlueprintShardComponent>(shard).Locator = ent;
            hunt.Shards.Add(shard);
        }
    }

    private void OnShardShutdown(Entity<WGBlueprintShardComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.Locator is not { } locator || !TryComp<WGBlueprintLocatorComponent>(locator, out var comp)
            || comp.Hunt is not { } hunt)
            return;

        hunt.Shards.Remove(ent);
        if (hunt.Shards.Count == 0)
            EndHunt((locator, comp));
        else
            UpdateUi((locator, comp));
    }

    private void OnAbandon(Entity<WGBlueprintLocatorComponent> ent, ref WGBlueprintAbandonMessage args)
    {
        if (ent.Comp.Hunt == null)
            return;

        Abandon(ent);
        _popup.PopupEntity(Loc.GetString("wg-blueprint-locator-abandoned"), ent, args.Actor);
    }

    /// <summary>
    /// Ends the hunt early: shards lying at the site go. Shards someone carries, and shards taken off the site, stay.
    /// </summary>
    public void Abandon(Entity<WGBlueprintLocatorComponent> ent)
    {
        if (ent.Comp.Hunt is not { } hunt)
            return;

        DropShards(hunt);
        EndHunt(ent);
    }

    /// <summary>Lets go of a hunt's shards: those lying at the site are removed, the rest stay where they are.</summary>
    private void DropShards(WGBlueprintHunt hunt)
    {
        foreach (var uid in hunt.Shards.ToList())
        {
            if (!TryComp<WGBlueprintShardComponent>(uid, out var shard))
                continue;

            shard.Locator = null;
            if (!TerminatingOrDeleted(uid) && AtSite(hunt, uid) && !IsCarried(uid))
                QueueDel(uid);
        }

        hunt.Shards.Clear();
    }

    /// <summary>Whether the shard is inside the hunt's site, carried or not.</summary>
    public bool AtSite(WGBlueprintHunt hunt, EntityUid uid)
    {
        if (!TryComp<WGPlanetPoiComponent>(hunt.Ground, out var record) || hunt.SiteIndex >= record.Sites.Count
            || !TryComp<MapGridComponent>(hunt.Ground, out var grid))
            return false;

        var coords = _transform.GetMoverCoordinates(uid);
        if (_transform.GetGrid(coords) != hunt.Ground)
            return false;

        var tile = _map.LocalToTile(hunt.Ground, grid, coords);
        return record.Sites[hunt.SiteIndex].Bounds.Contains(tile);
    }

    /// <summary>
    /// Frees the site of a hunt that has no shard left in it, so a crew holding its shards undecoded doesn't keep the
    /// site from expeditions and contracts; the hunt itself runs on until the shards are used or it is abandoned.
    /// </summary>
    public void ReleaseEmptySites()
    {
        var query = EntityQueryEnumerator<WGBlueprintLocatorComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.Hunt is not { } hunt)
                continue;

            if (hunt.Shards.Count == 0)
            {
                EndHunt((uid, comp));
                continue;
            }

            if (!TryComp<WGPlanetPoiComponent>(hunt.Ground, out var record) || hunt.SiteIndex >= record.Sites.Count)
                continue;

            var site = record.Sites[hunt.SiteIndex];
            if (site.BlueprintClaim == uid && !hunt.Shards.Any(shard => AtSite(hunt, shard)))
                site.BlueprintClaim = null;
        }
    }

    private bool IsCarried(EntityUid uid)
    {
        var current = uid;
        while (_container.TryGetContainingContainer(current, out var container))
        {
            if (HasComp<MobStateComponent>(container.Owner))
                return true;

            current = container.Owner;
        }

        return false;
    }

    /// <summary>Releases the site and starts the cooldown.</summary>
    private void EndHunt(Entity<WGBlueprintLocatorComponent> ent)
    {
        if (ent.Comp.Hunt is not { } hunt)
            return;

        if (TryComp<WGPlanetPoiComponent>(hunt.Ground, out var record) && hunt.SiteIndex < record.Sites.Count
            && record.Sites[hunt.SiteIndex].BlueprintClaim == ent.Owner)
            record.Sites[hunt.SiteIndex].BlueprintClaim = null;

        ent.Comp.Hunt = null;
        ent.Comp.NextHunt = _timing.CurTime + ent.Comp.Cooldown;
        UpdateUi(ent);
    }

    /// <summary>A console taken apart abandons its hunt, so rebuilding it can't leave shards behind at a released site.</summary>
    private void OnLocatorShutdown(Entity<WGBlueprintLocatorComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.Hunt is not { } hunt)
            return;

        DropShards(hunt);
        if (TryComp<WGPlanetPoiComponent>(hunt.Ground, out var record) && hunt.SiteIndex < record.Sites.Count
            && record.Sites[hunt.SiteIndex].BlueprintClaim == ent.Owner)
            record.Sites[hunt.SiteIndex].BlueprintClaim = null;

        ent.Comp.Hunt = null;
    }
}
