# Breakpoint

**See where your structure is stressed, and watch it fail.**

Breakpoint is a set of Grasshopper components for early-stage structural design in concrete. They colour every element by how hard it is working (a **heatmap**). When something is too thin, or you take a column out, they **animate the failure**: columns buckle or crush, slabs punch through or crack, and the building comes down, right in the Rhino viewport.

- **Breakpoint Building**: drop in a **whole building made of solids** (any Breps, boxes, extrusions or meshes). It recognises columns, walls, slabs, beams and blocks, follows the load down to the ground, and lets you remove any element to watch the building fall.
- **Breakpoint Frame**: a parametric concrete building (bays, spans, storeys, column and slab sizes, core walls) made in Grasshopper, ready to feed into Breakpoint Building. No modelling in Rhino needed.
- **Breakpoint** (slab): one rectangular slab on columns, with a detailed slab heatmap, deflection and every check spelled out.

The structural analysis runs inside Grasshopper. The collapse is simulated by **Blender**, which runs hidden in the background. You never open it.

> IAAC Computational Design hackathon. Final presentation: 9 December 2026.

## Video: heatmap, demolition, collapse

[![Breakpoint: the heatmap, a column removed, the collapse simulated in Blender (click for the full video)](media/video/breakpoint_preview.gif)](media/video/breakpoint_explainer.mp4)

**[Watch the full explainer (69 s, mp4)](media/video/breakpoint_explainer.mp4)**. It walks through one building, step by step:

1. **Heatmap.** Breakpoint Building recognises 40 columns, 8 walls and 4 slabs from plain solids, follows the load to the ground and checks every element. The building stands: the hardest-working part is a slab at 91% (punching).
2. **Demolition.** Ground floor column #1 is removed with a slider. The analysis runs again: the slab above breaks in bending (383%).
3. **Collapse.** The failure spreads in rounds (36 of 51 elements fail, in 8 rounds), and Blender's rigid-body physics shows how the building comes down (198 pieces, 440 breakable joints).
4. **Rhino + Blender.** The collapse is controlled from Rhino (Scrub, Play). *Live Blender* mirrors it in a Blender window, in sync; *Open in Blender* saves it as an animation.

Every number and every motion in the video comes from the plugin itself: [scripts/video/](scripts/video/) rebuilds it from scratch.

![Heatmap of a sound design: punching around the edge columns is the hardest-working part](media/screenshots/heatmap_sound_8x6_t28_6col.png)

## Objectives

- **Structural feedback while designing.** Architects size slabs and columns by eye in early design. Breakpoint shows straight away whether a slab thickness, column size or column layout is in a sensible range.
- **Make structure readable.** A heatmap on the actual geometry (blue = relaxed, red = at capacity, purple = fails) is easier to read than tables of numbers.
- **Make failure tangible.** An under-sized design doesn't just turn red. It visibly breaks and collapses, which makes the consequences clear to students, clients and juries.
- **Stay in Grasshopper.** One component on the canvas, with Blender as an invisible engine.

## Breakpoint Building: any building

Find it in the **Breakpoint** tab. Connect your building's solids, one per element.

```
Building ──►┌──────────────┐──► Elements   every element coloured by utilisation
Remove ────►│              │──► Pieces     the falling building at the Scrub time
Load ──────►│              │──► Util %     utilisation per element
Concrete ──►│   BUILDING   │──► Kind       column / wall / slab / beam / block
Rebar ─────►│              │──► Info       one line per element: size, %, check, failure
Collapse ──►│              │──► Verdict    stands or collapses, and in which order
Scrub ─────►│              │
Labels ────►│              │
Detail ────►│              │
Play ──────►│              │
Blender ───►│              │
Live ──────►└──────────────┘
```

