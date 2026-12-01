using System.Numerics;
using Robust.Client.UserInterface;

namespace Content.Client._WG.ChatTabs;

/// <summary>
/// Holds the row of tab buttons at their own height and clips it to the width it is given, scrolled sideways when the
/// tabs don't all fit. It lays the row out once per pass, at one size, so the tabs sit still from the first frame.
/// </summary>
public sealed class ChatTabStrip : Control
{
    /// <summary>How far one notch of the mouse wheel scrolls the row, in UI pixels.</summary>
    private const float WheelStep = 40;

    private readonly Control _row;
    private float _offset;

    public ChatTabStrip(Control row)
    {
        _row = row;
        RectClipContent = true;
        MouseFilter = MouseFilterMode.Pass;
        AddChild(row);
    }

    /// <summary>How far the row is scrolled from its start, in UI pixels.</summary>
    public float Offset => _offset;

    /// <summary>Whether the row is wider than the room it has.</summary>
    public bool Overflows => _row.DesiredSize.X > Size.X;

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        _row.Measure(new Vector2(float.PositiveInfinity, availableSize.Y));

        // As tall as the tabs and as narrow as it is made: the row scrolls rather than widening the chat box.
        return new Vector2(0, _row.DesiredSize.Y);
    }

    protected override Vector2 ArrangeOverride(Vector2 finalSize)
    {
        var width = MathF.Max(_row.DesiredSize.X, finalSize.X);
        _offset = Math.Clamp(_offset, 0, width - finalSize.X);

        // Whole pixels, so the labels don't shimmer between two as the row scrolls.
        _row.Arrange(UIBox2.FromDimensions(new Vector2(-MathF.Round(_offset), 0), new Vector2(width, finalSize.Y)));
        return finalSize;
    }

    /// <summary>Scrolls as little as it takes to show the row from <paramref name="left"/> to <paramref name="right"/>.</summary>
    public void ScrollIntoView(float left, float right)
    {
        var offset = _offset;
        if (left < offset)
            offset = left;
        else if (right > offset + Size.X)
            offset = right - Size.X;

        SetOffset(offset);
    }

    private void SetOffset(float offset)
    {
        if (offset == _offset)
            return;

        _offset = offset;
        InvalidateArrange();
    }

    protected override void MouseWheel(GUIMouseWheelEventArgs args)
    {
        base.MouseWheel(args);

        if (!Overflows)
            return;

        var delta = args.Delta.X != 0 ? args.Delta.X : -args.Delta.Y;
        SetOffset(_offset + delta * WheelStep);
        args.Handle();
    }
}
