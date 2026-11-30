using System.IO;
using System.Threading.Tasks;
using Content.Server._WG.Planets;
using Content.Shared._WG.Caverns;
using Content.Shared.Mind.Components;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;

namespace Content.Server._WG.ColdStorage;

/// <summary>Saving, deleting and rebuilding a world, each a slice a tick.</summary>
public sealed partial class WGPlanetStoreSystem
{
    /// <summary>
    /// Starts unloading a world: marks its layers and hulls hollow, so atmos stops before their walls go, and lists
    /// what stands on them for <see cref="StepSorting"/> to sort a slice a tick.
    /// </summary>
    private void BeginUnload(WGStoredPlanet planet, WGPlanetNetworkComponent net)
    {
        planet.Tops.Clear();
        planet.Slept.Clear();
        planet.Entities.Clear();
        planet.Hollow.Clear();
        planet.Pending.Clear();
        planet.Kept.Clear();
        planet.StoredSet.Clear();
        planet.SortNext = 0;
        planet.Sorted = false;
        planet.Next = 0;
        planet.Frozen = 0;
        planet.Froze.Clear();
        planet.Errors = 0;
        planet.KeptEntities = 0;
        planet.SaveMs = 0;
        planet.DeleteMs = 0;
        planet.SaveTicks = 0;
        planet.DeleteTicks = 0;
        planet.SaveWorstMs = 0;
        planet.SaveWorstStep = string.Empty;
        planet.SaveWorstGcMs = 0;
        planet.DeleteWorstMs = 0;
        planet.SweepNext = 0;
        planet.Zip = null;
        planet.File = null;
        planet.LoadWanted = false;

        foreach (var layer in Maps(net, false))
        {
            if (TerminatingOrDeleted(layer))
                continue;

            planet.Hollow.Add(layer);
            var children = Transform(layer).ChildEnumerator;
            while (children.MoveNext(out var child))
            {
                // A hull standing on the world stays, as a ship's does in space; what is on it is sorted like the rest.
                if (_gridQuery.HasComp(child))
                {
                    planet.Hollow.Add(child);
                    var aboard = Transform(child).ChildEnumerator;
                    while (aboard.MoveNext(out var onHull))
                    {
                        planet.Pending.Add(onHull);
                    }

                    continue;
                }

                planet.Pending.Add(child);
            }
        }

        foreach (var uid in planet.Hollow)
        {
            _stasis.SetHollow(uid, true);
            _away.Add(uid);
        }

        planet.State = WGPlanetStoreState.Saving;
        _saving = planet;
    }

    /// <summary>
    /// Sorts this tick's share of what stands on a world into what goes into the file and what stays, and puts what
    /// stays to sleep. Once all is sorted the serializer is made and the ids reserved. True when sorting is done.
    /// </summary>
    private bool StepSorting(WGStoredPlanet planet)
    {
        while (planet.SortNext < planet.Pending.Count)
        {
            if (_timer.Elapsed.TotalMilliseconds >= _budgetMs)
                return false;

            var top = planet.Pending[planet.SortNext++];
            // Something that has since gone, or moved off the layer or hull it stood on, is sorted with its new tree
            // if that comes later, or set down as a newcomer when its tree is deleted.
            if (TerminatingOrDeleted(top) || !planet.Hollow.Contains(Transform(top).ParentUid))
                continue;

            Sort(planet, top, planet.Kept, planet.StoredSet);
        }

        // What stays sleeps until the world is whole again; what the site stash already put to sleep is its own.
        foreach (var top in planet.Kept)
        {
            _walk.Clear();
            _walk.Add(top);
            for (var i = 0; i < _walk.Count; i++)
            {
                planet.KeptEntities++;
                if (_stash.PauseEntity(_walk[i]))
                    planet.Slept.Add(_walk[i]);

                var children = Transform(_walk[i]).ChildEnumerator;
                while (children.MoveNext(out var child))
                {
                    _walk.Add(child);
                }
            }
        }

        _walk.Clear();
        planet.Kept.Clear();
        planet.Pending.Clear();

        var serializer = new EntitySerializer(_dependencies, SerializationOptions.Default with
        {
            MissingEntityBehaviour = MissingEntityBehaviour.Ignore,
            LogAutoInclude = null,
            ErrorOnOrphan = false,
            KeepExternalReferences = true,
            KeepExternalParents = true,
        });

        // Only what will save is written; a sound or a passing effect inside a stored tree goes with it.
        planet.Entities.RemoveAll(uid => TerminatingOrDeleted(uid) || !serializer.IsSerializable(uid));
        planet.StoredSet.IntersectWith(planet.Entities);
        serializer.ReserveYamlIds(planet.StoredSet);
        planet.StoredSet.Clear();
        planet.Serializer = serializer;
        planet.Sorted = true;
        return true;
    }

