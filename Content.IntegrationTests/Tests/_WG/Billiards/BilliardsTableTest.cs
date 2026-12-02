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
        EntityUid farPiece = default;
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
            farPiece = pieces[5];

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

            Send(bob, new BilliardsShootMessage(Vector2.UnitX, 1f));
            Assert.That(table.Shots, Is.EqualTo(0), "Bob shot before any game was picked.");

            Send(alice, new BilliardsNewGameMessage(BilliardsMode.Casual));
            Assert.That(table.Mode, Is.EqualTo(BilliardsMode.Casual));
            Assert.That(table.Players, Has.Count.EqualTo(1), "Starting the game seats Alice.");

            Send(bob, new BilliardsJoinMessage());
            Assert.That(table.Players, Has.Count.EqualTo(2));
            Assert.That(table.Turn, Is.EqualTo(0));

            Send(bob, new BilliardsNewGameMessage(BilliardsMode.Killer));
            Assert.That(table.Mode, Is.EqualTo(BilliardsMode.Casual), "Bob restarted a game in progress.");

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

            // Within the window's own range of the root piece, but over two tiles from every piece.
            xforms.SetCoordinates(alice, new EntityCoordinates(map.Grid.Owner, 1.5f, 4.5f));
        });

        await pair.RunTicksSync(30);

        await server.WaitAssertion(() =>
        {
            Assert.That(ui.IsUiOpen(root, WGBilliardsUiKey.Key, alice), Is.False, "Alice walked away from the table.");
            Assert.That(ui.IsUiOpen(root, WGBilliardsUiKey.Key, bob), Is.True);

            // A message sent to a piece that doesn't hold the game is ignored.
            var table = em.GetComponent<WGBilliardsTableComponent>(root);
            var shots = table.Shots;
            var other = farPiece;
            var shoot = new BilliardsShootMessage(Vector2.UnitX, 1f) { Actor = bob };
            ui.RaiseUiMessage(other, WGBilliardsUiKey.Key, shoot);
            Assert.That(table.Shots, Is.EqualTo(shots));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OversizedClusterDoesNotOpenFromAnyPiece()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            var ui = em.System<SharedUserInterfaceSystem>();
            var pieces = new List<EntityUid>();
            for (var x = 0; x < 7; x++)
            {
                for (var y = 0; y < 2; y++)
                {
                    maps.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                    pieces.Add(em.SpawnEntity("CoyoteTableSnooker", new EntityCoordinates(map.Grid.Owner, x + 0.5f, y + 0.5f)));
                }
            }

            var player = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid.Owner, 3.5f, 2.5f));
            foreach (var piece in pieces)
            {
                em.EventBus.RaiseLocalEvent(piece, new ActivateInWorldEvent(player, piece, true));
                Assert.That(ui.IsUiOpen(piece, WGBilliardsUiKey.Key, player), Is.False,
                    "Fourteen joined pieces are over the twelve-piece limit.");
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task JoiningTwoOpenTablesPastTheLimitClosesBoth()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var ui = em.System<SharedUserInterfaceSystem>();

        EntityUid left = default;
        EntityUid right = default;
        EntityUid alice = default;
        EntityUid bob = default;

        await server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            for (var x = 0; x < 7; x++)
            {
                for (var y = 0; y < 2; y++)
                {
                    maps.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                    // Two six-piece tables, with the middle column left open.
                    if (x != 3)
                        em.SpawnEntity("CoyoteTableSnooker", new EntityCoordinates(map.Grid.Owner, x + 0.5f, y + 0.5f));
                }
            }

            var lookup = em.System<EntityLookupSystem>();
            var billiards = em.System<SharedBilliardsTableSystem>();
            EntityUid PieceAt(int x)
            {
                foreach (var uid in lookup.GetEntitiesIntersecting(map.MapId, new Box2(x + 0.4f, 0.4f, x + 0.6f, 0.6f)))
                {
                    if (em.TryGetComponent(uid, out WGBilliardsTableComponent? table))
                        return billiards.GetRoot((uid, table));
                }

                return default;
            }

            left = PieceAt(0);
            right = PieceAt(4);
            Assert.That(left, Is.Not.EqualTo(right));

            alice = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid.Owner, 1.5f, 2.5f));
            bob = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid.Owner, 5.5f, 2.5f));
            var cue = em.SpawnEntity("WGBilliardsCue", em.GetComponent<TransformComponent>(alice).Coordinates);
            Assert.That(em.System<SharedHandsSystem>().TryPickupAnyHand(alice, cue), Is.True);
            em.EventBus.RaiseLocalEvent(left, new ActivateInWorldEvent(alice, left, true));
            em.EventBus.RaiseLocalEvent(right, new ActivateInWorldEvent(bob, right, true));
            Assert.That(ui.IsUiOpen(left, WGBilliardsUiKey.Key, alice), Is.True);
            Assert.That(ui.IsUiOpen(right, WGBilliardsUiKey.Key, bob), Is.True);

            // Filling the gap joins them into one fourteen-piece cluster.
            for (var y = 0; y < 2; y++)
            {
                em.SpawnEntity("CoyoteTableSnooker", new EntityCoordinates(map.Grid.Owner, 3.5f, y + 0.5f));
            }
        });

        await pair.RunTicksSync(30);

        await server.WaitAssertion(() =>
        {
            Assert.That(ui.IsUiOpen(left, WGBilliardsUiKey.Key, alice), Is.False, "The left table's window stayed open.");
            Assert.That(ui.IsUiOpen(right, WGBilliardsUiKey.Key, bob), Is.False, "The right table's window stayed open.");

            var table = em.GetComponent<WGBilliardsTableComponent>(left);
            ui.RaiseUiMessage(left, WGBilliardsUiKey.Key, new BilliardsNewGameMessage(BilliardsMode.Freeplay) { Actor = alice });
            Assert.That(table.Mode, Is.EqualTo(BilliardsMode.Unselected), "An oversized cluster took a message.");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task EliminatedKillerPlayerCannotTakeTheTurnOnRejoining()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            var ui = em.System<SharedUserInterfaceSystem>();
            var hands = em.System<SharedHandsSystem>();
            for (var x = -1; x <= 1; x++)
            {
                for (var y = 0; y <= 1; y++)
                {
                    maps.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                }
            }

            var table = em.SpawnEntity("WGBilliardsTable", new EntityCoordinates(map.Grid.Owner, 0.5f, 0.5f));
            var comp = em.GetComponent<WGBilliardsTableComponent>(table);
            var players = new EntityUid[3];
            for (var i = 0; i < players.Length; i++)
            {
                players[i] = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid.Owner, i - 0.5f, 1.5f));
                var cue = em.SpawnEntity("WGBilliardsCue", em.GetComponent<TransformComponent>(players[i]).Coordinates);
                Assert.That(hands.TryPickupAnyHand(players[i], cue), Is.True);
                em.EventBus.RaiseLocalEvent(table, new ActivateInWorldEvent(players[i], table, true));
            }

            var (a, b, c) = (players[0], players[1], players[2]);
            void Send(EntityUid actor, BoundUserInterfaceMessage message)
            {
                message.Actor = actor;
                ui.RaiseUiMessage(table, WGBilliardsUiKey.Key, message);
            }

            Send(a, new BilliardsNewGameMessage(BilliardsMode.Killer));
            Send(b, new BilliardsJoinMessage());
            Send(c, new BilliardsJoinMessage());
            Assert.That(comp.Players, Has.Count.EqualTo(3));

            // A is out of lives; then everyone walks away from the unfinished rack.
            comp.Players[0] = comp.Players[0] with { Score = 0 };
            Send(a, new BilliardsLeaveMessage());
            Send(b, new BilliardsLeaveMessage());
            Send(c, new BilliardsLeaveMessage());
            Assert.That(comp.Players, Is.Empty);
            Assert.That(comp.Finished, Is.False);

            Send(a, new BilliardsJoinMessage());
            Send(a, new BilliardsShootMessage(Vector2.UnitX, 1f));
            Assert.That(comp.ShotEnd, Is.Null, "A has no lives left and shot anyway.");

            Send(b, new BilliardsJoinMessage());
            Assert.That(comp.Players[comp.Turn].Entity, Is.EqualTo(em.GetNetEntity(b)), "The turn should pass to B, who is alive.");
            Send(b, new BilliardsShootMessage(Vector2.UnitX, 1f));
            Assert.That(comp.ShotEnd, Is.Not.Null, "B should be able to shoot.");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task GridJoltRollsTheBallsWithoutTakingATurn()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;

        var ui = em.System<SharedUserInterfaceSystem>();

        EntityUid table = default;
        EntityUid alice = default;
        List<BilliardsBall> before = default!;

        await server.WaitAssertion(() =>
        {
            var maps = em.System<SharedMapSystem>();
            for (var x = -1; x <= 1; x++)
            {
                for (var y = 0; y <= 1; y++)
                {
                    maps.SetTile(map.Grid.Owner, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                }
            }

            table = em.SpawnEntity("WGBilliardsTable", new EntityCoordinates(map.Grid.Owner, 0.5f, 0.5f));
            alice = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid.Owner, 0.5f, 1.5f));
            var cue = em.SpawnEntity("WGBilliardsCue", em.GetComponent<TransformComponent>(alice).Coordinates);
            Assert.That(em.System<SharedHandsSystem>().TryPickupAnyHand(alice, cue), Is.True);

            // A real game: Alice starts it, so she is seated and the rack waits for her break.
            em.EventBus.RaiseLocalEvent(table, new ActivateInWorldEvent(alice, table, true));
            ui.RaiseUiMessage(table, WGBilliardsUiKey.Key, new BilliardsNewGameMessage(BilliardsMode.Casual) { Actor = alice });
            var comp = em.GetComponent<WGBilliardsTableComponent>(table);
            Assert.That(comp.Mode, Is.EqualTo(BilliardsMode.Casual));
            Assert.That(comp.AwaitingBreak, Is.True);
            before = new List<BilliardsBall>(comp.Balls);

            var tooSoft = new Content.Server._WG.Billiards.WGGridJoltEvent(map.Grid.Owner, new Vector2(0.05f, 0f));
            em.EventBus.RaiseEvent(EventSource.Local, ref tooSoft);
            Assert.That(comp.ShotEnd, Is.Null, "A gentle bump leaves the balls be.");

            var jolt = new Content.Server._WG.Billiards.WGGridJoltEvent(map.Grid.Owner, new Vector2(0f, 4f));
            em.EventBus.RaiseEvent(EventSource.Local, ref jolt);
            Assert.That(comp.ShotEnd, Is.Not.Null, "The balls should be rolling.");
            Assert.That(comp.Jolt, Is.Not.EqualTo(Vector2.Zero));
            Assert.That(comp.Turn, Is.EqualTo(0));
        });

        await pair.RunSeconds(BilliardsSimulation.MaxSeconds + 1f);

        await server.WaitAssertion(() =>
        {
            var comp = em.GetComponent<WGBilliardsTableComponent>(table);
            Assert.That(comp.ShotEnd, Is.Null, "The jolt should have settled.");
            Assert.That(comp.Jolt, Is.EqualTo(Vector2.Zero));
            Assert.That(comp.AwaitingBreak, Is.True, "A jolt used up Alice's break.");

            var moved = 0;
            for (var ball = 0; ball < BilliardsSimulation.BallCount; ball++)
            {
                if (comp.Balls[ball] != before[ball])
                    moved++;
            }

            Assert.That(moved, Is.GreaterThan(1), "The jolt should move the balls.");

            if (comp.BallInHand)
            {
                var spot = BilliardsSimulation.FreeSpot(comp.Balls, BilliardsSimulation.HeadSpot);
                ui.RaiseUiMessage(table, WGBilliardsUiKey.Key, new BilliardsPlaceCueMessage(spot) { Actor = alice });
            }

            ui.RaiseUiMessage(table, WGBilliardsUiKey.Key, new BilliardsShootMessage(Vector2.UnitX, 1f) { Actor = alice });
            Assert.That(comp.ShotEnd, Is.Not.Null, "Alice's break should be rolling.");
        });

        await pair.RunSeconds(BilliardsSimulation.MaxSeconds + 1f);

        await server.WaitAssertion(() =>
        {
            var comp = em.GetComponent<WGBilliardsTableComponent>(table);
            Assert.That(comp.ShotEnd, Is.Null);
            Assert.That(comp.AwaitingBreak, Is.False, "Alice's shot after the jolt should count as the break.");
        });

        await pair.CleanReturnAsync();
    }
}
