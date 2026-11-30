#nullable enable
using Content.Server.Cargo.Systems;
using Content.Server.RequiresGrid;
using Content.Shared.Construction.Components;
using Content.Shared.Movement.Pulling.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._WG.Weapons;

/// <summary>
/// Flatpacked ship guns unwrench again, while the raiders' ion disruptor built on the Rubicon stays bolted and grid-bound.
/// </summary>
[TestFixture]
public sealed class WGShipGunAnchoringTest
{
    private static readonly EntProtoId Disruptor = "WGIonDisruptor";

    private static readonly EntProtoId[] FlatpackGuns =
    {
        "WeaponTurretM220",
        "WeaponTurretCharonReload",
    };

    [Test]
    public async Task FlatpackGunsAnchorAndUnanchor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var protoMan = server.ProtoMan;
        var factory = server.ResolveDependency<IComponentFactory>();

        await server.WaitAssertion(() =>
        {
            foreach (var id in FlatpackGuns)
            {
                var proto = protoMan.Index(id);
                Assert.That(proto.TryGetComponent<AnchorableComponent>(out var anchorable, factory), $"{id} has no Anchorable.");
                Assert.That(anchorable!.Flags.HasFlag(AnchorableFlags.Anchorable), $"{id} can't be wrenched down.");
                Assert.That(anchorable.Flags.HasFlag(AnchorableFlags.Unanchorable), $"{id} can't be unwrenched.");
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RaiderDisruptorStaysBolted()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var factory = server.ResolveDependency<IComponentFactory>();

        await server.WaitAssertion(() =>
        {
            var proto = server.ProtoMan.Index(Disruptor);
            if (proto.TryGetComponent<AnchorableComponent>(out var anchorable, factory))
            {
                Assert.That(anchorable.Flags.HasFlag(AnchorableFlags.Unanchorable), Is.False,
                    $"{Disruptor} can be unwrenched off the raider ship.");
            }

            Assert.That(proto.HasComponent<PullableComponent>(factory), Is.False, $"{Disruptor} can be pulled away.");
            Assert.That(proto.HasComponent<RequiresGridComponent>(factory), $"{Disruptor} survives off a grid.");
            Assert.That(proto.HasComponent<PirateBountyItemComponent>(factory), Is.False,
                $"{Disruptor} counts for a pirate ship-weapon bounty.");
        });

        await pair.CleanReturnAsync();
    }
}
