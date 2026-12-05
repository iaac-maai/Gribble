<p align="center">
  <img src="media/logo/termite_256.png" width="160" alt="Termite logo: a termite seen from above, its body banded blue to red like the heatmap">
</p>

<h1 align="center">Termite</h1>

<p align="center"><b>See where your structure is stressed, and watch it fail.</b></p>

<p align="center"><sub>Termites build some of nature's most complex structures, and bring buildings down from the inside. The logo's body is banded like the plugin's heatmap: cool blue at the tail, red where it is overloaded.</sub></p>

Termite is a set of Grasshopper components for early-stage structural design in concrete. They colour every element of a building by how hard it is working (a **heatmap**). Take a column out, or make something too thin, and they **simulate the collapse**: slabs crack and punch through, columns crush and buckle, and the building comes down, in the Rhino viewport and, live, in Blender.

![Rhino and Blender in sync: the collapse is scrubbed in Grasshopper and the Live Blender window follows frame by frame](media/readme/live_sync.gif)

<sub>Every picture on this page is the real plugin at work: the Grasshopper canvas, the Rhino viewport and the Blender window, captured by [scripts/capture/](scripts/capture/) and [scripts/video/](scripts/video/).</sub>

> IAAC Computational Design hackathon · **Jerome Eid** and **Soumyajyoti Datta** · final presentation 9 December 2026

**[▶ Watch the explainer video (69 s)](media/video/termite_explainer.mp4)**: heatmap, demolition, collapse and the Blender link, with captions.

---

## How it works in four steps

### 1 · Design the building with sliders

**Termite Frame** builds a concrete frame from sliders. **Termite Building** analyses it in about 0.2 s and colours it. Add storeys, thin the slab, slim the columns or lengthen the spans, and the heatmap follows as you drag.

![Grasshopper sliders on the left drive the building; the Rhino heatmap on the right updates as storeys, slab, columns and spans change](media/readme/rhino_design.gif)

### 2 · Remove an element

Every element has a number in the viewport. Put one into **Remove** and the analysis runs again without it. The slab above the missing column turns red, then purple: it can no longer span the gap. The **Verdict** panel lists what fails, and in which order.

![Removing different ground floor columns with the Remove slider: the failing zone moves with the missing column, and the Verdict panel lists the collapse](media/readme/rhino_remove.gif)

### 3 · Let it fall

Switch **Collapse** on and drag **Scrub** (or switch **Play** on). Grasshopper decides **what** breaks and **when**. Blender's rigid-body physics, running hidden in the background, decides **how it falls**. Rhino never freezes.

![Collapse on, Scrub dragged from 0 to 1: the building comes down in the Rhino viewport; the Verdict lists 36 of 51 elements failing in 8 rounds](media/readme/rhino_collapse.gif)

### 4 · See it in Blender

| **Live Blender**: a Blender window that follows Grasshopper, in sync | **Open in Blender**: the collapse saved as an animation, ready to render |
|---|---|
| ![The Live Blender window mirrors the building and the collapse](media/readme/blender_live_window.png) | ![A saved collapse playing in Blender, with camera, colours and keyframes](media/readme/blender_open_file.gif) |
| Control the simulation in Rhino, watch it in Blender. Every change and every Scrub or Play step shows up immediately. | Keyframes, heatmap colours, a camera and a sun. Press Space to play, orbit around, render a video. |

---

## The Grasshopper definition

The demo, wired exactly as in [examples/building_demo.gh](examples/building_demo.gh): **design sliders → Termite Frame → Termite Building → Verdict**, with the test inputs (Remove, Load, Rebar, Collapse, Scrub, Play, Open in Blender, Live Blender) on the right.

![The Grasshopper definition: design sliders feed Termite Frame, whose Building output feeds Termite Building, with the test sliders and toggles and the Verdict panel](media/readme/gh_building_definition.png)

### The three components

All three are in the **Termite** tab.

| ![Termite Frame component](media/readme/gh_frame_component.png) | ![Termite Building component](media/readme/gh_building_component.png) | ![Termite slab component](media/readme/gh_slab_component.png) |
|:---:|:---:|:---:|
| **Termite Frame** | **Termite Building** | **Termite Slab** |
| A parametric concrete building: bays, spans, storeys, column and slab sizes, core walls. No Rhino modelling needed. | **Any building made of solids.** Recognises columns, walls, slabs, beams and blocks, follows the load to the ground, removes elements, simulates the collapse. | One rectangular slab on columns, with a detailed slab heatmap, deflection and every check spelled out. |

