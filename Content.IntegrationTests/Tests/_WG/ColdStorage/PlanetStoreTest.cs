#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Server._WG.ColdStorage;
using Content.Server._WG.Planets;
using Content.Server._WG.Planets.Bounds;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.Planets;
using Content.Shared.Mobs.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._WG.ColdStorage;

/// <summary>
/// A real world is unloaded and loaded back: its layers, hulls and mobs stay, everything else goes and returns
/// where it was, and nothing is left asleep.
/// </summary>
[TestFixture]
[TestOf(typeof(WGPlanetStoreSystem))]
public sealed class PlanetStoreTest
{
    [TestCase("WGSurfaceAerumna")]
    [TestCase("WGSurfaceCarcinoma", Explicit = true)]
    [TestCase("WGSurfaceFervidus", Explicit = true)]
    [TestCase("WGSurfaceMerak", Explicit = true)]
    [TestCase("WGSurfaceThrascias", Explicit = true)]
    public async Task AWorldGoesAndComesBackAsItWas(string surface)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = false, Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var proto = server.ResolveDependency<IPrototypeManager>();
        var networks = server.System<WGPlanetNetworkSystem>();
        var store = server.System<WGPlanetStoreSystem>();
        EntityUid network = default;

        await server.WaitPost(() =>
        {
            var cfg = server.CfgMan;
            cfg.SetCVar(PlanetCVars.PlanetNetworks, true);
            cfg.SetCVar(PlanetCVars.Bounds, true);
            cfg.SetCVar(PlanetCVars.Radius, 0);
            cfg.SetCVar(PlanetCVars.Preload, true);
            cfg.SetCVar(PlanetCVars.FixedCities, true);
            cfg.SetCVar(PlanetCVars.PreloadBudget, 2000f);
            cfg.SetCVar(PlanetCVars.GenerationBudget, 2000f);
            cfg.SetCVar(PlanetCVars.TerrainLoadBudget, 0f);
            cfg.SetCVar(CavernCVars.Caverns, true);
            cfg.SetCVar(PlanetCVars.SiteStash, true);
            cfg.SetCVar(WGPlanetStoreCVars.Idle, 100000f);
            cfg.SetCVar(WGPlanetStoreCVars.BudgetMs, 50f);
            cfg.SetCVar(WGPlanetStoreCVars.Enabled, true);

            var built = networks.BuildNetwork(proto.Index<WGPlanetSurfacePrototype>(surface), new Vector2(4000f, 0f), surface, null);
            Assert.That(built, Is.Not.Null);
            network = built!.Value;
        });

        var net = entMan.GetComponent<WGPlanetNetworkComponent>(network);
        for (var tick = 0; tick < 40000 && !entMan.HasComponent<WGPlanetPreloadedComponent>(net.GroundMap); tick++)
        {
            await server.WaitRunTicks(5);
        }

        Assert.That(entMan.HasComponent<WGPlanetPreloadedComponent>(net.GroundMap), Is.True, "The world never formed.");
        await server.WaitRunTicks(120);

        // The site stash pauses the regions it stashed at preload a slice a tick; counted before it is done, more
        // would be asleep after the round trip whatever the store does.
        var stash = server.System<Content.Server._WG.Dormancy.WGSiteStashSystem>();
        for (var tick = 0; tick < 4000 && stash.Regions.Any(r => r.State == Content.Server._WG.Dormancy.WGStashState.Stashing); tick++)
        {
            await server.WaitRunTicks(5);
        }

        Assert.That(stash.Regions.Any(r => r.State == Content.Server._WG.Dormancy.WGStashState.Stashing), Is.False, "The site stash never settled.");

        var layers = new HashSet<EntityUid>(net.Layers);
        layers.UnionWith(net.LowerLayers);
        layers.Add(net.GroundMap);
        layers.Add(net.OrbitMap);

