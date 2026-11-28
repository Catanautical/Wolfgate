using System.Linq;
using Content.Shared._WG.MentorHelp;
using Content.Shared._WG.MentorObserve;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Utility;

namespace Content.Client._WG.MentorHelp;

/// <summary>Watching and critters in the Mentor Help window: the asker's prompt and controls, the mentor's buttons.</summary>
public sealed partial class MentorHelpWindow
{
    /// <summary>Ticket, kind, critter, and whether staff go without asking.</summary>
    public event Action<int, MentorVisitKind, string?, bool>? VisitRequested;
    public event Action<bool>? VisitAnswered;
    public event Action<bool>? VisitsEnded;
    public event Action? ReturnPressed;

    private readonly BoxContainer _visitBox = Column();
    private readonly RichTextLabel _visitText = new();
    private readonly BoxContainer _visitButtons = Row();
    private readonly OptionButton _critterPick = new();

    private Control BuildVisitBox()
    {
        _visitBox.AddChild(_visitText);
        _visitBox.AddChild(_visitButtons);
        _critterPick.OnItemSelected += args => _critterPick.SelectId(args.Id);
        return _visitBox;
    }

    /// <summary>The asker's side: answer a prompt, see that a mentor is watching or riding, end it.</summary>
    private void UpdateVisitBox(bool open)
    {
        var visits = _state.Visits;
        _visitButtons.RemoveAllChildren();
        _visitBox.Visible = open && (_state.VisitPrompt != null || visits.Watched || visits.CritterWithMe);
        if (!_visitBox.Visible)
            return;

        if (_state.VisitPrompt is { } prompt)
        {
            _visitText.SetMessage(FormattedMessage.FromUnformatted(prompt.Kind == MentorVisitKind.Critter
                ? Loc.GetString("wg-mentor-critter-prompt", ("animal", prompt.Animal))
                : Loc.GetString("wg-mentor-watch-prompt")));
            _visitButtons.AddChild(Button("wg-mentor-watch-allow", () => VisitAnswered?.Invoke(true)));
            _visitButtons.AddChild(Button("wg-mentor-watch-deny", () => VisitAnswered?.Invoke(false)));
            return;
        }

        _visitText.SetMessage(FormattedMessage.FromUnformatted(Loc.GetString("wg-mentor-watch-active")));
        if (visits.CritterRiding)
            _visitButtons.AddChild(Button("wg-mentor-critter-take-out", () => VisitsEnded?.Invoke(true)));

        _visitButtons.AddChild(Button("wg-mentor-watch-stop", () => VisitsEnded?.Invoke(false)));
    }

    /// <summary>What the visit buttons depend on, so the action rows are rebuilt only when it changes.</summary>
    private string VisitKey(MentorHelpTicketView ticket)
    {
        var visits = _state.Visits;
        return $"{visits.VisitingTicket}|{visits.VisitingAsGhost}|{visits.Pending.Contains(ticket.Id)}|{string.Join(",", _state.Critters.Select(c => c.Id))}";
    }

    /// <summary>
    /// The mentor's side on the selected ticket: watch, join as a critter, or go back. Staff can also go at once,
    /// without waiting for the asker.
    /// </summary>
    private void FillVisitActions(MentorHelpTicketView ticket)
    {
        _critterPick.Orphan();
        if (!ticket.ClaimedByMe && !_state.Staff)
            return;

        var visits = _state.Visits;
        if (visits.VisitingTicket == ticket.Id)
        {
            _visitActions.AddChild(Button(visits.VisitingAsGhost ? "wg-mentor-unbind" : "wg-mentor-action-return", () => ReturnPressed?.Invoke()));
            return;
        }

        if (visits.VisitingTicket != null)
            return;

        // While the asker hasn't answered, only staff's go-now buttons are offered.
        var waiting = visits.Pending.Contains(ticket.Id);
        if (waiting && !_state.Staff)
            return;

        if (!waiting)
            _visitActions.AddChild(Button("wg-mentor-watch", () => VisitRequested?.Invoke(ticket.Id, MentorVisitKind.Watch, null, false)));

        if (_state.Staff)
            _visitActions.AddChild(Button("wg-mentor-watch-force", () => VisitRequested?.Invoke(ticket.Id, MentorVisitKind.Watch, null, true)));

        if (_state.Critters.Count == 0)
            return;

        var selected = _critterPick.SelectedId;
        _critterPick.Clear();
        for (var i = 0; i < _state.Critters.Count; i++)
        {
            _critterPick.AddItem(_state.Critters[i].Name, i);
        }

        _critterPick.SelectId(selected >= 0 && selected < _state.Critters.Count ? selected : 0);
        _critterPick.ToolTip = Loc.GetString("wg-mentor-critter-pick");
        _visitActions.AddChild(_critterPick);
        if (!waiting)
            _visitActions.AddChild(Button("wg-mentor-critter", () => RequestCritter(ticket.Id, false)));

        if (_state.Staff)
            _visitActions.AddChild(Button("wg-mentor-critter-force", () => RequestCritter(ticket.Id, true)));
    }

    /// <summary>Asks to join as the picked critter, if the list still has it.</summary>
    private void RequestCritter(int ticket, bool force)
    {
        var index = _critterPick.SelectedId;
        if (index < 0 || index >= _state.Critters.Count)
            return;

        VisitRequested?.Invoke(ticket, MentorVisitKind.Critter, _state.Critters[index].Id, force);
    }
}
