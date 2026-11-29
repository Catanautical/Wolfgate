#nullable enable
using System.Linq;
using System.Numerics;
using Content.Client._WG.UserInterface.ResizeEdges;
using Content.Client.UserInterface.Controls;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._WG.UserInterface;

/// <summary>A resizable window's edge takes the press over its contents and a few pixels past its frame.</summary>
[TestFixture]
[TestOf(typeof(WGResizeEdge))]
public sealed class WGResizeEdgeTest
{
    [Test]
    public async Task WindowEdgesWinOverTheirContents()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;
        var ui = client.ResolveDependency<IUserInterfaceManager>();
        FancyWindow fancy = default!;
        DefaultWindow plain = default!;
        FancyWindow fixedSize = default!;

        // Side by side on the 1280x720 headless screen, each filled edge to edge with a control that takes presses.
        await client.WaitPost(() =>
        {
            fancy = new FancyWindow { Title = "Fancy", SetSize = new Vector2(400, 300) };
            fancy.ContentsContainer.AddChild(Filler());
            fancy.Open(new Vector2(100, 100));
            plain = new DefaultWindow { Title = "Plain", SetSize = new Vector2(400, 300) };
            plain.Contents.AddChild(Filler());
            plain.Open(new Vector2(600, 100));
            fixedSize = new FancyWindow { Title = "Fixed", SetSize = new Vector2(400, 250), Resizable = false };
            fixedSize.ContentsContainer.AddChild(Filler());
            fixedSize.Open(new Vector2(600, 450));
        });
        await pair.RunTicksSync(5);

        await client.WaitAssertion(() =>
        {
            foreach (var window in new BaseWindow[] { fancy, plain })
            {
                var name = window.GetType().Name;
                var (w, h) = (window.PixelSize.X, window.PixelSize.Y);
                Assert.Multiple(() =>
                {
                    Assert.That(At(ui, window, w - 1, h / 2f), Is.InstanceOf<WGResizeEdge>(), $"{name}: its contents cover the right edge");
                    Assert.That(At(ui, window, 1, h / 2f), Is.InstanceOf<WGResizeEdge>(), $"{name}: its contents cover the left edge");
                    Assert.That(At(ui, window, w + 4, h / 2f), Is.InstanceOf<WGResizeEdge>(), $"{name}: no grab just past the right edge");
                    Assert.That(At(ui, window, w / 2f, h + 4), Is.InstanceOf<WGResizeEdge>(), $"{name}: no grab just past the bottom edge");
                    Assert.That(At(ui, window, w - 10, h / 2f), Is.Not.InstanceOf<WGResizeEdge>(), $"{name}: the grab reaches too far in");
                    Assert.That(At(ui, window, w + 10, h / 2f), Is.Not.InstanceOf<WGResizeEdge>(), $"{name}: the grab reaches too far out");
                    Assert.That(window.Children.OfType<WGResizeEdge>().Count(), Is.EqualTo(1));
                    // Overlays that ignore the mouse, like the branding header, may sit above it.
                    var above = window.Children.SkipWhile(c => c is not WGResizeEdge).Skip(1);
                    Assert.That(above.Where(c => c.MouseFilter != Control.MouseFilterMode.Ignore), Is.Empty,
                        $"{name}: a control that takes presses sits above the strip");
                });
            }

            Assert.That(At(ui, fixedSize, fixedSize.PixelSize.X + 4, fixedSize.PixelSize.Y / 2f), Is.Not.InstanceOf<WGResizeEdge>(),
                "A window that can't be resized got a grab past its frame.");

            // Hovered, the strip widens, so a pixel's drift across its edge doesn't flip the cursor.
            var strip = fancy.Children.OfType<WGResizeEdge>().Single();
            var (fw, fh) = (fancy.PixelSize.X, fancy.PixelSize.Y);
            Assert.That(At(ui, fancy, fw + 8, fh / 2f), Is.Not.InstanceOf<WGResizeEdge>(), "Unhovered, the strip reaches 6 out.");
            ui.SetHovered(strip);
            Assert.Multiple(() =>
            {
                Assert.That(At(ui, fancy, fw + 8, fh / 2f), Is.SameAs(strip), "Hovered, the strip should reach further out.");
                Assert.That(At(ui, fancy, fw - 5, fh / 2f), Is.SameAs(strip), "Hovered, the strip should reach further in.");
                Assert.That(At(ui, fancy, fw + 12, fh / 2f), Is.Not.SameAs(strip));
            });
            ui.SetHovered(null);
            Assert.That(At(ui, fancy, fw + 8, fh / 2f), Is.Not.InstanceOf<WGResizeEdge>(), "Unhovered again, it shrinks back.");

            fancy.Close();
            plain.Close();
            fixedSize.Close();
        });

