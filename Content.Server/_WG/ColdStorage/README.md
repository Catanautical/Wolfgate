# ColdStorage

Cold Storage makes the server's cost follow the players online, not the age of the round or the size of the world.
It is the package behind rounds that never have to end and a population cap set by hardware, not by entity count.

Today every ship, wreck, rock and site ever made stays fully loaded until the round restarts. A round that starts at
330,000 entities passes 800,000 in a few hours, and the server drops below 30 TPS whoever is online. Cold Storage
keeps only what someone can see or use loaded, in three tiers:

| Tier | State | Cost | Wakes in |
|---|---|---|---|
| Live | Someone is aboard or near. Simulated as now. | Full | - |
| Stasis | Nobody near for a few minutes. Paused where it stands; keeps every entity and all state. | Memory only | A tick or a few |
| Stored | In stasis long enough. Saved and deleted, leaving one stand-in entity; an owned ship keeps its own grid as the stand-in and only what is on it goes. Kept in server memory for the round (a database row is planned). | Its compressed bytes | A few milliseconds a tick, before anyone can see it; up to 20 ms a tick if they are already near |

A stored grid's stand-in keeps its place in the world: its radar blip, name, owner, position, drift and outline. A
player approaching or plotting a jump to it brings the grid back before it is in view, and an owner taking a body
brings their stored ships back. On the way back the time away is applied to rot, plant growth and batteries that
recharge themselves (see Catch-up); what needs power is not caught up, as an owned ship is only stored with its power
off.

