using System.Linq;
using System.Numerics;
using Content.Client.UserInterface.Controls;
using Content.Client.UserInterface.Systems.Guidebook;
using Content.Client._WG.Mentors;
using Content.Client._WG.ShipAdmin;
using Content.Shared._WG.MentorHelp;
using Content.Shared._WG.MentorObserve;
using Content.Shared._WG.Mentors;
using Content.Shared.Guidebook;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client._WG.MentorHelp;

/// <summary>Everything the Mentor Help window shows, rebuilt from the client systems on each change.</summary>
public sealed class MentorHelpWindowState
{
    public MentorHelpPlayerTicket? Own;
    public bool Responder;
    public bool Staff;
    public bool IsMentor;
    public bool OnDuty;
    public bool StartOffDuty;
    public bool ShowCrown;
    public int MentorsOnDuty;
    public IEnumerable<MentorHelpTicketView> Tickets = Array.Empty<MentorHelpTicketView>();
    public IReadOnlyList<MentorCannedAnswer> Canned = Array.Empty<MentorCannedAnswer>();
    public bool CanEditCanned;
    public bool Sound;
    public MentorTier Tier;

    /// <summary>Watching and critters: the prompt waiting for this player, and where their visits stand.</summary>
    public WGMentorVisitPromptEvent? VisitPrompt;
    public WGMentorVisitStateEvent Visits = new();

    /// <summary>The critters this mentor may join as, by prototype id and name; empty when they may not.</summary>
    public List<(string Id, string Name)> Critters = new();
}

/// <summary>
/// The Mentor Help window: the player's own question (ask, reply, end, rate, reopen), for responders the queue of
/// open questions with the actions on the selected one, and a settings page.
/// </summary>
public sealed partial class MentorHelpWindow : DefaultWindow
{
    public event Action<string, string?, bool>? OpenPressed;
    public event Action<int?, string>? PostPressed;
    public event Action<int, MentorHelpAction, string?, string?>? ActionPressed;
    public event Action<MentorHelpPlayerAction, bool, string?>? PlayerActionPressed;
    public event Action? AskStaffPressed;
    public event Action<bool>? DutyToggled;
    public event Action<bool>? StartOffDutyToggled;
    public event Action<bool>? CrownToggled;
    public event Action<bool>? SoundToggled;
    public event Action<int?, bool>? TypingChanged;
    public event Action<MentorCannedAnswer>? CannedSaved;
    public event Action<int>? CannedDeleted;

    private const int AskTab = 0;
    private const int QueueTab = 1;
    private const int BoardTab = 2;
    private const int ApplicationsTab = 3;
    private const int SettingsTab = 4;

    /// <summary>How long a confirm button waits for its second press.</summary>
    private static readonly TimeSpan ConfirmTime = TimeSpan.FromSeconds(4);

    private readonly IPrototypeManager _prototypes;
    private readonly IUserInterfaceManager _ui;

    private readonly Label _onDuty = new();
    private readonly TabContainer _tabs = new() { VerticalExpand = true };
    private readonly Label _notice = new() { FontColorOverride = Color.Khaki };
    private readonly MentorBoardControl _board = new() { VerticalExpand = true };
    private readonly MentorApplicationsControl _applications = new() { VerticalExpand = true };

    // The player's side.
    private readonly BoxContainer _form = Column();
    private readonly Button _newQuestion = new();
    private bool _askAnother;
    private readonly WGShipAdminDropdown _topic = new() { HorizontalExpand = true };
    private readonly CheckBox _secret = new();
    private readonly LineEdit _question = new() { HorizontalExpand = true };
    private readonly BoxContainer _suggestions = Column();
    private readonly BoxContainer _noneOnDuty = Column();
    private readonly BoxContainer _ownBox = Column();
    private readonly RichTextLabel _ownStatus = new();
    private readonly BoxContainer _ownLines = Column();
    private readonly BoxContainer _ownReplyRow = Row();
    private readonly LineEdit _ownReply = new() { HorizontalExpand = true };
    private readonly WrapContainer _ownActions = Wrap();
    private readonly ConfirmButton _end = new();
    private readonly Button _ownStaff = new();
    private readonly BoxContainer _rateBox = Column();
    private readonly LineEdit _rateComment = new() { HorizontalExpand = true };
    private readonly BoxContainer _reopenBox = Row();
    private readonly Label _reopenHint = new();
    private readonly ConfirmButton _report = new();

    // The settings page.
    private readonly CheckBox _duty = new();
    private readonly CheckBox _startOff = new();
    private readonly CheckBox _crown = new();
    private readonly CheckBox _sound = new();

