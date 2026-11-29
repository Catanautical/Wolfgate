using System.IO;
using System.Linq;
using System.Text.Json;
using Content.Server.Administration.Managers;
using Content.Server.Administration.Systems;
using Content.Server.GameTicking;
using Content.Shared._WG.CaseFiles;
using Content.Shared.Administration;
using Content.Shared.GameTicking;
using Robust.Server.Player;
using Robust.Shared.ContentPack;
using Robust.Shared.Enums;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server._WG.CaseFiles;

/// <summary>
/// Case files: folders of logs, report sections and notes that staff with the Logs flag build together during a round.
/// Each round's files are saved under the server's data folder as they change; at round end they become read-only
/// archives that can still be opened and pasted from.
/// </summary>
public sealed class WGCaseFileSystem : EntitySystem
{
    [Dependency] private IAdminManager _admins = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private BwoinkSystem _bwoink = default!;
    [Dependency] private GameTicker _ticker = default!;

    private static readonly ResPath Folder = new("/wg_case_files");
    private static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(60);
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };

    public const int MaxCases = 100;
    public const int MaxEntries = 300;
    public const int MaxAddAtOnce = 50;
    public const int MaxTitle = 120;
    public const int MaxText = 4000;
    private const int ArchiveListLength = 60;

    private readonly Dictionary<int, WGCaseFile> _cases = new();
    private readonly HashSet<ICommonSession> _subscribers = new();
    private int _round;
    private int _nextId = 1;
    private bool _dirty;
    private TimeSpan _nextSave;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeNetworkEvent<WGCaseFilesSubscribeMessage>(OnSubscribe);
        SubscribeNetworkEvent<WGCaseFileCreateMessage>(OnCreate);
        SubscribeNetworkEvent<WGCaseFileRenameMessage>(OnRename);
        SubscribeNetworkEvent<WGCaseFileDeleteMessage>(OnDelete);
        SubscribeNetworkEvent<WGCaseFileAddMessage>(OnAdd);
        SubscribeNetworkEvent<WGCaseFileRemoveEntryMessage>(OnRemoveEntry);
        SubscribeNetworkEvent<WGCaseFilePasteMessage>(OnPaste);
        SubscribeNetworkEvent<WGCaseFileArchiveListRequest>(OnArchiveList);
        SubscribeNetworkEvent<WGCaseFileArchiveOpenMessage>(OnArchiveOpen);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
        _players.PlayerStatusChanged += OnPlayerStatus;
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _players.PlayerStatusChanged -= OnPlayerStatus;
        Save();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_dirty || _timing.RealTime < _nextSave)
            return;

        _nextSave = _timing.RealTime + SaveInterval;
        Save();
    }

    /// <summary>This round's case files.</summary>
    public IReadOnlyCollection<WGCaseFile> Cases => _cases.Values;

    private bool CanUse(ICommonSession session)
    {
        return _admins.HasAdminFlag(session, AdminFlags.Logs);
    }

    private void OnPlayerStatus(object? sender, SessionStatusEventArgs args)
    {
        if (args.NewStatus == SessionStatus.Disconnected)
            _subscribers.Remove(args.Session);
    }

    #region Round and storage

    /// <summary>The round is over: its files are saved for good and the next round starts with none.</summary>
    private void OnRoundRestart(RoundRestartCleanupEvent ev)
    {
        Save();
        _cases.Clear();
        _nextId = 1;
        _round = 0;
        foreach (var session in Subscribers())
        {
            RaiseNetworkEvent(new WGCaseFilesResetMessage(_ticker.RoundId, new List<WGCaseFile>()), session);
        }
    }

    /// <summary>The round new files belong to; set by the first file of a round.</summary>
    private int Round()
    {
        if (_round == 0)
            _round = _ticker.RoundId;
        return _round;
    }

    private static ResPath RoundPath(int round)
    {
        return Folder / $"round-{round}.json";
    }

    /// <summary>Writes this round's files to disk; a round with none writes nothing.</summary>
    private void Save()
    {
        _dirty = false;
        if (_round == 0)
            return;

        try
        {
            _resources.UserData.CreateDir(Folder);
            var files = _cases.Values.OrderBy(c => c.Id).ToList();
            _resources.UserData.WriteAllText(RoundPath(_round), JsonSerializer.Serialize(files, Json));
        }
        catch (Exception e)
        {
            Log.Error($"Saving case files for round {_round} failed: {e}");
        }
    }

    /// <summary>A past round's files, marked read-only; empty when there are none.</summary>
    private List<WGCaseFile> LoadArchive(int round)
    {
        try
        {
            if (!_resources.UserData.TryReadAllText(RoundPath(round), out var text))
                return new List<WGCaseFile>();

            var files = JsonSerializer.Deserialize<List<WGCaseFile>>(text, Json) ?? new List<WGCaseFile>();
            foreach (var file in files)
            {
                file.Archived = true;
            }

            return files;
        }
        catch (Exception e)
        {
            Log.Error($"Reading case files for round {round} failed: {e}");
            return new List<WGCaseFile>();
        }
    }

    private void OnArchiveList(WGCaseFileArchiveListRequest msg, EntitySessionEventArgs args)
    {
        if (!CanUse(args.SenderSession))
            return;

        var rounds = new List<int>();
        try
        {
            if (_resources.UserData.Exists(Folder))
            {
                foreach (var name in _resources.UserData.DirectoryEntries(Folder))
                {
                    var file = Path.GetFileNameWithoutExtension(name);
                    if (file.StartsWith("round-") && int.TryParse(file["round-".Length..], out var round) && round != _round)
                        rounds.Add(round);
                }
            }
        }
        catch (Exception e)
        {
            Log.Error($"Listing case file archives failed: {e}");
        }

        rounds.Sort((a, b) => b.CompareTo(a));
        RaiseNetworkEvent(new WGCaseFileArchiveListMessage(rounds.Take(ArchiveListLength).ToList()), args.SenderSession);
    }

    private void OnArchiveOpen(WGCaseFileArchiveOpenMessage msg, EntitySessionEventArgs args)
    {
        if (!CanUse(args.SenderSession) || msg.Round <= 0 || msg.Round == _round)
            return;

        RaiseNetworkEvent(new WGCaseFileArchiveMessage(msg.Round, LoadArchive(msg.Round)), args.SenderSession);
    }

    #endregion

    #region Editing

    private IEnumerable<ICommonSession> Subscribers()
    {
        return _subscribers.Where(s => s.Status == SessionStatus.InGame && CanUse(s)).ToList();
    }

    private void Changed(WGCaseFile file, bool deleted = false, string? createdBy = null)
    {
        _dirty = true;
        var update = new WGCaseFileUpdateMessage(file, deleted, createdBy);
        foreach (var session in Subscribers())
        {
            RaiseNetworkEvent(update, session);
        }
    }

    private void OnSubscribe(WGCaseFilesSubscribeMessage msg, EntitySessionEventArgs args)
    {
        var session = args.SenderSession;
        if (!msg.Subscribe)
        {
            _subscribers.Remove(session);
            return;
        }

        if (!CanUse(session))
            return;

        _subscribers.Add(session);
        RaiseNetworkEvent(new WGCaseFilesResetMessage(_round == 0 ? _ticker.RoundId : _round, _cases.Values.ToList()), session);
    }

    private static string Clip(string text, int length)
    {
        text = text.Trim();
        return text.Length > length ? text[..length] : text;
    }

    private void OnCreate(WGCaseFileCreateMessage msg, EntitySessionEventArgs args)
    {
        var staff = args.SenderSession;
        if (!CanUse(staff) || _cases.Count >= MaxCases)
            return;

        var title = Clip(msg.Title, MaxTitle);
        var file = new WGCaseFile
        {
            Id = _nextId++,
            RoundId = Round(),
            Title = title.Length > 0 ? title : Loc.GetString("wg-case-default-title", ("number", _nextId - 1)),
            Owner = staff.Name,
            Created = DateTime.UtcNow,
            TicketNumber = msg.TicketNumber is > 0 ? msg.TicketNumber : null,
        };
        _cases[file.Id] = file;
        Changed(file, createdBy: staff.Name);
    }

    private void OnRename(WGCaseFileRenameMessage msg, EntitySessionEventArgs args)
    {
        var title = Clip(msg.Title, MaxTitle);
        if (!CanUse(args.SenderSession) || title.Length == 0 || !_cases.TryGetValue(msg.Id, out var file))
            return;

        file.Title = title;
        Changed(file);
    }

    private void OnDelete(WGCaseFileDeleteMessage msg, EntitySessionEventArgs args)
    {
        if (!CanUse(args.SenderSession) || !_cases.Remove(msg.Id, out var file))
            return;

        Log.Info($"{args.SenderSession.Name} deleted case file {file.Id} \"{file.Title}\" of round {file.RoundId}");
        Changed(file, deleted: true);
    }

    private void OnAdd(WGCaseFileAddMessage msg, EntitySessionEventArgs args)
    {
        var staff = args.SenderSession;
        if (!CanUse(staff) || !_cases.TryGetValue(msg.Id, out var file))
            return;

        var nextEntry = file.Entries.Count == 0 ? 1 : file.Entries.Max(e => e.Id) + 1;
        foreach (var draft in msg.Entries.Take(MaxAddAtOnce))
        {
            if (file.Entries.Count >= MaxEntries)
                break;

            var text = Clip(draft.Text, MaxText);
            if (text.Length == 0)
                continue;

            file.Entries.Add(new WGCaseEntry
            {
                Id = nextEntry++,
                Kind = draft.Kind,
                Author = staff.Name,
                Added = DateTime.UtcNow,
                Title = Clip(draft.Title, MaxTitle),
                Text = text,
                LogId = draft.Kind == WGCaseEntryKind.Log ? draft.LogId : null,
                LogRound = draft.Kind == WGCaseEntryKind.Log ? draft.LogRound : null,
            });
        }

        Changed(file);
    }

    private void OnRemoveEntry(WGCaseFileRemoveEntryMessage msg, EntitySessionEventArgs args)
    {
        if (!CanUse(args.SenderSession) || !_cases.TryGetValue(msg.Id, out var file) || file.Entries.RemoveAll(e => e.Id == msg.EntryId) == 0)
            return;

        Changed(file);
    }

    #endregion

    #region Evidence

    /// <summary>
    /// Posts the picked entries in the player's ticket as the staffer's reply. Entity ids and every username but the
    /// player's own are taken out; character names stay.
    /// </summary>
    private void OnPaste(WGCaseFilePasteMessage msg, EntitySessionEventArgs args)
    {
        var staff = args.SenderSession;
        if (!CanUse(staff) || !_bwoink.WGCanAnswer(staff, msg.Player) || msg.EntryIds.Count == 0)
            return;

        var file = msg.Round == _round || _round == 0 && msg.Round == _ticker.RoundId
            ? _cases.GetValueOrDefault(msg.Id)
            : LoadArchive(msg.Round).FirstOrDefault(c => c.Id == msg.Id);
        if (file == null)
            return;

        var picked = new HashSet<int>(msg.EntryIds);
        var entries = file.Entries.Where(e => picked.Contains(e.Id)).ToList();
        if (entries.Count == 0)
            return;

        var keep = _players.TryGetPlayerData(msg.Player, out var data) ? data.UserName : null;
        var usernames = _players.GetAllPlayerData().Select(p => p.UserName).ToList();
        var hidden = Loc.GetString("wg-case-paste-hidden");
        var deleted = Loc.GetString("wg-case-paste-deleted");

        var lines = new List<string>();
        foreach (var entry in entries)
        {
            var title = WGCaseFileText.Sanitize(entry.Title, usernames, keep, hidden, deleted);
            var text = WGCaseFileText.Sanitize(entry.Text, usernames, keep, hidden, deleted);
            lines.Add(entry.Kind == WGCaseEntryKind.Note || title.Length == 0 ? $"• {text}" : $"• {title} {text}");
        }

        var header = Loc.GetString("wg-case-paste-header", ("count", entries.Count));
        foreach (var chunk in WGCaseFileText.Chunk(header, lines))
        {
            _bwoink.WGSendAsStaff(staff, new SharedBwoinkSystem.BwoinkTextMessage(msg.Player, staff.UserId, chunk));
        }

        Log.Info($"{staff.Name} pasted {entries.Count} entries of case file {file.Id} (round {file.RoundId}) into the ahelp of {msg.Player}");
    }

    #endregion
}
