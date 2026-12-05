# Architecture

## Two programs, one tool

| | Rhino 8 + Grasshopper | Blender (headless) |
|---|---|---|
| Role | User interface, geometry, **structural analysis**, heatmap | **Failure simulation**: fracture, breakable joints, gravity |
| Language | C# (compiled `.gha` plugin) | Python (runs inside Blender) |
| Visible to the user | Yes: the only program they use | No: started and stopped by the component |

## Lifecycle of the engine

1. The first time a Breakpoint component needs Blender, `BlenderEngine.EnsureRunning()`:
   - finds `blender.exe` (newest version in Program Files, or `BREAKPOINT_BLENDER`),
   - starts `blender -b --factory-startup --python blender/engine.py -- --port 28770 --parent-pid <Rhino> --log <temp>/breakpoint/engine.log` with no window,
   - waits until the engine answers `ping`, for up to 60 s.
2. All components in the session share that engine.
3. The engine exits on a `quit` request, or by itself when Rhino's process is gone, so no orphan Blender process is left behind.

`--factory-startup` makes Blender ignore the user's own add-ons and preferences, so a broken add-on can't break Breakpoint.

## Threading inside Blender

Blender's Python API (`bpy`) may only be used from Blender's main thread.

- A **server thread** only reads and writes sockets. It decodes each request and puts it in a queue with a one-slot reply box, then waits for the reply.
- The **main loop** in `engine.py` drains the queue, calls the registered handler and puts the reply in the box.
- If a handler raises an exception, the reply is `{"ok": false, "error": ...}` and the engine keeps running.

New features are added as handlers:

```python
from breakpoint_engine import handler

@handler("collapse")
def collapse(msg):
    return {"ok": True, ...}
```

## Two components, one engine

| | Breakpoint (slab) | Breakpoint Building |
|---|---|---|
| Input | rectangle + column points | any solids |
| Analysis | `GrillageSolver` | `BuildingAnalysis`: recognition, contacts, top-down load path, a grillage per plate, rounds |
| Collapse plan | `CollapsePlan` | `BuildingCollapse`: chunks per element, joints with static strength |
| Background simulation | `SimulationCache` (shared) | `SimulationCache` (shared) |

Both send the same `collapse` request to the same Blender engine. `SimulationCache` runs it on a background thread, keeps only the newest pending request, and asks Grasshopper to recompute when it is done.

## Data exchange

- **Units.** Grasshopper converts document units to **metres** before sending. Results that come back are converted to document units.
- **Motions, not meshes.** For animations, Blender returns each piece's motion as a 3×4 matrix per sampled frame. Grasshopper applies these to its own geometry, which keeps the replies small and the geometry precise. The `Scrub` input then picks a frame without re-simulating.

## Source layout

```
src/grasshopper/Info.cs                          plugin identity, Breakpoint tab
src/grasshopper/Components/BreakpointComponent.cs the slab component: inputs, outputs, meshes
src/grasshopper/Components/BuildingComponent.cs  the building component: solids in, oriented boxes, heatmap, labels
src/grasshopper/Components/FrameComponent.cs     the frame component: parametric building as solids
src/grasshopper/Building/FrameGenerator.cs       frame boxes from bays, spans, storeys, sizes
src/grasshopper/Building/Element.cs              element boxes, recognition, contacts, plan polygon helpers
src/grasshopper/Building/BuildingAnalysis.cs     load path, plate grillages, post checks, progressive rounds
src/grasshopper/Building/BuildingCollapse.cs     chunks, joints, break times and strengths for Blender
src/grasshopper/Structure/GrillageSolver.cs      grillage analysis + Eurocode 2 checks + verdict
src/grasshopper/Structure/BandMatrix.cs          banded Cholesky solver
src/grasshopper/Structure/SlabModel.cs           model and result types, automatic column layout
src/grasshopper/Structure/Materials.cs           concrete classes, steel
src/grasshopper/Collapse/CollapsePlan.cs         slab: pieces, joints and break times from the results
src/grasshopper/Collapse/SimulationCache.cs      background simulation, latest-only queue, result cache
src/grasshopper/Engine/BlenderEngine.cs          start the hidden engine, send requests
src/grasshopper/Util/                            heatmap colours, icons
src/blender/engine.py                            headless main loop
src/blender/breakpoint_engine/__init__.py        bridge core: server, queue, handlers
src/blender/breakpoint_engine/collapse.py        collapse physics
```

## Blender pitfalls (found while building)

- `bpy.ops.rigidbody.constraint_add` **crashes Blender headless** (access violation) unless the context override includes `scene` and `view_layer`.
- When resetting a simulation, **delete the joints before removing the rigid-body world**. Freeing a constraint looks up the world, and Blender crashes if it's already gone.
- Pieces use **box** collision shapes. Box margins sit inside the shape, so touching pieces don't start overlapping and push apart.
