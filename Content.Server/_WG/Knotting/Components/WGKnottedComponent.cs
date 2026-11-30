namespace Content.Server._WG.Knotting.Components;

/// <summary>Every knot this entity is part of. Both partners hold a matching link.</summary>
[RegisterComponent]
public sealed partial class WGKnottedComponent : Component
{
    [ViewVariables]
    public List<WGKnotLink> Links = new();
}

/// <summary>One side of a knot between two entities.</summary>
public sealed class WGKnotLink
{
    /// <summary>The other entity of the knot.</summary>
    [ViewVariables]
    public EntityUid Partner;

    /// <summary>The knot's id, unique for the round and shared by both sides.</summary>
    [ViewVariables]
    public int Id;

    /// <summary>Whether this side is the giver, whose body holds the joint.</summary>
    [ViewVariables]
    public bool Giver;

    /// <summary>The distance joint's id, on the giver's body.</summary>
    [ViewVariables]
    public string JointId = string.Empty;

    /// <summary>When the knot releases on its own, with no damage.</summary>
    [ViewVariables]
    public TimeSpan EndTime;

    /// <summary>When this side last told the partner it is pulling free.</summary>
    [ViewVariables]
    public TimeSpan PartnerToldAt = TimeSpan.MinValue;
}