    /// <summary>Puts a child of a layer or hull, with its tree, among the stored or the kept.</summary>
    private void Sort(WGStoredPlanet planet, EntityUid top, List<EntityUid> kept, HashSet<EntityUid> stored)
    {
        var start = planet.Entities.Count;
        var keep = false;
        _walk.Clear();
        _walk.Add(top);
        for (var i = 0; i < _walk.Count; i++)
        {
            var uid = _walk[i];
            // Sorted already, in an earlier slice, before it was moved in here.
            if (stored.Contains(uid))
                continue;

            if (_metaQuery.GetComponent(uid).EntityPrototype is { MapSavable: false } && !Harmless(uid)
                || HasComp<ActorComponent>(uid)
                || TryComp<MindContainerComponent>(uid, out var mind) && mind.HasMind
                || Registered(uid))
            {
                keep = true;
                break;
            }

            planet.Entities.Add(uid);
            var children = Transform(uid).ChildEnumerator;
            while (children.MoveNext(out var child))
            {
                _walk.Add(child);
            }
        }

        _walk.Clear();
        if (keep)
        {
            planet.Entities.RemoveRange(start, planet.Entities.Count - start);
            kept.Add(top);
            return;
        }

        planet.Tops.Add(top);
        for (var i = start; i < planet.Entities.Count; i++)
        {
            stored.Add(planet.Entities[i]);
            _coldStore.KeepEntity(planet.Entities[i]);
        }
    }

    /// <summary>
    /// Whether something outside the entity keeps a list it is on and would make a new one when it went: a cavern
    /// mouth's shade is in its ground's registry, which cuts a fresh shade over any hole that has lost its own.
    /// </summary>
    private bool Registered(EntityUid uid)
    {
        return HasComp<WGCavernShaftComponent>(uid);
    }

    private void StepUnloading(WGStoredPlanet planet)
    {
        if (planet.State == WGPlanetStoreState.Deleting)
        {
            StepDeleting(planet);
            if (planet.State == WGPlanetStoreState.Unloaded && planet.LoadWanted)
            {
                planet.LoadWanted = false;
                BeginLoad(planet);
            }

            return;
        }

        if (planet.State != WGPlanetStoreState.Saving)
        {
            _saving = null;
            return;
        }

        if (!planet.Sorted)
        {
            StartTick();
            StepSorting(planet);
            NoteSaveTick(planet, "sort");
            return;
        }

        if (planet.Serializer is not { } serializer)
        {
            _saving = null;
            return;
        }

        if (planet.Zip != null)
        {
            if (!planet.Zip.IsCompleted)
                return;

            var bytes = planet.Zip.IsCompletedSuccessfully ? planet.Zip.GetAwaiter().GetResult() : null;
            if (bytes == null)
            {
                FailSave(planet, "the file could not be written, or did not read back");
                return;
            }

            planet.File = bytes;
            planet.Bytes = bytes.Length;
            planet.Ids = new Dictionary<EntityUid, int>(serializer.YamlUidMap);
            planet.Serializer = null;
            planet.StoredEntities = planet.Entities.Count;
            planet.Next = 0;
            planet.State = WGPlanetStoreState.Deleting;
            return;
        }

        // What is to be written sleeps first, so it is deleted as it was written: nothing fills, spawns in or leaves
        // a stored thing in between. What the site stash already put to sleep is its own.
        StartTick();
        while (planet.Frozen < planet.Entities.Count)
        {
            if (_timer.Elapsed.TotalMilliseconds >= _budgetMs)
            {
                NoteSaveTick(planet, "freeze");
                return;
            }

            var uid = planet.Entities[planet.Frozen++];
            if (_stash.PauseEntity(uid))
                planet.Froze.Add(uid);
        }

        _slicing = planet;
        try
        {
            while (planet.Next < planet.Entities.Count)
            {
                if (_timer.Elapsed.TotalMilliseconds >= _budgetMs)
                {
                    NoteSaveTick(planet, "serialize");
                    return;
                }

                var uid = planet.Entities[planet.Next++];
                if (!TerminatingOrDeleted(uid))
                    serializer.SerializeEntity(uid);
            }

            if (planet.Errors != 0)
            {
                FailSave(planet, "the serializer logged errors");
                return;
            }

            // Every entity is written; putting the file together, compressing it and reading it back touch no
            // entity, so they run on a worker. Nothing is deleted unless the file parses again. A throw there faults
            // the task and fails the save.
            var name = planet.Name;
            var failVerify = FailNextVerify;
            FailNextVerify = false;
            planet.Zip = Task.Run(() =>
            {
                var bytes = Compress(_shipyard.WGWriteCopy(serializer.Write(), name));
                return bytes != null && !failVerify && WGColdStoreSystem.ReadsBack(bytes) ? bytes : null;
            });
            NoteSaveTick(planet, "serialize");
        }
        catch (Exception e)
        {
            FailSave(planet, $"{e.GetType().Name}: {e.Message}");
        }
        finally
        {
            _slicing = null;
        }
    }