    // The responder's side.
    private readonly Label _staffMode = new();
    private readonly Label _offDuty = new() { FontColorOverride = Color.Gray };
    private readonly BoxContainer _tools = Column();
    private readonly LineEdit _guideSearch = new() { HorizontalExpand = true };
    private readonly WrapContainer _guideResults = Wrap();
    private readonly WGShipAdminDropdown _cannedPick = new() { HorizontalExpand = true, MinWidth = 160 };
    private readonly Button _cannedInsert = new();
    private readonly Label _cannedNone = new() { HorizontalExpand = true, FontColorOverride = Color.Gray };
    private readonly Button _cannedEdit = new();
    private readonly BoxContainer _cannedEditor = Column();
    private readonly LineEdit _cannedTitle = new() { HorizontalExpand = true };
    private readonly LineEdit _cannedText = new() { HorizontalExpand = true };
    private readonly LineEdit _cannedGuide = new() { HorizontalExpand = true };
    // The answer picked in the list, and the one the editor saves to (0 for a new answer); both by id.
    private int _cannedSelected;
    private int _cannedEditing;
    private string? _cannedKey;
    private bool _ownTyping;
    private int? _typingTicket;
    private readonly Dictionary<int, string> _drafts = new();
    private readonly BoxContainer _queue = Column();
    private string? _queueKey;
    private readonly RichTextLabel _ticketHeader = new();
    private readonly BoxContainer _ticketLines = Column();
    private readonly RichTextLabel _mineNote = new();
    private readonly RichTextLabel _pickHint = new();
    private readonly WrapContainer _ticketActions = Wrap();
    private readonly WrapContainer _visitActions = Wrap();
    private string? _actionsKey;
    private readonly BoxContainer _takeOverRow = Row();
    private readonly LineEdit _note = new() { HorizontalExpand = true };
    private readonly BoxContainer _transferRow = Row();
    private readonly WGShipAdminDropdown _handTo = new() { HorizontalExpand = true };
    private readonly Button _handToButton = new();
    private readonly Label _handToNone = new() { HorizontalExpand = true, FontColorOverride = Color.Gray };
    private readonly BoxContainer _ticketReplyRow = Row();
    private readonly LineEdit _ticketReply = new() { HorizontalExpand = true };

    private int? _selected;
    private MentorHelpWindowState _state = new();

    public MentorHelpWindow()
    {
        _prototypes = IoCManager.Resolve<IPrototypeManager>();
        _ui = IoCManager.Resolve<IUserInterfaceManager>();
        Title = Loc.GetString("wg-mhelp-window-title");
        MinSize = new Vector2(640, 520);
        SetSize = new Vector2(880, 660);

        var root = Column();
        root.Margin = new Thickness(6);
        root.VerticalExpand = true;
        root.HorizontalExpand = true;
        root.AddChild(_onDuty);
        root.AddChild(_tabs);
        root.AddChild(_notice);
        Contents.AddChild(root);

        _tabs.AddChild(BuildAsk());
        _tabs.AddChild(BuildQueue());
        _tabs.AddChild(_board);
        _tabs.AddChild(_applications);
        _tabs.AddChild(BuildSettings());
        _tabs.SetTabTitle(AskTab, Loc.GetString("wg-mhelp-window-title"));
        _tabs.SetTabTitle(QueueTab, Loc.GetString("wg-mhelp-queue-title"));
        _tabs.SetTabTitle(BoardTab, Loc.GetString("wg-mentor-board-tab"));
        _tabs.SetTabTitle(ApplicationsTab, Loc.GetString("wg-mentor-tab-applications"));
        _tabs.SetTabTitle(SettingsTab, Loc.GetString("wg-mhelp-settings-tab"));
        _tabs.OnTabChanged += tab =>
        {
            if (tab == BoardTab)
                _board.Request();
            else if (tab == ApplicationsTab)
                _applications.Request();
        };
    }

    /// <summary>
    /// Fills the question box, as when a how-to question comes over from the ahelp; the reply box instead when the
    /// player already has an open question, since the question box is hidden then.
    /// </summary>
    public void SetQuestion(string text)
    {
        if (_state.Own is { Status: not MentorTicketStatus.Closed })
        {
            _ownReply.Text = text;
        }
        else
        {
            _question.Text = text;
            _askAnother = true;
            UpdateOwn();
        }

        _tabs.CurrentTab = AskTab;
    }

    /// <summary>Shows a notice from the server under the tabs.</summary>
    public void ShowNotice(string text)
    {
        _notice.Text = text;
    }

    public void SetState(MentorHelpWindowState state)
    {
        // A notice about an earlier question goes once a new one is asked.
        if (state.Own != null && state.Own.Id != _state.Own?.Id)
            _notice.Text = string.Empty;

        _state = state;
        _onDuty.Text = Loc.GetString("wg-mhelp-on-duty", ("count", state.MentorsOnDuty));

        UpdateOwn();

        var showQueue = state.Responder || state.IsMentor;
        _tabs.SetTabVisible(QueueTab, showQueue);
        _tabs.SetTabVisible(BoardTab, state.IsMentor || state.Staff);
        _tabs.SetTabVisible(ApplicationsTab, state.IsMentor && state.Tier == MentorTier.Senior);
        _tabs.SetTabVisible(SettingsTab, state.IsMentor || state.Responder);
        if (!_tabs.GetTabVisible(_tabs.CurrentTab))
            _tabs.CurrentTab = AskTab;

        UpdateSettings();
        UpdateQueue();
    }

    #region Building

