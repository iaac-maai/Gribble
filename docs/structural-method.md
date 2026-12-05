# Structural method

Breakpoint is a **pre-design** tool. It uses simplified, well-known engineering methods so the results are fast (about 0.1 s), explainable and in the right range. It doesn't replace a structural engineer.

Code: [`src/grasshopper/Structure/GrillageSolver.cs`](../src/grasshopper/Structure/GrillageSolver.cs)

## Model

- Flat rectangular reinforced-concrete slab of thickness *t*, carried by vertical square columns of width *a* and height *H*.
- **Slab: grillage** (Hambly). The slab is replaced by a grid of beams about 0.25 m apart, with **grid lines passing exactly through every column**. Each beam represents the strip of slab around it:
  - bending stiffness E·b·t³/12
  - torsion stiffness G·b·t³/6
  - with **ν = 0** (cracked concrete, EC2 3.1.3(4)). With ν = 0 the grillage stores exactly the strain energy of a continuous plate.
- Unknowns per node: deflection *w* and the slopes ∂w/∂x and ∂w/∂y. Solved by the direct stiffness method with a banded Cholesky solver.
- **Columns:** an axial spring E·A/H and, for columns cast into the slab and fixed at the base, rotational springs 4·E·I/H. Stiffer columns attract more moment, as in a real frame.
- **Material:** Eurocode 2. E_cm = 22·((f_ck+8)/10)^0.3 GPa, f_cd = 0.85·f_ck/1.5, steel f_yd = 500/1.15 MPa.

## Loads

| Load | Value |
|---|---|
| Self-weight | 25 kN/m³ × t |
| Finishes and partitions (permanent) | 1.0 kN/m² |
| Imposed (input *Load*) | for example 3 kN/m² for offices |
| **Design (ULS)** | 1.35·G + 1.5·Q |
| Deflection (quasi-permanent) | (G + 0.3·Q), × 3 for creep (φ = 2) |

## Checks and utilisation

Utilisation = demand ÷ capacity. Above 100% means it fails.

| Check | Method |
|---|---|
| **Slab bending** | Moment per metre from the curvature of the grillage beams. Design moment max(\|m_x\|, \|m_y\|) + \|m_xy\| (Wood–Armer style). Capacity: rectangular stress block with the given reinforcement ratio, d = t − 40 mm. The theoretical spike at a point support is replaced by the moment at the column face. |
| **Punching shear** | EC2 6.4: control perimeter at 2d from the column face (interior 4a + 4πd, edge 3a + 2πd, corner 2a + πd), β = 1.15 / 1.4 / 1.5, v_Rd,c = 0.12·k·(100·ρ·f_ck)^⅓ ≥ v_min, **no shear reinforcement**. Shown on the slab within the control perimeter. |
| **Column compression and bending** | Symmetric bars (1%), both layers yielding up to the balanced load (N = 0.8·x·b·f_cd, M = N·(h/2 − 0.4x) + A_s/2·f_yd·(h − 2d′)), falling linearly to zero at N_Rd. |
| **Column buckling** | Euler load with reduced stiffness 0.3·E_cm·I (cracking, creep) and effective length = H. |
| **Deflection** (serviceability, does not cause collapse) | Largest long-term deflection against span/250. The span is the largest distance between column lines, or twice a cantilever. |

## Validation

Automated in [`tests/test_structure.ps1`](../tests/test_structure.ps1).

| Case | Expected | Breakpoint | Difference |
|---|---|---|---|
| Strip 6 m simply supported, t = 0.25: midspan deflection | 5qL⁴/384EI = 3.33 mm | 3.33 mm | 0.00 % |
| Same strip: midspan moment | qL²/8 = 37.97 kNm/m | 37.97 kNm/m | 0.0 % |
| Square plate 6 × 6 m, simply supported edges: centre deflection | Navier 0.00406·qa⁴/D = 0.721 mm | 0.737 mm | 2.2 % |
| Sum of column reactions | applied load 766.8 kN | 766.8 kN | exact |
| Square slab on 4 corner columns | 4 equal reactions | equal | exact |
| Grid 0.25 m vs 0.125 m | converged | 0.5 % apart | |
| Edge column, 25 cm slab: punching | hand calc 0.594 / 0.585 MPa = 101.5 % | 101.5 % | exact |
| 8 × 6 m, 28 cm slab, 6 columns 40 cm (span/depth 20) | should pass | 75 % | |
| 12 × 10 m, 15 cm slab on 4 columns | should fail in bending | fails | |
| 12 cm columns, 4 m tall, 5 kN/m² | should fail | columns fail | |
| Two pinned columns in a line | mechanism | rejected with a message | |

