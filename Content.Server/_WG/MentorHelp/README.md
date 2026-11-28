# MentorHelp

Mentor Help: a ticket a player opens for a "how do I...?" question, answered by mentors on duty. A player has one
open ticket at a time; mentors claim, hand on, escalate to staff and resolve it, and the player rates it after. An
unclaimed ticket falls back to staff as a Gameplay ahelp. Players reach it from the menu bar, the lobby, Shift+F1,
`mhelp` and the how-to topic in Admin Help; staff can send an ahelp over to it.

`WGMentorHelpSystem` holds the round's tickets in memory and writes each message and state change to the database in
the background (`MentorTicket.Writes`). Responders are on-duty mentors (from `WGMentorSystem` in the `Mentors`
module) and staff with Adminhelp or Event. A ticket marked as about a secret role reaches only mentors out of the
round, and staff. Names follow decision D6: the asker sees responders only as "Mentor", responders see the asker only
by character name (the one played, or the one selected in the lobby), and staff see both. A responder's first post
claims an unclaimed ticket. The fallback puts the player's question into their ahelp as a Gameplay issue through
`BwoinkSystem.SendFromMentorHelp` (a partial here). Players can also use `mhelp <question>`.

On the client, `WGClientMentorHelpSystem` holds what the server sends, and `MentorHelpUIController` opens
`MentorHelpWindow` from the menu bar button, the lobby menu and Shift+F1 (`WGMentorHelpKeys`). Its tabs: the player's
own question (ask with a topic and the secret-role box, reply, end, rate, reopen); for responders, the queue; and for
mentors and staff, Settings (duty, starting off duty, the crown, the sound). In the queue, mentors claim, unclaim,
take over with a note, hand a question to another responder picked from those who can answer it, mark it answered,
send it to staff, reply, and reopen a closed one they held. The asker reopens a question closed in the last 10
minutes (answered, ended or idle) with Reopen or just by replying to it. Staff can do all of that on any ticket, including one another mentor holds, and reopen any
ticket closed in the last 10 minutes but for the round's end. A responder's own question is listed in their queue,
marked as theirs, so they see it is open, but only someone else can answer it (`CanList` against `CanSee`). The
menu button turns red when a reply or a new question arrives while the window is closed.

Every Mentor Help admin log entry starts "Mentor Help:" and names whoever acted with their role (Staff, Trainee
Mentor, Mentor, Senior Mentor, or the asker), and carries their session, so it shows when the logs are filtered by
player. Roster entries (duty, grant, tier, revoke, restore, resign, promotion, applications) start "Mentor roster:"
and carry the session of each player named who is online.

Helping the player find answers:

- As a player types a question, up to three guidebook pages whose names match it are offered
  (`MentorGuideLinks.Suggest`).
- Mentors link a page by searching for it under a ticket; the reply carries a `{guide:ENTRYID}` token, which every
  window shows as the page name, clickable (`WGGuideLinkTag`, `[wgguide=ID/]`). Tokens are plain text, so they
  survive the server's markup strip.
- Canned answers (`WGMentorHelpCannedSystem`, `wolfgate_mentor_canned`) are inserted from a searchable list under a ticket;
  Senior Mentors and staff with Adminhelp add, change and delete them there.
- Typing shows as `✎` in the queue and under the conversation, on both sides, and lapses after 10 seconds.
- A sound plays on a reply to the player's own question, and for responders on a new question or message unless
  they turn it off (`wg.mentor.sound`).

With the Admin Help:

- Players: the ahelp window shows how many Mentors are on duty with an Ask a Mentor button
  (`MentorHelpAHelpHeader`). Text sent under the How do I…? topic opens Mentor Help with the question filled in
  (`AHelpUIController.MentorHelp.cs`).
- Staff: **Send to Mentor Help** in the staff ahelp panel opens a ticket from the player's last ahelp line, tells
  both sides and resolves the ahelp. When it can't (the player left, wrote nothing since the last resolve, or is
  locked out of Mentor Help), a staff-only line in that player's ahelp says why. The player list shows `(Mentor)` before mentors and `?` before players with an
  open question, and the **Mentor Help** button opens the queue (`BwoinkControl.MentorHelp.cs`).
- Mentors: **Send to Staff** closes a ticket and puts it in the player's ahelp as a Gameplay issue, tagged
  `(MENTOR #n)`, with the conversation. The asker's **Report this Mentor** does the same as a Player issue.
  `BwoinkSystem.MentorHelp.cs` sends these without touching the upstream bwoink flow.

