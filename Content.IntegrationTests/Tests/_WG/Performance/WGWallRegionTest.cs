#nullable enable
using System.Collections.Generic;
using System.Numerics;
using Content.Server._CE.ZLevels.Core;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._WG.Performance;

/// <summary>The z-level wall region cache sees a wall built inside an already scanned region at once.</summary>
[TestFixture]
public sealed class WGWallRegionTest
{
    [Test]
    public async Task WallAnchoredAfterTheScanMakesAContact()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        await EnableFeature(pair);
        var layers = await BuildStandalone(pair);
        var ground = layers[0];
        await LayTiles(pair, ground, new Vector2i(-8, -8), new Vector2i(16, 16));
        var hull = await BuildDebris(pair, entMan.GetComponent<MapComponent>(ground).MapId, size: 5);

        await server.WaitAssertion(() =>
        {
            var zLevels = server.System<CEZLevelsSystem>();
            var contacts = new List<CESharedZLevelsSystem.CEWallContact>();

            zLevels.GetWallContacts(hull, contacts);
            Assert.That(contacts, Is.Empty, "Precondition: no wall under the hull yet.");

            // Same tick as the scan, so only the anchor hook, not the refresh timer, can pick it up.
            var wall = entMan.SpawnEntity("WallSolid", new EntityCoordinates(ground, new Vector2(2.5f, 2.5f)));
            Assert.That(entMan.GetComponent<TransformComponent>(wall).Anchored, Is.True);

            zLevels.GetWallContacts(hull, contacts);
            Assert.That(contacts, Is.Not.Empty, "A wall built inside the cached region made no contact.");
        });

        await Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }
}
