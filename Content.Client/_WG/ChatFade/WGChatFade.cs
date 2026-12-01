using Robust.Shared.Utility;

namespace Content.Client._WG.ChatFade;

/// <summary>The timing and the arithmetic of the chat window's fade, kept apart from the controls so it can be tested.</summary>
public static class WGChatFade
{
    /// <summary>How long the cursor has to be away before the window starts to fade, in seconds.</summary>
    public const float Delay = 0.6f;

    /// <summary>How long fading out takes, and coming back, in seconds.</summary>
    public const float OutTime = 0.5f;
    public const float InTime = 0.12f;

    /// <summary>How solid the tabs, the input line and the unmatched lines stay when the whole window is faded.</summary>
    public const float FadedWindow = 0.15f;

    /// <summary>
    /// The steps the log's text fades out in. A line's colour is part of its layout, so each step lays the lines out
    /// again; the rest of the window fades every frame.
    /// </summary>
    public const int TextSteps = 3;

    /// <summary>The newest lines of the log that are faded: more than a chat window shows at once.</summary>
    public const int Tail = 150;

    /// <summary>
    /// The fade a frame later: 0 is fully shown and 1 fully faded. It rises once the cursor has been
    /// <paramref name="away"/> for <see cref="Delay"/>, and falls, faster, as soon as it is back.
    /// </summary>
    public static float Step(float progress, bool away, float awayFor, float deltaSeconds)
    {
        if (!away)
            return MathF.Max(0, progress - deltaSeconds / InTime);

        return awayFor < Delay ? progress : MathF.Min(1, progress + deltaSeconds / OutTime);
    }

    /// <summary>The background's opacity at a point of the fade, from the player's own setting down to nothing.</summary>
    public static float Background(float opacity, float progress)
    {
        return opacity * (1 - Math.Clamp(progress, 0, 1));
    }

    /// <summary>How solid the tabs and the input line are at a point of the fade.</summary>
    public static float Window(float progress)
    {
        return 1 + (FadedWindow - 1) * Math.Clamp(progress, 0, 1);
    }

    /// <summary>The step of the text fade at a point of the fade, from 0 to <see cref="TextSteps"/>.</summary>
    public static int TextLevel(float progress)
    {
        return (int) MathF.Round(Math.Clamp(progress, 0, 1) * TextSteps);
    }

    /// <summary>How solid an unmatched line's text is at a step of the text fade.</summary>
    public static float TextAlpha(int level)
    {
        return Window(Math.Clamp(level, 0, TextSteps) / (float) TextSteps);
    }

    /// <summary>
    /// A copy of a chat line with every colour in it <paramref name="ratio"/> times as solid. Scaling by a step's
    /// alpha and later by its inverse gives the line back, so nothing has to remember the original.
    /// </summary>
    public static FormattedMessage Scale(FormattedMessage message, float ratio)
    {
        var scaled = new FormattedMessage(message.Count);
        foreach (var node in message.Nodes)
        {
            if (node.Name == "color" && !node.Closing && node.Value.TryGetColor(out var color))
            {
                var faded = color.Value.WithAlpha(Math.Clamp(color.Value.A * ratio, 0, 1));
                scaled.PushTag(new MarkupNode("color", new MarkupParameter(faded), node.Attributes));
            }
            else
            {
                scaled.PushTag(node);
            }
        }

        return scaled;
    }
}