    private Control BuildAsk()
    {
        var page = Column();
        page.Margin = new Thickness(4);
        page.VerticalExpand = true;

        var intro = new RichTextLabel();
        intro.SetMessage(Loc.GetString("wg-mhelp-intro"));
        page.AddChild(intro);

        // The form for a new question.
        var topicRow = Row();
        topicRow.AddChild(new Label { Text = Loc.GetString("wg-mhelp-topic-label"), MinWidth = 80 });
        for (var i = 0; i < MentorHelpTopics.All.Length; i++)
        {
            _topic.AddItem(Loc.GetString($"wg-mhelp-topic-{MentorHelpTopics.All[i]}"), i);
        }

        _topic.SelectId(MentorHelpTopics.All.Length - 1);
        topicRow.AddChild(_topic);
        _form.AddChild(topicRow);

        _secret.Text = Loc.GetString("wg-mhelp-secret-box");
        _secret.ToolTip = Loc.GetString("wg-mhelp-secret-hint");
        _form.AddChild(_secret);

        var askRow = Row();
        _question.PlaceHolder = Loc.GetString("wg-mhelp-question-placeholder");
        _question.OnTextEntered += _ => Ask();
        _question.OnTextChanged += _ => UpdateSuggestions();
        askRow.AddChild(_question);
        askRow.AddChild(Button("wg-mhelp-send", Ask));
        _form.AddChild(askRow);
        _form.AddChild(_suggestions);

        var none = new RichTextLabel();
        none.SetMessage(Loc.GetString("wg-mhelp-none-on-duty"));
        _noneOnDuty.AddChild(none);
        _noneOnDuty.AddChild(Button("wg-mhelp-ask-staff", () => AskStaffPressed?.Invoke()));
        _form.AddChild(_noneOnDuty);
        page.AddChild(_form);

        _newQuestion.Text = Loc.GetString("wg-mhelp-ask-another");
        _newQuestion.HorizontalAlignment = HAlignment.Left;
        _newQuestion.OnPressed += _ =>
        {
            _askAnother = true;
            UpdateOwn();
        };
        page.AddChild(_newQuestion);

        // The open or just-closed ticket; its conversation takes the rest of the page.
        _ownBox.VerticalExpand = true;
        _ownBox.AddChild(_ownStatus);
        _ownBox.AddChild(Scroll(_ownLines));

        _ownReply.PlaceHolder = Loc.GetString("wg-mhelp-reply-placeholder");
        _ownReply.OnTextEntered += _ => ReplyOwn();
        _ownReply.OnTextChanged += args => SetOwnTyping(args.Text.Length > 0);
        _ownReplyRow.AddChild(_ownReply);
        _ownReplyRow.AddChild(Button("wg-mhelp-reply", ReplyOwn));
        _ownBox.AddChild(_ownReplyRow);

        _end.Text = Loc.GetString("wg-mhelp-end");
        _end.ConfirmationText = Loc.GetString("wg-mhelp-end-confirm");
        _end.ResetTime = ConfirmTime;
        _end.OnPressed += _ => PlayerActionPressed?.Invoke(MentorHelpPlayerAction.End, false, null);
        _ownActions.AddChild(_end);

        _report.Text = Loc.GetString("wg-mhelp-report");
        _report.ConfirmationText = Loc.GetString("wg-mhelp-report-confirm");
        _report.ResetTime = ConfirmTime;
        _report.OnPressed += _ => PlayerActionPressed?.Invoke(MentorHelpPlayerAction.Report, false, null);
        _ownActions.AddChild(_report);
        _ownStaff.Text = Loc.GetString("wg-mhelp-ask-staff");
        _ownStaff.OnPressed += _ => AskStaffPressed?.Invoke();
        _ownActions.AddChild(_ownStaff);
        _ownBox.AddChild(_ownActions);

        var rateRow = Row();
        rateRow.AddChild(Button("wg-mhelp-rate-up", () => Rate(true)));
        rateRow.AddChild(Button("wg-mhelp-rate-down", () => Rate(false)));
        _rateComment.PlaceHolder = Loc.GetString("wg-mhelp-rate-comment");
        _rateBox.AddChild(rateRow);
        _rateBox.AddChild(_rateComment);
        _ownBox.AddChild(_rateBox);

        _reopenBox.AddChild(Button("wg-mhelp-reopen", () => PlayerActionPressed?.Invoke(MentorHelpPlayerAction.Reopen, false, null)));
        _reopenBox.AddChild(_reopenHint);
        _ownBox.AddChild(_reopenBox);

        _ownBox.AddChild(BuildVisitBox());
        page.AddChild(_ownBox);
        return page;
    }

    private Control BuildSettings()
    {
        var page = Column();
        page.Margin = new Thickness(8);

        _duty.Text = Loc.GetString("wg-mentor-duty-toggle");
        _duty.OnToggled += args => DutyToggled?.Invoke(args.Pressed);
        _startOff.Text = Loc.GetString("wg-mentor-duty-start-off");
        _startOff.OnToggled += args => StartOffDutyToggled?.Invoke(args.Pressed);
        _crown.Text = Loc.GetString("wg-mentor-crown-option");
        _crown.OnToggled += args => CrownToggled?.Invoke(args.Pressed);
        _sound.Text = Loc.GetString("wg-mhelp-sound-option");
        _sound.OnToggled += args => SoundToggled?.Invoke(args.Pressed);

        page.AddChild(_duty);
        page.AddChild(_startOff);
        page.AddChild(_crown);
        page.AddChild(_sound);
        return page;
    }

