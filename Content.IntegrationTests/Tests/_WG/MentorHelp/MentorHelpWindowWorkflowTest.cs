#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Content.Client._WG.MentorHelp;
using Content.Client.UserInterface.Controls;
using Content.IntegrationTests.Pair;
using Content.IntegrationTests.Tests._WG.CombatConsole;
using Content.Server._WG.MentorHelp;
using Content.Server._WG.Mentors;
using Content.Server.Administration.Managers;
using Content.Shared._WG.MentorHelp;
using Content.Shared._WG.Mentors;
using Content.Shared.Administration;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Localization;
using Robust.Shared.Maths;
using Robust.Shared.Player;

namespace Content.IntegrationTests.Tests._WG.MentorHelp;

/// <summary>
/// Drives the real Mentor Help window through the asker's, a mentor's and staff's workflows with real clicks, and
/// checks at every step that nothing is laid out off the window or squeezed, and that the buttons say what they do.
/// Writes what each step showed to <c>mentor-help-workflow.md</c> in the test work directory.
/// </summary>
[TestFixture]
[TestOf(typeof(MentorHelpWindow))]
public sealed class MentorHelpWindowWorkflowTest
{
    private readonly StringBuilder _report = new();
    private readonly List<string> _problems = new();

    [Test]
    public async Task AskAnswerStaffWorkflows()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true, InLobby = true });
        var server = pair.Server;
        var client = pair.Client;
        var help = server.System<WGMentorHelpSystem>();
        var mentors = server.System<WGMentorSystem>();
        var admins = server.ResolveDependency<IAdminManager>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        var loc = client.ResolveDependency<ILocalizationManager>();
        var ui = client.ResolveDependency<IUserInterfaceManager>();

        var me = server.ResolveDependency<IPlayerManager>().Sessions.Single();
        var (mentor, _) = await MentorHelpTicketTest.TwoMentors(pair);
        var asker = await MentorHelpTicketTest.FreshDummy(pair, "asker");

        await server.WaitPost(() =>
        {
            cfg.SetCVar(MentorHelpCVars.TicketCooldown, 0);
            // The test client connects locally and is made host; start it as a plain player.
            admins.DeAdmin(me);
        });
        await pair.RunTicksSync(10);

        MentorHelpWindow window = null!;
        await client.WaitPost(() => ui.GetUIController<MentorHelpUIController>().Open());
        await pair.RunTicksSync(10);
        await client.WaitPost(() => window = Find<MentorHelpWindow>(ui.WindowRoot).Single());

        // 1. A player asks.
        await Step(pair, window, "Player: the empty window", () => { });
        await client.WaitPost(() =>
        {
            LineEditWithPlaceholder(window, loc.GetString("wg-mhelp-question-placeholder"))!.Text = "How do I dock my ship?";
            Click(ButtonNamed(window, loc.GetString("wg-mhelp-send")));
        });
        await pair.RunTicksSync(10);

        MentorTicket ticket = null!;
        await server.WaitAssertion(() =>
        {
            ticket = help.GetOpenTicket(me.UserId)!;
            Assert.That(ticket, Is.Not.Null, "Ask didn't open a ticket.");
            Assert.That(help.Claim(mentor, ticket.Id));
            Assert.That(help.PostAsResponder(mentor, ticket.Id, "Open the shuttle console and pick a port."));
        });
        await pair.RunTicksSync(10);

        await Step(pair, window, "Player: a Mentor answered", () =>
        {
            var line = LabelsWithText(window, "pick a port").FirstOrDefault();
            Check(line != null && line.Height > 1, "the Mentor's reply is shown with real height in the asker's window");
            Check(ButtonNamed(window, loc.GetString("wg-mhelp-reply"), required: false) != null, "the asker's send button says Reply");
            Check(!LabelsWithText(window, loc.GetString("wg-mhelp-from-ahelp")).Any(), "no notice left over from before this question");
        });

        await server.WaitPost(() => Assert.That(help.Resolve(mentor, ticket.Id)));
        await pair.RunTicksSync(10);
        await Step(pair, window, "Player: marked answered", () =>
        {
            Check(ButtonNamed(window, loc.GetString("wg-mhelp-rate-up"), required: false) != null, "the asker can rate it");
            Check(ButtonNamed(window, loc.GetString("wg-mhelp-reopen"), required: false) != null, "the asker can reopen it");
            Check(LineEditWithPlaceholder(window, loc.GetString("wg-mhelp-reply-reopen-placeholder"), required: false) != null,
                "the asker can reply, which reopens it");
        });

        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-reopen"))));
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() => Assert.That(ticket.Closed, Is.False, "Reopen didn't reopen it."));

        // I'm done asks for a second press.
        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-end"))));
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() => Assert.That(ticket.Closed, Is.False, "One press of I'm done must not end it."));
        await Step(pair, window, "Player: I'm done, waiting for the second press", () => { });
        await pair.RunTicksSync(60);
        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-end-confirm"))));
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() => Assert.That(ticket.Closed, "The second press didn't end it."));

        // 2. I'm a Senior Mentor on duty and someone asks.
        await Run(pair, () => mentors.GrantAsync(me.UserId, MentorTier.Senior, null, MentorRows.SourceStaff));
        await MentorHelpTicketTest.WaitFor(pair, () => mentors.IsOnDuty(me.UserId), "I never went on duty.");
        MentorTicket theirs = null!;
        await server.WaitPost(() =>
        {
            Assert.That(help.Open(asker, "Where do I sell ore? I have a lot of it and the station won't take it.", "trade", false),
                Is.EqualTo(MentorHelpOpenResult.Opened));
            theirs = help.GetOpenTicket(asker.UserId)!;
        });
        await pair.RunTicksSync(10);

        await client.WaitPost(() => SelectTab(window, loc.GetString("wg-mhelp-settings-tab")));
        await Step(pair, window, "Mentor: settings page", () =>
        {
            foreach (var key in new[] { "wg-mentor-duty-toggle", "wg-mentor-duty-start-off", "wg-mentor-crown-option", "wg-mhelp-sound-option" })
            {
                Check(Find<CheckBox>(window).Any(c => c.VisibleInTree && c.Text == loc.GetString(key)), $"Settings has \"{loc.GetString(key)}\"");
            }
        });

        await client.WaitPost(() => SelectTab(window, loc.GetString("wg-mhelp-queue-title")));
        await Step(pair, window, "Mentor: the queue, nothing selected", () => { });
        await client.WaitPost(() => Click(QueueEntry(window, theirs.CharacterName)));
        await pair.RunTicksSync(5);
        await Step(pair, window, "Mentor: an unclaimed question selected", () =>
        {
            Check(ButtonNamed(window, loc.GetString("wg-mhelp-claim"), required: false) != null, "Claim is offered");
            Check(ButtonNamed(window, loc.GetString("wg-mhelp-reply"), required: false) != null, "the mentor's send button says Reply");
            Check(LabelsWithText(window, loc.GetString("wg-mhelp-canned-none")).Any(), "an empty canned list says there are none");
        });

        // A Senior Mentor adds a canned answer; it shows in a searchable list and Insert puts it in the reply.
        await Run(pair, () => server.System<WGMentorHelpCannedSystem>().SaveAsync(me,
            new MentorCannedAnswer { Title = "Selling ore", Text = "Trade stations buy ore at their ore console." }));
        await pair.RunTicksSync(10);
        await Step(pair, window, "Mentor: with a canned answer", () =>
        {
            Check(Find<OptionButton>(window).Any(o => o.VisibleInTree && o.Filterable && o.ItemCount == 1), "the canned answers list is searchable");
        });
        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-canned-insert"))));
        await client.WaitAssertion(() =>
        {
            var reply = LineEditWithPlaceholder(window, loc.GetString("wg-mhelp-reply-placeholder"))!;
            Check(reply.Text.Contains("ore console"), "Insert puts the canned answer in the reply box");
            reply.Text = string.Empty;
        });

        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-claim"))));
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() => Assert.That(theirs.Claimer, Is.EqualTo(me.UserId), "Claim didn't claim it."));
        await client.WaitPost(() =>
        {
            LineEditWithPlaceholder(window, loc.GetString("wg-mhelp-reply-placeholder"))!.Text = "Any trade station buys ore.";
            Click(ButtonNamed(window, loc.GetString("wg-mhelp-reply")));
        });
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() => Assert.That(theirs.Answered, "Reply didn't post."));
        await Step(pair, window, "Mentor: claimed and answered", () =>
        {
            Check(ButtonNamed(window, loc.GetString("wg-mhelp-unclaim"), required: false) != null, "the claimer can unclaim");
        });

        // Mark answered asks first, and holds through an update from the server.
        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-resolve"))));
        await server.WaitPost(() => help.SetTyping(asker, null, true));
        await pair.RunTicksSync(60);
        await server.WaitAssertion(() => Assert.That(theirs.Closed, Is.False, "One press of Mark answered must not close it."));
        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-resolve-confirm"))));
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() => Assert.That(theirs.CloseReason, Is.EqualTo(MentorCloseReason.Resolved), "The confirm didn't resolve it."));

        await Step(pair, window, "Mentor: a closed question they held", () =>
        {
            Check(ButtonNamed(window, loc.GetString("wg-mhelp-reopen"), required: false) != null, "the claimer can reopen it");
        });
        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-reopen"))));
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() => Assert.That(theirs.Closed, Is.False, "The mentor's reopen didn't reopen it."));

        // A mentor's own question is listed, but not answerable by them.
        await client.WaitPost(() => SelectTab(window, loc.GetString("wg-mhelp-window-title")));
        await Step(pair, window, "Mentor: their Ask tab beside the question they closed", () =>
        {
            Check(LineEditWithPlaceholder(window, loc.GetString("wg-mhelp-question-placeholder"), required: false) == null,
                "the new-question form waits behind a button while a closed question shows");
        });
        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-ask-another"))));
        await pair.RunTicksSync(3);
        await client.WaitPost(() =>
        {
            LineEditWithPlaceholder(window, loc.GetString("wg-mhelp-question-placeholder"))!.Text = "How do refits work?";
            Click(ButtonNamed(window, loc.GetString("wg-mhelp-send")));
        });
        await pair.RunTicksSync(10);
        await client.WaitPost(() =>
        {
            SelectTab(window, loc.GetString("wg-mhelp-queue-title"));
        });
        await pair.RunTicksSync(5);
        await client.WaitPost(() => Click(QueueEntry(window, loc.GetString("wg-mhelp-queue-mine"))));
        await pair.RunTicksSync(5);
        await Step(pair, window, "Mentor: their own question in the queue", () =>
        {
            Check(LabelsWithText(window, loc.GetString("wg-mhelp-mine-note")).Any(), "it says it is their own");
            Check(ButtonNamed(window, loc.GetString("wg-mhelp-claim"), required: false) == null, "they can't claim it");
            Check(ButtonNamed(window, loc.GetString("wg-mhelp-reply"), required: false) == null, "they can't answer it from the queue");
        });
        await server.WaitPost(() => help.End(me));

        // 3. Staff over a question another mentor holds.
        await server.WaitPost(() =>
        {
            admins.ReAdmin(me);
            Assert.That(help.Claim(mentor, theirs.Id) || help.TakeOver(mentor, theirs.Id, null));
        });
        await MentorHelpTicketTest.WaitFor(pair, () => help.IsStaff(me), "I never got my admin rank back.");
        await pair.RunTicksSync(10);
        await client.WaitPost(() =>
        {
            SelectTab(window, loc.GetString("wg-mhelp-queue-title"));
        });
        await pair.RunTicksSync(5);
        await client.WaitPost(() => Click(QueueEntry(window, theirs.CharacterName)));
        await pair.RunTicksSync(5);
        await Step(pair, window, "Staff: a question another mentor holds", () =>
        {
            foreach (var key in new[] { "wg-mhelp-unclaim-staff", "wg-mhelp-resolve", "wg-mhelp-escalate", "wg-mhelp-take-over", "wg-mhelp-transfer" })
            {
                Check(ButtonNamed(window, loc.GetString(key), required: false) != null, $"staff get \"{loc.GetString(key)}\"");
            }

            Check(Find<OptionButton>(window).Any(o => o.VisibleInTree && o.ItemCount > 0
                    && Enumerable.Range(0, o.ItemCount).Any(i => o.GetItemMetadata(i) as string == theirs.ClaimerName) == false
                    && Enumerable.Range(0, o.ItemCount).Any(i => o.GetItemMetadata(i) is string)),
                "Hand over offers a list of who else can take it, not whoever holds it");
        });
        await client.WaitPost(() => Click(ButtonNamed(window, loc.GetString("wg-mhelp-unclaim-staff"))));
        await pair.RunTicksSync(10);
        await server.WaitAssertion(() => Assert.That(theirs.Claimer, Is.Null, "Staff unclaim didn't let it go."));

        await client.WaitPost(() => window.Close());
        await server.WaitPost(() =>
        {
            help.End(asker);
            cfg.SetCVar(MentorHelpCVars.TicketCooldown, 30);
        });

        var path = Path.Combine(TestContext.CurrentContext.WorkDirectory, "mentor-help-workflow.md");
        await File.WriteAllTextAsync(path, _report.ToString());
        TestContext.Out.WriteLine($"Workflow report: {path}");
        TestContext.Out.WriteLine(_report.ToString());

        await MentorHelpTicketTest.RestoreLoginLocal(pair);
        await pair.CleanReturnAsync();

        Assert.That(_problems, Is.Empty, string.Join("\n", _problems));
    }

    /// <summary>Runs the checks for a step, then writes what the window shows and anything laid out badly.</summary>
    private async Task Step(TestPair pair, MentorHelpWindow window, string title, Action checks)
    {
        await pair.RunTicksSync(3);
        await pair.Client.WaitPost(() =>
        {
            _report.AppendLine($"## {title}");
            _report.AppendLine($"Window {window.Width:0}x{window.Height:0}");
            checks();
            foreach (var problem in Layout(window))
            {
                Problem($"{title}: {problem}");
            }

            foreach (var control in Find<Control>(window).Where(c => c.VisibleInTree && c.Width > 0))
            {
                var text = control switch
                {
                    ConfirmButton b => $"[{b.Text}] (confirm)",
                    Button b => $"[{b.Text}]",
                    CheckBox c => $"[{(c.Pressed ? "x" : " ")}] {c.Text}",
                    LineEdit e => $"<{(e.Text.Length > 0 ? e.Text : e.PlaceHolder)}>",
                    OptionButton o => $"[dropdown, {o.ItemCount} items{(o.Filterable ? ", searchable" : "")}]",
                    Label l when !string.IsNullOrWhiteSpace(l.Text) && l.Parent is not Button => l.Text,
                    RichTextLabel r when r.GetMessage() is { Length: > 0 } m => m.Length > 140 ? m[..140] + "…" : m,
                    _ => null,
                };

                if (text != null)
                    _report.AppendLine($"- {text} @ {Rect(control, window)}");
            }

            _report.AppendLine();
        });
    }

    private void Check(bool ok, string what)
    {
        _report.AppendLine(ok ? $"OK: {what}" : $"FAIL: {what}");
        if (!ok)
            Problem(what);
    }

    private void Problem(string text)
    {
        if (!_problems.Contains(text))
            _problems.Add(text);
    }

    /// <summary>Visible controls that stick out of the window, and buttons too narrow for their text.</summary>
    private static IEnumerable<string> Layout(MentorHelpWindow window)
    {
        var bounds = UIBox2.FromDimensions(window.GlobalPosition, window.Size);
        foreach (var control in Find<Control>(window).Where(c => c.VisibleInTree && c.Width > 0))
        {
            // Inside a scroll area, being past the bottom is scrolling, not overflow; past the sides still is.
            var box = UIBox2.FromDimensions(control.GlobalPosition, control.Size);
            var bottom = !InScroll(control, window) && box.Bottom > bounds.Bottom + 1;
            if (box.Right > bounds.Right + 1 || box.Left < bounds.Left - 1 || bottom)
                yield return $"{Describe(control)} sticks out of the window at {Rect(control, window)}";

            if (control is Button { ClipText: false } button && button.Label.Text is { Length: > 0 }
                && button.Label.DesiredSize.X > button.Label.Width + 1)
            {
                yield return $"{Describe(control)} is squeezed to {button.Width:0} px";
            }

            // A plain label doesn't wrap: wider text than its box is cut off, unless it clips on purpose.
            if (control is Label { ClipText: false } label && label.Parent is not Button && label.Text is { Length: > 0 }
                && label.DesiredSize.X > label.Width + 1)
            {
                yield return $"{Describe(control)} is cut off at {label.Width:0} px";
            }
        }
    }

    private static bool InScroll(Control control, Control root)
    {
        for (var parent = control.Parent; parent != null && parent != root; parent = parent.Parent)
        {
            if (parent is ScrollContainer)
                return true;
        }

        return false;
    }

    private static string Describe(Control control)
    {
        return control switch
        {
            Button b => $"button \"{b.Text}\"",
            CheckBox c => $"tick box \"{c.Text}\"",
            Label l => $"label \"{l.Text}\"",
            LineEdit e => $"text box \"{e.PlaceHolder}\"",
            _ => control.GetType().Name,
        };
    }

    private static string Rect(Control control, Control window)
    {
        var at = control.GlobalPosition - window.GlobalPosition;
        return $"{at.X:0},{at.Y:0} {control.Width:0}x{control.Height:0}";
    }

    /// <summary>Clicks a button <see cref="ButtonNamed"/> found; it has already failed the test when the button is missing.</summary>
    private static void Click(BaseButton? button)
    {
        Assert.That(button, Is.Not.Null);
        WGButtonTestInput.Click(button!);
    }

    private static void SelectTab(MentorHelpWindow window, string title)
    {
        var tabs = Find<TabContainer>(window).First();
        for (var i = 0; i < tabs.ChildCount; i++)
        {
            if (TabContainer.GetTabTitle(tabs.GetChild(i)) == title)
            {
                tabs.CurrentTab = i;
                return;
            }
        }

        Assert.Fail($"No tab \"{title}\".");
    }

    private static Button? ButtonNamed(Control root, string text, bool required = true)
    {
        var found = Find<Button>(root).FirstOrDefault(b => b.VisibleInTree && b.Text == text);
        if (required)
            Assert.That(found, Is.Not.Null, $"No visible button \"{text}\".");

        return found;
    }

    private static LineEdit? LineEditWithPlaceholder(Control root, string placeholder, bool required = true)
    {
        var found = Find<LineEdit>(root).FirstOrDefault(e => e.VisibleInTree && e.PlaceHolder == placeholder);
        if (required)
            Assert.That(found, Is.Not.Null, $"No visible text box \"{placeholder}\".");

        return found;
    }

    /// <summary>Visible labels and rich text labels showing the text.</summary>
    private static IEnumerable<Control> LabelsWithText(Control root, string text)
    {
        return Find<Label>(root).Where(l => l.VisibleInTree && l.Text?.Contains(text) == true)
            .Concat<Control>(Find<RichTextLabel>(root).Where(l => l.VisibleInTree && l.GetMessage()?.Contains(text) == true));
    }

    /// <summary>The queue entry whose first line contains the text.</summary>
    private static ContainerButton QueueEntry(Control root, string text)
    {
        var found = Find<ContainerButton>(root).FirstOrDefault(b => b is not Button && b.VisibleInTree
            && Find<Label>(b).Any(l => l.Text?.Contains(text) == true));
        Assert.That(found, Is.Not.Null, $"No queue entry for \"{text}\".");
        return found!;
    }

    private static IEnumerable<T> Find<T>(Control root) where T : Control
    {
        foreach (var child in root.Children)
        {
            if (child is T match)
                yield return match;

            foreach (var inner in Find<T>(child))
            {
                yield return inner;
            }
        }
    }

    private static async Task Run(TestPair pair, Func<Task> start)
    {
        await MentorHelpTicketTest.Run(pair, async () =>
        {
            await start();
            return true;
        });
    }
}