    /// <summary>Starts timing a tick's slice, and the garbage collector's pauses within it.</summary>
    private void StartTick()
    {
        _timer.Restart();
        _gcAtStart = GC.GetTotalPauseDuration();
    }

    /// <summary>
    /// Adds this tick's save slice to the totals and, if it is the slowest yet, notes which step it was and how much
    /// of it the garbage collector held.
    /// </summary>
    private void NoteSaveTick(WGStoredPlanet planet, string step)
    {
        var ms = _timer.Elapsed.TotalMilliseconds;
        planet.SaveMs += ms;
        planet.SaveTicks++;
        if (ms > planet.SaveWorstMs)
        {
            planet.SaveWorstMs = ms;
            planet.SaveWorstStep = step;
            planet.SaveWorstGcMs = (GC.GetTotalPauseDuration() - _gcAtStart).TotalMilliseconds;
        }

        NotePhase(PhaseSave, ms);
    }

    /// <summary>Stops a save that has deleted nothing and leaves the world as it was.</summary>
    private void CancelSave(WGStoredPlanet planet)
    {
        foreach (var uid in planet.Entities)
        {
            _coldStore.DropKeptOn(uid);
        }

        Wake(planet);
        QueueWake(planet.Froze);
        planet.Froze.Clear();
        planet.Serializer = null;
        planet.Zip = null;
        planet.Entities.Clear();
        planet.Tops.Clear();
        planet.Pending.Clear();
        planet.Kept.Clear();
        planet.StoredSet.Clear();
        planet.Sorted = false;
        planet.EmptySince = null;
        planet.State = WGPlanetStoreState.Loaded;
        if (_saving == planet)
            _saving = null;
    }

    private void FailSave(WGStoredPlanet planet, string why)
    {
        planet.Never = true;
        planet.LastError = why;
        FailuresCounter.WithLabels("save").Inc();
        Log.Error($"Could not unload {planet.Name}: {why}. Nothing was deleted; it stays loaded for the round.");
        CancelSave(planet);
    }

    /// <summary>
    /// Starts atmos again on a world's layers and hulls, and queues what this system put to sleep to be woken over
    /// the next ticks.
    /// </summary>
    private void Wake(WGStoredPlanet planet)
    {
        foreach (var uid in planet.Hollow)
        {
            _stasis.SetHollow(uid, false);
            _away.Remove(uid);
        }

        planet.Hollow.Clear();
        QueueWake(planet.Slept);
        planet.Slept.Clear();
    }

