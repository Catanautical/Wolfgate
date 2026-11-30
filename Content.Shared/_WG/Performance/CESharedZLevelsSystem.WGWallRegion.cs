using System.Numerics;
using Robust.Shared.Map.Components;

namespace Content.Shared._CE.ZLevels.Core.EntitySystems;

/// <summary>
/// Caches the walls around a grid on its z-level for its bounds plus a margin, and rescans when the grid leaves that
/// region or the scan is <see cref="WGWallRegionRefresh"/> old. Rescanning the swept area every tick cost a grid that
/// jitters in place a full anchored-entity scan per tick: crash fragments pinned against each other took a live server
/// to 95-134 ms/s.
/// </summary>
public abstract partial class CESharedZLevelsSystem
{
    /// <summary>Tiles past a grid's bounds that its wall cache covers.</summary>
    public const float WGWallRegionMargin = 4f;

    /// <summary>How long a scan is trusted, so a wall built or removed inside the region is picked up.</summary>
    public static readonly TimeSpan WGWallRegionRefresh = TimeSpan.FromSeconds(1);

    private readonly Dictionary<EntityUid, (EntityUid Map, Box2 Region, TimeSpan Scanned)> _wgWallRegions = new();

    /// <summary>The region the grid's cached walls cover, for the contact pass.</summary>
    private Box2 _wgWallRegion;

    /// <summary>
    /// Fills <paramref name="walls"/> with every wall in the grid's region, rescanning when the grid has left it or the
    /// scan has aged out. Contacts are tested against the grid's current tiles, so walls it merely passed between ticks
    /// don't matter.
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
        CacheWalls(map, new Box2Rotated(region), walls);
        _wgWallRegions[grid] = (map.Owner, region, now);
        _wgWallRegion = region;
    }

    /// <summary>Whether a wall outside the grid's bounds can still be kept, because its cached region holds it.</summary>
    private bool WGKeepWall(Vector2 wallPosition) => _wgWallRegion.Contains(wallPosition);

    private void WGForgetWallRegion(EntityUid grid) => _wgWallRegions.Remove(grid);
}
