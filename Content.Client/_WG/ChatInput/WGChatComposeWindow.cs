using System.Numerics;
using Content.Client.Stylesheets;
using Content.Client.UserInterface.Systems.Chat.Controls;
using Content.Shared._WG.ChatFormatting;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Input;
using Robust.Shared.Utility;

namespace Content.Client._WG.ChatInput;

/// <summary>
/// A larger editor for long messages, opened from beside the chat input. It shows how much room is left and a preview
/// of the formatting, and sends through the chat input it came from, so the channel and prefixes work the same way.
/// </summary>
public sealed class WGChatComposeWindow : DefaultWindow
{
    private readonly ChatInputBox _box;
    private readonly TextEdit _text;
    private readonly Label _remaining;
    private readonly RichTextLabel _preview;
    private readonly Button _send;
    private bool _sent;

    public WGChatComposeWindow(ChatInputBox box)
    {
        _box = box;
        Title = Loc.GetString("wg-chat-compose-title");
        MinSize = new Vector2(420, 320);
        SetSize = new Vector2(560, 440);

        _text = new TextEdit
        {
            HorizontalExpand = true,
            VerticalExpand = true,
            MinHeight = 140,
            Placeholder = new Rope.Leaf(Loc.GetString("wg-chat-compose-placeholder")),
        };
        _text.TextRope = new Rope.Leaf(box.Input.Text);

        _preview = new RichTextLabel { HorizontalExpand = true };
        _remaining = new Label { HorizontalExpand = true, StyleClasses = { StyleNano.StyleClassLabelSubText } };
        _send = new Button { Text = Loc.GetString("wg-chat-compose-send") };

        var layout = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 6,
            Children =
            {
                new Label { Text = Loc.GetString("wg-chat-compose-hint"), StyleClasses = { StyleNano.StyleClassLabelSubText } },
                new PanelContainer
                {
                    VerticalExpand = true,
                    StyleClasses = { StyleNano.StyleClassChatSubPanel },
                    Children = { _text },
                },
                new Label { Text = Loc.GetString("wg-chat-compose-preview") },
                new ScrollContainer
                {
                    MinHeight = 80,
                    HScrollEnabled = false,
                    Children = { _preview },
                },
                new BoxContainer
                {
                    Orientation = BoxContainer.LayoutOrientation.Horizontal,
                    Children = { _remaining, _send },
                },
            },
        };
        Contents.AddChild(layout);

        _text.OnTextChanged += _ => Refresh();
        _text.OnKeyBindDown += args =>
        {
            if (args.Function != EngineKeyFunctions.MultilineTextSubmit)
                return;

            Send();
            args.Handle();
        };
        _send.OnPressed += _ => Send();
        OnClose += KeepDraft;

        Refresh();
    }

    protected override void Opened()
    {
        base.Opened();
        _text.GrabKeyboardFocus();
        _text.CursorPosition = new TextEdit.CursorPos(_text.TextLength, TextEdit.LineBreakBias.Top);
    }

    private string Text => Rope.Collapse(_text.TextRope);

    private void Refresh()
    {
        var text = Text;
        var remaining = _box.WgRemaining(text);
        _remaining.Text = Loc.GetString("wg-chat-compose-remaining", ("remaining", remaining));
        _remaining.FontColorOverride = remaining < 0 ? StyleNano.DangerousRedFore : null;
        _send.Disabled = remaining < 0 || string.IsNullOrWhiteSpace(text);

        _box.WgEffectiveChannel(text, out var body);
        var preview = new FormattedMessage();
        try
        {
            preview.AddMarkupOrThrow(WGChatEmphasis.Safe(body));
        }
        catch (Exception)
        {
            preview.AddText(body);
        }

        _preview.SetMessage(preview);
    }

    private void Send()
    {
        if (_send.Disabled)
            return;

        _sent = true;
        _box.Input.SetText(Text);
        _box.Input.ForceSubmitText();
        Close();
    }

    /// <summary>Closing without sending keeps the draft in the chat input.</summary>
    private void KeepDraft()
    {
        if (!_sent)
            _box.Input.SetText(Text);
    }
}