The unit is always a whole grid, never single entities: a ship is a closed unit with its own air, power and links, so
it can be saved and rebuilt intact. Anything outside that points into a grid (a deed, a dock, an NPC's home) points at
the stand-in.

Planned, not built: keeping stored grids in the database, so the world survives a restart or a crash and a restart
becomes a pause, not the end of a round. Today stored grids are held in server memory and dropped at round end, like
everything else in the round.

## Parts

1. **Census** (`EntityCensus`, built): what the entities are and what is spawning.
2. **Pressure governor** (built): tightens cleanup and spawn budgets as the count climbs.
3. **Stasis** (built): the planet site stash (`Dormancy`) extended to grids in space.
4. **Store and restore** (built, in memory): the stand-in, waking on approach, owned ships behind their own switch
   and catch-up on wake (see Catch-up).
5. **Engine (Lupine, server-only)** (built, on `wolfgate/v295` and `wolfgate/v297`, not yet run live): grid loading spread over ticks, so a restore with
   time to spare (the usual case) no longer stalls a tick, and unchanged grids no longer re-added for every player every tick (`net.pvs_force_delta`, off by
   default).
6. **Persistence** (planned): stored grids in the database, restored after a restart.

## Stasis

`WGGridStasisSystem` pauses everything on a grid in space that nobody has attended for `wg.stasis.idle` (300 s), mobs
last, leaving anchored walls, windows, doors and cables alone as the site stash does. The grid entity itself is never
paused: a hull keeps drifting and colliding, and its deed, IFF and station membership keep working. Atmos skips a grid
in stasis (`AtmosphereSystem.WGGridCache` in `Performance`).

A grid is attended by a viewer within `wg.stasis.range` (128 m) of its bounds (player bodies, a vehicle's for someone
in its cabin, ghosts, eye targets and camera views, and spots announced with `NoteArrival`), by any body with a mind
aboard (a sleeping or dead player's too), and by being docked to an attended grid. A station never attends what is
docked to it. A grid in stasis wakes when a viewer comes within `wg.stasis.wake_range` (96 m), which is raised to PVS
range plus 32 m if set lower, and the stash range to the wake range plus 32 m. Attendance is worked out four times a
second: each viewer looks up the grids round it in its map's grid tree, and each mind marks the grid it is on.

Policy by owner (`WGStasisPolicy`): ownerless grids (wrecks, derelicts, debris) may enter; deeded ships only with
`wg.stasis.player_ships` (off) and only while no supplier is putting out power and no APC has its breaker on and charge
left. Stations and points of interest only with `wg.stasis.stations` (off), and encounter and crewed NPC ships only
with `wg.stasis.npc_ships` (off); on a live round those two are 245,000 and 60,000 entities, most of them at places
nobody is. A station sleeps like any grid: a player, a body with a mind or a docked attended ship keeps it awake.
An NPC ship's crew stops where it is and the hull drifts on. Planets and grids on them, grids in FTL or on a paused
map, vehicle cabins and asteroids never do.

`Wake(grid, hold)` wakes a grid this tick and keeps it awake for `hold` (60 s); `Pin`/`Unpin` hold it awake for as long
as any pin is held; `WGGridStasisChangedEvent` is raised on the grid when it starts going into stasis and when it
wakes. A `Wake` or `Pin` call wakes the grid whole that tick, since its caller needs it now. A grid a viewer comes
within PVS range plus 32 m of, or one a hold, jump or policy change wakes, goes ahead of the budget, up to
`UrgentCeilingMs` (20 ms) a tick; the rest is done within `wg.stasis.budget_ms` (2 ms, at least 0.1 ms) a tick. A grid in stasis is
swept every `wg.stasis.sweep` (60 s) for anything that turned up since. `wg.stasis.enabled` (off) is the kill switch:
turning it off stops all watching and wakes what stasis paused `wg.stasis.drain_ms` (5 ms) a tick, so a live server
with 300,000 paused entities drains in seconds without a stall; `wg_stasis wakeall` wakes everything in that tick.
Tests run with it off unless they turn it on. Gauges: `wg_stasis_grids{state}`, `wg_stasis_entities`,
`wg_stasis_worst_tick_ms` and `wg_stasis_max_cycles` (most pauses of one grid); counters `wg_stasis_pauses_total`
and `wg_stasis_wakes_total{reason}` (viewer, viewer_near, pin, hold, ftl, policy, call, map_change, drain, admin).

Never paused, on any grid: docks, spawn points, cryo pods and cryo sleep points (each with everything inside),
bodies with a mind, and any ID card or voucher holding a ship deed (the item only, even in a paused locker). Stasis is
not applied to a grid that changed map (the record is dropped and nothing is left paused).

Wakes beyond attendance: a split of the grid, a player taking a body on it, an explosion near it, a ship weapon hit or
ram or shield hit (120 s hold), and a jump or hop announced to exit beside it (`NoteArrival`). Systems that need a grid
awake call `Wake`, or `Pin` for as long as they work on it (rope ends, tractor beams, drydock jobs, hacks, autopilot
docking and orbit, salvage magnets, hull retirement); armed warheads and planted beacons keep their grid awake with a
repeating `Wake`. `wg_stasis` (Debug) shows the counts and wakes, pins or unpins a grid.

## Pressure governor

`WGEntityPressureSystem` turns the entity count into a pressure from 0 to 1 and the systems below read it where they
use a value, so a relaxed server behaves exactly as before. It is off by default (`wg.pressure.enabled`). Pressure is
0 at or below `wg.pressure.low` (500000), 1 at or above `wg.pressure.high` (800000), linear between. It is sampled
once a second and moves at most 0.02 a second toward the target, so a mass spawn or delete doesn't whip the knobs;
disabling it drops it to 0 at once. `Pressure` and `Scale(relaxed, strict)` are the API;
`WGEntityPressureChangedEvent` is broadcast when it moves 0.05, and when it returns to 0. The gauge is
`wg_entity_pressure`; crossing 0.25, 0.5, 0.75 and 1 either way writes an Info log line. `wg_entcensus` and `wg_stasis`
show it.

| What | Value at pressure 1 |
|---|---|
| Space cleanup player and grid protection radii (floors of 0.5 m kept) | 50% |
| Mob cleanup player and grid protection radii | 50% |
| Grid cleanup player distance, and how long a grid must stay a candidate | 50% |
| `wg.stasis.idle` | 25% |
| Encounter and freight spawn intervals | 200% |
| `wg.encounters.cleanup_delay` and `cleanup_linger` | 50% |
| Worldgen chunk unload grace and GC queue minimum age | 25% |

Cleanup price ceilings and `max_active` caps never change, and stasis wake ranges stay as they are.

## Stored tier (wrecks)

`WGColdStoreSystem` stores ownerless wrecks, and owned ships if asked to (see Owned ships below). A grid in stasis for `wg.coldstore.idle` (900 s, down to 25% at full
pressure) is saved with the raw engine serializer, deleted, and replaced by one stand-in entity; it is rebuilt where it
was, at the same position and rotation and at rest, when anything comes near. It is off by default
(`wg.coldstore.enabled`) and needs stasis on; turning either off restores every stored grid, one a tick.

A grid is stored only if all of these hold: stasis policy Ownerless and fully in stasis for the idle time; not pinned
or in FTL; on an unpaused map; not docked; at rest (under 0.1 m/s and 0.01 rad/s, so a drifting wreck stays in
stasis); no viewer or announced arrival within `wg.coldstore.restore_range` (600 m) of its bounds and no other grid
within half of it; nothing aboard with a mind or a player; nothing aboard that won't save (`MapSavable: false`) but
engine sounds and despawning effects, so any mob, corpse, mech or AI holo makes it ineligible; at least
`wg.coldstore.min_entities` (150) entities; and nothing outside holding its uid. That last one covers worldgen debris
(`OwnedDebris`), contract wrecks and their items, salvage claims, encounter deeds and squatters, game rules
(`RuleGrids`, bluespace errors), Shipmaster event targets, corruption, NPC pilots docking with or following it and
autodock targets; magnets, drydocks, ropes, beams, hacks and hull retirement pin the grid instead. Other systems can
veto with `WGColdStoreCheckEvent`. A grid whose save fails is put back and never tried again that round.

Storing is one grid at a time: the hull is parked and copied in slices by `WGHullRetireSystem.CopyParked` (nothing is
ever stripped), the YAML is written and gzipped on a worker and kept by an `IWGColdStoreBackend` (in memory for now),
then the stand-in is placed, `WGGridStoredEvent` is raised and the hull is deleted in slices. Before anything is
deleted, the worker unpacks the gzipped payload again and parses it; one that does not read back aborts the store.
Any throw, or a serializer error logged while one of its own slices runs, aborts too. The kept hull is never pruned or stripped, so an
abort puts it back unchanged; if its map went meanwhile it is deleted as the map would have deleted it. The stand-in sits at the centre of the grid's bounds with `WGStoredGridComponent`, a static body with no
fixtures and a `RadarBlip` the size of those bounds in the grid's IFF colour (none for a hidden grid); it shows no
label or tile outline. Space and grid cleanup leave it alone.

A stand-in is restored, nearest first and one at a time, by a viewer or arrival within the restore range, another
grid within half of it, a blast near it, `wg_coldstore restore`, or storing being turned off. The grid is loaded onto
a paused staging map, over several ticks or in one call (see `wg.coldstore.restore_budget_ms` below), run through `UsedShipReinitSystem.ReinitLoadedShip` (device net, wires, nav map,
shields and the other map-init state a load skips), placed, nudged off any grid now in the way, held awake 60 s and
`WGGridRestoredEvent` is raised. A failed load, or a hull that still overlaps a grid after being moved on eight times,
keeps the stand-in and bytes, logs an error and stays queued for a retry once a minute, three tries in all; after that
only an admin restore tries it again. A kept hull (an owned ship or a station) given up on that way has its payload
written, on a worker, to `wg_coldstore/<key>.yml.gz` in the server's data directory; admins are told once in admin
chat with the file's path on disk, and its owners if they are on. Its record stays: the hull can't be sold empty, and
neither grid cleanup nor the stored cleanup clock takes it. The file is deleted once the grid is restored or its
stand-in deleted; one left at round end, the only copy then, is pruned after seven days. A grid that grid cleanup would have deleted keeps cleanup's clock while stored, reset by a player near;
when it runs out the stand-in and bytes are deleted. Records are dropped at round end.

State a save does not write is carried or redone. Each pipe carries its share of its net's gas through the save in a
`WGKeptPipeGasComponent` and gives it back once its net exists. The re-init relinks ship guns to their hardpoints (so
they rejoin gunnery when power returns), tells locker contents which locker they are in and refreshes gun modifiers.

A board's cut wires, seed and serial number ride through in a `WGKeptWiresComponent` (the layout is the round's
and comes back by itself; what a cut did was saved with the device). The re-init also registers research clients
with their grid's servers and gives reactors and turbines back the inlet and outlet pipes they had, so they do not
make a second pair. Loads leave prototype migrations out: the file is this round's, and a migration that drops a
prototype from old maps deleted every radiation suit's hood.

Known losses on a round trip: what a wire's action remembered beyond the cut itself, power and atmos monitoring
console lists until they refresh, and sounds playing.

## Catch-up

`WGCatchUpSystem` applies the time a grid spent in stasis or stored when it comes back (`wg.coldstore.catch_up`,
on; absences under a minute are skipped): rot advances, plants grow up to an hour's cycles, and batteries that
recharge themselves fill. An owned ship is only frozen with its power off, so nothing that needs power is caught up; a wreck freezes as it
stands, power on or off, and what its power was doing simply resumes. On a grid waking from stasis only what was
paused is caught up: what stayed awake aboard lived through the time already. Other
systems can add their own with `WGGridCatchUpEvent`. Power, breakers, doors, lockers, stacks, damage, solutions, tile air, canisters, decals, device
links, access and names come back.

Gauges: `wg_coldstore_grids`, `wg_coldstore_entities`, `wg_coldstore_bytes`, `wg_coldstore_worst_restore_ms`,
`wg_coldstore_worst_store_tick_ms` and `wg_coldstore_max_cycles` (most stores of one grid this round), and counters
for stores, restores, aborts, failed loads and expiries; `wg_entcensus` shows the stored totals.
`wg.coldstore.restore_budget_ms` (4) spreads a restore's load over ticks: the bytes are unpacked and parsed on a
worker thread, then the engine builds the grid that many milliseconds a tick (`MapLoaderSystem.BeginLoadGrid`, a
Lupine patch). Once what woke the grid is within 150 m the rest goes ahead of the budget, up to `UrgentCeilingMs`
(20 ms) a tick; 0 loads in one call as before (admin restores and sales still load in one call).
`wg.coldstore.max_restore_ms` (50) only marks restores whose slowest tick was over it in the log.
`wg_coldstore` (Debug) lists stored grids, `wg_coldstore store <grid>` stores one now (whether or not it is in stasis; every other rule still holds;
refused while storing or stasis is off) or says why not, `wg_coldstore restore <stand-in>` brings one back now, and
`wg_coldstore restore all` queues every one to come back a tick at a time.

## Owned ships

With `wg.coldstore.player_ships` (off) a deeded ship in stasis is stored too, differently: its own grid entity is
kept and only what is on it is saved and deleted. The empty hull is put back where it was as its own stand-in
(`WGStoredGrid.Hollow`), so its deed, the owner's card, its station, ship access, IFF and radar outline all still
point at the real grid, and nothing outside has to be repointed. A restore builds the contents back onto the same
grid (`MapLoaderSystem.BeginLoadOntoGrid`, a Lupine patch), where it stands, hidden until it is whole.

- A station or point of interest in stasis is stored the same way with `wg.coldstore.stations` (off): its grid
  stays, with its station membership, and one with a job open or a ship docked is left alone. NPC ships are never
  stored.
- It needs `wg.stasis.player_ships` as well: on its own the system only stores a ship in stasis, and a ship with power running never
  enters stasis.
- A kept hull counts as in stasis for as long as it is empty, so atmos does not vent its tiles through walls that
  are not there, and grid cleanup leaves it to its record.
- A ship whose station has an open job slot is refused, since a joining player could be put aboard.
- A body with a mind aboard (a player, asleep or dead) keeps the ship from being stored at all.
- Anything else that will not save, such as a pet, a mindless body, a mech or an AI holo, stays alive on the kept
  hull, paused, together with whatever child of the grid holds it (the crate, locker or bed, with all its contents).
  Everything else is stored round it. What a kept thing points at among the stored (a device link, say) is not
  repointed when the ship comes back.
- What a ship points at off the hull (the station record a door reader checks, a card) is written as that entity
  itself (`SerializationOptions.KeepExternalReferences`) and comes back if it still exists.

An owner taking a body brings their stored ships back, by the deed card that body carries or by being one of the
ship's owning players, wherever the ship is.

## Planets

`WGPlanetStoreSystem` unloads a world nobody is on (`wg.planetstore.enabled`, off). The six round-start worlds hold
about 129,000 entities, nine in ten of an empty sector, and most of it is walls, cables, flora and furniture nobody
is near.

A world that has had nobody on it for `wg.planetstore.idle` (600 s) is sorted, saved into one file and what the file
holds is deleted, each `wg.planetstore.budget_ms` (4) a tick, sorting's last steps (putting kept trees to sleep,
filtering what saves and reserving file ids) included. Assembling, compressing and reading the file back run on a
worker, and nothing is deleted unless it parses again and holds as many entities as were written. Coming back, the
engine's load, then the re-init, waking and catch-up are each done a slice a tick too; catch-up waits until what
slept is awake. What this system put to sleep wakes from a queue within the slice budget, or up to `UrgentCeilingMs`
(20 ms) a tick while a world is loading or someone is on one; neither budget cvar can be set above that ceiling. The `Unloaded` and `Loaded` log
lines give each phase's total, its tick count and its slowest tick. Gauges: `wg_planetstore_worlds{state}`,
`wg_planetstore_entities`, `wg_planetstore_bytes` and `wg_planetstore_worst_tick_ms{phase}` (save, delete, load,
finish, wake); counters for unloads, loads, cancels and failures by phase. What stays:

