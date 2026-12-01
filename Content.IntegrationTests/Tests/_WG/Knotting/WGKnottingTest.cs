using Content.IntegrationTests.Tests._WG.Genitals;
using Content.Server._WG.Knotting;
using Content.Server._WG.Knotting.Components;
using Content.Server._WG.Wolfmed.Life;
using Content.Server.Carrying;
using Content.Shared._Onyx.Wounds;
using Content.Shared._WG.Genitals.Components;
using System.Linq;
using Content.Shared.Bed.Sleep;
using Content.Shared.Damage;
using Content.Shared.Mind;
using Content.Shared.Silicons.Borgs.Components;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Content.Shared.FixedPoint;
using Content.Shared.Humanoid;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.SSDIndicator;
using Content.Shared.Stunnable;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using static Content.IntegrationTests.Tests._WG.Genitals.GenitalTestHelpers;

namespace Content.IntegrationTests.Tests._WG.Knotting;

/// <summary>The knotting gate, the link, forced and quiet separations, and the spawn confirmation check.</summary>
[TestFixture]
[TestOf(typeof(WGKnottingSystem))]
public sealed class WGKnottingTest
{
    private const string KnotToggle = "WGKnotting";
    private const string BorgMob = "BorgChassisGeneric";
    private const string IpcMob = "MobIPC";

    /// <summary>A present, consenting, confirmed body. Server thread only.</summary>
    private static EntityUid Ready(IEntityManager entMan, EntityUid uid)
    {
        if (entMan.TryGetComponent<HumanoidAppearanceComponent>(uid, out var humanoid))
        {
            humanoid.Age = 30;
            entMan.Dirty(uid, humanoid);
        }

        // A borg chassis has no SSD indicator in real play; its presence is an attached player (see ReadyBorg).
        if (!entMan.HasComponent<BorgChassisComponent>(uid))
        {
            entMan.EnsureComponent<SSDIndicatorComponent>(uid);
            GenitalConsentTestHelpers.SetSsd(entMan, uid, false);
        }

        GrantConsent(entMan, uid, KnotToggle);
        entMan.EnsureComponent<WGKnotConfirmedComponent>(uid);
        return uid;
    }

    /// <summary>A ready borg with a player attached, as a connected borg has.</summary>
    private static async Task<EntityUid> ReadyBorg(Pair.TestPair pair, EntityCoordinates coords)
    {
        var server = pair.Server;
        var session = (await server.AddDummySessions(1)).Single();
        EntityUid borg = default;
        await server.WaitPost(() =>
        {
            // Attached first, so the yes below is given by the player in the chassis, as the gate requires.
            borg = server.EntMan.SpawnEntity(BorgMob, coords);
            server.PlayerMan.SetAttachedEntity(session, borg);
            Ready(server.EntMan, borg);
            server.EntMan.System<WGKnottingSystem>().Confirm(borg, session);
        });
        return borg;
    }

