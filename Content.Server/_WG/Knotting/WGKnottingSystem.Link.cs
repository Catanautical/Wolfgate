using Content.Server._WG.Knotting.Components;
using Content.Shared._Common.Consent;
using Content.Shared._Onyx.Wounds;
using Content.Shared._WG.Knotting;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Database;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs;
using Content.Shared.Movement.Pulling.Events;
using Content.Shared.Silicons.Borgs.Components;
using Content.Shared.Stunnable;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Knotting;

public sealed partial class WGKnottingSystem
{
    public const string JointPrefix = "wg-knot-";

    /// <summary>How long a knot holds before it releases on its own.</summary>
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(5);

    /// <summary>How long a participant takes to pull a knot apart.</summary>
    public static readonly TimeSpan PullApartTime = TimeSpan.FromSeconds(5);

    /// <summary>The least time between two "starts pulling free" lines to the same partner.</summary>
    public static readonly TimeSpan PullApartNoticeCooldown = TimeSpan.FromSeconds(10);

    /// <summary>The longest the joint lets the two bodies drift apart.</summary>
    public const float MaxLength = 0.8f;

    public static readonly ProtoId<DamageTypePrototype> SeparationDamageType = "Blunt";
    public static readonly FixedPoint2 SeparationDamage = 5;

    /// <summary>Pain added to the root part on a forced separation. A machine reads it as fault signals.</summary>
    public static readonly FixedPoint2 SeparationPain = 15;

    private readonly List<(EntityUid A, EntityUid B, bool Expired)> _toRelease = new();

    private int _lastKnotId;

    private void InitializeLink()
    {
        SubscribeLocalEvent<WGKnottedComponent, WGKnotPullApartDoAfterEvent>(OnPullApartDoAfter);
        SubscribeLocalEvent<WGKnottedComponent, KnockedDownEvent>(OnKnockedDown);
        SubscribeLocalEvent<WGKnottedComponent, MobStateChangedEvent>(OnMobStateChanged);
        SubscribeLocalEvent<WGKnottedComponent, EntityConsentToggleUpdatedEvent>(OnConsentToggleUpdated);
        SubscribeLocalEvent<WGKnottedComponent, PullAttemptEvent>(OnPullAttempt);
        SubscribeLocalEvent<WGKnottedComponent, JointRemovedEvent>(OnJointRemoved);
        SubscribeLocalEvent<WGKnottedComponent, ComponentShutdown>(OnShutdown);
    }

    /// <summary>Whether the two entities share a knot.</summary>
    public bool AreLinked(EntityUid a, EntityUid b)
    {
        return FindLink(a, b) != null;
    }

    /// <summary>Whether the entity is part of any knot.</summary>
    public bool IsKnotted(EntityUid uid)
    {
        return HasComp<WGKnottedComponent>(uid);
    }

    private WGKnotLink? FindLink(EntityUid a, EntityUid b)
    {
        if (!TryComp<WGKnottedComponent>(a, out var knotted))
            return null;

        foreach (var link in knotted.Links)
        {
            if (link.Partner == b)
                return link;
        }

        return null;
    }

    /// <summary>Knots the receiver to the giver when every check passes.</summary>
    public bool TryKnot(EntityUid giver, EntityUid receiver)
    {
        if (!CanKnot(giver, receiver) || !HasComp<PhysicsComponent>(giver) || !HasComp<PhysicsComponent>(receiver))
            return false;

        // The knot's own id keeps the joint name unique, so a pair that re-knots within one tick never repeats it.
        var knot = ++_lastKnotId;
        var id = $"{JointPrefix}{knot}";
        var joint = _joints.CreateDistanceJoint(giver, receiver, id: id);
        // Stiffness 0 with distinct limits leaves only the upper bound: either body drags the other past it.
        joint.MinLength = 0f;
        joint.MaxLength = MaxLength;
        joint.Length = MaxLength;
        joint.Stiffness = 0f;
        joint.Damping = 0f;

        var end = _timing.CurTime + Duration;
        EnsureComp<WGKnottedComponent>(giver).Links.Add(new WGKnotLink { Id = knot, Partner = receiver, Giver = true, JointId = id, EndTime = end });
        EnsureComp<WGKnottedComponent>(receiver).Links.Add(new WGKnotLink { Id = knot, Partner = giver, Giver = false, JointId = id, EndTime = end });

        Tell(giver, "wg-knotting-knotted-giver", ("target", receiver));
        Tell(receiver, "wg-knotting-knotted-receiver", ("user", giver));
        _adminLog.Add(LogType.Action, $"{ToPrettyString(giver):player} knotted {ToPrettyString(receiver):player}");
        return true;
    }

    /// <summary>
    /// Removes the knot between two entities with no damage, telling each side the given line if one is given. With a
    /// reason, the end goes in the admin log; callers that log their own end leave it out.
    /// </summary>
    public void Unlink(EntityUid a, EntityUid b, string? line = null, string? why = null)
    {
        var link = FindLink(a, b);
        if (link == null)
            return;

        if (why != null)
            _adminLog.Add(LogType.Action, $"The knot between {ToPrettyString(a):player} and {ToPrettyString(b):player} ended: {why}");

        var giver = link.Giver ? a : b;
        var id = link.JointId;

        // The links go first, so the joint's removal event finds nothing left to undo.
        RemoveLinkEntry(a, b);
        RemoveLinkEntry(b, a);

        if (!TerminatingOrDeleted(giver) && TryComp<JointComponent>(giver, out var joints) && joints.GetJoints.ContainsKey(id))
            _joints.RemoveJoint(giver, id);

        if (line == null)
            return;

        if (!TerminatingOrDeleted(a))
            Tell(a, line, ("partner", b));
        if (!TerminatingOrDeleted(b))
            Tell(b, line, ("partner", a));
    }