<details>
<summary><b>Termite Building: inputs and outputs</b></summary>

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
| **Play** | False | Plays the collapse by itself in the Rhino viewport, in real time and in a loop |
| **Open in Blender** | False | Saves the collapse as a `.blend` in `Documents\Termite` and opens it in Blender (about 15 s) |
| **Live Blender** | False | Opens a Blender window that mirrors Grasshopper live: the coloured building, every change, and the collapse in sync with Scrub and Play |

| Output | Meaning |
|---|---|
| **Elements** | Every element coloured by utilisation |
| **Pieces** | The falling building at the Scrub time |
| **Util %** | Utilisation per element |
| **Kind** | column / wall / slab / beam / block |
| **Info** | One line per element: size, %, check, failure |
| **Verdict** | Stands or collapses, and in which order |

**Your own building:** any Grasshopper geometry works. For example, `Square` grid points → `Center Box` for columns, an extruded `Rectangle` for slabs, `Series` × `Unit Z` → `Move` to stack the floors, then `Merge` → `Flatten` → **Building**. Keep one solid per element (no `Solid Union`), and make the elements touch.
</details>

<details>
<summary><b>Termite Frame: inputs and outputs</b></summary>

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
</details>

---

## The heatmap

🟦 < 50 % · 🟩 < 80 % · 🟨 < 100 % · 🟥 **at capacity** · 🟪 **fails**

![Heatmap of the 4-storey demo building in Rhino: punching around the columns is the hardest-working part; it stands at 91 %](media/readme/rhino_heatmap.png)

The default building stands: its hardest-working part is a slab at **91 %**, in punching shear around a column (the bright spots at the column heads). Each slab is solved as a grillage on its real supports, so the colours show where the load really goes.

| Sound slab, 28 cm | Punching at the columns | Slab too thin, 15 cm |
|---|---|---|
| ![Sound slab heatmap](media/screenshots/heatmap_sound_8x6_t28_6col.png) | ![Punching heatmap](media/screenshots/heatmap_9x6_t25_6col_punching.png) | ![Thin slab heatmap](media/screenshots/heatmap_thin_slab_12x10_t15_4col.png) |

---

## Failure gallery

Four ways to bring the same building down. Each one was analysed by the plugin and simulated by Blender's physics.

| **Corner column removed** | **Core wall removed** |
|:---:|:---:|
| ![A ground floor corner column removed: the corner bay collapses and drags the building down](media/readme/gallery_corner_column.gif) | ![A ground floor core wall removed](media/readme/gallery_core_wall.gif) |
| Slab #12 breaks in bending (335 %) · 31 of 51 elements fail, in 7 rounds | Slab #12 breaks in bending (380 %) · 36 of 51 fail, in 8 rounds |
| **Slabs too thin (18 cm)**, nothing removed | **Columns too slender (22 cm)**, nothing removed |
| ![18 cm slabs punch through at the columns under their own weight](media/readme/gallery_thin_slabs.gif) | ![22 cm columns are crushed](media/readme/gallery_slender_columns.gif) |
| The roof slab punches through at a column (159 %) · 36 of 52 fail, in 2 rounds | Column #4 is crushed (301 %) · 41 of 52 fail, in 8 rounds |

---

## One slab: the Termite Slab component

The original component: one slab on columns, with every check spelled out. Thin the slab and it goes red, then purple. Switch Collapse on and it breaks into pieces.

![The slab component: thickness reduced from 30 to 14 cm, the slab turns red and purple, then collapses when Scrub is dragged](media/readme/rhino_slab.gif)

![The slab demo definition in Grasshopper](media/readme/gh_slab_definition.png)

<details>
<summary><b>Termite Slab: inputs and outputs</b></summary>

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

Outputs: **Slab** and **Columns** (coloured meshes), **Pieces** (the broken structure at the Scrub time), **Slab %**, **Columns %**, **Deflection** (cm) and **Verdict**. Geometry inputs follow the Rhino document units; dimensions are always in metres.
</details>

---

## System architecture