        Dictionary<string, int> before = new();
        List<EntityUid> mobs = new(), hulls = new(), awake = new();
        EntityUid newcomer = default;
        var asleep = 0;
        var total = 0;
        await server.WaitPost(() =>
        {
            before = Census(entMan, layers, out total);
            var all = entMan.AllEntityQueryEnumerator<TransformComponent>();
            while (all.MoveNext(out var uid, out var xform))
            {
                if (xform.MapUid is not { } map || !layers.Contains(map))
                    continue;

                // A few mobs save like furniture (a tumbleweed, a turret) and go into the file with it.
                if (entMan.HasComponent<MobStateComponent>(uid)
                    && entMan.GetComponent<MetaDataComponent>(uid).EntityPrototype is { MapSavable: false })
                    mobs.Add(uid);
                else if (uid != map && entMan.HasComponent<MapGridComponent>(uid))
                    hulls.Add(uid);
            }

            Assert.That(mobs, Is.Not.Empty, "Precondition: the world has mobs.");
            Assert.That(hulls, Is.Not.Empty, "Precondition: the world has hulls standing on it.");
            awake.AddRange(mobs.Where(m => !entMan.GetComponent<MetaDataComponent>(m).EntityPaused));
            asleep = Asleep(entMan, layers, stash);
            Assert.That(store.Occupied(network, net, out var who), Is.False, $"Precondition: the world is empty, but {who}.");

            // A file that does not read back deletes nothing. The failed save logs an error, which is the point.
            store.FailNextVerify = true;
            Assert.That(store.TryUnload(network, out var why), Is.True, why);
        });

        var failureLevel = pair.ServerLogHandler.FailureLevel;
        pair.ServerLogHandler.FailureLevel = LogLevel.Fatal;
        try
        {
            for (var tick = 0; tick < 20000 && store.Planets[network].State == WGPlanetStoreState.Saving; tick++)
            {
                await server.WaitRunTicks(5);
            }
        }
        finally
        {
            pair.ServerLogHandler.FailureLevel = failureLevel;
        }

        await server.WaitRunTicks(30);
        await server.WaitAssertion(() =>
        {
            var failed = store.Planets[network];
            Assert.That(failed.State, Is.EqualTo(WGPlanetStoreState.Loaded), "A save whose file did not read back went on.");
            Assert.That(failed.LastError, Does.Contain("read back"));
            Census(entMan, layers, out var still);
            Assert.That(still, Is.EqualTo(total).Within(50), "A save whose file did not read back deleted something.");
            Assert.That(Asleep(entMan, layers, stash), Is.LessThanOrEqualTo(asleep), "A save that failed left things asleep.");

            // Given up on for the round; let it try again for the real round trip.
            failed.Never = false;
            failed.LastError = null;
            Assert.That(store.TryUnload(network, out var why), Is.True, why);
        });

        // What stands on the world is sorted a slice a tick before anything is written.
        for (var tick = 0; tick < 2000 && !store.Planets[network].Sorted && store.Planets[network].State == WGPlanetStoreState.Saving; tick++)
        {
            await server.WaitRunTicks(1);
        }

        await server.WaitPost(() =>
        {
            Assert.That(store.Planets[network].Sorted, Is.True, store.Planets[network].LastError);

            // Something turns up inside a stored thing once the save has started: the file will not hold it.
            var stored = store.Planets[network];
            var into = stored.Tops.First(t => entMan.GetComponent<TransformComponent>(t).Anchored);
            newcomer = entMan.SpawnEntity("Crowbar", new EntityCoordinates(into, Vector2.Zero));
        });