    /// <summary>Queues entities to be woken, <see cref="WGGridStasisSystem.UrgentCeilingMs"/> a tick at most.</summary>
    private void QueueWake(List<EntityUid> uids)
    {
        _wakeQueue.AddRange(uids);
    }

    /// <summary>Wakes queued entities until the tick has spent the urgent ceiling: someone may be arriving.</summary>
    private void StepWakeQueue()
    {
        if (_wakeQueue.Count == 0)
            return;

        _timer.Restart();
        while (_wakeNext < _wakeQueue.Count)
        {
            if (_timer.Elapsed.TotalMilliseconds >= WGGridStasisSystem.UrgentCeilingMs)
            {
                NotePhase(PhaseWake, _timer.Elapsed.TotalMilliseconds);
                return;
            }

            var end = Math.Min(_wakeQueue.Count, _wakeNext + 32);
            for (; _wakeNext < end; _wakeNext++)
            {
                _stash.WakeEntity(_wakeQueue[_wakeNext]);
            }
        }

        NotePhase(PhaseWake, _timer.Elapsed.TotalMilliseconds);
        _wakeQueue.Clear();
        _wakeNext = 0;
    }

    /// <summary>
    /// Deletes what the file holds, a slice a tick. The world went on between being written and now, so only what
    /// was written goes: anything that has got into a stored tree since is set down outside it first, and anything
    /// written that has got out of its tree is deleted on its own, so nothing is lost and nothing comes back twice.
    /// </summary>
    private void StepDeleting(WGStoredPlanet planet)
    {
        _timer.Restart();
        var budget = planet.LoadWanted ? _urgentMs : _budgetMs;
        while (planet.Next < planet.Tops.Count)
        {
            if (_timer.Elapsed.TotalMilliseconds >= budget)
            {
                NoteDeleteTick(planet);
                return;
            }

            var top = planet.Tops[planet.Next++];
            if (Deleted(top))
                continue;

            SetDownNewcomers(planet, top);
            Del(top);
        }

        // What was written and has left its tree since goes on its own.
        while (planet.SweepNext < planet.Entities.Count)
        {
            if (_timer.Elapsed.TotalMilliseconds >= budget)
            {
                NoteDeleteTick(planet);
                return;
            }

            var end = Math.Min(planet.Entities.Count, planet.SweepNext + 256);
            for (; planet.SweepNext < end; planet.SweepNext++)
            {
                var uid = planet.Entities[planet.SweepNext];
                if (!TerminatingOrDeleted(uid))
                    Del(uid);
            }
        }

        NoteDeleteTick(planet);
        UnloadsCounter.Inc();
        planet.Tops.Clear();
        planet.Entities.Clear();
        planet.Next = 0;
        planet.UnloadedAt = _timing.CurTime;
        planet.State = WGPlanetStoreState.Unloaded;
        StoredEntities += planet.StoredEntities;
        if (_saving == planet)
            _saving = null;

        Log.Info($"Unloaded {planet.Name}: {planet.StoredEntities} entities stored, {planet.KeptEntities} kept asleep, save {planet.SaveMs:0} ms over {planet.SaveTicks} ticks, delete {planet.DeleteMs:0} ms over {planet.DeleteTicks} ticks, slowest save tick {planet.SaveWorstMs:0.#} ms ({planet.SaveWorstStep}, {planet.SaveWorstGcMs:0.#} ms of it GC), slowest delete tick {planet.DeleteWorstMs:0.#} ms, {planet.Bytes} bytes.");
    }

    /// <summary>Adds this tick's delete slice to the totals and to the slowest tick of the unload.</summary>
    private void NoteDeleteTick(WGStoredPlanet planet)
    {
        var ms = _timer.Elapsed.TotalMilliseconds;
        planet.DeleteMs += ms;
        planet.DeleteTicks++;
        planet.DeleteWorstMs = Math.Max(planet.DeleteWorstMs, ms);
        NotePhase(PhaseDelete, ms);
    }