### Things we learned while validating
- **ν must be consistent.** Mixing ν = 0 in bending with ν = 0.2 in torsion made the plate 11% too soft against Navier. Using ν = 0 throughout brought it to 2.2%.
- **Columns must sit exactly on grid nodes.** Snapping them to the nearest node moved the columns when the grid changed, and changed the deflection by 16%. A non-uniform grid through the columns fixed it (0.5%).
- **Point supports create false peaks.** The slab moment at a column centre is a mathematical spike, so the moment at the column face is used, as in practice.
- **Thinner columns don't always look worse in bending.** A slender column attracts less moment from the slab (moment grows with a⁴, capacity with a³). Buckling is what catches slender columns.

## Whole buildings (Breakpoint Building)

The building component generalises the slab solver to any set of solids. Code: [`src/grasshopper/Building/`](../src/grasshopper/Building/). Tests: [`tests/test_building.ps1`](../tests/test_building.ps1).

### Elements
Each solid becomes its smallest **upright box**: the turn about the vertical axis that gives the smallest plan area, found at 1° and then refined to 0.05°. *Fill* = solid volume / box volume.
- **Post** (column, or wall if it is more than 3× longer than thick): height ≥ 1.5 × thickness and ≥ 0.25 × length, with thickness = box width × Fill. It carries axial load.
- **Plate** (slab, beam, block): everything else. It spans between supports.

### Contacts and load path
Elements whose boxes come within 3 cm of each other touch. The contact region is the intersection of the plan outlines (convex clipping). The element with the lower underside carries the other one if the other rests on its top, or if it is a post running past the other's underside (a beam or slab framing into a column or wall). Elements side by side at the same level are only glued.

Elements are solved **top-down**, so each one already knows everything resting on it:
- **Posts:** N = 1.35 × 25 kN/m³ × volume + everything from above. Shared between their supports by contact area. Checks: N/N_Rd with N_Rd = A(f_cd + ρ f_yd) and ρ = 1 %, and buckling N/N_cr with N_cr = π² 0.3 E_cm I / H².
- **Plates:** a grillage, as for the slab, on **point supports** spread over each contact about 1 m apart (a wall supports a slab along a line of points). Each support is a spring E A / H with rotational stiffness 4 E I / H, from its share of the contact area and the height of the supporting element. Loads: self-weight and finishes; imposed load on slabs and beams; point loads from elements above at their contact points. The support reactions are handed down as point loads. Checks: bending at the support faces, and punching at columns using the net force (load from a column standing straight on top goes through and is subtracted, EC2 6.4.3).
- Elements bearing on the lowest level rest on the ground.

### Progressive collapse
The analysis runs in **rounds**. After each round:
- columns and walls over 100 % are removed, since they carry nothing any more;
- slabs over 100 % break *locally*: contacts on the broken part (utilisation > 100 % over the contact) stop carrying load, and punching tears the slab off that column;
- an element with nothing left to stand on, or on supports in one line (a mechanism), falls as a whole.

Round *k* failures happen at k × 0.6 s plus the usual overload delay. It stops when a round adds no new failure, or after 8 rounds.

### Physics
Every standing element is cut into chunks of one common size, chosen so the whole building stays under the piece budget (default 200). Posts get at least 2 segments, so a buckling column can kink. Joints are placed inside elements, between touching chunks of touching elements, and to the ground. Scheduled joints break at the analysis' times. All others hold 3× the static load the analysis says passes through them, or 60× their pieces' weight, whichever is larger. This keeps a sound multi-storey building standing (16 mm sag in the test) and lets falling floors smash what is below.

### Validation
| Case | Result |
|---|---|
| Recognition: column, wall, slab, beam, block, curved wall (fill 30 %) | all recognised |
| Equilibrium, 3-storey 2 × 2-bay frame | ground reactions = applied load, 0.00 % |
| Load path | 45 support contacts (27 column tops + 18 column bases) |
| Whole building rotated 30° | utilisations identical (0.000 %) |
| Same slab, building solver vs slab solver | punching 100 % vs 109 % (bending lower: stiffer discrete supports) |
| Under-designed flat slab (25 cm, 0.5 %, 6 m bays) | punching 129 %, hand calculation 130 % |
| Designed frame (30 cm slabs, 0.8 %, 45 cm columns) | stands at 95 % |
| Ground floor 15 cm columns (soft storey) | all 9 crushed first, 40 elements in 8 rounds; roof falls 11 m |
| Interior ground column removed | slab above breaks (276 %), progressive collapse |
| 6 storeys, 126 elements | analysis + cutting in 0.2 s |

### Limits (building)
- Elements are their bounding boxes for stiffness and contacts. Weight and axial area use the real volume.
- Gravity only. No lateral loads, no foundation settlement, no robustness ties (EC1-1-7). Real tied buildings resist column loss better than this model.
- A slab that has broken still distributes load with its intact stiffness in later rounds. Only its broken contacts are cut.