    private Control BuildQueue()
    {
        var page = Column();
        page.Margin = new Thickness(4);
        page.VerticalExpand = true;

        _staffMode.Text = Loc.GetString("wg-mhelp-mode-staff");
        page.AddChild(_staffMode);
        _offDuty.Text = Loc.GetString("wg-mhelp-off-duty-hint");
        page.AddChild(_offDuty);

        var split = new SplitContainer
        {
            Orientation = SplitContainer.SplitOrientation.Horizontal,
            VerticalExpand = true,
            HorizontalExpand = true,
            ResizeMode = SplitContainer.SplitResizeMode.RespectChildrenMinSize,
        };

        var list = Scroll(_queue);
        list.MinWidth = 180;
        list.SizeFlagsStretchRatio = 1;
        split.AddChild(list);

        // The conversation above, everything to act with below; the reader can drag the line between them, and the
        // lower part scrolls, so neither is ever squeezed to nothing.
        var detailSplit = new SplitContainer
        {
            Orientation = SplitContainer.SplitOrientation.Vertical,
            HorizontalExpand = true,
            VerticalExpand = true,
            MinWidth = 320,
            SizeFlagsStretchRatio = 2.4f,
        };

        var conversation = Column();
        conversation.VerticalExpand = true;
        conversation.MinHeight = 120;
        conversation.SizeFlagsStretchRatio = 1.4f;
        _pickHint.SetMessage(FormattedMessage.FromUnformatted(Loc.GetString("wg-mhelp-pick-hint")), Color.Gray);
        conversation.AddChild(_pickHint);
        conversation.AddChild(_ticketHeader);
        conversation.AddChild(Scroll(_ticketLines));
        detailSplit.AddChild(conversation);

        var detail = Column();
        detail.HorizontalExpand = true;
        detail.Margin = new Thickness(0, 0, 4, 0);
        var lower = Scroll(detail);
        lower.MinHeight = 120;
        lower.SizeFlagsStretchRatio = 1;
        detailSplit.AddChild(lower);

        detail.AddChild(_mineNote);
        _mineNote.SetMessage(FormattedMessage.FromUnformatted(Loc.GetString("wg-mhelp-mine-note")), Color.Gray);

        // The reply box sits right under the conversation it answers.
        _ticketReply.PlaceHolder = Loc.GetString("wg-mhelp-reply-placeholder");
        _ticketReply.OnTextEntered += _ => ReplyTicket();
        _ticketReply.OnTextChanged += args => SetTicketTyping(args.Text.Length > 0);
        _ticketReplyRow.AddChild(_ticketReply);
        _ticketReplyRow.AddChild(Button("wg-mhelp-reply", ReplyTicket));
        detail.AddChild(_ticketReplyRow);

        detail.AddChild(_ticketActions);
        detail.AddChild(_visitActions);

        _note.PlaceHolder = Loc.GetString("wg-mhelp-take-over-note");
        _takeOverRow.AddChild(_note);
        _takeOverRow.AddChild(Button("wg-mhelp-take-over", () =>
        {
            if (SelectedTicket() is { } ticket)
                Act(ticket, MentorHelpAction.TakeOver, note: _note.Text);
        }));
        detail.AddChild(_takeOverRow);

        // Hand it on: a pick of who else may answer it, as the server lists them; nobody to pick says so.
        _transferRow.AddChild(new Label { Text = Loc.GetString("wg-mhelp-transfer-label") });
        _transferRow.AddChild(_handTo);
        _handToNone.Text = Loc.GetString("wg-mhelp-transfer-none");
        _transferRow.AddChild(_handToNone);
        _handToButton.Text = Loc.GetString("wg-mhelp-transfer");
        _handToButton.OnPressed += _ =>
        {
            if (SelectedTicket() is { } ticket && _handTo.ItemCount > 0 && _handTo.SelectedMetadata is string target)
                Act(ticket, MentorHelpAction.Transfer, target: target);
        };
        _transferRow.AddChild(_handToButton);
        detail.AddChild(_transferRow);

        detail.AddChild(BuildTools());

        split.AddChild(detailSplit);
        page.AddChild(split);
        return page;
    }

    /// <summary>The responder's tools under a ticket: link a guidebook page, insert or edit a canned answer.</summary>
    private Control BuildTools()
    {
        _guideSearch.PlaceHolder = Loc.GetString("wg-mhelp-guide-link");
        _guideSearch.OnTextChanged += _ => UpdateGuideResults();
        _tools.AddChild(_guideSearch);
        _tools.AddChild(_guideResults);

        var cannedRow = Row();
        cannedRow.AddChild(new Label { Text = Loc.GetString("wg-mhelp-canned") });
        _cannedPick.OnItemSelected += args =>
        {
            _cannedSelected = args.Id;
            FillCannedEditor();
        };
        cannedRow.AddChild(_cannedPick);
        cannedRow.AddChild(_cannedNone);
        _cannedNone.Text = Loc.GetString("wg-mhelp-canned-none");
        _cannedInsert.Text = Loc.GetString("wg-mhelp-canned-insert");
        _cannedInsert.OnPressed += _ => InsertCanned();
        cannedRow.AddChild(_cannedInsert);
        _cannedEdit.Text = Loc.GetString("wg-mhelp-canned-edit");
        _cannedEdit.ToggleMode = true;
        _cannedEdit.OnToggled += args =>
        {
            _cannedEditor.Visible = args.Pressed;
            FillCannedEditor();
        };
        cannedRow.AddChild(_cannedEdit);
        _tools.AddChild(cannedRow);

        _cannedTitle.PlaceHolder = Loc.GetString("wg-mhelp-canned-title");
        _cannedText.PlaceHolder = Loc.GetString("wg-mhelp-canned-text");
        _cannedGuide.PlaceHolder = Loc.GetString("wg-mhelp-canned-guide");
        _cannedEditor.AddChild(_cannedTitle);
        _cannedEditor.AddChild(_cannedText);
        _cannedEditor.AddChild(_cannedGuide);
        var editRow = Row();
        editRow.AddChild(Button("wg-mhelp-canned-new", () =>
        {
            _cannedEditing = 0;
            _cannedTitle.Text = string.Empty;
            _cannedText.Text = string.Empty;
            _cannedGuide.Text = string.Empty;
        }));
        editRow.AddChild(Button("wg-mhelp-canned-save", SaveCanned));
        var delete = new ConfirmButton
        {
            Text = Loc.GetString("wg-mhelp-canned-delete"),
            ConfirmationText = Loc.GetString("wg-mhelp-canned-delete-confirm"),
            ResetTime = ConfirmTime,
        };
        delete.OnPressed += _ =>
        {
            if (_cannedEditing != 0)
                CannedDeleted?.Invoke(_cannedEditing);
        };
        editRow.AddChild(delete);
        _cannedEditor.AddChild(editRow);
        _cannedEditor.Visible = false;
        _tools.AddChild(_cannedEditor);

        return _tools;
    }