| Input | Default | Meaning |
|---|---|---|
| **Building** | (required) | Solids, one per element: Breps, boxes, extrusions, SubDs or closed meshes, in any Rhino unit |
| **Remove** | (none) | Element numbers to take out (the numbers show in the viewport). -1 = none |
| **Load** | 3.0 | Imposed load on slabs and beams, kN/m². Self-weight is added automatically |
| **Concrete** | C30/37 | Concrete class |
| **Rebar** | 0.5 | Slab and beam reinforcement, % of the section |
| **Collapse** | False | True: simulate the collapse in Blender (in the background, Rhino stays usable) |
| **Scrub** | 1.0 | 0 → 1 plays the collapse without re-simulating |
| **Labels** | True | Show element numbers in the viewport |
| **Detail** | 200 | Most pieces in the collapse: 100 fast, 200 default, 500 slow |
| **Play** | False | Plays the collapse by itself in the Rhino viewport, in real time and in a loop (instead of dragging Scrub) |
| **Live Blender** | False | Opens a Blender window that **mirrors Grasshopper live**: the coloured building, every change you make, and the collapse in sync with Scrub and Play. Control in Rhino, watch and render in Blender |
| **Open in Blender** | False | Saves the collapse as a `.blend` in `Documents\Breakpoint` and opens it in Blender. The motion is saved as keyframes, with heatmap colours, a camera and a sun: press Space to play, orbit around, render the video (about 15 s to save) |

**How it works**

1. **Recognise.** Each solid gets the smallest upright box around it. Its proportions say what it is: tall and thin means a column or wall (a *post*, which carries load axially); flat means a slab, beam or block (a *plate*, which spans). Curved or L-shaped solids count by their real thickness (box × how much of it is solid).
2. **Connect.** Elements closer than 3 cm touch. The lower one carries the upper one if the upper rests on it, or if the lower one is a column or wall running past the upper one's underside (a beam framing into a column).
3. **Load path.** From the top down, every element carries its own weight plus whatever rests on it, and hands that down. Plates are solved as grillages on point supports (the slab solver below, generalised), so a slab knows which column takes how much. Posts are checked for crushing and buckling. Slabs are checked for bending and punching.
4. **Progressive collapse.** Failed columns and walls are removed. Slabs that break lose what stands on the broken part, and punching tears them off their columns. Then everything is analysed again, round after round, until nothing new fails.
5. **Fall.** The building is cut into about 200 pieces. Joints break at the analysis' failure times, and every other joint holds 3× the load it really carries. Blender's physics shows what happens next.

**Demo, all in Grasshopper:** run [examples/build_building_demo.py](examples/build_building_demo.py) in Rhino (`_-RunPythonScript`). It writes and opens `examples/building_demo.gh`, wired as sliders → **Breakpoint Frame** → **Breakpoint Building**. The default building has 4 storeys, 3 × 2 bays of 6 m and a core, and stands at 91 %. Change the storeys, spans or column size and the heatmap follows. Remove a ground-floor column (Remove = 1): the slab above breaks, the columns above lose their support floor by floor, and the building comes down.

**Your own building, without Rhino modelling:** any Grasshopper geometry works too. For example, `Square` grid points → `Center Box` for columns, an extruded `Rectangle` for slabs, `Series` × `Unit Z` → `Move` to stack the floors, then `Merge` → `Flatten` → **Building**. Keep one solid per element (no `Solid Union`), and make the elements touch.

### Breakpoint Frame

| Input | Default | Meaning |
|---|---|---|
| **Bays X / Bays Y** | 3 / 2 | Number of bays in each direction |
| **Span X / Span Y** | 6.0 / 6.0 | Column spacing, metres |
| **Storeys** | 4 | Number of floors |
| **Storey height** | 3.2 | Floor to floor, metres |
| **Column** | 0.45 | Square column width, metres |
| **Slab** | 0.30 | Slab thickness, metres |
| **Core** | True | Two core walls at the east end, in place of two columns |

