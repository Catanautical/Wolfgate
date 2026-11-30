using System.IO;
using System.Threading.Tasks;
using Content.Server.Chat.Managers;
using Content.Shared._WG.ShipAccess;
using Robust.Server.Player;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Utility;

namespace Content.Server._WG.ColdStorage;

/// <summary>
/// Checks a payload reads back before anything is deleted, and keeps a kept hull's payload for an admin once its
/// restores have been given up on.
/// </summary>
public sealed partial class WGColdStoreSystem
{
    [Dependency] private IResourceManager _resources = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private IPlayerManager _players = default!;

    /// <summary>Where given-up payloads are written, under the server's data directory.</summary>
    public static readonly ResPath RecoveryDir = new("/wg_coldstore");

    /// <summary>For tests: the next store's payload is treated as one that did not read back.</summary>
    public bool FailNextVerify;

    /// <summary>
    /// Whether gzipped bytes unpack and parse back into a file. Run on a worker after compression, before the store
    /// deletes anything, so a payload that could never be loaded aborts the store instead.
    /// </summary>
    public static bool ReadsBack(byte[] bytes, int? expected = null)
    {
        try
        {
            if (!MapLoaderSystem.TryParse(new StringReader(Decompress(bytes)), out var data) || data == null)
                return false;

            return expected == null || CountEntities(data) == expected;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>How long a recovery file is kept on disk after the round that wrote it.</summary>
    public static readonly TimeSpan RecoveryKeptFor = TimeSpan.FromDays(7);

    /// <summary>Recovery notices sent to admins this round, for tests.</summary>
    public int RecoveryNotices;

    /// <summary>How many entities a parsed file holds, across its prototype groups.</summary>
    private static int CountEntities(MappingDataNode data)
    {
        if (!data.TryGet("entities", out SequenceDataNode? groups))
            return 0;

        var count = 0;
        foreach (var group in groups)
        {
            if (group is MappingDataNode mapping && mapping.TryGet("entities", out SequenceDataNode? entities))
                count += entities.Count;
        }

        return count;
    }

    /// <summary>
    /// A kept hull (an owned ship or a station) whose restores are given up on: its payload is written to disk on a
    /// worker for an admin, admins are told, and its owners if they are on. The record stays, so the hull is never
    /// sold empty or cleaned up with its contents still away. Done once per record; later failed tries only log.
    /// </summary>
    private void KeepForRecovery(WGStoredGrid record, string why)
    {
        if (record.RecoveryFile != null)
        {
            Log.Error($"COLD STORE: {record.Name} ({record.Key}) is still given up on after {record.Failures} tries: {why}. Its payload is at {RecoveryPath(record.RecoveryFile)}.");
            return;
        }

        var shown = Loc.GetString("wg-coldstore-recovery-none");
        if (Backend.TryGet(record.Key, out var bytes))
        {
            var file = RecoveryDir / $"{record.Key}.yml.gz";
            record.RecoveryFile = file.ToString();
            shown = RecoveryPath(record.RecoveryFile);
            var data = bytes;
            var log = Log;
            var name = record.Name;
            record.RecoveryWrite = Task.Run(() =>
            {
                try
                {
                    _resources.UserData.CreateDir(RecoveryDir);
                    using var stream = _resources.UserData.OpenWrite(file);
                    stream.Write(data);
                }
                catch (Exception e)
                {
                    log.Error($"Could not write the payload of {name} for recovery to {file}: {e.GetType().Name}: {e.Message}");
                }
            });
        }

        RecoveryNotices++;
        Log.Error($"COLD STORE: gave up restoring {record.Name} ({record.Key}) after {record.Failures} tries: {why}. Payload: {shown}. The hull and its record are kept; it can't be sold or cleaned up until an admin restores it.");
        _chat.SendAdminAnnouncement(Loc.GetString("wg-coldstore-admin-restore-failed",
            ("name", record.Name), ("key", record.Key), ("why", why), ("path", shown)));

        if (!TryComp<WGShipAccessComponent>(record.StandIn, out var access))
            return;

        foreach (var user in access.OwnerUsers)
        {
            if (_players.TryGetSessionById(user, out var session))
                _chat.DispatchServerMessage(session, Loc.GetString("wg-coldstore-owner-restore-failed", ("name", record.Name)));
        }
    }

    /// <summary>The recovery file as an admin finds it on the server's disk, or its data path where there is no disk.</summary>
    private string RecoveryPath(string file)
    {
        return _resources.UserData.RootDir is { } root
            ? Path.Combine(root, file.TrimStart('/').Replace('/', Path.DirectorySeparatorChar))
            : file;
    }

    /// <summary>Deletes a record's recovery file, once it is written, now that its grid is back or gone.</summary>
    private void DropRecovery(WGStoredGrid record)
    {
        if (record.RecoveryFile is not { } file)
            return;

        record.RecoveryFile = null;
        var path = new ResPath(file);
        var write = record.RecoveryWrite ?? Task.CompletedTask;
        record.RecoveryWrite = null;
        var log = Log;
        write.ContinueWith(_ =>
        {
            try
            {
                if (_resources.UserData.Exists(path))
                    _resources.UserData.Delete(path);
            }
            catch (Exception e)
            {
                log.Warning($"Could not delete the recovery file {path}: {e.Message}");
            }
        });
    }

    /// <summary>Deletes recovery files older than <see cref="RecoveryKeptFor"/>, which outlive the round that wrote them.</summary>
    private void PruneRecovery()
    {
        if (_resources.UserData.RootDir is not { } root)
            return;

        var dir = Path.Combine(root, RecoveryDir.ToString().TrimStart('/'));
        if (!Directory.Exists(dir))
            return;

        var cutoff = DateTime.UtcNow - RecoveryKeptFor;
        foreach (var file in Directory.EnumerateFiles(dir, "*.yml.gz"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                    File.Delete(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warning($"Could not prune the recovery file {file}: {e.Message}");
            }
        }
    }
}