    private static EntityUid ReadyGiver(IEntityManager entMan, EntityCoordinates coords)
    {
        var giver = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, coords));
        SetMirror(entMan, giver, penis: new GenitalOrganState { Shape = PenisKnotted });
        SetArousal(entMan, giver, 100);
        return giver;
    }

    /// <summary>Sets the raw arousal value: 70 and up is Full, 30 to 69 Partial.</summary>
    private static void SetArousal(IEntityManager entMan, EntityUid uid, byte value)
    {
        var genitals = entMan.GetComponent<GenitalsComponent>(uid);
        genitals.Arousal = value;
        entMan.Dirty(uid, genitals);
    }

    private static FixedPoint2 Damage(IEntityManager entMan, EntityUid uid)
    {
        return entMan.GetComponent<DamageableComponent>(uid).TotalDamage;
    }

    private static FixedPoint2 RootPain(IEntityManager entMan, EntityUid uid)
    {
        if (RootPart(entMan, uid) is not { } root || !entMan.TryGetComponent<PainComponent>(root, out var pain))
            return FixedPoint2.Zero;

        return entMan.System<PainSystem>().GetRawPain((root, pain));
    }

    /// <summary>Both toggles, both confirmations, a knotted shape and an adult receiver are all required; borgs skip the shape.</summary>
    [Test]
    public async Task GateTest()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var borg = await ReadyBorg(pair, map.GridCoords);

        await server.WaitAssertion(() =>
        {
            var knotting = entMan.System<WGKnottingSystem>();
            var giver = ReadyGiver(entMan, map.GridCoords);
            var receiver = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));

            Assert.That(knotting.CanKnot(giver, receiver), Is.True, "A ready pair must be able to knot.");
            Assert.That(knotting.CanKnot(receiver, giver), Is.False, "A receiver without a knotted shape is not a giver.");

            SetArousal(entMan, giver, 50);
            Assert.That(knotting.CanKnot(giver, receiver), Is.False, "A giver below Full arousal must not see Knot.");
            SetArousal(entMan, giver, 100);

            entMan.RemoveComponent<WGKnotConfirmedComponent>(receiver);
            Assert.That(knotting.CanKnot(giver, receiver), Is.False, "An unconfirmed receiver must refuse.");
            entMan.EnsureComponent<WGKnotConfirmedComponent>(receiver);

            GrantConsent(entMan, receiver);
            Assert.That(knotting.CanKnot(giver, receiver), Is.False, "A receiver without the Knotting toggle must refuse.");
            GrantConsent(entMan, receiver, KnotToggle);

            GrantConsent(entMan, giver);
            SetMirror(entMan, giver, penis: new GenitalOrganState { Shape = PenisKnotted });
            Assert.That(knotting.CanKnot(giver, receiver), Is.False, "A giver without the Knotting toggle must refuse.");
            GrantConsent(entMan, giver, KnotToggle);
            SetMirror(entMan, giver, penis: new GenitalOrganState { Shape = PenisHuman });
            Assert.That(knotting.CanKnot(giver, receiver), Is.False, "A plain shape is not knotted.");

            var minor = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));
            var minorHumanoid = entMan.GetComponent<HumanoidAppearanceComponent>(minor);
            minorHumanoid.Age = 10;
            var unplayed = Ready(entMan, entMan.SpawnEntity(BorgMob, map.GridCoords));
            Assert.Multiple(() =>
            {
                Assert.That(knotting.CanKnot(borg, receiver), Is.True, "A borg skips the shape check.");
                Assert.That(knotting.CanKnot(borg, minor), Is.False, "A minor is never a receiver.");
                Assert.That(knotting.CanKnot(unplayed, receiver), Is.False, "A borg with no player isn't present.");
            });
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>One giver holds two knots; pulling one apart hurts both of its parties and leaves the other.</summary>
    [Test]
    public async Task LinkAndForcedSeparationTest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var knotting = entMan.System<WGKnottingSystem>();
            var giver = ReadyGiver(entMan, map.GridCoords);
            var first = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));
            var second = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));

            Assert.That(knotting.TryKnot(giver, first), Is.True);
            Assert.That(knotting.TryKnot(giver, second), Is.True, "A body may hold several knots.");
            Assert.That(knotting.CanKnot(giver, first), Is.False, "A pair that is already knotted can't knot again.");
            Assert.That(entMan.GetComponent<JointComponent>(giver).GetJoints.Keys,
                Has.Exactly(2).StartsWith(WGKnottingSystem.JointPrefix));
            Assert.That(entMan.System<CarryingSystem>().CanCarry(second, first), Is.False, "A knotted body can't be carried.");

            var giverDamage = Damage(entMan, giver);
            var firstDamage = Damage(entMan, first);
            var giverPain = RootPain(entMan, giver);
            knotting.ForcedSeparation(giver, first);

            Assert.Multiple(() =>
            {
                Assert.That(knotting.AreLinked(giver, first), Is.False);
                Assert.That(knotting.AreLinked(giver, second), Is.True, "The other knot must hold.");
                Assert.That(Damage(entMan, giver), Is.GreaterThan(giverDamage), "The giver took no damage.");
                Assert.That(Damage(entMan, first), Is.GreaterThan(firstDamage), "The receiver took no damage.");
                Assert.That(RootPain(entMan, giver), Is.GreaterThan(giverPain), "The giver felt no pain.");
                Assert.That(entMan.HasComponent<WGKnottedComponent>(first), Is.False, "An unlinked body keeps its component.");
            });
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>A knockdown tears the knot apart with damage; the natural end and death part it with none.</summary>
    [Test]
    public async Task EndingsTest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var timing = server.ResolveDependency<IGameTiming>();
        var map = await pair.CreateTestMap();

        EntityUid giver = default, knocked = default, timed = default, dying = default;
        FixedPoint2 timedDamage = default;
        await server.WaitAssertion(() =>
        {
            var knotting = entMan.System<WGKnottingSystem>();
            giver = ReadyGiver(entMan, map.GridCoords);
            knocked = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));
            timed = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));
            dying = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));
            Assert.That(knotting.TryKnot(giver, knocked) && knotting.TryKnot(giver, timed) && knotting.TryKnot(giver, dying));

            var knockedDamage = Damage(entMan, knocked);
            entMan.System<SharedStunSystem>().TryKnockdown(knocked, TimeSpan.FromSeconds(2), true);
            Assert.That(knotting.AreLinked(giver, knocked), Is.False, "A knockdown must tear the knot apart.");
            Assert.That(Damage(entMan, knocked), Is.GreaterThan(knockedDamage), "A knockdown separation deals damage.");

            entMan.System<MobStateSystem>().ChangeMobState(dying, MobState.Dead);
            Assert.That(knotting.AreLinked(giver, dying), Is.False, "Death must end the knot.");

            timedDamage = Damage(entMan, timed);
            foreach (var link in entMan.GetComponent<WGKnottedComponent>(timed).Links)
            {
                link.EndTime = timing.CurTime;
            }

            foreach (var link in entMan.GetComponent<WGKnottedComponent>(giver).Links)
            {
                if (link.Partner == timed)
                    link.EndTime = timing.CurTime;
            }
        });

        await pair.RunTicksSync(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<WGKnottingSystem>().AreLinked(giver, timed), Is.False, "The knot must release on its own.");
            // The airless test map can add a little damage of its own between ticks; a separation adds at least its 5.
            Assert.That(Damage(entMan, timed), Is.LessThan(timedDamage + WGKnottingSystem.SeparationDamage),
                "The natural end deals no separation damage.");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>An IPC partner reads the pain as fault signals on its mechanical body; a borg takes only the blunt damage.</summary>
    [Test]
    public async Task SyntheticSeparationTest()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var borg = await ReadyBorg(pair, map.GridCoords);

        await server.WaitAssertion(() =>
        {
            var knotting = entMan.System<WGKnottingSystem>();
            var ipc = Ready(entMan, entMan.SpawnEntity(IpcMob, map.GridCoords));
            Assert.That(entMan.System<WolfmedShutdownSystem>().IsMechanical(ipc), Is.True, "Precondition: an IPC is mechanical.");

            Assert.That(knotting.TryKnot(borg, ipc), Is.True);
            var borgDamage = Damage(entMan, borg);
            var ipcPain = RootPain(entMan, ipc);
            knotting.ForcedSeparation(borg, ipc);

            Assert.Multiple(() =>
            {
                Assert.That(Damage(entMan, borg), Is.GreaterThan(borgDamage), "The borg took no damage.");
                Assert.That(RootPain(entMan, ipc), Is.GreaterThan(ipcPain), "The IPC got no fault signals.");
            });
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// A helpless partner can't be knotted, a mind leaving the body takes the yes with it, and a disconnect ends the knot.
    /// </summary>
    [Test]
    public async Task ConfirmationAndPresenceTest()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        EntityUid giver = default, receiver = default, leaving = default;
        await server.WaitAssertion(() =>
        {
            var knotting = entMan.System<WGKnottingSystem>();
            giver = ReadyGiver(entMan, map.GridCoords);
            receiver = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));
            Assert.That(knotting.CanKnot(giver, receiver), Is.True, "Precondition: a ready pair can knot.");

            // Each helpless state on its own body: falling asleep or a stun also knocks the body down.
            var sleeper = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));
            entMan.EnsureComponent<SleepingComponent>(sleeper);
            Assert.That(knotting.CanKnot(giver, sleeper), Is.False, "A sleeping receiver must refuse.");

            var stunned = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));
            entMan.EnsureComponent<StunnedComponent>(stunned);
            Assert.That(knotting.CanKnot(giver, stunned), Is.False, "A stunned receiver must refuse.");

            // The yes is tied to the mind that gave it: the mind leaving takes it.
            leaving = GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords);
            var minds = entMan.System<SharedMindSystem>();
            var mind = minds.CreateMind(null);
            minds.TransferTo(mind, leaving);
            Ready(entMan, leaving);
            Assert.That(knotting.CanKnot(giver, leaving), Is.True, "Precondition: the possessed body is ready.");
            minds.TransferTo(mind, null);
        });

        await pair.RunTicksSync(2);

        await server.WaitAssertion(() =>
        {
            var knotting = entMan.System<WGKnottingSystem>();
            Assert.That(entMan.HasComponent<WGKnotConfirmedComponent>(leaving), Is.False, "The yes must leave with the mind.");

            Assert.That(knotting.TryKnot(giver, receiver), Is.True);
            GenitalConsentTestHelpers.SetSsd(entMan, receiver, true);
        });

        await pair.RunTicksSync(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.System<WGKnottingSystem>().AreLinked(giver, receiver), Is.False, "A disconnect must end the knot.");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>Every chat line's markup parses once its names are filled in.</summary>
    [Test]
    public async Task ChatLineMarkupTest()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var loc = server.ResolveDependency<ILocalizationManager>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var other = entMan.SpawnEntity(GenitalConsentTestHelpers.HumanMob, map.GridCoords);
            string[] keys =
            {
                "wg-knotting-knotted-giver", "wg-knotting-knotted-receiver", "wg-knotting-released",
                "wg-knotting-separated-quiet", "wg-knotting-separated-admin", "wg-knotting-pull-apart-start-user",
                "wg-knotting-pull-apart-start-partner", "wg-knotting-separated-forced",
                "wg-knotting-separated-forced-synth", "wg-knotting-separated-forced-borg",
                "wg-knotting-consent-title", "wg-knotting-consent-text", "wg-knotting-consent-accept",
                "wg-knotting-consent-deny",
            };

            Assert.Multiple(() =>
            {
                foreach (var key in keys)
                {
                    Assert.That(loc.TryGetString(key, out var text, ("target", other), ("user", other), ("partner", other)),
                        Is.True, $"{key} is missing.");
                    Assert.DoesNotThrow(() => FormattedMessage.FromMarkupOrThrow(text!), $"{key} has invalid markup: {text}");
                }
            });
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>The spawn confirmation is offered only to a player whose saved Adult content and Knotting toggles are on.</summary>
    [Test]
    public async Task SpawnConfirmationTest()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var player = await GenitalConsentTestHelpers.AttachToNewBody(pair);
        var knotting = pair.Server.EntMan.System<WGKnottingSystem>();

        await GenitalConsentTestHelpers.SetPlayerConsent(pair, MasterToggle);
        Assert.That(knotting.ShouldConfirm(player.Body, player.Session.UserId), Is.False,
            "A player without the Knotting toggle must not be asked.");

        await GenitalConsentTestHelpers.SetPlayerConsent(pair, MasterToggle, KnotToggle);
        Assert.That(knotting.ShouldConfirm(player.Body, player.Session.UserId), Is.True,
            "A player with both toggles must be asked.");

        await pair.Server.WaitPost(() => knotting.Confirm(player.Body, player.Session));
        Assert.That(pair.Server.EntMan.HasComponent<WGKnotConfirmedComponent>(player.Body), Is.True,
            "Answering yes must confirm the body.");

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// A player moved into a real chassis, as a brain or MMI insertion does, is asked on entry and counts as present
    /// while attached, with no SSD indicator.
    /// </summary>
    [Test]
    public async Task PlayerBorgTest()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var player = await GenitalConsentTestHelpers.AttachToNewBody(pair);
        var knotting = entMan.System<WGKnottingSystem>();
        await GenitalConsentTestHelpers.SetPlayerConsent(pair, MasterToggle, KnotToggle);

        EntityUid borg = default;
        await server.WaitPost(() =>
        {
            borg = entMan.SpawnEntity(BorgMob, player.Map.GridCoords);
            entMan.System<SharedMindSystem>().TransferTo(player.Mind, borg);
        });
        await pair.RunTicksSync(5);

        EntityUid receiver = default;
        await server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                Assert.That(entMan.HasComponent<SSDIndicatorComponent>(borg), Is.False, "Precondition: a chassis has no SSD indicator.");
                Assert.That(entMan.HasComponent<WGKnotAskedComponent>(borg), Is.True, "Entering a chassis must offer the confirmation.");
                Assert.That(knotting.IsPresent(borg), Is.True, "A chassis with its player attached is present.");
            });

            knotting.Confirm(borg, player.Session);
            GrantConsent(entMan, borg, KnotToggle);
            receiver = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, player.Map.GridCoords));
            Assert.That(knotting.CanKnot(borg, receiver), Is.True, "A confirmed player borg must be able to knot.");

            server.PlayerMan.SetAttachedEntity(player.Session, null);
        });
        await pair.RunTicksSync(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(knotting.IsPresent(borg), Is.False, "A chassis with no player attached isn't present.");
            Assert.That(knotting.CanKnot(borg, receiver), Is.False);
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>A player who visits another body and comes back has lost the yes, and their knots ended when they left.</summary>
    [Test]
    public async Task AVisitTakesTheYesAway()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var player = await GenitalConsentTestHelpers.AttachToNewBody(pair);
        var minds = entMan.System<SharedMindSystem>();
        await GenitalConsentTestHelpers.SetPlayerConsent(pair, MasterToggle, KnotToggle);

        // Leaving and re-entering offers the confirmation, so the body holds an asked marker before the visit.
        await server.WaitPost(() =>
        {
            server.PlayerMan.SetAttachedEntity(player.Session, null);
            server.PlayerMan.SetAttachedEntity(player.Session, player.Body);
        });
        await pair.RunTicksSync(2);
        Assert.That(entMan.HasComponent<WGKnotAskedComponent>(player.Body), Is.True, "Precondition: the player was asked on entry.");

        EntityUid receiver = default;
        await server.WaitAssertion(() =>
        {
            var knotting = entMan.System<WGKnottingSystem>();
            Ready(entMan, player.Body);
            knotting.Confirm(player.Body, player.Session);
            SetMirror(entMan, player.Body, penis: new GenitalOrganState { Shape = PenisKnotted });
            SetArousal(entMan, player.Body, 100);
            receiver = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, player.Map.GridCoords));
            Assert.That(knotting.TryKnot(player.Body, receiver), Is.True, "Precondition: the confirmed player can knot.");

            var elsewhere = entMan.SpawnEntity("MobObserver", player.Map.GridCoords);
            minds.Visit(player.Mind, elsewhere);
            Assert.That(knotting.AreLinked(player.Body, receiver), Is.False, "Leaving the body on a visit must end its knots.");
            Assert.That(entMan.HasComponent<WGKnotAskedComponent>(player.Body), Is.False,
                "Leaving the body must clear the asked marker at once.");
            minds.UnVisit(player.Mind);
        });
        await pair.RunTicksSync(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<WGKnotConfirmedComponent>(player.Body), Is.False,
                "Coming back from a visit must not keep the old yes.");
            Assert.That(entMan.System<WGKnottingSystem>().CanKnot(player.Body, receiver), Is.False);
            // The visit ended in the same tick it began, so this marker is the new offer, not the old one.
            Assert.That(entMan.TryGetComponent<WGKnotAskedComponent>(player.Body, out var asked) && asked.User == player.Session.UserId,
                Is.True, "Coming straight back must offer the confirmation again.");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>A pull-apart started on one knot does nothing to a new knot the same pair forms before it completes.</summary>
    [Test]
    public async Task APullApartOnlyEndsItsOwnKnot()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var player = await GenitalConsentTestHelpers.AttachToNewBody(pair);
        var knotting = entMan.System<WGKnottingSystem>();
        var verbs = entMan.System<SharedVerbSystem>();
        var pullApart = server.ResolveDependency<ILocalizationManager>().GetString("wg-knotting-verb-pull-apart");
        var ticks = (int) Math.Ceiling((WGKnottingSystem.PullApartTime.TotalSeconds + 1) * server.Timing.TickRate);

        void StartPullApart(EntityUid user, EntityUid target)
        {
            var verb = verbs.GetLocalVerbs(target, user, typeof(Verb)).Single(v => v.Text == pullApart);
            verb.Act!.Invoke();
        }

        EntityUid receiver = default;
        await server.WaitAssertion(() =>
        {
            Ready(entMan, player.Body);
            knotting.Confirm(player.Body, player.Session);
            SetMirror(entMan, player.Body, penis: new GenitalOrganState { Shape = PenisKnotted });
            SetArousal(entMan, player.Body, 100);
            receiver = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, player.Map.GridCoords));
            Assert.That(knotting.TryKnot(player.Body, receiver), Is.True, "Precondition: the confirmed player can knot.");

            // The tug starts on the first knot, which then ends and re-forms before the tug completes.
            StartPullApart(player.Body, receiver);
            knotting.Unlink(player.Body, receiver);
        });
        // A tick between, as in play: the client can't take a joint's removal and re-creation in one state.
        await pair.RunTicksSync(1);
        await server.WaitAssertion(() =>
            Assert.That(knotting.TryKnot(player.Body, receiver), Is.True, "Precondition: the pair can knot again."));
        await pair.RunTicksSync(ticks);

        await server.WaitAssertion(() =>
        {
            Assert.That(knotting.AreLinked(player.Body, receiver), Is.True, "A tug on an ended knot must not tear apart the new one.");
            StartPullApart(player.Body, receiver);
        });
        await pair.RunTicksSync(ticks);

        await server.WaitAssertion(() =>
            Assert.That(knotting.AreLinked(player.Body, receiver), Is.False, "A tug on the current knot still pulls it apart."));

        await pair.CleanReturnAsync();
    }

    /// <summary>A different player taking over a confirmed, knotted body ends its knots and doesn't inherit the yes.</summary>
    [Test]
    public async Task AnotherPlayerDoesNotInheritTheYes()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();
        var borg = await ReadyBorg(pair, map.GridCoords);
        var other = (await server.AddDummySessions(1)).Single();

        EntityUid receiver = default;
        await server.WaitAssertion(() =>
        {
            var knotting = entMan.System<WGKnottingSystem>();
            receiver = Ready(entMan, GenitalConsentTestHelpers.SpawnPresentAdult(entMan, map.GridCoords));
            Assert.That(knotting.TryKnot(borg, receiver), Is.True, "Precondition: the confirmed borg can knot.");

            // The first player leaves the chassis and another takes it, as a swap or possession does.
            var first = entMan.GetComponent<ActorComponent>(borg).PlayerSession;
            server.PlayerMan.SetAttachedEntity(first, null);
            Assert.That(server.PlayerMan.SetAttachedEntity(other, borg), Is.True, "Precondition: the new player took the body.");
            Assert.That(knotting.AreLinked(borg, receiver), Is.False, "A new player in the body must end its knots.");
        });
        await pair.RunTicksSync(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<WGKnotConfirmedComponent>(borg), Is.False, "The new player must not inherit the yes.");
            Assert.That(entMan.System<WGKnottingSystem>().CanKnot(borg, receiver), Is.False);
            server.PlayerMan.SetAttachedEntity(other, null);
        });

        await pair.CleanReturnAsync();
    }
}