        // Opening again doesn't add a second strip.
        await client.WaitPost(() => fancy.Open(new Vector2(100, 100)));
        await pair.RunTicksSync(1);
        await client.WaitAssertion(() =>
        {
            Assert.That(fancy.Children.OfType<WGResizeEdge>().Count(), Is.EqualTo(1));
            fancy.Close();
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public void CursorMatchesTheEdgeAndCorner()
    {
        var all = DirectionFlag.North | DirectionFlag.South | DirectionFlag.East | DirectionFlag.West;
        var size = new Vector2(400, 300);
        Assert.Multiple(() =>
        {
            Assert.That(WGResizeEdge.ShapeAt(all, new Vector2(401, 150), size), Is.EqualTo(Control.CursorShape.HResize));
            Assert.That(WGResizeEdge.ShapeAt(all, new Vector2(-4, 150), size), Is.EqualTo(Control.CursorShape.HResize));
            Assert.That(WGResizeEdge.ShapeAt(all, new Vector2(200, 302), size), Is.EqualTo(Control.CursorShape.VResize));
            Assert.That(WGResizeEdge.ShapeAt(all, new Vector2(200, 1), size), Is.EqualTo(Control.CursorShape.VResize));
            // Within the windows' 7-pixel corner, as their drag code resizes both ways there.
            Assert.That(WGResizeEdge.ShapeAt(all, new Vector2(401, 295), size), Is.EqualTo(Control.CursorShape.NWSEResize));
            Assert.That(WGResizeEdge.ShapeAt(all, new Vector2(1, 5), size), Is.EqualTo(Control.CursorShape.NWSEResize));
            Assert.That(WGResizeEdge.ShapeAt(all, new Vector2(398, -2), size), Is.EqualTo(Control.CursorShape.NESWResize));
            Assert.That(WGResizeEdge.ShapeAt(all, new Vector2(-1, 304), size), Is.EqualTo(Control.CursorShape.NESWResize));
            // The chat box resizes from its left and bottom only.
            // Hovered and widened, 5 in from the right edge is still the edge.
            Assert.That(WGResizeEdge.ShapeAt(all, new Vector2(395, 150), size, WGResizeEdge.HoverInside),
                Is.EqualTo(Control.CursorShape.HResize));
            var chat = DirectionFlag.West | DirectionFlag.South;
            Assert.That(WGResizeEdge.ShapeAt(chat, new Vector2(1, 2), size), Is.EqualTo(Control.CursorShape.HResize));
            Assert.That(WGResizeEdge.ShapeAt(chat, new Vector2(1, 299), size), Is.EqualTo(Control.CursorShape.NESWResize));
        });
    }

    private static Control Filler()
    {
        return new PanelContainer
        {
            MouseFilter = Control.MouseFilterMode.Stop,
            HorizontalExpand = true,
            VerticalExpand = true,
        };
    }

    private static Control? At(IUserInterfaceManager ui, Control window, float x, float y)
    {
        return ui.MouseGetControl(new ScreenCoordinates(window.GlobalPixelPosition + new Vector2(x, y), window.Window!.Id));
    }
}
