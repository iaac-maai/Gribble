# Gribble: technical briefing for the presentation

What you need to explain how Gribble is built and connected, and to answer technical questions from the jury. Every number here comes from the code and the tests.

## 1. The one-sentence version

**Grasshopper decides *what* fails and *when*. Blender decides *how* it falls.** A C# Grasshopper plugin does the structural analysis (Eurocode 2 checks, a few hundred milliseconds). A hidden Blender, driven over a local TCP connection, runs the rigid-body physics (Bullet) and sends back the motion of every piece. Rhino never freezes: the physics runs on a background thread.

## 2. The parts and the languages

| Part | Language | Where | Role |
|---|---|---|---|
| Grasshopper plugin `Gribble.gha` | **C#** (.NET Framework, C# 5) | `src/grasshopper/` (~4,000 lines) | Components, structural analysis, collapse plan, talking to Blender |
| Blender engine | **Python** (Blender's `bpy` API) | `src/blender/` (~840 lines) | Rigid-body simulation, live viewer, `.blend` export |
| Link | **TCP sockets + JSON** | ports 28770 and 28780, local machine only | Requests and replies between the two |

**How it's built:** with Windows' built-in C# compiler (`csc.exe`), against `RhinoCommon.dll`, `Grasshopper.dll` and `Newtonsoft.Json.dll`. There's no Visual Studio project: `scripts/build.ps1` compiles it and copies it into Grasshopper's Libraries folder.

**Code map:**

| Folder | What's inside |
|---|---|
| `Components/` | The two Grasshopper components: `FrameComponent.cs` and `BuildingComponent.cs` (inputs, outputs, viewport drawing) |
| `Building/` | Recognition of elements (`Element.cs`), the load path and the failure rounds (`BuildingAnalysis.cs`), cutting into pieces and joints (`BuildingCollapse.cs`), the parametric frame (`FrameGenerator.cs`) |
| `Structure/` | The grillage solver (`GrillageSolver.cs`), a banded matrix solver (`BandMatrix.cs`), Eurocode 2 materials (`Materials.cs`) |
| `Collapse/` | The background simulation cache (`SimulationCache.cs`), break timing, Open in Blender (`BlenderExport.cs`) |
| `Engine/` | Starting and talking to the hidden Blender (`BlenderEngine.cs`) and the Live Blender window (`LiveLink.cs`) |
| `src/blender/gribble_engine/` | `collapse.py` (physics), `live.py` (live viewer), `__init__.py` (TCP server) |

## 3. The two components

**Gribble Frame** generates a concrete building as solids from sliders: bays in X and Y, spans, storeys, storey height, column size, slab thickness, and core walls. Its output is one closed solid per element. You can skip it and feed your own Rhino solids instead.

**Gribble Building** is the main component.
- **Inputs:** Building (solids), Remove, Load, Concrete, Rebar, Collapse, Scrub, Labels, Detail, Play, Open in Blender, Live Blender.
- **Outputs:** Elements, Pieces, Util %, Kind, Info, Verdict.

What happens each time Grasshopper solves it:
1. Read the solids and convert them to metres.
2. **Recognise** each element.
3. Run the **load path and checks**, in rounds.
4. Colour the meshes (the **heatmap**) and write the **Verdict**.
5. If Collapse is on: build the **collapse plan**, ask the background cache for the simulation, and show the frame picked by Scrub or Play.

## 4. The structural analysis (in C#, no Blender)

**Recognition.** Each solid is turned into its smallest **upright box**. The plugin tries rotations about the vertical axis at 1°, then refines to 0.05°. *Fill* = solid volume / box volume.
- **Post** (column, or wall if more than 3× longer than thick): tall compared with its thickness. It carries axial load.
- **Plate** (slab, beam, block): everything else. It spans between supports.

**Contacts.** Two elements touch if their boxes come within **3 cm**. The contact area is the overlap of their plan outlines (convex polygon clipping).

**Load path, top-down.** Elements are solved from the top floor down, so each one already knows everything resting on it.
- **Posts:** N = 1.35 × own weight + everything from above. Checks: crushing (N_Rd = A·(f_cd + ρ·f_yd), ρ = 1 %) and buckling (Euler load with reduced stiffness 0.3·E·I).
- **Plates:** solved as a **grillage**. The slab is replaced by a grid of beams about **0.25 m** apart (Hambly's method), with grid lines passing exactly through every support. The stiffness system is solved with a **banded matrix solver**. Checks: **bending** at the column faces and **punching shear** (Eurocode 2 §6.4) around columns.
- Support reactions are handed down to the elements below as point loads.

**Loads (Eurocode):** design load = 1.35·G + 1.5·Q.
- G: concrete self-weight at 25 kN/m³, plus 1 kN/m² finishes.
- Q: the **Load** input, e.g. 3 kN/m² for offices.

**Utilisation** = demand / capacity: 50 % is blue, 80 % green, 100 % yellow to red, and **over 100 %, purple, fails**.

**Progressive collapse, in rounds.** After each round:
- columns and walls over 100 % are removed;
- slabs over 100 % break locally, at the overloaded supports;
- anything left with nothing to stand on falls.

Then the analysis runs again. It stops when a round adds nothing new, or after 8 rounds. Round *k* happens at k × 0.6 s; that timing drives the animation.

**Speed:** about 0.2 s for a 4-storey building, and 0.22 s for 6 storeys and 126 elements.

**Validation (tests in `tests/`):**
- A beam strip matches the textbook formula exactly (5qL⁴/384EI).
- A square plate is within 2.2 % of Navier's solution.
- Equilibrium: reactions = applied load, exact.
- Punching matches a hand calculation (129 % vs 130 %).
- Rotating the whole building 30° gives identical results.

## 5. From analysis to physics: the collapse plan (C#)

- Every element is **cut into box pieces** of one common size, chosen so the whole building stays near the **Detail** budget (default 200 pieces). Columns get at least 2 segments, so they can kink.
- **Joints** glue touching pieces: inside an element, between touching elements, and to the ground. Each joint gets a rule:
  - **break at a scheduled time:** the time the analysis says that element fails;
  - **break on impact:** it holds 3× the load the analysis says passes through it, or 60× its pieces' weight, whichever is larger, so a falling floor can smash what's below;
  - **never break.**
- The plan becomes a JSON message: pieces (box, mass, heatmap colour), joints (the two pieces, position, break time, strength), the floor height and the duration.

## 6. The link: Grasshopper ↔ hidden Blender

1. **Start (first time only).** `BlenderEngine.EnsureRunning()` launches `blender.exe -b` (background mode, no window) with `engine.py`. It passes the port and Rhino's process id. Blender opens a **TCP server on 127.0.0.1:28770** and stays running for the whole Rhino session.
2. **Message format.** A 4-byte length (big-endian), then the JSON text, in both directions. The full protocol is in `docs/protocol.md`.
3. **Never block Rhino.** `SimulationCache` sends the request from a **background thread** (`Task.Run`) and keeps only the newest pending request: drag a slider ten times and only the last one is simulated. When the reply arrives, it asks Grasshopper to recompute, and the pieces move.
4. **Results are cached** by a hash of the message, so Scrub and Play just pick a stored frame with no new simulation.
5. **Safety.** The engine watches Rhino on its own thread and quits within about 2 s of Rhino closing. If the port is busy, the plugin says so instead of starting a second Blender.

## 7. Inside Blender: the physics (Python, `collapse.py`)

1. Build a **box mesh** for every piece and a ground box under the building.
2. Create a **rigid-body world** and turn the pieces into **active rigid bodies** with their mass (concrete density 2,500 kg/m³). The ground is a **passive** body. All of them are created in one bulk call (see section 10).
3. Every joint becomes a **fixed rigid-body constraint** between two pieces:
   - scheduled joints are **keyframed off** at their break time;
   - impact joints get Bullet's **breaking threshold**;
   - joints to the ground keep collisions on, so a failed column can't fall through the floor.
4. Settings: **24 frames per second, 10 physics substeps per frame, 30 solver iterations**, friction 0.7, restitution 0.02 (concrete barely bounces).
5. Step through the frames; Blender's built-in **Bullet** engine computes gravity, falling and collisions.
6. **Reply with motion only:** for each sampled frame (96 by default) and each piece, a **3×4 matrix** (rotation + translation from rest), 12 numbers. Grasshopper applies these to its own exact geometry, so the reply stays small.

## 8. The two visible Blender options

- **Live Blender:** a second, normal Blender window running `live.py`, with a **TCP server on port 28780**.
  - Grasshopper sends it the coloured pieces when they change, the motion once per simulation, and the frame index on every Scrub or Play step.
  - A Blender timer checks for messages every 20 ms, and a frame-change handler moves the pieces.
  - The sending side only ever queues the **newest** update, so it never builds a backlog.
- **Open in Blender:** the engine runs the simulation, **bakes it into keyframes** (position and rotation per piece per frame), removes the physics, and adds heatmap materials, a camera and a sun. It saves a `.blend` in `Documents\Gribble\` and opens it, ready to play or render.

## 9. Design decisions worth mentioning

- **Why Blender, not physics in C#?** Bullet is a mature, stable rigid-body engine (used in games and film), and Blender gives us rendering and a real 3D viewer for free. Writing a stable stacking and collision solver from scratch is a project on its own.
- **Why a hidden process over TCP, not a Blender add-on?** Grasshopper stays the main tool. Blender is just an engine you never have to open, and the two programs stay independent: if one crashes, the other doesn't.
- **Why send motions, not meshes?** It keeps replies small and keeps Rhino's geometry exact. Scrubbing is instant because it only applies stored matrices.
- **Why a grillage, not full finite elements?** It needs no meshing and no boundary-condition setup, runs in milliseconds, and is validated against textbook solutions. That's right for early design, and it's what makes the heatmap live.

## 10. Performance story (a good anecdote)

A 10-storey building (848 pieces, 1,297 joints) first took **6½ minutes**. Profiling showed **334 s were setup and only 8 s physics**: we created each rigid body and joint with a separate Blender operator call, and each call got slower as the scene grew, so the time grew with the square of the size. Switching to one bulk call for the bodies, and linking joints directly into the constraint collection, brought it down to **11 s**, with identical physics results. The 4-storey demo went from 5–7 s to 1–2 s.

Also: Bullet runs on **one CPU core**. A powerful graphics card helps drawing and rendering, not the simulation.

## 11. Honest limits (they will ask)

- A **pre-design** tool: linear-elastic, simplified checks. An engineer must verify the design.
- Elements are analysed as **upright boxes**: no sloped or curved members, shells or arches. Their weight comes from the true volume, though.
- **Gravity only:** no wind or earthquake, no foundations, no robustness ties, so collapses are more dramatic than in a properly tied building.
- The **collapse is a visualisation**: the order of failures comes from the analysis; the falling motion is physics, but the break timing is illustrative.
- Windows, Rhino 8, Blender 4.2 or newer.

## 12. Likely questions and short answers

- **"Is this FEA?"** It's a grillage, a beam-grid method for slabs used in practice, validated against closed-form solutions within 2.2 %. It's not full shell FEA, and that's deliberate: it runs in milliseconds.
- **"How do Grasshopper and Blender talk?"** Over a local TCP socket: a 4-byte length, then JSON. Blender runs headless in the background, launched by the plugin.
- **"Why doesn't Rhino freeze?"** The request runs on a background thread, only the newest request is kept, and results are cached.
- **"Which code did you write?"** All of it: the C# analysis and components, the Python Blender engine, the protocol, the tests, and the scripts that made the README pictures and the video.
- **"Can I use my own geometry?"** Yes. Any closed solids, one per element, touching within 3 cm.
- **"What decides when something breaks?"** The analysis: utilisation over 100 % in a round gives that element's break time. Blender only simulates the consequences.
- **"How accurate is the collapse?"** *Where* it fails is engineering (Eurocode 2 checks). *How* it falls is physically plausible rigid-body motion. It's not a forensic prediction.
- **"What's next?"** Lateral loads and robustness ties, slab openings, steel and timber, and publishing on food4rhino.
