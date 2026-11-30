using System.Numerics;
using Robust.Shared.Map.Components;

namespace Content.Shared._CE.ZLevels.Core.EntitySystems;

/// <summary>
/// Caches the anchored, fixtured entities around a grid on its z-level for its bounds plus a margin, and rescans when the
/// grid leaves that region, something fixtured is anchored or unanchored on that z-level, or the scan is
/// <see cref="WGWallRegionRefresh"/> old. Whether a candidate blocks is decided at contact time, so a door closing or a
/// barrier hardening after the scan counts at once. Rescanning the swept area every tick cost a grid that jitters in
/// place a full anchored-entity scan per tick: crash fragments pinned against each other took a live server to
/// 95-134 ms/s.
/// </summary>
public abstract partial class CESharedZLevelsSystem
{
    /// <summary>Tiles past a grid's bounds that its wall cache covers.</summary>
    public const float WGWallRegionMargin = 4f;

    /// <summary>How long a scan is trusted before it is redone anyway.</summary>
    public static readonly TimeSpan WGWallRegionRefresh = TimeSpan.FromSeconds(1);

    private readonly Dictionary<EntityUid, (EntityUid Map, Box2 Region, TimeSpan Scanned)> _wgWallRegions = new();

    private readonly List<EntityUid> _wgStaleRegions = new();

    /// <summary>The region the grid's cached candidates cover, for the contact pass.</summary>
    private Box2 _wgWallRegion;

    private void WGInitializeWallRegion()
    {
        SubscribeLocalEvent<AnchorStateChangedEvent>(WGOnAnchorChanged);
    }

    /// <summary>
    /// Fills <paramref name="walls"/> with every anchored, fixtured entity in the grid's region, rescanning when the grid
    /// has left it or the scan has aged out. Contacts are tested against the grid's current tiles, so what it merely
    /// passed between ticks doesn't matter.
    /// </summary>
    private void WGCacheWallRegion(EntityUid grid, Entity<MapGridComponent> map, Box2Rotated current, HashSet<EntityUid> walls)
    {
        var bounds = current.CalcBoundingBox();
        var now = _timing.CurTime;
        if (_wgWallRegions.TryGetValue(grid, out var cached)
            && cached.Map == map.Owner
            && cached.Region.Encloses(bounds)
            && now - cached.Scanned < WGWallRegionRefresh)
        {
            _wgWallRegion = cached.Region;
            return;
        }

        var region = bounds.Enlarged(WGWallRegionMargin * map.Comp.TileSize);
        walls.Clear();
        foreach (var ent in _map.GetAnchoredEntities(map.Owner, map.Comp, new Box2Rotated(region)))
        {
            if (_wallFixturesQuery.HasComp(ent))
                walls.Add(ent);
        }

        _wgWallRegions[grid] = (map.Owner, region, now);
        _wgWallRegion = region;
    }

    /// <summary>Whether a candidate outside the grid's bounds can still be kept, because its cached region holds it.</summary>
    private bool WGKeepWall(Vector2 wallPosition) => _wgWallRegion.Contains(wallPosition);

    private void WGForgetWallRegion(EntityUid grid) => _wgWallRegions.Remove(grid);

    /// <summary>Anything fixtured anchored or unanchored on a z-level drops every region cached there.</summary>
    private void WGOnAnchorChanged(ref AnchorStateChangedEvent args)
    {
        if (_wgWallRegions.Count == 0
            || args.Transform.GridUid is not { } map
            || !_wallFixturesQuery.HasComp(args.Entity))
        {
            return;
        }

        _wgStaleRegions.Clear();
        foreach (var (grid, cached) in _wgWallRegions)
        {
            if (cached.Map == map)
                _wgStaleRegions.Add(grid);
        }

        foreach (var grid in _wgStaleRegions)
        {
            _wgWallRegions.Remove(grid);
        }
    }
}
