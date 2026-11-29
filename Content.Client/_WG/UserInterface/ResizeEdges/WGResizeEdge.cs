using System.Numerics;
using Robust.Client.UserInterface;
using Robust.Shared.Input;
using Robust.Shared.Maths;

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

    /// <summary>How far from a corner the diagonal cursor reaches, matching the windows' own drag margin.</summary>
    private const float CornerReach = 7;

    private readonly DirectionFlag _edges;
    private readonly Func<bool>? _enabled;
    private Control? _parent;
    private bool _pressed;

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

    // A window closed mid-drag never sends the release.
    protected override void ExitedTree()
    {
        _pressed = false;
        base.ExitedTree();
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);
        if (args.Function == EngineKeyFunctions.UIClick)
            _pressed = true;
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);
        if (args.Function == EngineKeyFunctions.UIClick)
            _pressed = false;
    }

    // The shape is set here on every move, not copied from the parent a frame later, so it never shows a stale one.
    // During a drag it stays as it was pressed.
    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        if (!_pressed && Parent is { } parent)
            DefaultCursorShape = ShapeAt(_edges, args.RelativePosition + Position, parent.Size);
    }

    /// <summary>
    /// The resize cursor at a point on the strip, in the parent's coordinates. Near a corner, within the windows' own
    /// 7-pixel margin, it takes the diagonal, as their drag code does.
    /// </summary>
    public static CursorShape ShapeAt(DirectionFlag edges, Vector2 p, Vector2 size)
    {
        var west = (edges & DirectionFlag.West) != 0 && p.X < Inside;
        var east = !west && (edges & DirectionFlag.East) != 0 && p.X > size.X - Inside;
        var north = (edges & DirectionFlag.North) != 0 && p.Y < Inside;
        var south = !north && (edges & DirectionFlag.South) != 0 && p.Y > size.Y - Inside;

        if (west || east)
        {
            north |= (edges & DirectionFlag.North) != 0 && p.Y < CornerReach;
            south |= !north && (edges & DirectionFlag.South) != 0 && p.Y > size.Y - CornerReach;
        }

        if (north || south)
        {
            west |= (edges & DirectionFlag.West) != 0 && p.X < CornerReach;
            east |= !west && (edges & DirectionFlag.East) != 0 && p.X > size.X - CornerReach;
        }

        if ((north || south) && (west || east))
            return north == west ? CursorShape.NWSEResize : CursorShape.NESWResize;
        if (north || south)
            return CursorShape.VResize;
        return west || east ? CursorShape.HResize : CursorShape.Arrow;
    }
}
