using System.Numerics;
using Robust.Client.UserInterface;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Content.Client._WG.UserInterface.ResizeEdges;

/// <summary>
/// An invisible strip along some edges of its parent, on top of the parent's children and a few pixels past its frame.
/// Presses and moves on it pass through to the parent, so the parent's own resize grab is easy to catch.
/// </summary>
public sealed class WGResizeEdge : Control
{
    /// <summary>How far inside the parent's frame the strip reaches, in virtual pixels.</summary>
    public const float Inside = 3;

    /// <summary>How far outside the parent's frame the strip reaches, in virtual pixels.</summary>
    public const float Outside = 6;

    private readonly DirectionFlag _edges;
    private readonly Func<bool>? _enabled;
    private Control? _parent;

    /// <param name="edges">The parent's edges the strip covers.</param>
    /// <param name="enabled">Whether the parent can be resized right now; always, if null.</param>
    public WGResizeEdge(DirectionFlag edges, Func<bool>? enabled = null)
    {
        _edges = edges;
        _enabled = enabled;
        MouseFilter = MouseFilterMode.Pass;
    }

    // Tracked from parenting rather than tree entry, so children a parent adds before it is shown can't cover the strip.
    protected override void Parented(Control newParent)
    {
        base.Parented(newParent);
        _parent = newParent;
        _parent.OnChildAdded += OnSiblingAdded;
    }

    protected override void Deparented()
    {
        if (_parent != null)
            _parent.OnChildAdded -= OnSiblingAdded;
        _parent = null;
        base.Deparented();
    }

    // A child added later would otherwise cover the strip; overlays that ignore the mouse can stay above it.
    private void OnSiblingAdded(Control child)
    {
        if (child != this && child.MouseFilter != MouseFilterMode.Ignore && Parent != null)
            SetPositionLast();
    }

    protected override bool HasPoint(Vector2 point)
    {
        if (Parent is not { } parent || _enabled?.Invoke() == false)
            return false;

        var p = point + Position;
        var size = parent.Size;
        if (p.X < -Outside || p.Y < -Outside || p.X > size.X + Outside || p.Y > size.Y + Outside)
            return false;

        return (_edges & DirectionFlag.West) != 0 && p.X < Inside
            || (_edges & DirectionFlag.East) != 0 && p.X > size.X - Inside
            || (_edges & DirectionFlag.North) != 0 && p.Y < Inside
            || (_edges & DirectionFlag.South) != 0 && p.Y > size.Y - Inside;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);

        // The parent picks the resize cursor from the moves it gets through the strip; the cursor shown is the strip's.
        if (Parent is { } parent && DefaultCursorShape != parent.DefaultCursorShape)
            DefaultCursorShape = parent.DefaultCursorShape;
    }
}
