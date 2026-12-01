using System.Numerics;
using Content.Client._WG.Subtle;
using Content.Client.Stylesheets;
using Content.Client.UserInterface.Systems.Chat;
using Content.Client.UserInterface.Systems.Chat.Controls;
using Content.Shared._WG.ChatInput;
using Content.Shared._WG.ChatLimits;
using Content.Shared._WG.Subtle;
using Content.Shared.Chat;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._WG.ChatInput;

/// <summary>How the composer was set when it sent a message: its channel, and the subtle reach if it was a subtle emote.</summary>
public readonly record struct WGComposeDraft(ChatSelectChannel Channel, WGSubtleChoice? Subtle);

/// <summary>
/// A larger editor for long messages, opened from beside the chat input. It picks its own channel, buttons apply the
/// emphasis, and a preview shows the message as the chat log will. For a subtle emote the channel list gives way to a
/// target list: a Subtle, or a Subtler for the people around, on the same tile, or one person in view.
/// </summary>
public sealed partial class WGChatComposeWindow : DefaultWindow
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    /// <summary>The chat log allows every tag, as its wraps use more than the default ones; the preview does the same.</summary>
    private static readonly Type[]? AllTags = null;

    /// <summary>The target list's entry that goes back to the channel list.</summary>
    private const int LeaveSubtleId = 100000;

    private static readonly Color RefusedTint = Color.FromHex("#ff5a5a");

    private readonly ChatInputBox _box;
    private readonly ChatUIController _chat;
    private readonly WGSubtleClientSystem? _subtleSystem;
    private readonly TextEdit _text;
    private readonly PanelContainer _textPanel;
    private readonly OptionButton _channelPicker;
    private readonly OptionButton _reachPicker;
    private readonly Button _refresh;
    private readonly Label _override;
    private readonly Label _note;
    private readonly Label _refusal;
    private readonly Label _remaining;
    private readonly RichTextLabel _preview;
    private readonly Button _send;
    private readonly List<Button> _formatButtons = new();

    /// <summary>The target list's entries, by their id in it.</summary>
    private readonly List<WGSubtleChoice> _reaches = new();

    private ChatSelectChannel _picked;
    private WGSubtleChoice _reach = WGSubtleChoice.Subtle;
    private bool _subtle;
    private bool _sent;

    /// <summary>The frame the window opened in; the text box takes the focus a frame later, after the key that opened it.</summary>
    private uint? _openedFrame;

    /// <summary>Seconds since a refused message began its flash; negative while there is none.</summary>
    private float _flash = -1;

    /// <summary>The text box, for tests.</summary>
    public TextEdit Editor => _text;

    /// <summary>The markup the preview last showed; empty while there is nothing to show.</summary>
    public string PreviewMarkup { get; private set; } = string.Empty;

    /// <summary>Whether this is a subtle emote, with the target list in place of the channel list.</summary>
    public bool Subtle => _subtle;

    /// <summary>The channel picked in the channel list; a prefix typed at the start of the message still wins over it.</summary>
    public ChatSelectChannel PickedChannel => _picked;

    /// <summary>The entry picked in the target list.</summary>
    public WGSubtleChoice Reach => _reach;

    /// <summary>The target list's entries, in order, for tests.</summary>
    public IReadOnlyList<WGSubtleChoice> Reaches => _reaches;

    /// <summary>Why the last try to send didn't go out; empty once the text changes.</summary>
    public string Refusal => _refusal.Visible ? _refusal.Text ?? string.Empty : string.Empty;

    /// <summary>Whether the editor is flashing at a refused message.</summary>
    public bool Flashing => _flash >= 0;

    public WGChatComposeWindow(ChatInputBox box, bool subtle = false, string? text = null, WGComposeDraft? draft = null)
    {
        IoCManager.InjectDependencies(this);

        _box = box;
        _chat = UserInterfaceManager.GetUIController<ChatUIController>();
        _entities.EntitySysManager.TryGetEntitySystem(out _subtleSystem);
        MinSize = new Vector2(480, 400);
        SetSize = new Vector2(640, 540);

        _text = new TextEdit
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            MinHeight = 120,
            Placeholder = new Rope.Leaf(Loc.GetString("wg-chat-compose-placeholder")),
        };

        _channelPicker = new OptionButton { ToolTip = Loc.GetString("wg-chat-compose-channel-tooltip"), MinWidth = 140 };
        _reachPicker = new OptionButton { ToolTip = Loc.GetString("wg-subtle-reach-tooltip"), MinWidth = 220, Visible = false };
        _refresh = new Button
        {
            Text = Loc.GetString("wg-subtle-refresh"),
            ToolTip = Loc.GetString("wg-subtle-refresh-tooltip"),
            Visible = false,
        };
        _override = new Label { Visible = false, VerticalAlignment = VAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        _note = new Label { Visible = false, ClipText = true, StyleClasses = { StyleNano.StyleClassLabelSubText } };
        _refusal = new Label { Visible = false, ClipText = true, FontColorOverride = StyleNano.DangerousRedFore };
        _preview = new RichTextLabel { HorizontalExpand = true, Margin = new Thickness(8, 6) };
        _remaining = new Label { VerticalAlignment = VAlignment.Center, StyleClasses = { StyleNano.StyleClassLabelSubText } };
        _send = new Button { Text = Loc.GetString("wg-chat-compose-send"), MinWidth = 80 };
        _textPanel = new PanelContainer
        {
            VerticalExpand = true,
            SizeFlagsStretchRatio = 3,
            StyleClasses = { StyleNano.StyleClassChatSubPanel },
            Children = { _text },
        };

        var toolbar = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            Children =
            {
                FormatButton("bold", WGChatFormatEdit.Bold, StyleBase.ButtonOpenRight),
                FormatButton("italic", WGChatFormatEdit.Italic, StyleBase.ButtonOpenBoth),
                FormatButton("small", WGChatFormatEdit.Small, StyleBase.ButtonOpenLeft),
                new Control { HorizontalExpand = true },
                _override,
                new Label
                {
                    Text = Loc.GetString("wg-chat-compose-to"),
                    VerticalAlignment = VAlignment.Center,
                    Margin = new Thickness(0, 0, 6, 0),
                },
                _channelPicker,
                _reachPicker,
                _refresh,
            },
        };

        var layout = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 6,
            Children =
            {
                toolbar,
                _textPanel,
                _refusal,
                _note,
                new Label { Text = Loc.GetString("wg-chat-compose-preview"), StyleClasses = { StyleNano.StyleClassLabelSubText } },
                new PanelContainer
                {
                    VerticalExpand = true,
                    SizeFlagsStretchRatio = 2,
                    MinHeight = 80,
                    StyleClasses = { StyleNano.StyleClassChatPanel },
                    Children =
                    {
                        new ScrollContainer
                        {
                            HScrollEnabled = false,
                            HorizontalExpand = true,
                            VerticalExpand = true,
                            Children = { _preview },
                        },
                    },
                },
                new BoxContainer
                {
                    Orientation = BoxContainer.LayoutOrientation.Horizontal,
                    SeparationOverride = 8,
                    Children =
                    {
                        new Label
                        {
                            Text = Loc.GetString("wg-chat-compose-hint"),
                            HorizontalExpand = true,
                            ClipText = true,
                            VerticalAlignment = VAlignment.Center,
                            StyleClasses = { StyleNano.StyleClassLabelSubText },
                        },
                        _remaining,
                        _send,
                    },
                },
            },
        };
        Contents.AddChild(layout);

        // The channel starts as the chat box's, and is the composer's own from there. A chat box on Subtle opens a
        // subtle emote.
        var boxOnSubtle = box.ChannelSelector.SelectedChannel == ChatSelectChannel.Subtle;
        if (draft == null && boxOnSubtle)
            subtle = true;

        _picked = draft?.Channel ?? box.ChannelSelector.SelectedChannel;
        FillChannels();
        if (draft?.Subtle is { } reach)
            _reach = reach;

        // The composer takes the chat box's draft, and closing it gives the draft back. A subtle emote only takes it
        // from a chat box on Subtle: any other draft is bound for another channel, and stays where it is.
        if (text == null && (!subtle || boxOnSubtle))
        {
            text = box.Input.Text;
            box.Input.Clear();
        }

        if (subtle && string.IsNullOrEmpty(text))
        {
            text = _chat.WgSubtleDraft;
            _chat.WgSubtleDraft = string.Empty;
        }

        _text.TextRope = new Rope.Leaf(text ?? string.Empty);

        _text.OnTextChanged += _ =>
        {
            _refusal.Visible = false;
            Refresh();
        };
        _text.OnKeyBindDown += args =>
        {
            if (args.Function != EngineKeyFunctions.MultilineTextSubmit)
                return;

            Send();
            args.Handle();
        };
        _send.OnPressed += _ => Send();
        _channelPicker.OnItemSelected += args => PickChannel((ChatSelectChannel) args.Id);
        _reachPicker.OnItemSelected += args => PickReach(args.Id);
        _refresh.OnPressed += _ => _subtleSystem?.RequestTargets();
        if (_subtleSystem != null)
            _subtleSystem.TargetsChanged += FillReaches;
        OnClose += KeepDraft;

        SetSubtle(subtle);
    }

    protected override void Opened()
    {
        base.Opened();
        _openedFrame = _timing.CurFrame;
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);

        // A key that opened the window types its own character this frame, so the text box is focused after it.
        if (_openedFrame is { } opened && _timing.CurFrame != opened)
        {
            _openedFrame = null;
            _text.GrabKeyboardFocus();
            _text.CursorPosition = new TextEdit.CursorPos(_text.TextLength, TextEdit.LineBreakBias.Top);
        }

        if (_flash < 0)
            return;

        _flash += args.DeltaSeconds;
        var strength = WGChatFlash.Strength(_flash);
        if (strength <= 0)
        {
            _flash = -1;
            _textPanel.Modulate = Color.White;
            _text.Margin = default;
            return;
        }

        _textPanel.Modulate = Color.InterpolateBetween(Color.White, RefusedTint, strength);
        // The text keeps its width while it shakes: what the left margin adds, the right one takes back.
        var offset = WGChatFlash.Offset(_flash);
        _text.Margin = new Thickness(offset, 0, -offset, 0);
    }

    private string Text => Rope.Collapse(_text.TextRope);

    private Button FormatButton(string key, char delimiter, string styleClass)
    {
        var button = new Button
        {
            Text = Loc.GetString($"wg-chat-compose-{key}"),
            ToolTip = Loc.GetString($"wg-chat-compose-{key}-tooltip"),
            MinWidth = 64,
            StyleClasses = { styleClass },
        };
        button.OnPressed += _ => Format(delimiter);
        _formatButtons.Add(button);
        return button;
    }

    /// <summary>Puts one kind of emphasis on the selection, or takes it off; see <see cref="WGChatFormatEdit"/>.</summary>
    public void Format(char delimiter)
    {
        var result = WGChatFormatEdit.Toggle(Text, _text.SelectionLower.Index, _text.SelectionUpper.Index, delimiter);
        _text.TextRope = new Rope.Leaf(result.Text);
        // Setting the cursor collapses the selection onto it, so the cursor goes first.
        _text.CursorPosition = new TextEdit.CursorPos(result.SelectionEnd, TextEdit.LineBreakBias.Top);
        _text.SelectionStart = new TextEdit.CursorPos(result.SelectionStart, TextEdit.LineBreakBias.Top);
        // The button took the focus when it was clicked.
        _text.GrabKeyboardFocus();
        Refresh();
    }

    /// <summary>Lists the channels the player can send on, in the chat box's order, and shows the picked one.</summary>
    private void FillChannels()
    {
        _channelPicker.Clear();
        foreach (var channel in ChannelSelectorPopup.ChannelSelectorOrder)
        {
            // The chat box's channel is listed even if it can't be used now, as the chat box shows it too.
            if ((_chat.SelectableChannels & channel) != 0 || channel == _picked)
                _channelPicker.AddItem(ChannelSelectorButton.ChannelSelectorName(channel), (int) channel);
        }

        // Subtle has the target list instead, so the channel list never rests on it.
        if (_picked != ChatSelectChannel.Subtle && _channelPicker.TrySelectId((int) _picked))
            return;

        foreach (var channel in ChannelSelectorPopup.ChannelSelectorOrder)
        {
            if (channel == ChatSelectChannel.Subtle || !_channelPicker.TrySelectId((int) channel))
                continue;

            _picked = channel;
            return;
        }
    }

    /// <summary>Picks where the message goes. Subtle swaps the channel list for the target list.</summary>
    public void PickChannel(ChatSelectChannel channel)
    {
        if (channel == ChatSelectChannel.Subtle)
        {
            SetSubtle(true);
            return;
        }

        if (!_channelPicker.TrySelectId((int) channel))
            return;

        _picked = channel;
        Refresh();
    }

    /// <summary>
    /// Lists who a subtle emote can go to: a Subtle, a Subtler for the tiles around or the sender's own, and a Subtler
    /// for each person the server says is in view. A person picked earlier stays listed after walking out of view, so
    /// the choice never slides to a wider one; the server refuses the message if they are still gone when it is sent.
    /// </summary>
    private void FillReaches()
    {
        _reaches.Clear();
        _reaches.Add(WGSubtleChoice.Subtle);
        _reaches.Add(new WGSubtleChoice(true, WGSubtlerReach.Near, NetEntity.Invalid, null));
        _reaches.Add(new WGSubtleChoice(true, WGSubtlerReach.SameTile, NetEntity.Invalid, null));
        if (_subtleSystem != null)
        {
            foreach (var target in _subtleSystem.Targets)
            {
                _reaches.Add(new WGSubtleChoice(true, WGSubtlerReach.Person, target.Entity, target.Name));
            }
        }

        var picked = _reaches.FindIndex(choice => choice.SameAs(_reach));
        if (picked < 0)
        {
            _reaches.Add(_reach);
            picked = _reaches.Count - 1;
        }

        _reachPicker.Clear();
        for (var i = 0; i < _reaches.Count; i++)
        {
            _reachPicker.AddItem(ReachName(_reaches[i]), i);
        }

        _reachPicker.AddItem(Loc.GetString("wg-subtle-reach-leave"), LeaveSubtleId);
        _reachPicker.SelectId(picked);
        _reach = _reaches[picked];
    }

    private static string ReachName(WGSubtleChoice choice)
    {
        if (!choice.Subtler)
            return Loc.GetString("wg-subtle-reach-subtle");

        return choice.Reach switch
        {
            WGSubtlerReach.SameTile => Loc.GetString("wg-subtle-reach-tile"),
            WGSubtlerReach.Person => Loc.GetString("wg-subtle-reach-person", ("name", choice.Name ?? string.Empty)),
            _ => Loc.GetString("wg-subtle-reach-near"),
        };
    }

    /// <summary>Picks an entry of the target list by its id; the last entry goes back to the channel list.</summary>
    public void PickReach(int id)
    {
        if (id == LeaveSubtleId)
        {
            SetSubtle(false);
            return;
        }

        if (id < 0 || id >= _reaches.Count)
            return;

        _reachPicker.SelectId(id);
        _reach = _reaches[id];
        Refresh();
    }

    /// <summary>Turns the composer into a subtle emote's, with the target list where the channel list was, or back.</summary>
    public void SetSubtle(bool subtle)
    {
        _subtle = subtle;
        _channelPicker.Visible = !subtle;
        _reachPicker.Visible = subtle;
        _refresh.Visible = subtle;
        Title = Loc.GetString(subtle ? "wg-subtle-compose-title" : "wg-chat-compose-title");

        if (subtle)
        {
            FillReaches();
            _subtleSystem?.RequestTargets();
        }
        else
        {
            FillChannels();
        }

        Refresh();
    }

    /// <summary>
    /// Takes a request to open the composer while it is open: it becomes a subtle emote's if asked, and text sent
    /// along is added on a new line.
    /// </summary>
    public void Adopt(bool subtle, string? text)
    {
        if (subtle && !_subtle)
            SetSubtle(true);

        if (string.IsNullOrEmpty(text))
            return;

        var current = Text;
        _text.TextRope = new Rope.Leaf(current.Length == 0 ? text : $"{current}\n{text}");
        _text.CursorPosition = new TextEdit.CursorPos(_text.TextLength, TextEdit.LineBreakBias.Top);
        Refresh();
    }

    /// <summary>The channel the message will go to and its text without a prefix; a subtle emote takes no prefix.</summary>
    private ChatSelectChannel EffectiveChannel(string text, out string body, out bool overridden)
    {
        overridden = false;
        if (_subtle)
        {
            body = text.Trim();
            return ChatSelectChannel.Subtle;
        }

        var (prefixChannel, stripped, _, _) = _chat.SplitInputContents(text);
        body = stripped;
        overridden = prefixChannel != ChatSelectChannel.None && prefixChannel != _picked;
        return prefixChannel != ChatSelectChannel.None ? prefixChannel : _picked;
    }

    private void Refresh()
    {
        var text = Text;
        var channel = EffectiveChannel(text, out var body, out var overridden);
        var remaining = WGChatLimits.MaxFor(_cfg, channel) - body.Length;
        _remaining.Text = Loc.GetString("wg-chat-compose-remaining", ("remaining", remaining));
        _remaining.FontColorOverride = remaining < 0 ? StyleNano.DangerousRedFore : null;

        var channelName = ChannelSelectorButton.ChannelSelectorName(channel);
        _override.Visible = overridden;
        if (overridden)
        {
            _override.Text = Loc.GetString("wg-chat-selector-override", ("name", channelName));
            _override.FontColorOverride = _box.ChannelSelector.ChannelSelectColor(channel);
        }

        var emphasis = WGChatPreview.TakesEmphasis(channel);
        foreach (var button in _formatButtons)
        {
            button.Disabled = !emphasis;
        }

        var folded = !WGChatPreview.KeepsNewlines(channel) && body.Contains('\n');
        _note.Visible = _subtle || !emphasis || folded;
        if (_subtle)
        {
            _note.Text = Loc.GetString(_reach.Subtler ? "wg-subtle-note" : "wg-subtle-note-ghosts");
        }
        else if (_note.Visible)
        {
            var id = emphasis ? "wg-chat-compose-note-folded" : folded ? "wg-chat-compose-note-plain-folded" : "wg-chat-compose-note-plain";
            _note.Text = Loc.GetString(id, ("channel", channelName));
        }

        ShowPreview(channel, body);
    }

    private void ShowPreview(ChatSelectChannel channel, string body)
    {
        var preview = new FormattedMessage();
        if (string.IsNullOrWhiteSpace(body))
        {
            PreviewMarkup = string.Empty;
            preview.PushColor(Color.Gray);
            preview.AddText(Loc.GetString("wg-chat-compose-preview-empty"));
            preview.Pop();
            _preview.SetMessage(preview, AllTags);
            return;
        }

        // Laid out as the chat log lays a line out: the channel's colour around the wrapped message.
        var color = WGChatPreview.ChannelColor(channel);
        try
        {
            PreviewMarkup = WGChatPreview.Markup(channel, body, _entities, _player, _prototypes);
            preview.PushColor(color);
            preview.AddMarkupOrThrow(PreviewMarkup);
            preview.Pop();
        }
        catch (Exception)
        {
            PreviewMarkup = FormattedMessage.EscapeText(body);
            preview = new FormattedMessage();
            preview.PushColor(color);
            preview.AddText(body);
            preview.Pop();
        }

        _preview.SetMessage(preview, AllTags);
    }

    /// <summary>
    /// Sends the message and closes. One the client can tell won't go out stays, with the reason under the editor,
    /// which flashes; one the server refuses comes back the same way, see <see cref="ChatUIController.WgOnRefused"/>.
    /// </summary>
    public void Send()
    {
        if (!_chat.WgSendComposed(_box, Text, _picked, _subtle ? _reach : null, out var refusal))
        {
            _refusal.Text = refusal;
            _refusal.Visible = true;
            FlashRefused();
            return;
        }

        _sent = true;
        Close();
    }

    /// <summary>Flashes the editor red and shakes its text for a moment: the message wasn't sent, and is still here.</summary>
    public void FlashRefused()
    {
        _flash = 0;
        _textPanel.Modulate = RefusedTint;
    }

    /// <summary>
    /// Closing without sending keeps the draft: in the chat input, along with the channel it was written for, or
    /// aside for the next subtle emote, which must not end up on another channel.
    /// </summary>
    private void KeepDraft()
    {
        if (_subtleSystem != null)
            _subtleSystem.TargetsChanged -= FillReaches;

        var text = Text;
        if (_sent || text.Length == 0)
            return;

        if (_subtle)
        {
            _chat.WgSubtleDraft = text;
            return;
        }

        _box.Input.SetText(text);
        if (_picked != _box.ChannelSelector.SelectedChannel && (_chat.SelectableChannels & _picked) != 0)
            _box.ChannelSelector.Select(_picked);
    }
}
