using System.IO;
using Content.Server.Chat.Managers;
using Content.Shared._WG.ShipAccess;
using Robust.Server.Player;
using Robust.Shared.ContentPack;
using Robust.Shared.EntitySerialization.Systems;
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
    public static bool ReadsBack(byte[] bytes)
    {
        try
        {
            return MapLoaderSystem.TryParse(new StringReader(Decompress(bytes)), out var data) && data != null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// A kept hull (an owned ship or a station) whose restores are given up on: its payload goes to disk for an
    /// admin, admins are told, and its owners if they are on. The record stays, so the hull is never sold empty or
    /// cleaned up with its contents still away.
    /// </summary>
    private void KeepForRecovery(WGStoredGrid record, string why)
    {
        if (Backend.TryGet(record.Key, out var bytes))
        {
            try
            {
                _resources.UserData.CreateDir(RecoveryDir);
                var file = RecoveryDir / $"{record.Key}.yml.gz";
                using (var stream = _resources.UserData.OpenWrite(file))
                {
                    stream.Write(bytes);
                }

                record.RecoveryFile = file.ToString();
            }
            catch (Exception e)
            {
                Log.Error($"Could not write the payload of {record.Name} ({record.Key}) for recovery: {e.GetType().Name}: {e.Message}");
            }
        }

        var path = record.RecoveryFile ?? Loc.GetString("wg-coldstore-recovery-none");
        Log.Error($"COLD STORE: gave up restoring {record.Name} ({record.Key}) after {record.Failures} tries: {why}. Payload: {path}. The hull and its record are kept; it can't be sold or cleaned up until an admin restores it.");
        _chat.SendAdminAnnouncement(Loc.GetString("wg-coldstore-admin-restore-failed",
            ("name", record.Name), ("key", record.Key), ("why", why), ("path", path)));

        if (!TryComp<WGShipAccessComponent>(record.StandIn, out var access))
            return;

        foreach (var user in access.OwnerUsers)
        {
            if (_players.TryGetSessionById(user, out var session))
                _chat.DispatchServerMessage(session, Loc.GetString("wg-coldstore-owner-restore-failed", ("name", record.Name)));
        }
    }
}
