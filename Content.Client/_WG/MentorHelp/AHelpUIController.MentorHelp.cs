using Content.Client._WG.MentorHelp;

namespace Content.Client.UserInterface.Systems.Bwoink;

public sealed partial class AHelpUIController
{
    /// <summary>
    /// When the player picked the how-to topic, hands their text to Mentor Help instead of sending it to staff.
    /// True when it did.
    /// </summary>
    private bool WgSendToMentorHelp(string text)
    {
        // The plain player window or the ticket window, whichever this player has.
        var selector = (UIHelper as UserAHelpUIHandler)?.CategorySelector
                       ?? (UIHelper as Content.Client._WG.AHelpTickets.WGPlayerAHelpUIHandler)?.CategorySelector;
        if (selector is not { HowTo: true })
            return false;

        selector.Reset();
        UIManager.GetUIController<MentorHelpUIController>().AskFromAHelp(text);
        return true;
    }
}