    #endregion

    #region Updating

    private void UpdateOwn()
    {
        var own = _state.Own;
        var open = own is { Status: not MentorTicketStatus.Closed };

        // Beside a closed question the form waits behind a button, so the rating and Reopen come first.
        if (own == null || open)
            _askAnother = false;

        _form.Visible = own == null || !open && _askAnother;
        _newQuestion.Visible = own != null && !open && !_askAnother;
        _noneOnDuty.Visible = _state.MentorsOnDuty == 0;
        _ownBox.Visible = own != null;
        if (own == null)
            return;

        _ownStatus.SetMessage(own.Status switch
        {
            MentorTicketStatus.Waiting => Loc.GetString(_state.MentorsOnDuty == 0 ? "wg-mhelp-none-on-duty" : "wg-mhelp-waiting"),
            MentorTicketStatus.Claimed => Loc.GetString("wg-mhelp-claimed"),
            _ when own.CloseReason == MentorCloseReason.Resolved => Loc.GetString("wg-mhelp-resolved"),
            _ => Loc.GetString("wg-mhelp-closed"),
        });

        FillLines(_ownLines, own.Lines);
        if (open && own.ResponderTyping)
            _ownLines.AddChild(new Label { Text = $"✎ {Loc.GetString("wg-mhelp-sender-mentor")}", FontColorOverride = Color.Gray });

        // A reply to a question closed in the last few minutes reopens it, as in most help desks.
        _ownReplyRow.Visible = open || own.ReopenUntil != null;
        _ownReply.PlaceHolder = Loc.GetString(open ? "wg-mhelp-reply-placeholder" : "wg-mhelp-reply-reopen-placeholder");
        _end.Visible = open;
        _rateBox.Visible = !open && own.Answered && !own.Rated;

        _report.Visible = own.Answered && !own.Reported;
        // Waiting with nobody on duty: the way to Staff stays in reach, not only in the form above.
        _ownStaff.Visible = own.Status == MentorTicketStatus.Waiting && _state.MentorsOnDuty == 0;
        _ownActions.Visible = _end.Visible || _report.Visible || _ownStaff.Visible;

        var reopenMinutes = own.ReopenUntil is { } until ? (int) Math.Ceiling((until - DateTime.UtcNow).TotalMinutes) : 0;
        _reopenBox.Visible = !open && own.ReopenUntil != null;
        _reopenHint.Text = Loc.GetString("wg-mhelp-reopen-hint", ("minutes", Math.Clamp(reopenMinutes, 1, 10)));
        UpdateVisitBox(open);
    }

    private void UpdateSettings()
    {
        _duty.Visible = _state.IsMentor;
        _startOff.Visible = _state.IsMentor;
        _crown.Visible = _state.IsMentor;
        _sound.Visible = _state.IsMentor || _state.Responder;
        _duty.Pressed = _state.OnDuty;
        _startOff.Pressed = _state.StartOffDuty;
        _crown.Pressed = _state.ShowCrown;
        _sound.Pressed = _state.Sound;
    }

    private void UpdateQueue()
    {
        _staffMode.Visible = _state.Staff;
        _offDuty.Visible = _state.IsMentor && !_state.Responder;
        FillCannedList();

        var ordered = _state.Tickets
            .OrderBy(t => t.Status == MentorTicketStatus.Closed)
            .ThenBy(t => t.Mine)
            .ThenByDescending(t => t.Newbie)
            .ThenBy(t => t.OpenedAt)
            .ToList();

        FillQueueList(ordered);

        var selected = _selected is { } sel ? ordered.FirstOrDefault(t => t.Id == sel) : null;
        var open = selected is { Status: not MentorTicketStatus.Closed };
        var answering = open && !selected!.Mine;
        _ticketHeader.Visible = selected != null;
        _mineNote.Visible = selected is { Mine: true };
        _pickHint.Visible = selected == null && ordered.Count > 0;
        _ticketReplyRow.Visible = answering;
        _tools.Visible = answering;
        _ticketLines.RemoveAllChildren();

        FillActions(selected);
        if (selected == null)
            return;

        var header = new FormattedMessage();
        header.AddText(Asker(selected));
        if (selected.AskerUsername != null)
            header.AddText($" ({selected.AskerUsername})");

        if (selected.ClaimedBy != null)
        {
            header.PushNewline();
            header.AddText(Loc.GetString("wg-mhelp-claimed-by", ("mentor", selected.ClaimedBy)));
        }

        if (selected.Status == MentorTicketStatus.Closed)
        {
            header.PushNewline();
            header.AddText(Loc.GetString("wg-mhelp-queue-closed"));
        }

        _ticketHeader.SetMessage(header);
        FillLines(_ticketLines, selected.Lines);
        if (selected.Typing.Count > 0)
            _ticketLines.AddChild(new Label { Text = $"✎ {string.Join(", ", selected.Typing)}", FontColorOverride = Color.Gray });
    }