```mermaid
flowchart LR
    subgraph GH["Rhino 8 + Grasshopper · C# plugin"]
        F["Termite Frame<br/>parametric building"] --> B["Termite Building<br/>recognise · load path · EC2 checks"]
        S["Your own solids"] --> B
        B --> H["Heatmap + Verdict<br/>about 0.2 s"]
        B --> P["Collapse plan<br/>pieces · joints · break times"]
        M["Scrub / Play<br/>in the Rhino viewport"]
    end
    subgraph BL["Blender, hidden · Python + Bullet"]
        E["Rigid bodies<br/>breakable joints · gravity"]
    end
    subgraph LV["Blender windows"]
        L["Live Blender<br/>follows Rhino in sync"]
        O["Open in Blender<br/>saved .blend animation"]
    end
    P -- "JSON over TCP :28770" --> E
    E -- "motion of every piece, per frame" --> M
    M -- "scene + frame :28780" --> L
    E -- "keyframes" --> O
```

- **Grasshopper decides what fails; Blender decides how it falls.** The engineering judgement comes from the analysis. Physics only makes it visible.
- **The heatmap never needs Blender.** Blender starts only when Collapse is switched on, then stays running for the session.
- **Motions, not meshes, come back.** Results are cached, so Scrub and Play are instant.
- **Live Blender** is a second, visible Blender window. Grasshopper sends it the coloured pieces whenever they change, the motion once per simulation, and the current frame on every Scrub or Play step, from a background thread that only ever queues the newest update.

### Inside the analysis

```mermaid
flowchart TD
    A["Solids, one per element"] --> R["Recognise<br/>column · wall · slab · beam · block"]
    R --> C["Contacts<br/>who carries whom (3 cm)"]
    C --> L["Load path, top-down<br/>grillage per slab · crushing, buckling, bending, punching"]
    L --> Q{"Anything over 100 %?"}
    Q -- no --> OK["Stands: heatmap + verdict"]
    Q -- yes --> X["Next round: remove failed columns and walls,<br/>cut broken slab zones, drop what lost its support"]
    X --> L
    X --> P["Collapse plan for Blender<br/>about 200 pieces, joints break at their failure time"]
```

1. **Recognise.** Each solid gets the smallest upright box around it. Its proportions say what it is: tall and thin means a column or wall (a *post*); flat means a slab, beam or block (a *plate*). Curved or L-shaped solids count by their real thickness.
2. **Connect.** Elements closer than 3 cm touch. The lower one carries the upper one if the upper rests on it, or if the lower one is a column or wall running past the upper one's underside.
3. **Load path.** From the top down, every element carries its own weight plus whatever rests on it. Plates are solved as grillages on point supports, so a slab knows which column takes how much. Posts are checked for crushing and buckling, slabs for bending and punching.
4. **Progressive collapse.** Failed columns and walls are removed. Broken slabs lose what stands on the broken part, and punching tears them off their columns. Then everything is analysed again, round after round, until nothing new fails.
5. **Fall.** The building is cut into about 200 pieces. Joints break at the analysis' failure times; every other joint holds 3× the load it really carries. Blender's physics shows what happens next.

More detail: [docs/architecture.md](docs/architecture.md) · [docs/structural-method.md](docs/structural-method.md) · [docs/protocol.md](docs/protocol.md)

---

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