    /// <summary>Removes every knot the entity is part of, with no damage.</summary>
    public void UnlinkAll(EntityUid uid, string? line = null, string? why = null)
    {
        if (!TryComp<WGKnottedComponent>(uid, out var knotted))
            return;

        foreach (var link in knotted.Links.ToArray())
        {
            Unlink(uid, link.Partner, line, why);
        }
    }

    private void RemoveLinkEntry(EntityUid owner, EntityUid partner)
    {
        if (!TryComp<WGKnottedComponent>(owner, out var knotted))
            return;

        knotted.Links.RemoveAll(l => l.Partner == partner);
        if (knotted.Links.Count == 0 && knotted.LifeStage < ComponentLifeStage.Stopping && !TerminatingOrDeleted(owner))
            RemComp<WGKnottedComponent>(owner);
    }

    /// <summary>Tears a knot apart early: both parties take blunt damage and pain, or fault signals for a synth.</summary>
    public void ForcedSeparation(EntityUid a, EntityUid b)
    {
        if (!AreLinked(a, b))
            return;

        Unlink(a, b);
        Hurt(a, b);
        Hurt(b, a);
    }

    private void Hurt(EntityUid uid, EntityUid partner)
    {
        if (TerminatingOrDeleted(uid))
            return;

        var damage = new DamageSpecifier(_proto.Index(SeparationDamageType), SeparationDamage);
        _damageable.TryChangeDamage(uid, damage, origin: partner);

        string line;
        if (HasComp<BorgChassisComponent>(uid))
        {
            line = "wg-knotting-separated-forced-borg";
        }
        else
        {
            if (_body.GetRootPartOrNull(uid) is { } root && TryComp<PainComponent>(root.Entity, out var pain))
                _pain.ChangePain((root.Entity, pain), SeparationPain);

            line = _shutdown.IsMechanical(uid) ? "wg-knotting-separated-forced-synth" : "wg-knotting-separated-forced";
        }

        Tell(uid, line, ("partner", partner));
    }

    private void OnKnockedDown(Entity<WGKnottedComponent> ent, ref KnockedDownEvent args)
    {
        foreach (var link in ent.Comp.Links.ToArray())
        {
            _adminLog.Add(LogType.Action, $"A knockdown of {ToPrettyString(ent):player} tore apart their knot with {ToPrettyString(link.Partner):player}");
            ForcedSeparation(ent, link.Partner);
        }
    }

    private void OnMobStateChanged(Entity<WGKnottedComponent> ent, ref MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Alive)
            UnlinkAll(ent, "wg-knotting-separated-quiet", $"{ToPrettyString(ent)} went {args.NewMobState}");
    }

    private void OnConsentToggleUpdated(Entity<WGKnottedComponent> ent, ref EntityConsentToggleUpdatedEvent args)
    {
        if (args.NewState == "on")
            return;

        if (args.ConsentToggleProtoId == KnotConsent || args.ConsentToggleProtoId == _genitals.Settings.MasterConsent)
            UnlinkAll(ent, "wg-knotting-separated-quiet", $"{ToPrettyString(ent)} turned off {args.ConsentToggleProtoId}");
    }

    private void OnPullAttempt(EntityUid uid, WGKnottedComponent comp, PullAttemptEvent args)
    {
        if (AreLinked(args.PullerUid, args.PulledUid))
            args.Cancelled = true;
    }

    private void OnJointRemoved(EntityUid uid, WGKnottedComponent comp, JointRemovedEvent args)
    {
        if (!args.Joint.ID.StartsWith(JointPrefix))
            return;

        foreach (var link in comp.Links.ToArray())
        {
            if (link.JointId == args.Joint.ID)
                Unlink(uid, link.Partner, "wg-knotting-separated-quiet", "its joint was removed");
        }
    }

    private void OnShutdown(Entity<WGKnottedComponent> ent, ref ComponentShutdown args)
    {
        foreach (var link in ent.Comp.Links.ToArray())
        {
            Unlink(ent, link.Partner, why: "one body was removed");
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<WGKnottedComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var knotted, out var xform))
        {
            foreach (var link in knotted.Links)
            {
                if (!link.Giver)
                    continue;

                if (now >= link.EndTime)
                    _toRelease.Add((uid, link.Partner, true));
                else if (TerminatingOrDeleted(link.Partner) || Transform(link.Partner).MapID != xform.MapID ||
                         !IsPresent(uid) || !IsPresent(link.Partner))
                    _toRelease.Add((uid, link.Partner, false));
            }
        }

        foreach (var (a, b, expired) in _toRelease)
        {
            Unlink(a, b, expired ? "wg-knotting-released" : "wg-knotting-separated-quiet",
                expired ? "it released on its own" : "one of them left, disconnected or changed map");
        }

        _toRelease.Clear();
    }
}
