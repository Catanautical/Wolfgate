using System.Numerics;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using static Robust.Client.UserInterface.Controls.BoxContainer;

namespace Content.Client._WG.Knotting;

/// <summary>The spawn-time yes/no for knotting this round.</summary>
public sealed class WGKnotConsentWindow : DefaultWindow
{
    public readonly Button AcceptButton;
    public readonly Button DenyButton;

    public WGKnotConsentWindow()
    {
        Title = Loc.GetString("wg-knotting-consent-title");

        Contents.AddChild(new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            Children =
            {
                new Label { Text = Loc.GetString("wg-knotting-consent-text") },
                new BoxContainer
                {
                    Orientation = LayoutOrientation.Horizontal,
                    Align = AlignMode.Center,
                    Children =
                    {
                        (AcceptButton = new Button { Text = Loc.GetString("wg-knotting-consent-accept") }),
                        new Control { MinSize = new Vector2(20, 0) },
                        (DenyButton = new Button { Text = Loc.GetString("wg-knotting-consent-deny") }),
                    },
                },
            },
        });
    }
}