    /// <summary>Moves out of a tree about to be deleted whatever is in it that the file does not hold.</summary>
    private void SetDownNewcomers(WGStoredPlanet planet, EntityUid top)
    {
        if (planet.Ids is not { } written)
            return;

        _walk.Clear();
        _newcomers.Clear();
        _walk.Add(top);
        for (var i = 0; i < _walk.Count; i++)
        {
            var children = Transform(_walk[i]).ChildEnumerator;
            while (children.MoveNext(out var child))
            {
                if (written.ContainsKey(child))
                    _walk.Add(child);
                else if (!Harmless(child) && !TerminatingOrDeleted(child))
                    _newcomers.Add(child);
            }
        }

        _walk.Clear();
        foreach (var uid in _newcomers)
        {
            _transform.AttachToGridOrMap(uid);
        }

        if (_newcomers.Count > 0)
            Log.Info($"Unloading {planet.Name}: {_newcomers.Count} entities that entered {ToPrettyString(top)} after it was written were set down beside it.");

        _newcomers.Clear();
    }

    private void BeginLoad(WGStoredPlanet planet)
    {
        if (planet.File is not { } bytes)
        {
            planet.Failures = MaxFailures;
            planet.LastError = "its file is missing";
            Log.Error($"Could not load {planet.Name}: its file is missing.");
            return;
        }

        planet.Data = null;
        planet.Load = null;
        planet.LoadMs = 0;
        planet.LoadTicks = 0;
        planet.WorstMs = 0;
        planet.Parse = Task.Run(() =>
        {
            if (MapLoaderSystem.TryParse(new StringReader(Decompress(bytes)), out var data))
                planet.Data = data;
        });
        planet.State = WGPlanetStoreState.Loading;
    }

    /// <summary>
    /// Gives a loading world this tick's share: more once someone is on a layer below orbit, where they may see the
    /// ground fill in.
    /// </summary>
    private void StepLoading(WGStoredPlanet planet)
    {
        if (planet.Finish is { } finish)
        {
            _timer.Restart();
            planet.FinishTicks++;
            StepFinish(planet, finish, Urgent(planet) ? _urgentMs : _budgetMs);
            var ms = _timer.Elapsed.TotalMilliseconds;
            planet.FinishWorstMs = Math.Max(planet.FinishWorstMs, ms);
            NotePhase(PhaseFinish, ms);
            return;
        }

        if (planet.Parse is not { IsCompleted: true } parse)
            return;

        if (parse.IsFaulted || planet.Data is not { } data)
        {
            FailLoad(planet, parse.Exception?.GetBaseException().Message ?? "its file holds nothing");
            return;
        }

        _timer.Restart();
        planet.LoadTicks++;
        // An unset entity field is written as "invalid", which is not worth an error on the way back.
        planet.Load ??= _loader.BeginLoadEntities(data, planet.Name, new DeserializationOptions { LogInvalidEntities = false }, migrate: false);
        var budget = TimeSpan.FromMilliseconds(Urgent(planet) ? _urgentMs : _budgetMs);
        var finished = _loader.StepLoad(planet.Load, budget);
        planet.WorstMs = Math.Max(planet.WorstMs, _timer.Elapsed.TotalMilliseconds);
        NotePhase(PhaseLoad, _timer.Elapsed.TotalMilliseconds);
        if (!finished)
            return;

        var load = planet.Load;
        planet.Load = null;
        planet.Parse = null;
        planet.Data = null;
        if (load.State != StagedLoadState.Done || load.Result is not { } result)
        {
            FailLoad(planet, "the load failed");
            return;
        }

        FinishLoad(planet, load, result);
    }

