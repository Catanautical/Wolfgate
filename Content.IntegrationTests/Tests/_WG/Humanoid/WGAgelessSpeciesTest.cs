using Content.Shared._WG.Genitals.Profile;
using Content.Shared._WG.Genitals.Systems;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.IdentityManagement.Components;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._WG.Humanoid;

/// <summary>An IPC has no age: its age is pinned to an adult value and no examine or identity text names an age.</summary>
[TestFixture]
public sealed class WGAgelessSpeciesTest
{
    private const string Ipc = "IPC";
    private const string Human = "Human";

    [Test]
    public async Task IpcIsAgelessTest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var proto = server.ResolveDependency<IPrototypeManager>();
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var humanoid = entMan.System<SharedHumanoidAppearanceSystem>();
            var ipc = proto.Index<SpeciesPrototype>(Ipc);

            Assert.Multiple(() =>
            {
                Assert.That(SharedHumanoidAppearanceSystem.IsAgeless(ipc), Is.True, "IPC must be ageless.");
                Assert.That(SharedHumanoidAppearanceSystem.IsAgeless(proto.Index<SpeciesPrototype>(Human)), Is.False);
                Assert.That(GenitalProfileValidator.IsAdultClamped(1, Ipc, proto), Is.True,
                    "Any saved IPC age must clamp to an adult one.");
                Assert.That(humanoid.GetAgeRepresentation(Ipc, ipc.MinAge), Is.Empty, "An IPC has no age word.");
                Assert.That(humanoid.GetAgeRepresentation(Human, 30), Is.Not.Empty);
                Assert.That(new IdentityRepresentation("x", Gender.Epicene, string.Empty).ToStringUnknown(),
                    Does.Not.StartWith(" "), "An empty age word must leave no leading space.");
            });

            var body = entMan.SpawnEntity("MobIPC", map.GridCoords);
            var appearance = entMan.GetComponent<HumanoidAppearanceComponent>(body);
            appearance.Age = ipc.MinAge;
            Assert.That(entMan.System<SharedGenitalsSystem>().IsAdult(body), Is.True, "A pinned IPC must be adult.");
        });

        await pair.CleanReturnAsync();
    }
}
