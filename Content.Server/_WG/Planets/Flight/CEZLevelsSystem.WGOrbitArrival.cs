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

    private readonly List<Entity<MapGridComponent>> _wgArrivalFound = new();

    /// <summary>
    /// Moves every grid of an exiting convoy so the layer arriving in orbit overlaps no grid there, searching outward in
    /// rings of the set's own size. Leaves them where they are when they're clear or nothing clear is found.
    /// </summary>
    private void WgClearOrbitArrival(List<(EntityUid ConvoyMap, EntityUid Destination, int Depth)> plans)
    {
        foreach (var (convoyMap, destination, _) in plans)
        {
            if (!WgIsOrbitLayer(destination) || !TryComp<MapComponent>(destination, out var destMap))
                continue;

            var arriving = CollectGridsOnMap(convoyMap);
            if (WgArrivalBounds(arriving) is not { } bounds)
                continue;

            if (WgArrivalClear(destMap.MapId, bounds, arriving))
                return;

            var step = MathF.Max(MathF.Max(bounds.Width, bounds.Height), 1f);
            for (var ring = 1; ring <= WGOrbitArrivalRings; ring++)
            {
                for (var sample = 0; sample < WGOrbitArrivalSamples; sample++)
                {
                    var offset = new Angle(Math.Tau * sample / WGOrbitArrivalSamples).ToVec() * step * ring;
                    if (!WgArrivalClear(destMap.MapId, bounds.Translated(offset), arriving))
                        continue;

                    // The whole convoy shifts together so its layers stay stacked.
                    foreach (var (layer, _, _) in plans)
                    {
                        foreach (var grid in CollectGridsOnMap(layer))
                        {
                            _transform.SetWorldPosition(grid, _transform.GetWorldPosition(grid) + offset);
                        }
                    }

                    return;
                }
            }

            return;
        }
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

    /// <summary>Whether no grid on the map, other than the arriving set, lies in the box.</summary>
    private bool WgArrivalClear(MapId map, Box2 box, HashSet<EntityUid> arriving)
    {
        _wgArrivalFound.Clear();
        _map.FindGridsIntersecting(map, box, ref _wgArrivalFound);
        foreach (var other in _wgArrivalFound)
        {
            if (!arriving.Contains(other.Owner))
                return false;
        }

        return true;
    }
}
