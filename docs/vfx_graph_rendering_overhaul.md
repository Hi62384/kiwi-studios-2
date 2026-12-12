# Graph and advanced rendering follow-up (2026-12-12)

Base: verified particle-overhaul checkpoint ff0876aa5c585e826c8783aaf3ef5b9a69318f4e; this branch includes its CPU motion/history baking, collision/death/spawn routes, native 2D/3D visuals, fog integration and sprite baking. It is not based on the older graph on main.

## Checkpoint 1 — typed per-event calculations

- New Event Value, Event Math, Event Branch and Event Number reroute nodes use a distinct typed dynamic scalar port. Event metrics include energy, measured impact speed, occurrence/repetition, source time, position, normal, velocity and deterministic seeded random.
- Event Math offers the existing scalar operations, comparisons and explicit missing-data fallback. Event Branch evaluates each occurrence, with distinct true and false routes. Missing payloads emit neither branch unless explicitly given a fallback.
- Emit's new per-event amount input multiplies authored emission, energy mapping and seeded variation. Both active-window selection and overlapping wave/particle windows use the same evaluation. A later rejected or zero-level repetition cannot hide an earlier active repetition.
- The compiled schedule stores validated scalar programs and branch conditions; edits to their authored dependencies invalidate the bake while existing graphs without these nodes retain their version-2 schedule format. Evaluation uses bounded register storage without Godot object allocation.
- Native C# regression fixtures exercise typed connections, per-event branches, missing speed, overlap, bake rewind, cache invalidation, malformed programs and zero-amount repeat fallback. The existing VFX workflow runs the fixtures in Compatibility and Forward+ without exports, with one MSBuild worker and two software-render threads.

## Scope and remaining acceptance

The queued graph and rendering specifications contain 377 and 354 requirement entries respectively. This is an incremental checkpoint, not a claim that all acceptance criteria are verified. Dynamic scalars work within a graph and its internal linked graph schedules; exposed dynamic scalar subgraph ports, arbitrary vector/color/resource payloads, stateful event counters/cooldowns, fully general GPU event graphs, renderer-specific appearance quality, and end-to-end render validation remain to be audited. Existing CPU and GPU backend limits remain in force.
