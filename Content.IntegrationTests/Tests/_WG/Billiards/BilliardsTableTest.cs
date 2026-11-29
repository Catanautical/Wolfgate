#nullable enable annotations

using System.Collections.Generic;
using System.Numerics;
using Content.Shared._WG.Billiards;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._WG.Billiards;

/// <summary>Billiards tables in the world: pieces share one game, play takes a cue, and turns pass between seated players.</summary>
public sealed class BilliardsTableTest
{
    [Test]
    public async Task PiecesShareOneGameAndShotsNeedACue()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var ui = em.System<SharedUserInterfaceSystem>();
        var xforms = em.System<SharedTransformSystem>();

        EntityUid root = default;
        EntityUid alice = default;
        EntityUid bob = default;

        void Send(EntityUid actor, BoundUserInterfaceMessage message)
        {
            message.Actor = actor;
            ui.RaiseUiMessage(root, WGBilliardsUiKey.Key, message);
        }

        await server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            var billiards = em.System<SharedBilliardsTableSystem>();
            var pieces = new List<EntityUid>();
            for (var x = 0; x < 3; x++)
            {
                for (var y = 0; y < 2; y++)
                {
                    maps.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                    var piece = em.SpawnEntity("CoyoteTableSnooker", new EntityCoordinates(map.Grid.Owner, x + 0.5f, y + 0.5f));
                    Assert.That(em.GetComponent<TransformComponent>(piece).Anchored, Is.True);
                    pieces.Add(piece);
                }
            }

            root = pieces[0];
            var farPiece = pieces[5];

            // Beside the far end of the table: three tiles from the root piece, one from the nearest.
            alice = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid.Owner, 3.5f, 0.5f));
            bob = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid.Owner, 3.5f, 1.5f));

            foreach (var piece in pieces)
            {
                Assert.That(billiards.GetRoot((piece, em.GetComponent<WGBilliardsTableComponent>(piece))),
                    Is.EqualTo(root), "Every piece should lead to the bottom left one.");
            }

            em.EventBus.RaiseLocalEvent(farPiece, new ActivateInWorldEvent(alice, farPiece, true));
            em.EventBus.RaiseLocalEvent(farPiece, new ActivateInWorldEvent(bob, farPiece, true));
            Assert.That(ui.IsUiOpen(root, WGBilliardsUiKey.Key, alice), Is.True);
            Assert.That(ui.IsUiOpen(root, WGBilliardsUiKey.Key, bob), Is.True);
        });

        await pair.RunTicksSync(30);

        await server.WaitAssertion(() =>
        {
            var table = em.GetComponent<WGBilliardsTableComponent>(root);
            Assert.That(ui.IsUiOpen(root, WGBilliardsUiKey.Key, alice), Is.True, "The window should stay open at the far end of the table.");
            Assert.That(table.Balls, Has.Count.EqualTo(BilliardsSimulation.BallCount), "The table starts racked.");

            Send(alice, new BilliardsNewGameMessage(BilliardsMode.Casual));
            Assert.That(table.Mode, Is.EqualTo(BilliardsMode.Unselected), "Alice picked a game without a cue.");

            var hands = em.System<SharedHandsSystem>();
            foreach (var player in new[] { alice, bob })
            {
                var cue = em.SpawnEntity("WGBilliardsCue", em.GetComponent<TransformComponent>(player).Coordinates);
                Assert.That(hands.TryPickupAnyHand(player, cue), Is.True);
            }

            Send(alice, new BilliardsNewGameMessage(BilliardsMode.Casual));
            Assert.That(table.Mode, Is.EqualTo(BilliardsMode.Casual));

            Send(alice, new BilliardsShootMessage(Vector2.UnitX, 1f));
            Assert.That(table.Shots, Is.EqualTo(0), "Alice shot without a seat.");

            Send(alice, new BilliardsJoinMessage());
            Send(bob, new BilliardsJoinMessage());
            Assert.That(table.Players, Has.Count.EqualTo(2));
            Assert.That(table.Turn, Is.EqualTo(0));

            Send(bob, new BilliardsShootMessage(Vector2.UnitX, 1f));
            Assert.That(table.Shots, Is.EqualTo(0), "Bob shot out of turn.");

            Send(alice, new BilliardsShootMessage(Vector2.UnitX, 1f));
            Assert.That(table.Shots, Is.EqualTo(1));
            Assert.That(table.ShotEnd, Is.Not.Null);

            Send(alice, new BilliardsShootMessage(Vector2.UnitX, 1f));
            Assert.That(table.Shots, Is.EqualTo(1), "The balls were still rolling.");
        });

        // The longest a shot can roll, plus margin.
        await pair.RunSeconds(BilliardsSimulation.MaxSeconds + 1f);

        await server.WaitAssertion(() =>
        {
            var table = em.GetComponent<WGBilliardsTableComponent>(root);
            Assert.That(table.ShotEnd, Is.Null, "The shot should have come to rest.");
            Assert.That(table.Balls[BilliardsSimulation.CueBall].Position, Is.Not.EqualTo(BilliardsSimulation.HeadSpot));

            xforms.SetCoordinates(alice, new EntityCoordinates(map.Grid.Owner, 7.5f, 0.5f));
        });

        await pair.RunTicksSync(30);

        await server.WaitAssertion(() =>
        {
            Assert.That(ui.IsUiOpen(root, WGBilliardsUiKey.Key, alice), Is.False, "Alice walked away from the table.");
            Assert.That(ui.IsUiOpen(root, WGBilliardsUiKey.Key, bob), Is.True);
        });

        await pair.CleanReturnAsync();
    }
}