    /// <summary>The list on the left: two lines per question. Rebuilt only when what it shows changes.</summary>
    private void FillQueueList(List<MentorHelpTicketView> ordered)
    {
        var key = string.Join("|", ordered.Select(t => $"{t.Id}:{t.Id == _selected}:{QueueName(t)}:{QueueTags(t)}"));
        if (key == _queueKey)
            return;

        _queueKey = key;
        _queue.RemoveAllChildren();
        if (ordered.Count == 0)
            _queue.AddChild(new Label { Text = Loc.GetString("wg-mhelp-queue-empty") });

        foreach (var ticket in ordered)
        {
            // The tooltip has the whole tag line, which the list may cut short.
            var entry = new ContainerButton
            {
                ToggleMode = true,
                Pressed = ticket.Id == _selected,
                HorizontalExpand = true,
                ToolTip = ticket.Crew
                    ? $"{QueueTags(ticket)}\n{Loc.GetString("wg-mhelp-tag-crew-hint")}"
                    : QueueTags(ticket),
            };
            entry.AddStyleClass(ContainerButton.StyleClassButton);

            var text = Column();
            text.SeparationOverride = 0;
            text.Margin = new Thickness(4, 2);
            text.AddChild(new Label { Text = QueueName(ticket), ClipText = true });
            text.AddChild(new Label { Text = QueueTags(ticket), ClipText = true, FontColorOverride = Color.Gray });
            entry.AddChild(text);

            var id = ticket.Id;
            entry.OnPressed += _ =>
            {
                SelectTicket(id);
                // Rebuild even when it was already selected, so a second click doesn't leave it unhighlighted.
                _queueKey = null;
                UpdateQueue();
            };
            _queue.AddChild(entry);
        }
    }

    /// <summary>
    /// The buttons for the selected ticket. Rebuilt only when the ticket's state or this player's say over it
    /// changes, so a confirm button keeps waiting for its second press through other updates.
    /// </summary>
    private void FillActions(MentorHelpTicketView? ticket)
    {
        var key = ticket == null
            ? string.Empty
            : $"{ticket.Id}|{ticket.Status}|{ticket.ClaimedBy}|{ticket.ClaimedByMe}|{ticket.Mine}|{ticket.ReopenUntil != null}|{_state.Staff}|{string.Join(",", ticket.HandTo)}|{VisitKey(ticket)}";

        if (key == _actionsKey)
            return;

        _actionsKey = key;
        _ticketActions.RemoveAllChildren();
        _visitActions.RemoveAllChildren();
        _takeOverRow.Visible = false;
        _transferRow.Visible = false;
        _ticketActions.Visible = false;
        _visitActions.Visible = false;

        if (ticket == null || ticket.Mine)
            return;

        if (ticket.Status == MentorTicketStatus.Closed)
        {
            if (ticket.ReopenUntil != null)
                _ticketActions.AddChild(Button("wg-mhelp-reopen", () => Act(ticket, MentorHelpAction.Reopen)));

            _ticketActions.Visible = _ticketActions.ChildCount > 0;
            return;
        }

        var staff = _state.Staff;
        if (ticket.ClaimedBy == null)
            _ticketActions.AddChild(Button("wg-mhelp-claim", () => Act(ticket, MentorHelpAction.Claim)));
        else if (ticket.ClaimedByMe || staff)
            _ticketActions.AddChild(Button(ticket.ClaimedByMe ? "wg-mhelp-unclaim" : "wg-mhelp-unclaim-staff", () => Act(ticket, MentorHelpAction.Unclaim)));

        if (ticket.ClaimedBy == null || ticket.ClaimedByMe || staff)
        {
            _ticketActions.AddChild(Confirm("wg-mhelp-resolve", "wg-mhelp-resolve-confirm", () => Act(ticket, MentorHelpAction.Resolve)));
            _ticketActions.AddChild(Confirm("wg-mhelp-escalate", "wg-mhelp-escalate-confirm", () => Act(ticket, MentorHelpAction.Escalate)));
            FillHandTo(ticket);
            _transferRow.Visible = true;
        }

        _takeOverRow.Visible = ticket.ClaimedBy != null && !ticket.ClaimedByMe;
        _ticketActions.Visible = true;

        FillVisitActions(ticket);
        _visitActions.Visible = _visitActions.ChildCount > 0;
    }

    /// <summary>The names the ticket can go to, keeping the one picked if it is still there.</summary>
    private void FillHandTo(MentorHelpTicketView ticket)
    {
        // SelectedMetadata throws on an empty list.
        var picked = _handTo.ItemCount > 0 ? _handTo.SelectedMetadata as string : null;
        _handTo.Clear();
        for (var i = 0; i < ticket.HandTo.Count; i++)
        {
            _handTo.AddItem(ticket.HandTo[i], i);
            _handTo.SetItemMetadata(i, ticket.HandTo[i]);
        }

        var any = ticket.HandTo.Count > 0;
        var keep = picked != null ? ticket.HandTo.IndexOf(picked) : -1;
        if (any)
            _handTo.SelectId(keep >= 0 ? keep : 0);

        _handTo.Visible = any;
        _handToButton.Visible = any;
        _handToNone.Visible = !any;
    }

