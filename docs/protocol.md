# Protocol

Transport: TCP on `127.0.0.1:28770` (or the port in the environment variable `BREAKPOINT_PORT`; the tests use 28771). Blender listens and Grasshopper connects.

Every request and every reply is framed as:

```
[4 bytes: body length, unsigned, big-endian][body: UTF-8 JSON]
```

Every request has a `"type"` and gets exactly one reply with `"ok": true|false`. A failed request also includes `"error"`. Every reply includes `"ms"`, the time Blender spent handling it.

## `ping`
```json
{"type": "ping"}
```
```json
{"ok": true, "blender": "5.1.2", "background": true, "features": ["ping", "quit"]}
```
`features` lists the request types this engine understands.

## `quit`
Stops the engine. `{"type": "quit"}` → `{"ok": true}`

## `collapse`

Grasshopper sends the structure already cut into boxes, in metres. The slab component uses slab-local coordinates (z = 0 at the slab underside). The building component uses world coordinates.

```json
{"type": "collapse",
 "pieces": [{"box": [x0, x1, y0, y1, z0, z1]}, ...],
 "joints": [{"a": 0, "b": 1, "at": [x, y, z], "break": 0.45}, ...],
 "floor": -3.0, "time": 4.0, "samples": 72}
```

| Field | Meaning |
|---|---|
| `pieces` | Slab tiles and column or wall segments |
| `pieces[].rot` | Optional. The box extents are in a frame turned by this angle (radians) about the vertical axis through the origin. Used for rotated buildings |
| `pieces[].mass` | Optional, kg. Default: 2500 kg/m³ × box volume. The building component sends the solid's real mass (a curved wall fills only part of its box) |
| `joints[].strength` | Optional, N. The load this joint carries when the building stands (from the analysis, without safety factors). An impact-breakable joint then holds `max(60 × its pieces' weight, 3 × strength)`, so a column under five floors doesn't snap under its own load |
| `joints[].b` | Index of the second piece, or `-1` for the ground |
| `joints[].break` | `≥ 0`: switched off at that time in seconds (overloaded). `-1`: holds the static weight, but snaps under a hard impact (secondary failure). `-2`: never breaks |
| `floor` | Height of the ground (the column bases) |

| `pieces[].color` | Optional, `[r, g, b]` 0–255: heatmap colour, used only in an exported file |
| `export` | Optional: a `.blend` path. After simulating, the engine removes the physics, saves every piece's motion as keyframes (every frame, linear), adds colours, a camera and a sun, and saves the file. The reply then includes `"file"` |

## Live viewer (`live_scene`, `live_frame`)

A visible Blender window started with `blender --factory-startup --python blender/live.py -- --port 28780`. Same framing. Requests are handled by a Blender timer, so the window stays usable.

```json
{"type": "live_scene", "pieces": [{"box": [...], "rot": 0.0, "color": [r, g, b]}, ...], "floor": 0.0,
 "frames": [[12 numbers per piece], ...], "times": [0.0, 0.08, ...]}
{"type": "live_frame", "index": 42}
{"type": "live_status"}
```
`live_scene` replaces what the window shows. Without `frames` the building is shown at rest. `live_frame` moves the timeline (and the pieces) to a sampled frame. `live_status` reports what is shown (used by the tests). `quit` closes the window.

In Blender, pieces become box rigid bodies (density 2500 kg/m³) and joints become fixed constraints. The simulation runs at 24 fps with 10 substeps (overridable with `substeps` and `joint_iterations`).

Reply:
```json
{"ok": true, "count": 72, "times": [0.0, 0.0556, ...],
 "frames": [[m00, m01, m02, m03, m10, ..., m23, ...next piece...], ...], "ms": 2900}
```
For each sample frame there is one 3×4 row-major matrix per piece. It moves the piece from its original position to its position at that time.
