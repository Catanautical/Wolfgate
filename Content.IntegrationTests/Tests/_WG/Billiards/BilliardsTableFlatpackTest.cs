using Content.Shared.Interaction;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._WG.Billiards;

/// <summary>The billiards table flatpack unpacks into a table and two cues.</summary>
[TestFixture]
public sealed class BilliardsTableFlatpackTest
{
    [Test]
    public async Task FlatpackUnpacksIntoTableAndCues()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        EntityUid flatpack = default;

        await server.WaitAssertion(() =>
        {
            // The table is three tiles wide, so give it floor on each side of the test tile.
            var maps = em.System<SharedMapSystem>();
            for (var x = -1; x <= 1; x++)
            {
                maps.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, 0), map.Tile.Tile);
            }

            var coords = new EntityCoordinates(map.Grid.Owner, 0.5f, 0.5f);
            var user = em.SpawnEntity(null, coords);
            var tool = em.SpawnEntity("Multitool", coords);
            flatpack = em.SpawnEntity("WGBilliardsTableFlatpack", coords);
            var ev = new InteractUsingEvent(user, tool, flatpack, coords);
            em.EventBus.RaiseLocalEvent(flatpack, ev);
            Assert.That(ev.Handled, Is.True);
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(em.Deleted(flatpack), Is.True, "The flatpack is used up.");
            Assert.That(Count(em, "WGBilliardsTable"), Is.EqualTo(1));
            Assert.That(Count(em, "WGBilliardsCue"), Is.EqualTo(2));
        });

        await pair.CleanReturnAsync();
    }

    private static int Count(IEntityManager em, string id)
    {
        var count = 0;
        var query = em.AllEntityQueryEnumerator<MetaDataComponent>();
        while (query.MoveNext(out var meta))
        {
            if (meta.EntityPrototype?.ID == id)
                count++;
        }

        return count;
    }
}
