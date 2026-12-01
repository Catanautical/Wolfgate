using Content.Client._WG.ChatFade;
using NUnit.Framework;
using Robust.Shared.Maths;
using Robust.Shared.Utility;

namespace Content.Tests._WG.ChatFade;

/// <summary>The chat window's fade: when it starts, how far it goes, and that a faded line can be brought back.</summary>
[TestFixture]
[TestOf(typeof(WGChatFade))]
public sealed class WGChatFadeTest
{
    [Test]
    public void NothingFadesUntilTheCursorHasBeenAwayAWhile()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WGChatFade.Step(0, true, WGChatFade.Delay / 2, 0.1f), Is.Zero);
            Assert.That(WGChatFade.Step(0, true, WGChatFade.Delay, 0.1f), Is.GreaterThan(0));
            Assert.That(WGChatFade.Step(0, false, 0, 0.1f), Is.Zero);
        });
    }

    [Test]
    public void ItFadesOutSlowlyAndComesBackFast()
    {
        var progress = 0f;
        var frames = 0;
        while (progress < 1 && frames++ < 1000)
        {
            progress = WGChatFade.Step(progress, true, WGChatFade.Delay + 1, 1 / 60f);
        }

        var back = 0;
        while (progress > 0 && back++ < 1000)
        {
            progress = WGChatFade.Step(progress, false, 0, 1 / 60f);
        }

        Assert.Multiple(() =>
        {
            Assert.That(frames / 60f, Is.EqualTo(WGChatFade.OutTime).Within(0.05f));
            Assert.That(back / 60f, Is.EqualTo(WGChatFade.InTime).Within(0.05f));
            Assert.That(back, Is.LessThan(frames));
        });
    }

    [Test]
    public void TheBackgroundFadesFromThePlayersOpacityToNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WGChatFade.Background(0.8f, 0), Is.EqualTo(0.8f));
            Assert.That(WGChatFade.Background(0.8f, 0.5f), Is.EqualTo(0.4f).Within(0.0001f));
            Assert.That(WGChatFade.Background(0.8f, 1), Is.Zero);
            Assert.That(WGChatFade.Window(0), Is.EqualTo(1f));
            Assert.That(WGChatFade.Window(1), Is.EqualTo(WGChatFade.FadedWindow).Within(0.0001f));
        });
    }

    [Test]
    public void TheTextFadesInSteps()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WGChatFade.TextLevel(0), Is.Zero);
            Assert.That(WGChatFade.TextLevel(1), Is.EqualTo(WGChatFade.TextSteps));
            Assert.That(WGChatFade.TextLevel(0.5f), Is.InRange(1, WGChatFade.TextSteps - 1));
            Assert.That(WGChatFade.TextAlpha(0), Is.EqualTo(1f));
            Assert.That(WGChatFade.TextAlpha(WGChatFade.TextSteps), Is.EqualTo(WGChatFade.FadedWindow).Within(0.0001f));
            Assert.That(WGChatFade.TextAlpha(1), Is.LessThan(1f).And.GreaterThan(WGChatFade.TextAlpha(2)));
        });
    }

    [Test]
    public void AFadedLineKeepsItsWordsAndComesBack()
    {
        var line = new FormattedMessage();
        line.PushColor(Color.White);
        line.AddMarkupOrThrow("[bold]Bob[/bold] says, \"[color=#ff000080]hello[/color] there\"");
        line.Pop();

        var faded = WGChatFade.Scale(line, 0.25f);
        var back = WGChatFade.Scale(faded, 1 / 0.25f);

        Assert.Multiple(() =>
        {
            Assert.That(faded.ToString(), Is.EqualTo(line.ToString()), "Fading changed the words.");
            Assert.That(faded.Count, Is.EqualTo(line.Count));
            Assert.That(Alpha(faded, 0), Is.EqualTo(0.25f).Within(0.001f));
            Assert.That(Alpha(faded, 1), Is.EqualTo(Alpha(line, 1) * 0.25f).Within(0.001f));
            Assert.That(Alpha(back, 0), Is.EqualTo(1f).Within(0.001f));
            Assert.That(Alpha(back, 1), Is.EqualTo(Alpha(line, 1)).Within(0.001f));
        });
    }

    /// <summary>The alpha of the nth colour tag in a message.</summary>
    private static float Alpha(FormattedMessage message, int nth)
    {
        foreach (var node in message.Nodes)
        {
            if (node.Name != "color" || node.Closing || !node.Value.TryGetColor(out var color))
                continue;

            if (nth-- == 0)
                return color.Value.A;
        }

        Assert.Fail("The message has no such colour tag.");
        return 0;
    }
}
