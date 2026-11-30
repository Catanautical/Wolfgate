using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.Server._CE.ZLevels.Core;

/// <summary>
/// A set climbing into a planet's orbit layer arrives clear of the grids parked there. A climb keeps its x and y, and
/// <c>TryExitTransit</c> crushes whatever the arriving hull overlaps with an explosion, which blew apart a ship that
/// lifted off under one parked in orbit and killed its crew (Fervidus, 30 Nov).
/// </summary>
public sealed partial class CEZLevelsSystem
{
    /// <summary>World units an arriving set keeps from any other grid in orbit.</summary>
    public const float WGOrbitArrivalMargin = 8f;

    private const int WGOrbitArrivalRings = 16;
    private const int WGOrbitArrivalSamples = 16;

    private List<Entity<MapGridComponent>> _wgArrivalFound = new();

    /// <summary>
    /// Moves every grid of an exiting convoy so the layer arriving in orbit overlaps no grid there, searching outward in
    /// rings of the set's own size. An offset is taken only if every layer of the convoy arrives clear with it, so the
    /// layers stay stacked. Leaves the convoy where it is when orbit is clear or nothing clear is found.
    /// </summary>
    private void WgClearOrbitArrival(List<(EntityUid ConvoyMap, EntityUid Destination, int Depth)> plans)
    {
        var layers = new List<(HashSet<EntityUid> Grids, Box2 Bounds, EntityUid Destination, bool Orbit)>(plans.Count);
        Box2? orbitBounds = null;

        foreach (var (convoyMap, destination, _) in plans)
        {
            var grids = CollectGridsOnMap(convoyMap);
            if (WgArrivalBounds(grids) is not { } bounds)
                continue;

            var orbit = WgIsOrbitLayer(destination);
            layers.Add((grids, bounds, destination, orbit));
            if (orbit)
                orbitBounds = bounds;
        }

        if (orbitBounds is not { } blocked || WgConvoyArrivesClear(layers, Vector2.Zero, orbitOnly: true))
            return;

        var step = MathF.Max(MathF.Max(blocked.Width, blocked.Height), 1f);
        for (var ring = 1; ring <= WGOrbitArrivalRings; ring++)
        {
            for (var sample = 0; sample < WGOrbitArrivalSamples; sample++)
            {
                var offset = new Angle(Math.Tau * sample / WGOrbitArrivalSamples).ToVec() * step * ring;
                if (!WgConvoyArrivesClear(layers, offset, orbitOnly: false))
                    continue;

                foreach (var (grids, _, _, _) in layers)
                {
                    // Loose riders are found by the hull's footprint, so they are adopted before it moves.
                    WgAdoptStanders(grids);
                    foreach (var grid in grids)
                    {
                        _transform.SetWorldPosition(grid, _transform.GetWorldPosition(grid) + offset);
                    }
                }

                return;
            }
        }
    }

    /// <summary>Whether every layer of the convoy, moved by the offset, overlaps no grid at its destination.</summary>
    private bool WgConvoyArrivesClear(
        List<(HashSet<EntityUid> Grids, Box2 Bounds, EntityUid Destination, bool Orbit)> layers,
        Vector2 offset,
        bool orbitOnly)
    {
        foreach (var (grids, bounds, destination, orbit) in layers)
        {
            if (orbitOnly && !orbit)
                continue;

            if (!WgArrivalClear(destination, bounds.Translated(offset), grids))
                return false;
        }

        return true;
    }

    /// <summary>The set's world bounds grown by the arrival margin, or null for a set with no grid.</summary>
    private Box2? WgArrivalBounds(HashSet<EntityUid> grids)
    {
        Box2? bounds = null;
        foreach (var grid in grids)
        {
            if (!_mapGridQuery.TryComp(grid, out var gridComp))
                continue;

            var box = _transform.GetWorldMatrix(grid).TransformBox(gridComp.LocalAABB);
            bounds = bounds is { } union ? union.Union(box) : box;
        }

        return bounds?.Enlarged(WGOrbitArrivalMargin);
    }

    /// <summary>Whether no grid on the map, other than the arriving set and a layer's own ground, lies in the box.</summary>
    private bool WgArrivalClear(EntityUid destination, Box2 box, HashSet<EntityUid> arriving)
    {
        if (!TryComp<MapComponent>(destination, out var map))
            return true;

        _wgArrivalFound.Clear();
        _map.FindGridsIntersecting(map.MapId, box, ref _wgArrivalFound);
        foreach (var other in _wgArrivalFound)
        {
            if (other.Owner != destination && !arriving.Contains(other.Owner))
                return false;
        }

        return true;
    }
}
