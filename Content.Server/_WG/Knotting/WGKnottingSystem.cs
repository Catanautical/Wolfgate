using Content.Server._Common.Consent;
using Content.Server._WG.Genitals;
using Content.Server._WG.Knotting.Components;
using Content.Server._WG.Wolfmed.Life;
using Content.Server.Administration.Managers;
using Content.Server.Carrying;
using Content.Server.Chat.Managers;
using Content.Server.EUI;
using Content.Shared._Common.Consent;
using Content.Shared._Onyx.Wounds;
using Content.Shared._WG.Genitals;
using Content.Shared._WG.Genitals.Components;
using Content.Shared._WG.Genitals.Prototypes;
using Content.Shared._WG.Genitals.Systems;
using Content.Shared._WG.Knotting;
using Content.Shared.Administration;
using Content.Shared.Administration.Logs;
using Content.Shared.Bed.Sleep;
using Content.Shared.Cuffs.Components;
using Content.Shared.Mind.Components;
using Content.Shared.SSDIndicator;
using Content.Shared.Stunnable;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Database;
using Content.Shared.DoAfter;
using Content.Shared.GameTicking;
using Content.Shared.Humanoid;
using Content.Shared.Mobs.Systems;
using Content.Shared.Chat;
using Content.Shared.Silicons.Borgs.Components;
using Content.Shared.Verbs;
using Robust.Shared.Network;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._WG.Knotting;

/// <summary>
/// Knotting: a consenting giver with a knotted shape, or a borg, links to a consenting receiver for a few minutes.
/// Both must have confirmed at spawn. Pulling apart early or a knockdown hurts both.
/// </summary>
public sealed partial class WGKnottingSystem : EntitySystem
{
    public static readonly ProtoId<ConsentTogglePrototype> KnotConsent = "WGKnotting";

