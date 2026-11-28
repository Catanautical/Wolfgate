using System.Numerics;
using Content.Shared._WG.Wilderness;
using Robust.Shared.Map;
using Robust.Shared.Random;

namespace Content.Server._WG.Wilderness;

/// <summary>
/// Keeps randomly placed Wildernesses clear of Safe Zones and outposts, so their rings never reach where the rules
/// protect.
/// </summary>
public sealed partial class WGZoneSystem
{
    [Dependency] private IRobustRandom _random = default!;

    /// <summary>How many random spots are tried before a site is given up.</summary>
    private const int PlacementTries = 32;

    private float _clearance;

    private void InitializePlacement()
    {
        Subs.CVar(_cfg, WildernessCVars.SafeClearance, value => _clearance = value, true);
    }

    /// <summary>Whether a zone shelters those in it from the Wilderness: a Safe Zone or an outpost.</summary>
    public static bool Shelters(WGZonePrototype zone)
    {
        return zone.Kind is WGZoneKind.Safe or WGZoneKind.Outpost;
    }

    /// <summary>
    /// Whether a zone source centred at a point keeps its ring, plus <see cref="WildernessCVars.SafeClearance"/>, out of
    /// every Safe Zone and outpost on the map. Anything but a Wilderness is always clear.
    /// </summary>
    public bool IsClear(MapId map, Vector2 point, WGZoneSourceComponent source)
    {
        GatherSources();
        return Clear(map, point, source);
    }

    /// <summary>
    /// Keeps a zone source's planned spot clear (<see cref="IsClear"/>), moving it to another random spot between two
    /// distances from the map's centre if it isn't. False if no spot tried is clear, and the site should be skipped.
    /// </summary>
    public bool TryKeepClear(MapId map, ref Vector2 point, float min, float max, WGZoneSourceComponent source)
    {
        GatherSources();
        if (Clear(map, point, source))
            return true;

        for (var i = 0; i < PlacementTries; i++)
        {
            var next = _random.NextVector2(min, max);
            if (!Clear(map, next, source))
                continue;

            point = next;
            return true;
        }

        return false;
    }

    private bool Clear(MapId map, Vector2 point, WGZoneSourceComponent source)
    {
        if (!_proto.TryIndex(source.Zone, out var zone) || zone.Kind != WGZoneKind.Wilderness)
            return true;

        var ring = (source.Radius ?? zone.Radius) + _clearance;
        foreach (var other in _sources)
        {
            if (other.Map != map || !Shelters(other.Zone))
                continue;

            if (Vector2.Distance(other.Centre, point) < other.Size + MathF.Max(other.Reach, 0f) + ring)
                return false;
        }

        return true;
    }
}