- the layers themselves, their terrain and air, and the orbit layer with everything on it;
- every hull standing on the world, emptied like an owned ship's, so whatever points at the grid still does;
- anything that will not save, with the child of the layer or hull that holds it: mobs and what they carry, a
  player's body, mechs. They sleep until the world is back;
- cavern mouth shades, which their ground keeps in a registry and would cut again.

Atmos is stopped on the layers and hulls for as long as their walls are away. `Away(map)` tells other systems a
world's furniture is in its file, not lost; the cavern mouth queue waits on it.

"Nobody on it" means no player's body, ghost or camera on any layer or in orbit, no hull hopping in (counted from
the moment the hop starts, two minutes), no body with a mind, no spawn point of a station with a job open (so the
city world stays loaded), no contract with a wreck or cargo there, and no veto on `WGPlanetStoreCheckEvent`. As soon
as that stops being true the world is built back from its file with the staged loader, 4 ms a tick, or
`wg.planetstore.urgent_ms` (15) once a player is on a layer below orbit. A world being saved when someone turns up
is simply left as it is; one being deleted finishes at the urgent pace and then loads. What is to be written is put to sleep
first, so it is deleted as it was written; as a backstop only what the file holds is deleted: what has still got
into a stored thing is set down beside it, and what was written and has left the world's stored trees since (picked
up, carried onto a hull that stays, taken off the world) is left where it is, awake, and its copy in the file is
deleted the moment the load makes it, so nothing comes back twice and nothing in a hand is lost. What a site stash
region still holds asleep is handed back to it under its new uid; everything else written asleep wakes. The time
away is applied to what came back, and `WGPlanetRestoredEvent` says what each stored entity became, for anything that
stayed and pointed at one. `wg_planetstore load` says so when a world can't start loading (its file is missing).