Ticket lines are copied to the mentors' Discord channel through `wg.mentor.discord_webhook`
(`WGMentorHelpDiscordSystem`).

Guidebook: "Getting help" (`WGMentorHelpGuide`, under the main guide list) explains Mentor Help and when to use the
Admin Help instead; the Mentor Code of Conduct (Mentors module) sits under it.

## Data

- `wolfgate_mentor_ticket`: one row per ticket, with the character name mentors saw, topic, flags, who held the claim
  (credited with the resolve), how it closed (`resolved`, `player`, `idle`, `round_end`, `escalated`, `fallback`)
  and the rating (1, -1 or none).
- `wolfgate_mentor_ticket_message`: each line, with its sender and role (`player`, `mentor`, `staff`, `system`).
  After `wg.mentor.transcript_days` the text and the rating comment are cleared; the rows stay for the numbers.
- `wolfgate_mentor_canned`: canned answers, each with an optional guidebook entry.

Read and written through `ServerDbManager.MentorHelp.cs`.

<!-- WOLFGATE-GENERATED START -->
<!-- Generated by python Tools/_WG/Ci/modules.py --write. Don't edit by hand. -->

## Files

### Server

- [`Content.Server/_WG/MentorHelp/BwoinkSystem.MentorHelp.cs`](BwoinkSystem.MentorHelp.cs)
- [`Content.Server/_WG/MentorHelp/Commands/MentorHelpCommand.cs`](Commands/MentorHelpCommand.cs)
- [`Content.Server/_WG/MentorHelp/MentorTicket.cs`](MentorTicket.cs)
- [`Content.Server/_WG/MentorHelp/ServerDbBase.MentorHelp.cs`](ServerDbBase.MentorHelp.cs)
- [`Content.Server/_WG/MentorHelp/ServerDbManager.MentorHelp.cs`](ServerDbManager.MentorHelp.cs)
- [`Content.Server/_WG/MentorHelp/WGMentorHelpCannedSystem.cs`](WGMentorHelpCannedSystem.cs)
- [`Content.Server/_WG/MentorHelp/WGMentorHelpDiscordSystem.cs`](WGMentorHelpDiscordSystem.cs)
- [`Content.Server/_WG/MentorHelp/WGMentorHelpSystem.cs`](WGMentorHelpSystem.cs)

### Shared

- [`Content.Shared/_WG/MentorHelp/MentorHelpCVars.cs`](../../../Content.Shared/_WG/MentorHelp/MentorHelpCVars.cs)
- [`Content.Shared/_WG/MentorHelp/MentorHelpEvents.cs`](../../../Content.Shared/_WG/MentorHelp/MentorHelpEvents.cs)
- [`Content.Shared/_WG/MentorHelp/WGMentorHelpKeys.cs`](../../../Content.Shared/_WG/MentorHelp/WGMentorHelpKeys.cs)

### Client

- [`Content.Client/_WG/MentorHelp/AHelpUIController.MentorHelp.cs`](../../../Content.Client/_WG/MentorHelp/AHelpUIController.MentorHelp.cs)
- [`Content.Client/_WG/MentorHelp/BwoinkControl.MentorHelp.cs`](../../../Content.Client/_WG/MentorHelp/BwoinkControl.MentorHelp.cs)
- [`Content.Client/_WG/MentorHelp/MentorGuideLinks.cs`](../../../Content.Client/_WG/MentorHelp/MentorGuideLinks.cs)
- [`Content.Client/_WG/MentorHelp/MentorHelpAHelpHeader.cs`](../../../Content.Client/_WG/MentorHelp/MentorHelpAHelpHeader.cs)
- [`Content.Client/_WG/MentorHelp/MentorHelpUIController.cs`](../../../Content.Client/_WG/MentorHelp/MentorHelpUIController.cs)
- [`Content.Client/_WG/MentorHelp/MentorHelpWindow.cs`](../../../Content.Client/_WG/MentorHelp/MentorHelpWindow.cs)
- [`Content.Client/_WG/MentorHelp/WGClientMentorHelpSystem.cs`](../../../Content.Client/_WG/MentorHelp/WGClientMentorHelpSystem.cs)
- [`Content.Client/_WG/MentorHelp/WGGuideLinkTag.cs`](../../../Content.Client/_WG/MentorHelp/WGGuideLinkTag.cs)

### Integration tests

