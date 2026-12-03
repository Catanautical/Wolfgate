using System.Numerics;
using Content.Client._WG.ChatInput;
using Content.Client.Stylesheets;
using Content.Shared._Starlight.CollectiveMind;
using Content.Shared._WG.ChatInput;
using Content.Shared.Chat;
using Content.Shared.Radio;
using Robust.Client.Graphics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;

namespace Content.Client.UserInterface.Systems.Chat.Controls;

/// <summary>
/// The selector's face: the channel's icon, a divider, its name, and along the foot a bar of the characters left. Below a
/// fifth of the limit the name gives way to the count (<see cref="WGChatInputCVars.ShowRemaining"/>).
/// </summary>
public sealed partial class ChannelSelectorButton
{
    /// <summary>The bar's height and its inset from the button's rounded edges, in virtual pixels.</summary>
    private const float WgBarHeight = 3;
    private const float WgBarInset = 2;

    /// <summary>What the button shows while nothing is typed: the channel's name, colour and tooltip.</summary>
    private string? _wgLabel;
    private Color _wgLabelColor = Color.White;
    private string? _wgLabelTip;
    private bool _wgHasLabel;

    private TextureRect _wgIcon = default!;
    private IConfigurationManager _wgCfg = default!;

    /// <summary>The characters left that the button is counting down; null while nothing is typed.</summary>
    public int? WgRemaining { get; private set; }

    /// <summary>The limit of the channel the message will go to, which the bar is a share of.</summary>
    public int WgLimit { get; private set; } = 1;

    /// <summary>The icon on show, for tests.</summary>
    public Texture? WgIconTexture => _wgIcon.Texture;

    /// <summary>Subtle was picked from the list. A Subtle is written in the composer, so the selection stays as it was.</summary>
    public event Action? WgSubtleRequested;

    /// <summary>Puts the icon and divider before the button's label; the bar is drawn by <see cref="Draw"/>.</summary>
    private void WgBuildFace()
    {
        // The setting is read each time the label changes, so a change shows from the next key typed.
        _wgCfg = IoCManager.Resolve<IConfigurationManager>();

        var label = Label;
        RemoveChild(label);
        label.HorizontalExpand = true;

        _wgIcon = new TextureRect
        {
            Stretch = TextureRect.StretchMode.KeepCentered,
            TextureScale = new Vector2(0.5f),
            MinSize = new Vector2(16, 16),
            VerticalAlignment = VAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
        };
        var divider = new PanelContainer
        {
            MinWidth = 1,
            Margin = new Thickness(0, 1, 7, 1 + WgBarHeight),
            PanelOverride = new StyleBoxFlat { BackgroundColor = Color.White.WithAlpha(0.3f) },
        };

        var row = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Horizontal,
            SeparationOverride = 0,
            // The label sits above the bar.
            Margin = new Thickness(0, 0, 0, WgBarHeight),
        };
        row.AddChild(_wgIcon);
        row.AddChild(divider);
        row.AddChild(label);
        AddChild(row);
        WgSetIcon(SelectedChannel, null, null);
    }

    /// <summary>Shows the icon of what the button names: a radio channel, a collective mind, or a chat channel.</summary>
    private void WgSetIcon(ChatSelectChannel channel, RadioChannelPrototype? radio, CollectiveMindPrototype? collectiveMind)
    {
        if (_wgIcon == null)
            return;

        radio ??= channel == ChatSelectChannel.Radio ? WgSelectedRadio : null;
        _wgIcon.Texture = radio != null
            ? WGChatChannelIcons.Get(radio)
            : WGChatChannelIcons.Get(collectiveMind != null ? ChatSelectChannel.CollectiveMind : channel);
    }

    /// <summary>
    /// Counts down <paramref name="remaining"/> characters of <paramref name="limit"/> for the message being typed:
    /// the bar shrinks, and the label turns to the count when the setting says so. Null is an empty box.
    /// </summary>
    public void WgSetRemaining(int? remaining, int limit)
    {
        if (WgRemaining == remaining && WgLimit == limit)
            return;

        WgRemaining = remaining;
        WgLimit = Math.Max(1, limit);
        WgShowLabel();
    }

    /// <summary>Hands a pick of Subtle to whoever opens the composer for it; true when that was done.</summary>
    private bool WgTakeSubtle(ChatSelectChannel channel)
    {
        if (channel != ChatSelectChannel.Subtle || WgSubtleRequested == null)
            return false;

        if (Popup.Visible)
            Popup.Close();

        WgSubtleRequested.Invoke();
        return true;
    }

    private void WgKeepLabel()
    {
        _wgLabel = Text;
        _wgLabelColor = Modulate;
        _wgLabelTip = ToolTip;
        _wgHasLabel = true;
        WgShowLabel();
    }

    private void WgShowLabel()
    {
        // Nothing has set the button up yet, as in a chat input with no chat box around it.
        var label = _wgHasLabel ? _wgLabel : ChannelSelectorName(SelectedChannel);
        var color = _wgHasLabel ? _wgLabelColor : ChannelSelectColor(SelectedChannel);
        var mode = (WGChatRemainingMode) (_wgCfg?.GetCVar(WGChatInputCVars.ShowRemaining) ?? 0);

        if (WgRemaining is not { } left)
        {
            Text = label;
            Modulate = color;
            ToolTip = _wgLabelTip;
            return;
        }

        var low = WGChatRemaining.IsLow(left, WgLimit);
        Modulate = left < 0 ? StyleNano.DangerousRedFore : low ? StyleNano.ConcerningOrangeFore : color;
        ToolTip = Loc.GetString("wg-chat-selector-remaining-tooltip", ("remaining", left), ("channel", label ?? string.Empty));
        Text = WGChatRemaining.ShowsCount(mode, left, WgLimit) ? left.ToString() : label;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        base.Draw(handle);

        // Drawn white: the button's own tint makes it the channel's colour, or the warning's.
        var inset = WgBarInset * UIScale;
        var height = WgBarHeight * UIScale;
        var width = PixelSize.X - inset * 2;
        var top = PixelSize.Y - inset - height;
        if (width <= 0)
            return;

        handle.DrawRect(UIBox2.FromDimensions(new Vector2(inset, top), new Vector2(width, height)), Color.Black.WithAlpha(0.35f));

        var fill = WgRemaining is { } left ? WGChatRemaining.BarFill(left, WgLimit) : 1;
        var alpha = WgRemaining == null ? 0.35f : 0.9f;
        if (fill > 0)
            handle.DrawRect(UIBox2.FromDimensions(new Vector2(inset, top), new Vector2(width * fill, height)), Color.White.WithAlpha(alpha));
    }
}