The whole world is one file so that links between its parts survive; the price is that it comes back whole, not
nearest first, and that an occupied world never unloads any part. On Aerumna, 10,270 entities drop to 2,887 and
come back in about 1.3 s of work.

Not covered: systems that keep their own list of a world's entities outside components and replace what goes
missing (the cavern queue was one, found by the round-trip test) or that go on pointing at a deleted entity. Each
world should pass `PlanetStoreTest` before the switch is turned on for it.

`wg_planetstore` (Debug) lists worlds with their state and who is keeping each loaded, and `wg_planetstore unload
<surface>` or `load <surface>` does it by hand. An unload by hand skips the idle wait only: it is refused, with the
reason, while the store is off or anything keeps the world loaded, since the next look would stop it. A save stopped
that way logs why.

## Known gaps and roadmap

Not built yet; each is a reason to watch a test merge closely.

- **One scheduler.** Stasis, the cold store and the planet store each keep their own per-tick budget, so in the worst
  tick they can add up. One shared work scheduler with one budget across all three is the next step.
- **Thrash.** Nothing yet stops a grid cycling: store only beyond 1.25 times `wg.coldstore.restore_range`, a minimum
  stay after a restore, and floors on how far pressure may shrink the idle timers. The cycle gauges show whether it is
  needed.