    private void FillLines(BoxContainer box, List<MentorHelpLine> lines)
    {
        box.RemoveAllChildren();
        foreach (var line in lines)
        {
            var message = new FormattedMessage();
            if (line.Sender.Length > 0)
            {
                message.PushTag(new MarkupNode("bold", null, null));
                message.AddText(line.Sender);
                message.Pop();
                message.AddText(": ");
            }

            MentorGuideLinks.AddText(message, line.Text, _prototypes);
            var label = new RichTextLabel();
            label.SetMessage(message, MentorGuideLinks.LineTags);
            box.AddChild(label);
        }
    }

    /// <summary>Guidebook pages that might answer the question being typed.</summary>
    private void UpdateSuggestions()
    {
        _suggestions.RemoveAllChildren();
        var found = MentorGuideLinks.Suggest(_question.Text, _prototypes);
        if (found.Count == 0)
            return;

        _suggestions.AddChild(new Label { Text = Loc.GetString("wg-mhelp-guide-suggestions"), FontColorOverride = Color.Gray });
        var row = Wrap();
        foreach (var entry in found)
        {
            var id = new ProtoId<GuideEntryPrototype>(entry.ID);
            var button = new Button { Text = Loc.GetString(entry.Name), ClipText = true, MaxWidth = 220 };
            button.OnPressed += _ => _ui.GetUIController<GuidebookUIController>().OpenGuidebook(selected: id);
            row.AddChild(button);
        }

        _suggestions.AddChild(row);
    }

    /// <summary>Pages matching the mentor's search; pressing one puts its link in the reply.</summary>
    private void UpdateGuideResults()
    {
        _guideResults.RemoveAllChildren();
        foreach (var entry in MentorGuideLinks.Search(_guideSearch.Text, _prototypes))
        {
            var button = new Button { Text = Loc.GetString(entry.Name), ClipText = true, MaxWidth = 220 };
            var token = MentorGuideLinks.TokenFor(entry.ID);
            button.OnPressed += _ =>
            {
                _ticketReply.Text = $"{_ticketReply.Text.TrimEnd()} {token}".TrimStart();
                _guideSearch.Text = string.Empty;
                _guideResults.RemoveAllChildren();
            };
            _guideResults.AddChild(button);
        }
    }

    /// <summary>The canned answers dropdown, searchable. Rebuilt only when the answers change.</summary>
    private void FillCannedList()
    {
        _cannedEdit.Visible = _state.CanEditCanned;
        if (!_state.CanEditCanned)
            _cannedEditor.Visible = false;

        var key = string.Join("|", _state.Canned.Select(a => $"{a.Id}:{a.Title}"));
        if (key == _cannedKey)
            return;

        _cannedKey = key;
        _cannedPick.Clear();
        var sorted = _state.Canned.OrderBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        foreach (var answer in sorted)
        {
            _cannedPick.AddItem(answer.Title, answer.Id);
        }

        if (SelectedCanned() == null)
            _cannedSelected = sorted.Count > 0 ? sorted[0].Id : 0;

        if (_cannedSelected != 0)
            _cannedPick.SelectId(_cannedSelected);

        var any = _state.Canned.Count > 0;
        _cannedPick.Visible = any;
        _cannedInsert.Visible = any;
        _cannedNone.Visible = !any;
    }

    private MentorCannedAnswer? SelectedCanned()
    {
        return _state.Canned.FirstOrDefault(a => a.Id == _cannedSelected);
    }

    private void InsertCanned()
    {
        if (SelectedCanned() is not { } answer)
            return;

        var text = answer.GuideEntry != null ? $"{answer.Text} {MentorGuideLinks.TokenFor(answer.GuideEntry)}" : answer.Text;
        _ticketReply.Text = $"{_ticketReply.Text.TrimEnd()} {text}".TrimStart();
    }

    /// <summary>Loads the picked answer into the editor; from then on Save and Delete act on that answer's id.</summary>
    private void FillCannedEditor()
    {
        var answer = SelectedCanned();
        _cannedEditing = answer?.Id ?? 0;
        _cannedTitle.Text = answer?.Title ?? string.Empty;
        _cannedText.Text = answer?.Text ?? string.Empty;
        _cannedGuide.Text = answer?.GuideEntry ?? string.Empty;
    }

    private void SaveCanned()
    {
        CannedSaved?.Invoke(new MentorCannedAnswer
        {
            Id = _cannedEditing,
            Title = _cannedTitle.Text,
            Text = _cannedText.Text,
            GuideEntry = _cannedGuide.Text.Trim().Length > 0 ? _cannedGuide.Text.Trim() : null,
        });
    }

    private void SetOwnTyping(bool typing)
    {
        if (typing == _ownTyping)
            return;

        _ownTyping = typing;
        TypingChanged?.Invoke(null, typing);
    }

    private void SetTicketTyping(bool typing)
    {
        if (_selected is not { } id)
            return;

        if (typing && _typingTicket == id || !typing && _typingTicket == null)
            return;

        if (typing)
        {
            _typingTicket = id;
            TypingChanged?.Invoke(id, true);
        }
        else
        {
            StopTicketTyping();
        }
    }

    /// <summary>Tells the server the responder stopped typing in the ticket they were typing in.</summary>
    private void StopTicketTyping()
    {
        if (_typingTicket is not { } id)
            return;

        _typingTicket = null;
        TypingChanged?.Invoke(id, false);
    }