Outputs **Building** (one solid per element, storey by storey: columns, core walls, slab, in the document's units) and **Info** (element counts, and which numbers are the ground floor columns, for **Remove**).

## Breakpoint: one slab on columns

```
Outline ───►┌──────────────┐──► Slab         slab mesh coloured by utilisation
Thickness ─►│              │──► Columns      column meshes coloured by utilisation
Columns ───►│              │──► Pieces       the broken structure at the Scrub time
Count ─────►│              │──► Slab %       highest slab utilisation
Size ──────►│  BREAKPOINT  │──► Columns %    utilisation per column
Height ────►│              │──► Deflection   long-term deflection, cm
Load ──────►│              │──► Verdict      what passes, what fails and why
Concrete ──►│              │
Rebar ─────►│              │
Collapse ──►│              │
Scrub ─────►└──────────────┘
```

| Input | Default | Meaning |
|---|---|---|
| **Outline** | (required) | Horizontal rectangle at the **underside** of the slab (= top of the columns) |
| **Thickness** | 0.30 | Slab thickness, **metres** |
| **Columns** | (empty) | Column centre points. If empty, *Count* columns are placed evenly |
| **Count** | 4 | 4 = 2×2, 6 = 3×2, 8 = 4×2, 9 = 3×3, flush with the slab edges |
| **Size** | 0.30 | Square column width, metres |
| **Height** | 3.0 | Column height, metres |
| **Load** | 3.0 | Imposed load, kN/m²: 2 home, 3 office, 5 assembly, 7.5 storage. Self-weight is added automatically |
| **Concrete** | C30/37 | Concrete class |
| **Rebar** | 0.5 | Slab reinforcement, % of the section |
| **Collapse** | False | True: simulate and show the failure (starts Blender on first use, about 5 s) |
| **Scrub** | 1.0 | 0 → 1 plays the 4-second collapse without re-simulating |

Geometry inputs (Outline, Columns) follow the Rhino document units. Dimensions are always in metres.

**Colours:** blue < 50% · green < 80% · yellow < 100% · **red = at capacity** · **purple = fails**

### Quick start
1. Draw a rectangle (for example 9 × 6 m) and connect it to **Outline**.
2. Add sliders for **Thickness** (0.15–0.40) and **Size** (0.10–0.50).
3. Drag them thinner until parts turn red or purple and the **Verdict** says *FAILS*.
4. Set **Collapse** to True and drag **Scrub** from 0 to 1.

## System architecture

```
 Rhino 8 + Grasshopper                                   Blender, headless (no window)
┌───────────────────────────────────┐                   ┌──────────────────────────────────┐
│ Breakpoint component (C#, .gha)    │                   │ blender/engine.py                │
│                                    │                   │  started by the component on     │
│ 1. Grillage analysis (~0.1 s)      │                   │  first collapse, exits with Rhino│
│    slab = grid of beams, columns   │                   │                                  │
│    = springs; Eurocode 2 checks    │                   │ breakpoint_engine/collapse.py    │
│ 2. Heatmap meshes + Verdict        │                   │ 4. pieces → rigid bodies         │
│                                    │  JSON over TCP    │    joints → fixed constraints    │
│ 3. Collapse plan: slab tiles,      │  localhost:28770  │    overloaded joints switched    │
│    column segments, joints; joints │ ────────────────► │    off at their break time       │
│    where utilisation > 100 % break │                   │ 5. gravity (Bullet physics)      │
│    (worse overload = earlier)      │ ◄──────────────── │ 6. each piece's motion per frame │
│ 7. Scrub picks a frame, moves the  │  3×4 matrices     │    (72 frames)                   │
│    coloured pieces                 │                   │                                  │
└───────────────────────────────────┘                   └──────────────────────────────────┘
```

- **Grasshopper decides what fails; Blender decides how it falls.** The engineering judgement comes from the analysis. Physics only makes it visible.
- **The heatmap never needs Blender.** Blender only starts when Collapse is switched on, and stays running for the rest of the session.
- **Motions, not meshes, come back.** Results are cached, so Scrub and Play are instant.
- **Live Blender.** A second, visible Blender window runs `blender/live.py`, which listens on port 28780. Grasshopper sends it the coloured pieces whenever they change, the collapse motion once per simulation, and the current frame on every Scrub or Play step, all from a background thread with only the newest update queued. Blender applies the motion in a frame-change handler, so its own timeline, playback and rendering work as well.
- **See it in Blender too.** *Open in Blender* asks the engine to freeze the simulation into keyframes and save a `.blend`, then opens it in a normal Blender window. Good for rendering the presentation video.

More detail: [docs/architecture.md](docs/architecture.md) · [docs/structural-method.md](docs/structural-method.md) · [docs/protocol.md](docs/protocol.md)

## Validation (summary)

| Check | Result |
|---|---|
| Simply supported beam strip against 5qL⁴/384EI and qL²/8 | 0.00 % off |
| Simply supported square plate against Navier's solution | 2.2 % off |
| Equilibrium (column reactions = applied load) | exact |
| Mesh convergence (grid 0.25 m vs 0.125 m) | 0.5 % |
| Punching shear against hand calculation (EC2 6.4) | exact |
| Sound design stands in the physics simulation | 0.9 mm sag in 4 s |
| Under-sized columns or slab collapse in the simulation | slab falls the full column height |
| **Building:** equilibrium of a 3-storey frame (ground reactions = all loads) | exact |
| **Building:** same frame rotated 30° | identical utilisations |
| **Building:** slab analysis against the validated slab solver | punching 100 % vs 109 %, same checks |
| **Building:** under-designed flat slab punching against hand calculation | 129 % vs 130 % |
| **Building:** sound 4-storey building in the physics | stands, 16 mm sag |
| **Building:** column removed / soft storey | progressive collapse, roof comes down 11 m |

Full list and assumptions: [docs/structural-method.md](docs/structural-method.md).

## Limits

- **Pre-design tool, not engineering software.** It uses simplified analysis (grillage, linear-elastic, uncracked stiffness with a creep factor). A structural engineer must check the design.
- **Slab component: one typology.** A flat rectangular slab on vertical square columns, with uniform load and no openings, beams, walls or cores.
- **Building component: boxes.** Every element is analysed as its upright bounding box (solid volume and weight are exact). A curved wall supports a slab over its box, and an L-shaped slab spans like its box. Elements must touch (within 3 cm) to carry each other. Gravity only: no wind or earthquake, no foundations. There are no robustness ties (EC1-1-7), so removing a column often brings down more than a properly tied building would. That makes it a strong demo, and it is on the safe side.
- **Simplified checks.** Slab bending, punching shear without shear reinforcement, column compression with bending, column buckling and deflection (L/250). Not checked: one-way shear, cracking, fire, dynamic effects, horizontal loads (wind, earthquake), foundations.
- **The collapse is a visualisation, not a prediction.** It shows *where* the structure is overloaded and roughly how it would fail. The order and timing of breaks are illustrative.
- **Rhino 8 on Windows,** with Blender 4.2 or newer for the collapse.

## Install

1. Copy the `Breakpoint` folder (`Breakpoint.gha` plus the `blender` folder) into `%APPDATA%\Grasshopper\Libraries\`, or run `scripts\build.ps1 -Install`.
2. For the collapse, install [Blender](https://www.blender.org/download/) 4.2 or newer. Breakpoint finds it in `C:\Program Files\Blender Foundation\`. For another location, set the environment variable `BREAKPOINT_BLENDER` to the full path of `blender.exe`.
3. Restart Rhino and open Grasshopper. The component is in the **Breakpoint** tab.

## Build and test

You only need Rhino 8; Windows' built-in C# compiler is enough.

```
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Install   # build + install
powershell -ExecutionPolicy Bypass -File tests\run_all.ps1            # every test, about 2 min, no Rhino
powershell -ExecutionPolicy Bypass -File tests\draw_heatmaps.ps1      # heatmap images → media/screenshots
```

The explainer video is rendered by Blender from the plugin's own analysis and physics (about 3 min):

```
powershell -ExecutionPolicy Bypass -File scripts\video\make_video_data.ps1   # analysis + physics -> media\video\video_data.json
blender -b --factory-startup --python scripts\video\render_video.py -- --data media\video\video_data.json --out media\video\breakpoint_explainer.mp4 --frames %TEMP%\bp_frames
.venv\Scripts\python scripts\video\make_gif.py %TEMP%\bp_frames media\video\breakpoint_preview.gif
```

## Repository

```
src/grasshopper/Components/   the three components (inputs, outputs, meshes, viewport labels)
src/grasshopper/Building/     frame generator, recognition, contacts, load path, progressive analysis, building collapse plan
src/grasshopper/Structure/    grillage solver, Eurocode 2 checks, materials
src/grasshopper/Collapse/     slab collapse plan, background simulation cache
src/grasshopper/Engine/       starts the hidden Blender and talks to it
src/blender/                  the engine Blender runs headless: bridge + collapse physics
tests/                        automated tests and heatmap drawings
examples/                     scripts that build ready-to-open demo definitions (.gh) in Rhino
docs/                         architecture, structural method, protocol, presentation
media/                        screenshots and demo video
scripts/                      build and install; video/ renders the explainer video
```

## Deliverables (course brief)

| Deliverable | Where |
|---|---|
| Presentation | [docs/presentation/](docs/presentation/) |
| GitHub repo | this repository |
| Documentation | this README and [docs/](docs/) |
| Video | [explainer](media/video/breakpoint_explainer.mp4) (heatmap, demolition, collapse); screen recording of the tool in use in [media/video/](media/video/) |

## Team

- Jerome Eid
- Soumyajyoti Datta