- **Pressure governor.** It acts as soon as it is on. Wanted: a shadow mode that only reports what it would do, a
  deadband and dwell time, and a tick-time input or a count of unpaused entities only (it counts paused ones now, so
  stasis can't bring it down).
- **Missed wakes.** Wakes are pushed by the systems that act on a grid. A slow liveness backstop, and a test that
  audits that every system acting on another grid wakes or pins it, would catch one that forgets.
- **Per-world switch.** The planet store is on or off for every world; an allowlist would let one world go first.
- **Catch-up.** A grid that goes from stasis into the store gets its absence once, from the stasis start; that and
  per-system caps on what catch-up may do (plant cycles are capped, the rest is not) need their own tests.
- **Across restarts.** Stored grids live in memory for the round. Keeping them over a restart needs a versioned
  envelope, `migration.yml` applied on load instead of `migrate: false`, a durable atomic commit before the delete, and
  a persisted world clock.

## Field test plan

Each stage is a cvar change on the test-merge server, held for at least a few populated sessions before the next.

| Stage | Switches | Watch |
|---|---|---|
| S0 | everything off | baseline tick times at the population of later stages |
| S1 | `wg.stasis.enabled` | ownerless grids only; `wg_stasis_*`, wakes by reason |
| S2 | `wg.stasis.stations`, then `wg.stasis.npc_ships` | station and NPC behaviour on waking |
| S3 | `wg.pressure.enabled` | shadow mode first, once built; until then, a quiet round |
| S4 | `wg.coldstore.enabled` | wreck stores and restores; a kill-switch drill (turn stasis and storing off mid-round) |
| S5 | `wg.planetstore.enabled` | one world first, and only once per-tick costs are shown bounded |
| S6 | `wg.coldstore.stations` | station stores and restores |
| S7 | `wg.stasis.player_ships`, `wg.coldstore.player_ships` | owned ships, last |

A stage passes when, against S0 at matched population:

- the p99 tick is no worse;
- no tick these systems spend is over 250 ms;
- each system's per-tick p99 is within its budget plus 1 ms;
- there are no load failures over at least 500 wreck restores and at least 50 planet loads;
- at least 99% of restores finish before the viewer is within PVS range;
- no grid wakes and sleeps more than 4 times an hour;
- the kill switch returns to baseline with no tick over 100 ms.

## Limits

- The entity count becomes proportional to players, not zero. 150 players spread over ships and stations still hold a
  few hundred thousand live entities.
- It does not make fights cheaper. Physics and state sending per player are separate work.
- Wrecks, derelicts and abandoned ships are stored first. Owned ships are behind their own switch until they have
  run on a test server; a ship that fails to restore exactly is worse than a slow server.

<!-- WOLFGATE-GENERATED START -->
<!-- Generated by python Tools/_WG/Ci/modules.py --write. Don't edit by hand. -->

## Files

### Server

- [`Content.Server/_WG/ColdStorage/CleanupPressure.cs`](CleanupPressure.cs)
- [`Content.Server/_WG/ColdStorage/GridCleanupSystem.WGColdStore.cs`](GridCleanupSystem.WGColdStore.cs)
- [`Content.Server/_WG/ColdStorage/RottingSystem.WGCatchUp.cs`](RottingSystem.WGCatchUp.cs)
- [`Content.Server/_WG/ColdStorage/SalvageSystem.WGStasis.cs`](SalvageSystem.WGStasis.cs)
- [`Content.Server/_WG/ColdStorage/WGCatchUpSystem.cs`](WGCatchUpSystem.cs)
- [`Content.Server/_WG/ColdStorage/WGColdStore.cs`](WGColdStore.cs)
- [`Content.Server/_WG/ColdStorage/WGColdStoreCommand.cs`](WGColdStoreCommand.cs)
- [`Content.Server/_WG/ColdStorage/WGColdStoreCVars.cs`](WGColdStoreCVars.cs)
- [`Content.Server/_WG/ColdStorage/WGColdStoreSystem.cs`](WGColdStoreSystem.cs)
- [`Content.Server/_WG/ColdStorage/WGColdStoreSystem.Eligibility.cs`](WGColdStoreSystem.Eligibility.cs)
- [`Content.Server/_WG/ColdStorage/WGColdStoreSystem.Keep.cs`](WGColdStoreSystem.Keep.cs)
- [`Content.Server/_WG/ColdStorage/WGColdStoreSystem.Recovery.cs`](WGColdStoreSystem.Recovery.cs)
- [`Content.Server/_WG/ColdStorage/WGColdStoreSystem.Restore.cs`](WGColdStoreSystem.Restore.cs)
- [`Content.Server/_WG/ColdStorage/WGColdStoreSystem.Staged.cs`](WGColdStoreSystem.Staged.cs)
- [`Content.Server/_WG/ColdStorage/WGEntityPressureSystem.cs`](WGEntityPressureSystem.cs)
- [`Content.Server/_WG/ColdStorage/WGGridStasis.cs`](WGGridStasis.cs)
- [`Content.Server/_WG/ColdStorage/WGGridStasisSystem.Attendance.cs`](WGGridStasisSystem.Attendance.cs)
- [`Content.Server/_WG/ColdStorage/WGGridStasisSystem.cs`](WGGridStasisSystem.cs)
- [`Content.Server/_WG/ColdStorage/WGGridStasisSystem.Exemptions.cs`](WGGridStasisSystem.Exemptions.cs)
- [`Content.Server/_WG/ColdStorage/WGGridStasisSystem.Policy.cs`](WGGridStasisSystem.Policy.cs)
- [`Content.Server/_WG/ColdStorage/WGGridStasisSystem.Wakes.cs`](WGGridStasisSystem.Wakes.cs)
- [`Content.Server/_WG/ColdStorage/WGKeptPipeGasComponent.cs`](WGKeptPipeGasComponent.cs)
- [`Content.Server/_WG/ColdStorage/WGKeptWiresComponent.cs`](WGKeptWiresComponent.cs)
- [`Content.Server/_WG/ColdStorage/WGPlanetStoreCommand.cs`](WGPlanetStoreCommand.cs)
- [`Content.Server/_WG/ColdStorage/WGPlanetStoreCVars.cs`](WGPlanetStoreCVars.cs)
- [`Content.Server/_WG/ColdStorage/WGPlanetStoreSystem.cs`](WGPlanetStoreSystem.cs)
- [`Content.Server/_WG/ColdStorage/WGPlanetStoreSystem.Work.cs`](WGPlanetStoreSystem.Work.cs)
- [`Content.Server/_WG/ColdStorage/WGPressureCVars.cs`](WGPressureCVars.cs)
- [`Content.Server/_WG/ColdStorage/WGStasisCommand.cs`](WGStasisCommand.cs)
- [`Content.Server/_WG/ColdStorage/WGStasisCVars.cs`](WGStasisCVars.cs)
- [`Content.Server/_WG/ColdStorage/WGStoredGridComponent.cs`](WGStoredGridComponent.cs)

### Integration tests

- [`Content.IntegrationTests/Tests/_WG/ColdStorage/ColdStoreTest.cs`](../../../Content.IntegrationTests/Tests/_WG/ColdStorage/ColdStoreTest.cs)
- [`Content.IntegrationTests/Tests/_WG/ColdStorage/EntityPressureTest.cs`](../../../Content.IntegrationTests/Tests/_WG/ColdStorage/EntityPressureTest.cs)
- [`Content.IntegrationTests/Tests/_WG/ColdStorage/GridRoundTripAudit.cs`](../../../Content.IntegrationTests/Tests/_WG/ColdStorage/GridRoundTripAudit.cs)
- [`Content.IntegrationTests/Tests/_WG/ColdStorage/GridStasisHooksTest.cs`](../../../Content.IntegrationTests/Tests/_WG/ColdStorage/GridStasisHooksTest.cs)
- [`Content.IntegrationTests/Tests/_WG/ColdStorage/GridStasisTest.cs`](../../../Content.IntegrationTests/Tests/_WG/ColdStorage/GridStasisTest.cs)
- [`Content.IntegrationTests/Tests/_WG/ColdStorage/PlanetStoreTest.cs`](../../../Content.IntegrationTests/Tests/_WG/ColdStorage/PlanetStoreTest.cs)

### Localization

- [`Resources/Locale/en-US/_WG/ColdStorage/cold-storage.ftl`](../../../Resources/Locale/en-US/_WG/ColdStorage/cold-storage.ftl)

## Non-modular edits

- [`Content.IntegrationTests/PoolManager.Cvars.cs`](../../../Content.IntegrationTests/PoolManager.Cvars.cs)
  - tests look at grids nobody is near; stasis tests turn it on
  - restores finish on the tick they start, not after a worker thread
- [`Content.Server/_Mono/Cleanup/GridCleanupSystem.cs`](../../_Mono/Cleanup/GridCleanupSystem.cs)
  - a kept grid's record runs the clock while its contents are stored
  - tighter under entity pressure
  - sooner under entity pressure
- [`Content.Server/_Mono/Cleanup/MobCleanupSystem.cs`](../../_Mono/Cleanup/MobCleanupSystem.cs): tighter under entity pressure
- [`Content.Server/_Mono/Cleanup/SpaceCleanupSystem.cs`](../../_Mono/Cleanup/SpaceCleanupSystem.cs): radii shrink as entity pressure climbs
- [`Content.Server/_Mono/FireControl/FireControlSystem.cs`](../../_Mono/FireControl/FireControlSystem.cs): paused guns of a grid in stasis still count
- [`Content.Server/_NF/Shipyard/Systems/ShipyardSystem.Consoles.cs`](../../_NF/Shipyard/Systems/ShipyardSystem.Consoles.cs)
  - the console query below skips paused consoles
  - the sale prechecks look at the hull's items, which are paused in stasis
  - and at its contents, which may be in the cold store
- [`Content.Server/_NF/Shipyard/Systems/ShipyardSystem.cs`](../../_NF/Shipyard/Systems/ShipyardSystem.cs)
  - the organics check, appraisal and clean-up need the hull awake
  - a hull whose contents are still in the cold store is not sold empty
  - a deed on a paused holder still counts
- [`Content.Server/Salvage/SalvageSystem.Magnet.cs`](../../Salvage/SalvageSystem.Magnet.cs)
  - split pieces are salvage too
  - the magnet's grid may sleep again
  - salvage stays out of stasis until the magnet lets go, if its lease is still live
  - the magnet's own grid stays out of stasis too, if its lease is still live
- [`Content.Server/Shuttles/Systems/ShuttleConsoleLockSystem.cs`](../../Shuttles/Systems/ShuttleConsoleLockSystem.cs): a deed on a paused holder still counts

<!-- WOLFGATE-GENERATED END -->
