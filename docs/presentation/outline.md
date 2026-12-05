# Presentation outline (9 December 2026)

Required by the brief: objectives and goals, system architecture, limits, video of the tool in use.

1. **Title.** Breakpoint: see where your structure is stressed, and watch it fail
2. **Problem.** Architects size slabs and columns by eye; structural feedback comes late
3. **Objectives and goals**
4. **Demo video** (media/video/): the building demo. It stands at 85 %; remove a ground-floor column; the slab breaks, floors above lose their support, and the building comes down
5. **The components:** Breakpoint Building (any solids → recognised elements → heatmap → collapse) and Breakpoint (one slab, in detail)
6. **System architecture:** Grasshopper (analysis) ↔ hidden Blender (failure simulation)
7. **Structural method:** recognition from proportions, top-down load path, a grillage per slab, column and wall checks, progressive rounds; validation (equilibrium exact, punching 129 % vs hand 130 %, rotation-invariant)
8. **Related tools:** Karamba3D (full FEA) and others, and how Breakpoint differs
9. **Limits**
10. **Next steps**
11. **Team and links:** Jerome Eid, Soumyajyotti Datta; GitHub repo
