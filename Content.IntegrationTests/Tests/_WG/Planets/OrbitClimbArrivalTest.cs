using System.Linq;
using System.Numerics;
using Content.Server._CE.ZLevels.Core;
using Content.Server._WG.Planets;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._WG.Planets;

/// <summary>A hull climbing into orbit under a grid parked there arrives beside it instead of exploding into it.</summary>
[TestFixture]
public sealed class OrbitClimbArrivalTest
{
    [Test]
    public async Task ClimbUnderAParkedGridArrivesClear()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        await EnableFeature(pair);
        var layers = await BuildStandalone(pair);
        var orbitMap = em.GetComponent<MapComponent>(layers[^1]).MapId;
        var hull = await BuildHull(pair, orbitMap);
        await MapInitHull(pair, hull);

        await server.WaitAssertion(() =>
        {
            Assert.That(server.System<WGOrbitEntrySystem>().TryDropFromOrbit(hull, out var reason), Is.True, reason);
        });

        // Parked where the hull left, so a climb that keeps its x and y lands inside it.
        var parked = await BuildDebris(pair, orbitMap, size: 5, offset: new Vector2(5f, 5f));
        var maps = server.System<SharedMapSystem>();
        var hullTiles = 0;
        var parkedTiles = 0;

        await server.WaitAssertion(() =>
        {
            hullTiles = maps.GetAllTiles(hull, em.GetComponent<MapGridComponent>(hull)).Count();
            parkedTiles = maps.GetAllTiles(parked, em.GetComponent<MapGridComponent>(parked)).Count();

            var levels = server.System<CEZLevelsSystem>();
            levels.SetZPosition(hull, 0.9f);
            Assert.That(levels.TryExitTransit((hull, em.GetComponent<MapGridComponent>(hull))), Is.True,
                "The hull would not climb into orbit.");
        });

        await server.WaitRunTicks(30);

        await server.WaitAssertion(() =>
        {
            Assert.That(em.EntityExists(hull) && em.EntityExists(parked), Is.True, "A grid was destroyed on arrival.");
            Assert.That(em.GetComponent<TransformComponent>(hull).MapUid, Is.EqualTo(layers[^1]), "The hull did not reach orbit.");

            var transform = server.System<SharedTransformSystem>();
            var hullBox = transform.GetWorldMatrix(hull).TransformBox(em.GetComponent<MapGridComponent>(hull).LocalAABB);
            var parkedBox = transform.GetWorldMatrix(parked).TransformBox(em.GetComponent<MapGridComponent>(parked).LocalAABB);
            Assert.That(hullBox.Intersects(parkedBox), Is.False, "The hull arrived overlapping the parked grid.");

            Assert.That(maps.GetAllTiles(hull, em.GetComponent<MapGridComponent>(hull)).Count(), Is.EqualTo(hullTiles),
                "The arriving hull lost tiles.");
            Assert.That(maps.GetAllTiles(parked, em.GetComponent<MapGridComponent>(parked)).Count(), Is.EqualTo(parkedTiles),
                "The parked grid lost tiles.");
        });

        await Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }
}