    /// <summary>
    /// Switches the selected ticket: the draft and typing mark stay with the ticket they belong to, and the new
    /// ticket's own draft comes back.
    /// </summary>
    private void SelectTicket(int id)
    {
        if (_selected == id)
            return;

        StopTicketTyping();
        if (_selected is { } previous)
        {
            if (_ticketReply.Text.Length > 0)
                _drafts[previous] = _ticketReply.Text;
            else
                _drafts.Remove(previous);
        }

        _selected = id;
        _ticketReply.Text = _drafts.Remove(id, out var draft) ? draft : string.Empty;
        _note.Text = string.Empty;
    }

    private MentorHelpTicketView? SelectedTicket()
    {
        return _selected is { } id ? _state.Tickets.FirstOrDefault(t => t.Id == id) : null;
    }

    private static string QueueName(MentorHelpTicketView ticket)
    {
        return ticket.Mine ? Loc.GetString("wg-mhelp-queue-mine") : Asker(ticket);
    }

    private static string QueueTags(MentorHelpTicketView ticket)
    {
        var parts = new List<string>();
        if (ticket.Status == MentorTicketStatus.Closed)
            parts.Add(Loc.GetString("wg-mhelp-tag-closed"));
        else if (ticket.ClaimedByMe)
            parts.Add(Loc.GetString("wg-mhelp-tag-yours"));
        else if (ticket.ClaimedBy != null)
            parts.Add(Loc.GetString("wg-mhelp-tag-claimed"));

        if (ticket.Newbie)
            parts.Add(Loc.GetString("wg-mhelp-tag-newbie"));

        if (ticket.Secret)
            parts.Add(Loc.GetString("wg-mhelp-tag-secret"));

        if (ticket.Crew)
            parts.Add(Loc.GetString("wg-mhelp-tag-crew"));

        if (ticket.Topic != null)
            parts.Add(Loc.GetString($"wg-mhelp-topic-{ticket.Topic}"));

        if (ticket.Typing.Count > 0)
            parts.Add("✎");

        var minutes = Math.Max(0, (int) (DateTime.UtcNow - ticket.OpenedAt).TotalMinutes);
        parts.Add(Loc.GetString("wg-mhelp-waited", ("minutes", minutes)));
        return string.Join(" · ", parts);
    }

    private static string Asker(MentorHelpTicketView ticket)
    {
        return Loc.GetString(ticket.AskerInLobby ? "wg-mhelp-asker-lobby" : "wg-mhelp-asker", ("character", ticket.Asker));
    }

    #endregion

    #region Input

    private void Ask()
    {
        var text = _question.Text.Trim();
        if (text.Length == 0)
            return;

        var topic = _topic.SelectedId >= 0 && _topic.SelectedId < MentorHelpTopics.All.Length
            ? MentorHelpTopics.All[_topic.SelectedId]
            : null;

        OpenPressed?.Invoke(text, topic, _secret.Pressed);
        _question.Text = string.Empty;
        _secret.Pressed = false;
    }

    private void ReplyOwn()
    {
        var text = _ownReply.Text.Trim();
        if (text.Length == 0)
            return;

        PostPressed?.Invoke(null, text);
        _ownReply.Text = string.Empty;
        _ownTyping = false;
    }

    private void ReplyTicket()
    {
        var text = _ticketReply.Text.Trim();
        if (text.Length == 0 || _selected is not { } id)
            return;

        PostPressed?.Invoke(id, text);
        _ticketReply.Text = string.Empty;
        _drafts.Remove(id);
        _typingTicket = null;
    }

    private void Rate(bool up)
    {
        var comment = _rateComment.Text.Trim();
        PlayerActionPressed?.Invoke(MentorHelpPlayerAction.Rate, up, comment.Length > 0 ? comment : null);
        _rateComment.Text = string.Empty;
    }

    private void Act(MentorHelpTicketView ticket, MentorHelpAction action, string? note = null, string? target = null)
    {
        ActionPressed?.Invoke(ticket.Id, action, note, target);
        _note.Text = string.Empty;
    }

    #endregion

    #region Controls

    private static BoxContainer Column()
    {
        return new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 4 };
    }

    private static BoxContainer Row()
    {
        return new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 4 };
    }

    /// <summary>A row of buttons that wraps onto further lines instead of squeezing them.</summary>
    private static WrapContainer Wrap()
    {
        return new WrapContainer { SeparationOverride = 4, CrossSeparationOverride = 4 };
    }

    private static ScrollContainer Scroll(Control content)
    {
        var scroll = new ScrollContainer { VerticalExpand = true, HorizontalExpand = true, HScrollEnabled = false };
        scroll.AddChild(content);
        return scroll;
    }

    private static Button Button(string text, Action pressed)
    {
        var button = new Button { Text = Loc.GetString(text) };
        button.OnPressed += _ => pressed();
        return button;
    }

    /// <summary>A button that asks for a second press before it acts.</summary>
    private static ConfirmButton Confirm(string text, string confirmation, Action pressed)
    {
        var button = new ConfirmButton
        {
            Text = Loc.GetString(text),
            ConfirmationText = Loc.GetString(confirmation),
            ResetTime = ConfirmTime,
        };
        // ConfirmButton.OnPressed hides Button.OnPressed: subscribing through this type waits for the confirm.
        button.OnPressed += _ => pressed();
        return button;
    }

    #endregion
}