    [Dependency] private EuiManager _eui = default!;
    [Dependency] private IAdminManager _admin = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IServerConsentManager _consentManager = default!;
    [Dependency] private ISharedAdminLogManager _adminLog = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private GenitalConsentSystem _consent = default!;
    [Dependency] private GenitalsSystem _genitals = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private PainSystem _pain = default!;
    [Dependency] private SharedArousalSystem _arousal = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedJointSystem _joints = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private WolfmedShutdownSystem _shutdown = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawned);
        // Broadcast: WGBorgIdCardServerSystem owns the directed (BorgChassisComponent, PlayerAttachedEvent) pair.
        SubscribeLocalEvent<PlayerAttachedEvent>(OnPlayerAttached);
        SubscribeLocalEvent<PlayerDetachedEvent>(OnPlayerDetached);
        SubscribeLocalEvent<WGKnotConfirmedComponent, MindRemovedMessage>(OnConfirmedMindRemoved);
        SubscribeLocalEvent<WGKnotAskedComponent, MindRemovedMessage>(OnAskedMindRemoved);
        // Broadcast: SharedUndergarmentStripSystem owns the directed (GenitalsComponent, GetVerbsEvent<Verb>) pair.
        SubscribeLocalEvent<GetVerbsEvent<Verb>>(OnGetVerbs);

        InitializeLink();
    }

    /// <summary>Offers the round's knotting confirmation to a player who spawned with the toggle on.</summary>
    private void OnPlayerSpawned(PlayerSpawnCompleteEvent args)
    {
        Ask(args.Mob, args.Player);
    }

    /// <summary>
    /// A player entering a body (a brain into a chassis, a mind swap, a possession or a visit) is asked for themselves.
    /// A body confirmed by someone else loses that yes and its knots first. A spawned body is attached before its
    /// spawn completes, and the asked marker keeps it from being offered twice.
    /// </summary>
    private void OnPlayerAttached(PlayerAttachedEvent args)
    {
        if (TryComp<WGKnotConfirmedComponent>(args.Entity, out var confirmed) && confirmed.User != args.Player.UserId)
            Unconfirm(args.Entity, "another player took over the body");

        Ask(args.Entity, args.Player);
    }

    /// <summary>
    /// A player leaving a body by any route (a visit, ghosting, a possession or disconnecting) takes the yes with them,
    /// ending its knots, and is asked again if they come back.
    /// </summary>
    private void OnPlayerDetached(PlayerDetachedEvent args)
    {
        if (HasComp<WGKnotConfirmedComponent>(args.Entity))
            Unconfirm(args.Entity, "the player left the body");

        // At once, not deferred: a player coming straight back in the same tick must find no marker and be asked.
        RemComp<WGKnotAskedComponent>(args.Entity);
    }

    /// <summary>Opens the confirmation once for the player now in this body, if their saved toggles are on.</summary>
    private void Ask(EntityUid body, ICommonSession player)
    {
        if (TryComp<WGKnotAskedComponent>(body, out var asked) && asked.User == player.UserId ||
            !ShouldConfirm(body, player.UserId))
            return;

        EnsureComp<WGKnotAskedComponent>(body).User = player.UserId;
        _eui.OpenEui(new WGKnotConsentEui(this, body), player);
    }

    /// <summary>Ends the body's knots and takes away its yes.</summary>
    private void Unconfirm(EntityUid body, string why)
    {
        UnlinkAll(body, "wg-knotting-separated-quiet", why);
        RemComp<WGKnotConfirmedComponent>(body);
    }

    /// <summary>Whether a player spawning into this body is asked to confirm knotting: their saved toggles are on.</summary>
    public bool ShouldConfirm(EntityUid body, NetUserId user)
    {
        if (!_consent.AnatomyEnabled || !CanTakePart(body))
            return false;

        var toggles = _consentManager.GetPlayerConsentSettings(user).Toggles;
        return IsOn(toggles, _genitals.Settings.MasterConsent) && IsOn(toggles, KnotConsent);
    }

    private static bool IsOn(Dictionary<ProtoId<ConsentTogglePrototype>, string> toggles, ProtoId<ConsentTogglePrototype> id)
    {
        return toggles.TryGetValue(id, out var state) && state == "on";
    }

    /// <summary>Records the player's yes for the body they spawned in.</summary>
    public void Confirm(EntityUid body, ICommonSession player)
    {
        if (player.AttachedEntity != body || TerminatingOrDeleted(body))
            return;

        EnsureComp<WGKnotConfirmedComponent>(body).User = player.UserId;
        _adminLog.Add(LogType.Action, $"{ToPrettyString(body):player} confirmed knotting for this round");
    }

    /// <summary>
    /// The yes belongs to the player who gave it: a mind leaving the body, by a swap, possession or ghosting, takes it
    /// away and ends the body's knots.
    /// </summary>
    private void OnConfirmedMindRemoved(Entity<WGKnotConfirmedComponent> ent, ref MindRemovedMessage args)
    {
        Unconfirm(ent, "the player left the body");
    }

    /// <summary>The next player to enter the body is asked for themselves.</summary>
    private void OnAskedMindRemoved(Entity<WGKnotAskedComponent> ent, ref MindRemovedMessage args)
    {
        RemComp<WGKnotAskedComponent>(ent);
    }

    /// <summary>A body that can ever take part: a borg, or an adult humanoid.</summary>
    public bool CanTakePart(EntityUid uid)
    {
        return HasComp<BorgChassisComponent>(uid) || _genitals.IsAdult(uid);
    }

    /// <summary>The giver qualifies: a borg, or an adult with a knotted shape whose arousal is Full.</summary>
    public bool CanGive(EntityUid giver)
    {
        if (HasComp<BorgChassisComponent>(giver))
            return true;

        return _genitals.IsAdult(giver)
               && TryComp<GenitalsComponent>(giver, out var genitals)
               && genitals.Penis is { Shape: { } shape }
               && _proto.TryIndex(shape, out GenitalShapePrototype? proto)
               && proto.Knotted
               && _arousal.GetState((giver, genitals)) == ArousalState.Full;
    }

    /// <summary>One party's half of the check: consent, confirmation, presence, alive, awake and free.</summary>
    private bool PartyConsents(EntityUid uid)
    {
        return CanTakePart(uid)
               && _consent.HasMaster(uid)
               && _consent.HasStrictConsent(uid, KnotConsent)
               && ConfirmedByOccupant(uid)
               && IsPresent(uid)
               && _mobState.IsAlive(uid)
               && !IsHelpless(uid)
               && !HasComp<BeingCarriedComponent>(uid);
    }

    /// <summary>
    /// Whether the body's player is connected. A body with an SSD indicator uses it; a borg chassis has none, so its
    /// attached player counts.
    /// </summary>
    public bool IsPresent(EntityUid uid)
    {
        if (HasComp<SSDIndicatorComponent>(uid))
            return _consent.IsActivelyPresent(uid);

        return HasComp<BorgChassisComponent>(uid) && HasComp<ActorComponent>(uid);
    }

    /// <summary>The body has a yes, given by the player attached to it now.</summary>
    private bool ConfirmedByOccupant(EntityUid uid)
    {
        return TryComp<WGKnotConfirmedComponent>(uid, out var confirmed)
               && (!TryComp<ActorComponent>(uid, out var actor) || actor.PlayerSession.UserId == confirmed.User);
    }

    /// <summary>Asleep, stunned, knocked down or cuffed: in no state to take part.</summary>
    private bool IsHelpless(EntityUid uid)
    {
        return HasComp<SleepingComponent>(uid)
               || HasComp<StunnedComponent>(uid)
               || HasComp<KnockedDownComponent>(uid)
               || TryComp<CuffableComponent>(uid, out var cuffs) && cuffs.CuffedHandCount > 0;
    }

    /// <summary>Whether the giver may knot the receiver now.</summary>
    public bool CanKnot(EntityUid giver, EntityUid receiver)
    {
        return giver != receiver
               && _consent.AnatomyEnabled
               && CanGive(giver)
               && PartyConsents(giver)
               && PartyConsents(receiver)
               && !AreLinked(giver, receiver);
    }

    private void OnGetVerbs(GetVerbsEvent<Verb> args)
    {
        var user = args.User;
        var target = args.Target;

        if (user != target && args.CanAccess && args.CanInteract)
        {
            if (CanKnot(user, target))
            {
                args.Verbs.Add(new Verb
                {
                    Text = Loc.GetString("wg-knotting-verb-knot"),
                    Act = () => TryKnot(user, target),
                });
            }

            if (AreLinked(user, target))
            {
                args.Verbs.Add(new Verb
                {
                    Text = Loc.GetString("wg-knotting-verb-pull-apart"),
                    Message = Loc.GetString("wg-knotting-verb-pull-apart-message"),
                    Act = () => StartPullApart(user, target),
                });
            }
        }

        // Only admins with their own Adult content on see that a body is knotted.
        if (HasComp<WGKnottedComponent>(target)
            && TryComp<ActorComponent>(user, out var actor)
            && _admin.HasAdminFlag(actor.PlayerSession, AdminFlags.Admin)
            && _genitals.PlayerHasMaster(actor.PlayerSession.UserId))
        {
            args.Verbs.Add(new Verb
            {
                Text = Loc.GetString("wg-knotting-verb-admin-separate"),
                Message = Loc.GetString("wg-knotting-verb-admin-separate-message"),
                Category = VerbCategory.Admin,
                Act = () => AdminSeparate(user, target),
            });
        }
    }

    /// <summary>Starts the participant's pull-apart do-after.</summary>
    private void StartPullApart(EntityUid user, EntityUid partner)
    {
        if (FindLink(user, partner) is not { } link)
            return;

        var args = new DoAfterArgs(EntityManager, user, PullApartTime, new WGKnotPullApartDoAfterEvent(link.Id), user, target: partner)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            // Only the one pulling sees the bar; nobody nearby who hasn't opted in learns of it.
            Hidden = true,
        };

        if (!_doAfter.TryStartDoAfter(args))
            return;

        Tell(user, "wg-knotting-pull-apart-start-user");

        // A tug broken by moving can be restarted at once, so the partner hears about it at most once per cooldown.
        if (_timing.CurTime >= link.PartnerToldAt + PullApartNoticeCooldown)
        {
            link.PartnerToldAt = _timing.CurTime;
            Tell(partner, "wg-knotting-pull-apart-start-partner", ("user", user));
        }
    }

    private void OnPullApartDoAfter(Entity<WGKnottedComponent> ent, ref WGKnotPullApartDoAfterEvent args)
    {
        // Only the knot the tug began on: one that ended and re-formed between the same pair is a new knot.
        if (args.Cancelled || args.Handled || args.Target is not { } partner || FindLink(ent, partner)?.Id != args.KnotId)
            return;

        args.Handled = true;
        _adminLog.Add(LogType.Action, $"{ToPrettyString(ent):player} pulled apart their knot with {ToPrettyString(partner):player}");
        ForcedSeparation(ent, partner);
    }

    private void AdminSeparate(EntityUid admin, EntityUid target)
    {
        // Unlink logs each pair once, with the admin as the reason.
        UnlinkAll(target, "wg-knotting-separated-admin", $"separated by admin {ToPrettyString(admin)}");
    }

    /// <summary>Sends a knotting line to this body's player only, as a chat line. The Fluent text carries its own markup.</summary>
    private void Tell(EntityUid uid, string loc, params (string, object)[] args)
    {
        if (!TryComp<ActorComponent>(uid, out var actor))
            return;

        var wrapped = Loc.GetString(loc, args);
        var plain = FormattedMessage.RemoveMarkupPermissive(wrapped);
        _chat.ChatMessageToOne(ChatChannel.Emotes, plain, wrapped, EntityUid.Invalid, false, actor.PlayerSession.Channel);
    }
}