        var tools = entMan.Count<Content.Shared.Tools.Components.ToolComponent>();
        var away = await pair.CreateTestMap();
        EntityUid grabbed = default, holder = default;
        var grabbedProto = string.Empty;
        var grabbedCount = 0;
        try
        {
            // Something stored is carried off the world part-way through the delete, as a player picking it up
            // would: it stays where it was taken, awake, and its copy in the file does not come back with the load.
            for (var tick = 0; tick < 20000 && store.Planets[network].State == WGPlanetStoreState.Saving; tick++)
            {
                await server.WaitRunTicks(1);
            }

            await server.WaitPost(() =>
            {
                var deleting = store.Planets[network];
                Assert.That(deleting.State, Is.EqualTo(WGPlanetStoreState.Deleting), deleting.LastError);
                grabbed = deleting.Tops.Skip(deleting.Next + 1).First(t => !entMan.Deleted(t)
                    && entMan.HasComponent<Content.Shared.Item.ItemComponent>(t)
                    && !entMan.GetComponent<TransformComponent>(t).Anchored);
                grabbedProto = entMan.GetComponent<MetaDataComponent>(grabbed).EntityPrototype!.ID;
                grabbedCount = CountOf(entMan, grabbedProto);

                var was = Census(entMan, layers, out _);
                holder = entMan.SpawnEntity(null, new MapCoordinates(Vector2.Zero, away.MapId));
                entMan.System<SharedTransformSystem>().SetCoordinates(grabbed, new EntityCoordinates(holder, Vector2.Zero));
                var now = Census(entMan, layers, out _);
                foreach (var (key, count) in was)
                {
                    var gone = count - now.GetValueOrDefault(key);
                    if (gone != 0)
                        before[key] = before.GetValueOrDefault(key) - gone;
                }
            });

            for (var tick = 0; tick < 20000 && store.Planets[network].State != WGPlanetStoreState.Unloaded; tick++)
            {
                await server.WaitRunTicks(5);
            }

            await server.WaitAssertion(() => Assert.Multiple(() =>
            {
                Assert.That(entMan.EntityExists(grabbed), Is.True, "What was carried off during the delete was deleted.");
                Assert.That(entMan.GetComponent<TransformComponent>(grabbed).ParentUid, Is.EqualTo(holder), "What was carried off was moved.");
                Assert.That(entMan.GetComponent<MetaDataComponent>(grabbed).EntityPaused, Is.False, "What was carried off is still asleep.");
                Assert.That(store.Planets[network].EscapedIds, Is.Not.Empty, "The carried-off entity was not let go.");
            }));

            var planet = store.Planets[network];
            await server.WaitAssertion(() => Assert.Multiple(() =>
            {
                Assert.That(planet.State, Is.EqualTo(WGPlanetStoreState.Unloaded), planet.LastError);
                Assert.That(planet.StoredEntities, Is.GreaterThan(total / 2), "Less than half the world was unloaded.");
                Census(entMan, layers, out var left);
                Assert.That(left, Is.EqualTo(total - planet.StoredEntities).Within(50), "What is left is not what stayed.");
                Assert.That(layers.All(entMan.EntityExists), Is.True, "A layer was deleted.");
                Assert.That(hulls.All(entMan.EntityExists), Is.True, "A hull standing on the world was deleted.");
                Assert.That(mobs.All(entMan.EntityExists), Is.True, "A mob was deleted.");
                Assert.That(mobs.All(m => entMan.GetComponent<MetaDataComponent>(m).EntityPaused), Is.True, "A mob is awake on an empty world.");
                Assert.That(entMan.EntityExists(newcomer), Is.True, "What entered a stored thing after the save began was deleted with it.");
                TestContext.Out.WriteLine($"Unloaded: {total} -> {left} entities; stored {planet.StoredEntities}, kept {planet.KeptEntities}; save {planet.SaveMs:0} ms over {planet.SaveTicks} ticks, delete {planet.DeleteMs:0} ms over {planet.DeleteTicks} ticks, slowest save tick {planet.SaveWorstMs:0.#} ms, slowest delete tick {planet.DeleteWorstMs:0.#} ms, {planet.Bytes} bytes.");
                Assert.That(planet.SaveTicks, Is.GreaterThan(1), "The save ran in one tick, not in slices.");
            }));

            await server.WaitRunTicks(60);
            await server.WaitPost(() => store.Load(network));
            for (var tick = 0; tick < 20000 && planet.State != WGPlanetStoreState.Loaded; tick++)
            {
                await server.WaitRunTicks(5);
            }

            await server.WaitRunTicks(60);
            await server.WaitAssertion(() => Assert.Multiple(() =>
            {
                Assert.That(planet.State, Is.EqualTo(WGPlanetStoreState.Loaded), planet.LastError);
                Assert.That(store.StoredEntities, Is.Zero);
                Assert.That(awake.All(m => !entMan.GetComponent<MetaDataComponent>(m).EntityPaused), Is.True, "A mob that was awake before is still asleep.");
                Assert.That(entMan.EntityExists(newcomer), Is.True, "The newcomer did not outlast the load.");
                Assert.That(Asleep(entMan, layers, stash), Is.LessThanOrEqualTo(asleep), "Something that was awake came back asleep.");
                Assert.That(entMan.Count<Content.Shared.Tools.Components.ToolComponent>(), Is.EqualTo(tools), "Something came back twice or not at all.");
                Assert.That(CountOf(entMan, grabbedProto), Is.EqualTo(grabbedCount), $"The carried-off {grabbedProto} came back twice or was lost.");
                Assert.That(entMan.GetComponent<TransformComponent>(grabbed).ParentUid, Is.EqualTo(holder), "The load took back what was carried off.");
                entMan.DeleteEntity(newcomer);
                var after = Census(entMan, layers, out var back);
                var diff = before.Keys.Union(after.Keys)
                    .Where(k => before.GetValueOrDefault(k) != after.GetValueOrDefault(k))
                    .Select(k => $"{k} {before.GetValueOrDefault(k)}->{after.GetValueOrDefault(k)}")
                    .Take(40).ToList();
                Assert.That(diff, Is.Empty, "Things came back elsewhere, in other numbers or not at all.");
                Assert.That(mobs.All(entMan.EntityExists), Is.True);
                Assert.That(hulls.All(entMan.EntityExists), Is.True);
                Assert.That(entMan.Count<WGKeptPipeGasComponent>() + entMan.Count<WGKeptWiresComponent>(), Is.Zero, "Kept state was not given back.");
                TestContext.Out.WriteLine($"Loaded: {back} entities; load {planet.LoadMs:0} ms over {planet.LoadTicks} ticks, slowest {planet.WorstMs:0.#} ms.");
            }));

            // An unload the next look would stop is refused with its reason instead of starting.
            await server.WaitAssertion(() =>
            {
                server.CfgMan.SetCVar(WGPlanetStoreCVars.Enabled, false);
                Assert.That(store.TryUnload(network, out var why), Is.False);
                Assert.That(why, Is.EqualTo("wg-planetstore-why-disabled"));
                Assert.That(planet.State, Is.EqualTo(WGPlanetStoreState.Loaded));
            });
        }
        finally
        {
            await server.WaitPost(() => server.CfgMan.SetCVar(WGPlanetStoreCVars.Enabled, false));
        }

