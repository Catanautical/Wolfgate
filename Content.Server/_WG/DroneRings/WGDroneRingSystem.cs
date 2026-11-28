using System.Linq;
using System.Numerics;
using Content.Server.Worldgen;
using Content.Server.Worldgen.Components;
using Content.Server.Worldgen.Components.Debris;
using Content.Server.Worldgen.Prototypes;
using Content.Shared._WG.DroneRings;
using Content.Shared.Storage;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.DroneRings;

/// <summary>Works out where a map's world generation starts to spawn drones and tells clients, for the radar rings.</summary>
public sealed partial class WGDroneRingSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BiomeSelectionComponent, ComponentInit>(OnBiomesInit);
    }

    private void OnBiomesInit(EntityUid uid, BiomeSelectionComponent component, ComponentInit args)
    {
        var radii = Rings(component.Biomes);
        if (radii.Count == 0)
            return;

        var rings = EnsureComp<WGDroneRingsComponent>(uid);
        rings.Radii = radii;
        Dirty(uid, rings);
    }

    /// <summary>
    /// The distances from the centre at which the drones on offer change, going outward. Follows biome selection: at
    /// each distance the highest-priority biome in range wins, and one limited by noise shares the band with the next
    /// below it. A biome pinned to a block of chunks is a local patch and draws no ring.
    /// </summary>
    public List<float> Rings(IEnumerable<string> biomeIds)
    {
        var sources = Sources();
        var biomes = new List<(BiomePrototype Biome, HashSet<string> Drones)>();
        var edges = new SortedSet<float> { 0f };
        foreach (var id in biomeIds)
        {
            if (!_proto.TryIndex<BiomePrototype>(id, out var biome)
                || biome.MinX != null && biome.MaxX != null && biome.MinY != null && biome.MaxY != null)
                continue;

            biomes.Add((biome, Drones(biome, sources)));
            if (biome.DistanceRange is not { } range)
                continue;

            edges.Add(range.X);
            edges.Add(range.Y);
        }

        // A stable sort, so equal priorities keep their listed order as biome selection does.
        var ordered = biomes.OrderByDescending(entry => entry.Biome.Priority).ToList();
        var bounds = edges.ToList();
        var radii = new List<float>();
        var previous = new HashSet<string>();
        for (var i = 0; i < bounds.Count; i++)
        {
            var sample = i + 1 < bounds.Count ? (bounds[i] + bounds[i + 1]) / 2f : bounds[i] + 1f;
            var drones = DronesAt(ordered, sample);
            if (drones.Count > 0 && bounds[i] > 0f && !drones.SetEquals(previous))
                radii.Add(bounds[i]);

            previous = drones;
        }

        return radii;
    }

    /// <summary>
    /// Whether world generation can spawn drones in the chunk at a point on a map: past a drone ring, or in a patch
    /// pinned to a block of chunks such as the Wilds. A biome limited by noise counts wherever it is in range.
    /// </summary>
    public bool HasDrones(EntityUid map, Vector2 position)
    {
        if (!TryComp<BiomeSelectionComponent>(map, out var selection))
            return false;

        var sources = Sources();
        var chunk = WorldGen.WorldToChunkCoords(position).Floored();
        var distance = WorldGen.ChunkToWorldCoordsCentered(chunk).Length();
        var biomes = new List<BiomePrototype>();
        foreach (var id in selection.Biomes)
        {
            if (_proto.TryIndex<BiomePrototype>(id, out var biome))
                biomes.Add(biome);
        }

        // A stable sort, so equal priorities keep their listed order as biome selection does.
        foreach (var biome in biomes.OrderByDescending(entry => entry.Priority))
        {
            if (biome.DistanceRange is { } range && (distance < range.X || distance > range.Y))
                continue;

            var pinned = biome.MinX != null && biome.MaxX != null && biome.MinY != null && biome.MaxY != null;
            if (pinned && (chunk.X < biome.MinX || chunk.X > biome.MaxX || chunk.Y < biome.MinY || chunk.Y > biome.MaxY))
                continue;

            if (Drones(biome, sources).Count > 0)
                return true;

            // A pinned biome, or one with no noise limits, takes the chunk outright.
            if (pinned || biome.NoiseRanges.Count == 0)
                return false;
        }

        return false;
    }

    /// <summary>The debris-table entries that spawn drones.</summary>
    private HashSet<string> Sources()
    {
        var sources = new HashSet<string>();
        foreach (var list in _proto.EnumeratePrototypes<WGDroneSourcesPrototype>())
        {
            foreach (var spawner in list.Spawners)
            {
                sources.Add(spawner);
            }
        }

        return sources;
    }

    /// <summary>The drone spawners a chunk at this distance can roll.</summary>
    private static HashSet<string> DronesAt(List<(BiomePrototype Biome, HashSet<string> Drones)> ordered, float distance)
    {
        var drones = new HashSet<string>();
        foreach (var (biome, own) in ordered)
        {
            if (biome.DistanceRange is { } range && (distance < range.X || distance > range.Y))
                continue;

            drones.UnionWith(own);
            if (biome.NoiseRanges.Count == 0)
                break;
        }

        return drones;
    }

    /// <summary>The drone spawners in a biome's debris tables.</summary>
    private static HashSet<string> Drones(BiomePrototype biome, HashSet<string> sources)
    {
        var drones = new HashSet<string>();
        foreach (var entry in biome.ChunkComponents.Values)
        {
            IReadOnlyList<EntitySpawnEntry>? table = entry.Component switch
            {
                NoiseDrivenDebrisSelectorComponent noise => noise.WgEntries,
                SimpleDebrisSelectorComponent simple => simple.WgEntries,
                _ => null,
            };
            if (table == null)
                continue;

            foreach (var spawn in table)
            {
                if (spawn.PrototypeId is { } id && sources.Contains(id))
                    drones.Add(id);
            }
        }

        return drones;
    }
}