- [`Content.IntegrationTests/Tests/_WG/MentorHelp/MentorAHelpHandoffTest.cs`](../../../Content.IntegrationTests/Tests/_WG/MentorHelp/MentorAHelpHandoffTest.cs)
- [`Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpDbTest.cs`](../../../Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpDbTest.cs)
- [`Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpExtrasTest.cs`](../../../Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpExtrasTest.cs)
- [`Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpRoutingTest.cs`](../../../Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpRoutingTest.cs)
- [`Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpStaffControlTest.cs`](../../../Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpStaffControlTest.cs)
- [`Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpTicketTest.cs`](../../../Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpTicketTest.cs)
- [`Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpWindowWorkflowTest.cs`](../../../Content.IntegrationTests/Tests/_WG/MentorHelp/MentorHelpWindowWorkflowTest.cs)

### Prototypes

- [`Resources/Prototypes/_WG/MentorHelp/guidebook.yml`](../../../Resources/Prototypes/_WG/MentorHelp/guidebook.yml)

### Localization

- [`Resources/Locale/en-US/_WG/MentorHelp/mentor-help.ftl`](../../../Resources/Locale/en-US/_WG/MentorHelp/mentor-help.ftl)

### Guidebook

- [`Resources/ServerInfo/_WG/MentorHelp/Guidebook/GettingHelp.xml`](../../../Resources/ServerInfo/_WG/MentorHelp/Guidebook/GettingHelp.xml)

## Non-modular edits

- [`Content.Client/Administration/UI/Bwoink/BwoinkControl.xaml`](../../../Content.Client/Administration/UI/Bwoink/BwoinkControl.xaml): Mentor Help on a row of its own, so it doesn't squeeze the player list
- [`Content.Client/Administration/UI/Bwoink/BwoinkControl.xaml.cs`](../../../Content.Client/Administration/UI/Bwoink/BwoinkControl.xaml.cs)
  - mentor badge and open question mark
  - Mentor Help buttons and markers
- [`Content.Client/Input/ContentContexts.cs`](../../../Content.Client/Input/ContentContexts.cs): Mentor Help key
- [`Content.Client/Lobby/UI/LobbyGui.xaml`](../../../Content.Client/Lobby/UI/LobbyGui.xaml): Mentor Help entry in the lobby menu, above the ahelp
- [`Content.Client/Lobby/UI/LobbyGui.xaml.cs`](../../../Content.Client/Lobby/UI/LobbyGui.xaml.cs)
- [`Content.Client/Options/UI/Tabs/KeyRebindTab.xaml.cs`](../../../Content.Client/Options/UI/Tabs/KeyRebindTab.xaml.cs): Mentor Help key
- [`Content.Client/UserInterface/Systems/Bwoink/AHelpUIController.cs`](../../../Content.Client/UserInterface/Systems/Bwoink/AHelpUIController.cs)
  - a how-to question goes to Mentor Help instead
  - the how-to entry
  - mentors on duty and Ask a Mentor
- [`Content.Client/UserInterface/Systems/MenuBar/GameTopMenuBarUIController.cs`](../../../Content.Client/UserInterface/Systems/MenuBar/GameTopMenuBarUIController.cs): Mentor Help button
- [`Content.Client/UserInterface/Systems/MenuBar/Widgets/GameTopMenuBar.xaml`](../../../Content.Client/UserInterface/Systems/MenuBar/Widgets/GameTopMenuBar.xaml)
  - mh namespace for the Mentor Help key
  - Mentor Help button beside ahelp
- [`Content.Server.Database/Model.cs`](../../../Content.Server.Database/Model.cs)
  - Mentor Help tickets, their messages and the canned answers
  - messages gone with their ticket, tickets searched by player, mentor and date
- [`Content.Shared.Database/LogType.cs`](../../../Content.Shared.Database/LogType.cs): Mentor Help ticket messages and state
- [`Resources/keybinds.yml`](../../../Resources/keybinds.yml): Mentor Help on Shift+F1, beside the ahelp
- [`Resources/Prototypes/_NF/Guidebook/nf14.yml`](../../../Resources/Prototypes/_NF/Guidebook/nf14.yml): getting help, Mentor Help and the Mentor Code of Conduct
- [`Resources/ServerInfo/_Mono/Guidebook/Rules/Six_Ahelp.xml`](../../../Resources/ServerInfo/_Mono/Guidebook/Rules/Six_Ahelp.xml): Rule 6 points to Mentor Help

<!-- WOLFGATE-GENERATED END -->