    /// <summary>Whether a player is already on a layer of the world below orbit.</summary>
    private bool Urgent(WGStoredPlanet planet)
    {
        if (!TryComp<WGPlanetNetworkComponent>(planet.Network, out var net))
            return false;

        var maps = Maps(net, false);
        foreach (var session in _players.Sessions)
        {
            if (session.AttachedEntity is { } body && OnAny(body, maps))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Starts what a load leaves to do (re-init, waking, catch-up and the restored event), which
    /// <see cref="StepFinish"/> does a slice a tick.
    /// </summary>
    private void FinishLoad(WGStoredPlanet planet, StagedGridLoad load, LoadResult result)
    {
        planet.LoadMs = load.Elapsed.TotalMilliseconds;
        planet.FinishTicks = 0;
        planet.FinishWorstMs = 0;
        planet.Finish = new WGPlanetFinish
        {
            Loaded = new List<EntityUid>(result.Entities),
            Away = _timing.CurTime - planet.UnloadedAt,
            UidMap = load.UidMap,
        };
    }

    /// <summary>
    /// Gives a finishing load this tick's share: re-init and wires a slice at a time, then what slept is queued to
    /// wake, then catch-up a slice at a time; the world counts as loaded once all is done.
    /// </summary>
    private void StepFinish(WGStoredPlanet planet, WGPlanetFinish finish, float budgetMs)
    {
        while (true)
        {
            switch (finish.Phase)
            {
                case 0:
                    while (finish.Next < finish.Loaded.Count)
                    {
                        if (_timer.Elapsed.TotalMilliseconds >= budgetMs)
                            return;

                        var end = Math.Min(finish.Loaded.Count, finish.Next + 32);
                        for (; finish.Next < end; finish.Next++)
                        {
                            var uid = finish.Loaded[finish.Next];
                            _reinit.ReinitLoadedEntity(uid, finish.Clients, finish.Servers);
                            _coldStore.GiveBackWiresTo(uid);
                        }
                    }

                    _reinit.PairResearch(finish.Clients, finish.Servers);
                    finish.Phase = 1;
                    finish.Next = 0;
                    break;

                case 1:
                    // The file has what this put to sleep ahead of the save as asleep; it wakes, and nothing else does.
                    if (planet.Ids != null && finish.UidMap != null)
                    {
                        foreach (var (old, id) in planet.Ids)
                        {
                            if (finish.UidMap.TryGetValue(id, out var now))
                                finish.Became[old] = now;
                        }
                    }

                    var woken = new List<EntityUid>(planet.Froze.Count);
                    foreach (var old in planet.Froze)
                    {
                        if (finish.Became.TryGetValue(old, out var now))
                            woken.Add(now);
                    }

                    planet.Froze.Clear();
                    QueueWake(woken);
                    Wake(planet);
                    finish.Phase = 2;
                    break;

                case 2:
                    while (finish.Next < finish.Loaded.Count)
                    {
                        if (_timer.Elapsed.TotalMilliseconds >= budgetMs)
                            return;

                        var end = Math.Min(finish.Loaded.Count, finish.Next + 32);
                        for (; finish.Next < end; finish.Next++)
                        {
                            _catchUp.CatchUpOne(finish.Loaded[finish.Next], finish.Away);
                        }
                    }

                    _catchUp.FinishCatchUp(planet.Network, finish.Away);
                    finish.Phase = 3;
                    break;

                default:
                    StoredEntities -= planet.StoredEntities;
                    planet.File = null;
                    planet.Failures = 0;
                    planet.EmptySince = null;
                    planet.Ids = null;
                    planet.Finish = null;
                    planet.State = WGPlanetStoreState.Loaded;
                    LoadsCounter.Inc();

                    var ev = new WGPlanetRestoredEvent(planet.Network, finish.Became);
                    RaiseLocalEvent(ref ev);
                    Log.Info($"Loaded {planet.Name}: {finish.Loaded.Count} entities, load {planet.LoadMs:0} ms over {planet.LoadTicks} ticks, slowest {planet.WorstMs:0.#} ms; finish over {planet.FinishTicks} ticks, slowest {planet.FinishWorstMs:0.#} ms.");
                    return;
            }
        }
    }
    private void FailLoad(WGStoredPlanet planet, string why)
    {
        planet.Load = null;
        planet.Parse = null;
        planet.Data = null;
        planet.Failures++;
        planet.LastError = why;
        planet.State = WGPlanetStoreState.Unloaded;
        FailuresCounter.WithLabels("load").Inc();
        var next = planet.Failures < MaxFailures ? "it is tried again" : "it is left for an admin";
        Log.Error($"Could not load {planet.Name}, try {planet.Failures} of {MaxFailures}: {why}. Its file is kept; {next}.");
    }
}