        await pair.CleanReturnAsync();
    }

    private static int CountOf(IEntityManager entMan, string prototype)
    {
        var count = 0;
        var all = entMan.AllEntityQueryEnumerator<MetaDataComponent>();
        while (all.MoveNext(out _, out var meta))
        {
            if (meta.EntityPrototype?.ID == prototype)
                count++;
        }

        return count;
    }

    /// <summary>
    /// Counts what is asleep on a world, leaving out what a site stash region holds: the stash stashes and sweeps on its
    /// own clock, so its share moves whatever the store does.
    /// </summary>
    private static int Asleep(IEntityManager entMan, HashSet<EntityUid> layers, Content.Server._WG.Dormancy.WGSiteStashSystem stash)
    {
        var held = new HashSet<EntityUid>();
        foreach (var region in stash.Regions)
        {
            held.UnionWith(region.Paused);
        }

        var count = 0;
        var all = entMan.AllEntityQueryEnumerator<TransformComponent, MetaDataComponent>();
        while (all.MoveNext(out var uid, out var xform, out var meta))
        {
            if (meta.EntityPaused && xform.MapUid is { } map && layers.Contains(map) && !held.Contains(uid))
                count++;
        }

        return count;
    }

    /// <summary>
    /// Counts what would save on a world by prototype, what it stands on, where and whether it is anchored: the same
    /// before and after only if everything came back in place.
    /// </summary>
    private static Dictionary<string, int> Census(IEntityManager entMan, HashSet<EntityUid> layers, out int total)
    {
        var counts = new Dictionary<string, int>();
        total = 0;
        var all = entMan.AllEntityQueryEnumerator<TransformComponent, MetaDataComponent>();
        while (all.MoveNext(out var uid, out var xform, out var meta))
        {
            if (xform.MapUid is not { } map || !layers.Contains(map))
                continue;

            total++;
            if (meta.EntityPrototype is not { MapSavable: true } prototype || uid == map)
                continue;

            // A shield bubble is raised again by its emitter, not put back; xeno weeds spread on their own while the
            // world is awake, so their numbers move between the counts whatever the store does.
            if (prototype.ID == "ShipShield" || entMan.HasComponent<Content.Shared._WG.Xenonids.Weeds.XenoWeedsComponent>(uid))
                continue;

            // Only what stands straight on a layer or a hull has a place that must match; the rest is counted.
            var parent = xform.ParentUid;
            var placed = parent == map || entMan.HasComponent<MapGridComponent>(parent);
            // An anchored thing must be on its tile; a loose one may have settled a hair, so only what it is on counts.
            var where = !placed
                ? "inside"
                : xform.Anchored
                    ? $"{parent}@{MathF.Floor(xform.LocalPosition.X)},{MathF.Floor(xform.LocalPosition.Y)} anchored"
                    : $"{parent} loose";
            var key = $"{prototype.ID} {where}";
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        return counts;
    }
}
