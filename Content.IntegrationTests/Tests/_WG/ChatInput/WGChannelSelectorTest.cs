#nullable enable
using System.Linq;
using Content.Client.Stylesheets;
using Content.Client.UserInterface.Systems.Chat.Controls;
using Content.Shared.Chat;
using Content.Shared.Radio;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._WG.ChatInput;

/// <summary>The channel list: descriptions, a remembered radio channel, and the override marker.</summary>
[TestFixture]
[TestOf(typeof(ChannelSelectorButton))]
public sealed class WGChannelSelectorTest
{
    [Test]
    public async Task PickedRadioChannelSendsWithItsKey()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var client = pair.Client;

        await client.WaitAssertion(() =>
        {
            var engineering = client.ProtoMan.Index<RadioChannelPrototype>("Engineering");
            var button = new ChannelSelectorButton();

            Assert.That(button.WgRadioPrefix(), Is.EqualTo(";"), "With no channel picked, Radio uses the main channel.");

            button.WgSelectRadio(engineering);
            Assert.Multiple(() =>
            {
                Assert.That(button.SelectedChannel, Is.EqualTo(ChatSelectChannel.Radio));
                Assert.That(button.WgRadioPrefix(), Is.EqualTo($":{engineering.KeyCode} "));
            });

            // Shows the picked channel, and marks a typed prefix that goes elsewhere.
            button.UpdateChannelSelectButton(ChatSelectChannel.Radio, null);
            Assert.That(button.Text, Is.EqualTo(client.ResolveDependency<ILocalizationManager>().GetString(engineering.Name)));
            button.UpdateChannelSelectButton(ChatSelectChannel.OOC, null);
            Assert.That(button.ToolTip, Is.Not.Null.And.Not.Empty, "A prefix overriding the selection should say so.");

            button.Select(ChatSelectChannel.Local);
            Assert.That(button.WgRadioPrefix(), Is.EqualTo(";"), "Leaving Radio forgets the picked channel.");

            // The characters left take the channel's place on the button while there is text, and give it back.
            button.UpdateChannelSelectButton(ChatSelectChannel.Local, null);
            var name = button.Text;
            var color = button.Modulate;
            button.WgSetRemaining(ChannelSelectorButton.WgWarnRemaining + 1);
            Assert.Multiple(() =>
            {
                Assert.That(button.Text, Is.EqualTo((ChannelSelectorButton.WgWarnRemaining + 1).ToString()));
                Assert.That(button.Modulate, Is.EqualTo(color), "With room to spare the count keeps the channel's colour.");
                Assert.That(button.ToolTip, Does.Contain(name!), "The tooltip should still name the channel.");
            });
            button.WgSetRemaining(ChannelSelectorButton.WgWarnRemaining);
            Assert.That(button.Modulate, Is.EqualTo(StyleNano.ConcerningOrangeFore));
            button.WgSetRemaining(-1);
            Assert.That(button.Text, Is.EqualTo("-1"));
            Assert.That(button.Modulate, Is.EqualTo(StyleNano.DangerousRedFore));

            // A prefix typed meanwhile changes what the count stands in for, not the count.
            button.UpdateChannelSelectButton(ChatSelectChannel.OOC, null);
            Assert.That(button.Text, Is.EqualTo("-1"));
            button.WgSetRemaining(null);
            Assert.That(button.Text, Does.Contain(ChannelSelectorButton.ChannelSelectorName(ChatSelectChannel.OOC)));
            button.UpdateChannelSelectButton(ChatSelectChannel.Local, null);
            Assert.That(button.Text, Is.EqualTo(name));
            Assert.That(button.Modulate, Is.EqualTo(color));

            // Every channel in the list says what it's for, and the list runs down the screen.
            foreach (var channel in ChannelSelectorPopup.ChannelSelectorOrder)
            {
                var item = new ChannelSelectorItemButton(channel);
                Assert.That(item.ToolTip, Is.Not.Null.And.Not.Empty, $"{channel} has no description.");
            }

            var list = button.Popup.Children.OfType<BoxContainer>().Single();
            Assert.That(list.Orientation, Is.EqualTo(BoxContainer.LayoutOrientation.Vertical));
        });

        await pair.CleanReturnAsync();
    }
}