- **Pre-design tool, not engineering software.** Simplified analysis (grillage, linear-elastic, uncracked stiffness with a creep factor). A structural engineer must check the design.
- **Building component: boxes.** Every element is analysed as its upright bounding box (solid volume and weight are exact). Elements must touch (within 3 cm) to carry each other. Gravity only: no wind or earthquake, no foundations. There are no robustness ties (EC1-1-7), so removing a column often brings down more than a properly tied building would. That makes a strong demo, and it is on the safe side.
- **Slab component: one typology.** A flat rectangular slab on vertical square columns, uniform load, no openings, beams, walls or cores.
- **Simplified checks.** Slab bending, punching shear without shear reinforcement, column compression with bending, column buckling and deflection (L/250). Not checked: one-way shear, cracking, fire, dynamic effects, horizontal loads, foundations.
- **The collapse is a visualisation, not a prediction.** It shows *where* the structure is overloaded and roughly how it would fail. The order and timing of breaks are illustrative.
- **Rhino 8 on Windows,** with Blender 4.2 or newer for the collapse.
- **The name.** An unrelated Grasshopper plugin for clay 3D printing is also called [Termite](https://www.food4rhino.com/en/app/termite). Installing both has not been tested; their components would at least share the Termite tab.

## Install

1. Copy the `Termite` folder (`Termite.gha` plus the `blender` folder) into `%APPDATA%\Grasshopper\Libraries\`, or run `scripts\build.ps1 -Install`.
2. For the collapse, install [Blender](https://www.blender.org/download/) 4.2 or newer. Blender is the physics engine: gravity, falling and collisions. Without it, the heatmap and the Verdict still work, but nothing falls. Termite finds it in `C:\Program Files\Blender Foundation\`. For another location, set the environment variable `TERMITE_BLENDER` to the full path of `blender.exe`.
3. Restart Rhino and open Grasshopper. The components are in the **Termite** tab.
4. Open [examples/building_demo.gh](examples/building_demo.gh) (the building) or [examples/termite_demo.gh](examples/termite_demo.gh) (one slab). To rebuild them, run [examples/build_building_demo.py](examples/build_building_demo.py) or [examples/build_demo_gh.py](examples/build_demo_gh.py) in Rhino with `_-RunPythonScript`.

## Build and test

You only need Rhino 8; Windows' built-in C# compiler is enough.

```
powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Install   # build + install
powershell -ExecutionPolicy Bypass -File tests\run_all.ps1            # every test, about 2 min, no Rhino
powershell -ExecutionPolicy Bypass -File tests\draw_heatmaps.ps1      # heatmap images -> media\screenshots
```

**The pictures on this page** are made from the real plugin:

```
powershell -ExecutionPolicy Bypass -File scripts\capture\capture_all.ps1   # opens Rhino + Blender for ~6 min: Grasshopper canvas, Rhino viewport, Live Blender
.venv\Scripts\python scripts\capture\compose.py %TEMP%\termite_capture media\readme %TEMP%\bp_ui
powershell -ExecutionPolicy Bypass -File scripts\video\make_gallery.ps1    # the failure gallery, simulated in Blender
```

`scripts\capture\blender_ui.py` records Blender's interface playing a file saved by *Open in Blender* (`blender --factory-startup -p 0 0 1600 940 <file.blend> --python scripts\capture\blender_ui.py -- --out %TEMP%\bp_ui`). Blender and Rhino draw every picture themselves; nothing else on the screen is captured.

**The explainer video** is rendered by Blender from the plugin's own analysis and physics (about 3 min):

```
powershell -ExecutionPolicy Bypass -File scripts\video\make_video_data.ps1   # analysis + physics -> media\video\video_data.json
blender -b --factory-startup --python scripts\video\render_video.py -- --data media\video\video_data.json --out media\video\termite_explainer.mp4 --frames %TEMP%\bp_frames
.venv\Scripts\python scripts\video\make_gif.py %TEMP%\bp_frames media\video\termite_preview.gif
```

## Repository

```
src/grasshopper/Components/   the three components (inputs, outputs, meshes, viewport labels)
src/grasshopper/Building/     frame generator, recognition, contacts, load path, progressive analysis, collapse plan
src/grasshopper/Structure/    grillage solver, Eurocode 2 checks, materials
src/grasshopper/Collapse/     slab collapse plan, background simulation cache, Open in Blender
src/grasshopper/Engine/       starts the hidden Blender and the Live Blender window, and talks to them
src/blender/                  what Blender runs: the engine, collapse physics, the live viewer
tests/                        automated tests and heatmap drawings
examples/                     ready-to-open definitions (.gh) and the scripts that build them
docs/                         architecture, structural method, protocol, presentation
media/                        logo, README pictures, screenshots, explainer video
scripts/                      build and install, make_logo.ps1; capture/ and video/ make the pictures and the video
```

## Deliverables (course brief)

| Deliverable | Where |
|---|---|
| Presentation | [docs/presentation/](docs/presentation/) |
| GitHub repo | this repository |
| Documentation | this README and [docs/](docs/) |
| Video | [explainer](media/video/termite_explainer.mp4) (heatmap, demolition, collapse); the tool in use: the recordings on this page, and [media/video/](media/video/) |

## Team

- **Jerome Eid**
- **Soumyajyoti Datta**

IAAC · Computational Design · 2026
