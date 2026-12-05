"""Collapse: simulate how an overloaded slab-and-column structure falls apart.

Grasshopper sends the structure already cut into box pieces, and the joints
between them. Each joint is a Bullet "fixed" constraint:

  break >= 0   scheduled failure: the joint is switched off at that time (s),
               because the structural analysis found it overloaded;
  break == -1  holds the structure's own weight, but snaps under a hard impact
               (secondary failures when falling pieces hit it);
  break == -2  never breaks (the base of a column that is not failing).

Blender then runs gravity and returns, for sampled frames, each piece's motion
as a 3x4 matrix (from its original position), exactly like Grasshopper expects.
"""

import math
import time

import bpy
from mathutils import Vector

from . import handler

COLLECTION = "BP_Collapse"
FPS = 24
SUBSTEPS = 10            # physics steps per frame (speed vs. accuracy, see tests/bench_collapse.ps1)
JOINT_ITERATIONS = 30    # solver iterations per joint: stiffer glue, slower
GRAVITY = 9.81
DENSITY = 2500.0            # reinforced concrete, kg/m³
IMPACT_STRENGTH = 60.0      # how many times its static share a joint can carry before snapping
STATIC_MARGIN = 3.0         # joints that carry a known load (from the analysis) hold 3x that load
NEVER, ON_IMPACT = -2.0, -1.0


def _reset(scene):
    """Remove the previous simulation.

    Order matters: freeing a constraint looks up the rigid-body world, so Blender
    crashes if the world is removed first. Delete joints, then pieces, then the world.
    """
    col = bpy.data.collections.get(COLLECTION)
    if col is None:
        col = bpy.data.collections.new(COLLECTION)
    joints = [o for o in col.objects if o.type == "EMPTY"]
    for obj in joints + [o for o in col.objects if o.type != "EMPTY"]:
        data = obj.data
        bpy.data.objects.remove(obj, do_unlink=True)
        if isinstance(data, bpy.types.Mesh) and data.users == 0:
            bpy.data.meshes.remove(data)
    if scene.rigidbody_world is not None:
        with bpy.context.temp_override(scene=scene, view_layer=bpy.context.view_layer):
            bpy.ops.rigidbody.world_remove()
    if col.name not in scene.collection.children:
        scene.collection.children.link(col)
    return col


def _box(col, name, x0, x1, y0, y1, z0, z1, rot=0.0):
    """Box object with its origin at its centre (= centre of mass for Bullet).

    The extents are in a frame turned by `rot` (radians) about the world z axis.
    """
    hx, hy, hz = (x1 - x0) / 2, (y1 - y0) / 2, (z1 - z0) / 2
    verts = [(sx * hx, sy * hy, sz * hz)
             for sz in (-1, 1) for sx, sy in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    faces = [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)]
    me = bpy.data.meshes.new(name)
    me.from_pydata(verts, [], faces)
    me.update()
    obj = bpy.data.objects.new(name, me)
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    c, s = math.cos(rot), math.sin(rot)
    obj.location = (cx * c - cy * s, cx * s + cy * c, (z0 + z1) / 2)
    obj.rotation_euler = (0.0, 0.0, rot)
    col.objects.link(obj)
    return obj


def _rigid_body(obj, kind, mass=1.0):
    with bpy.context.temp_override(object=obj, active_object=obj, selected_objects=[obj]):
        bpy.ops.rigidbody.object_add(type=kind)
    rb = obj.rigid_body
    rb.collision_shape = "BOX"          # pieces are boxes: exact and stable
    rb.friction = 0.7
    rb.restitution = 0.02               # concrete barely bounces
    rb.use_margin = True
    rb.collision_margin = 0.002         # box margins sit inside the shape
    rb.use_deactivation = False         # pieces must wake when their support goes
    if kind == "ACTIVE":
        rb.mass = mass
    return rb


def _joint(col, index, at, a, b, break_time, step, iterations, strength=0.0):
    empty = bpy.data.objects.new("BP_Joint_%d" % index, None)
    empty.location = at
    col.objects.link(empty)
    # Headless, constraint_add dereferences the view layer: without scene and
    # view_layer in the context Blender crashes (access violation), so pass both.
    scene, view_layer = bpy.context.scene, bpy.context.view_layer
    view_layer.objects.active = empty
    with bpy.context.temp_override(scene=scene, view_layer=view_layer, object=empty,
                                   active_object=empty, selected_objects=[empty]):
        bpy.ops.rigidbody.constraint_add(type="FIXED")
    c = empty.rigid_body_constraint
    c.object1, c.object2 = a, b
    c.disable_collisions = True
    c.use_override_solver_iterations = True
    c.solver_iterations = iterations    # stiff glue: heavy slab tiles must not sag at the joints

    if break_time >= 0:
        frame = 1 + max(1, int(round(break_time * FPS)))
        c.enabled = True
        empty.keyframe_insert(data_path="rigid_body_constraint.enabled", frame=1)
        c.enabled = False
        empty.keyframe_insert(data_path="rigid_body_constraint.enabled", frame=frame)
    elif break_time == ON_IMPACT:
        # Bullet compares the impulse per substep with the threshold. Static weight of the
        # two pieces gives (ma + mb) g * step; allow a multiple of it before snapping.
        # A joint that carries more (a column under several floors) gets a margin over
        # the load the analysis says it carries (`strength`, N).
        ma = a.rigid_body.mass if a.rigid_body.type == "ACTIVE" else 0.0
        mb = b.rigid_body.mass if b.rigid_body.type == "ACTIVE" else 0.0
        c.use_breaking = True
        c.breaking_threshold = max(IMPACT_STRENGTH * (ma + mb) * GRAVITY, STATIC_MARGIN * strength) * step
    else:
        c.use_breaking = False
    return empty


@handler("collapse")
def collapse(msg):
    t0 = time.perf_counter()
    scene = bpy.context.scene
    col = _reset(scene)

    pieces = []
    for i, p in enumerate(msg["pieces"]):
        x0, x1, y0, y1, z0, z1 = p["box"]
        pieces.append(_box(col, "BP_Piece_%d" % i, x0, x1, y0, y1, z0, z1, float(p.get("rot", 0.0))))
    if not pieces:
        return {"ok": False, "error": "No pieces to simulate"}

    # Ground: a wide slab whose top is at the column bases.
    lo = Vector((min(p.location.x - p.dimensions.x for p in pieces), min(p.location.y - p.dimensions.y for p in pieces), 0))
    hi = Vector((max(p.location.x + p.dimensions.x for p in pieces), max(p.location.y + p.dimensions.y for p in pieces), 0))
    pad = max((hi - lo).length, 10.0)
    floor_z = float(msg.get("floor", 0.0))
    ground = _box(col, "BP_Ground", lo.x - pad, hi.x + pad, lo.y - pad, hi.y + pad, floor_z - 1.0, floor_z)

    seconds = max(0.5, float(msg.get("time", 4.0)))
    end = 1 + int(round(seconds * FPS))
    scene.render.fps = FPS
    scene.frame_start, scene.frame_end = 1, end
    with bpy.context.temp_override(scene=scene):
        bpy.ops.rigidbody.world_add()
    world = scene.rigidbody_world
    substeps = int(msg.get("substeps", SUBSTEPS))
    world.substeps_per_frame = substeps
    world.solver_iterations = 30
    world.point_cache.frame_start, world.point_cache.frame_end = 1, end

    for obj, p in zip(pieces, msg["pieces"]):
        d = obj.dimensions
        _rigid_body(obj, "ACTIVE", float(p.get("mass", DENSITY * d.x * d.y * d.z)))
    _rigid_body(ground, "PASSIVE")

    step = 1.0 / (FPS * substeps)
    iterations = int(msg.get("joint_iterations", JOINT_ITERATIONS))
    for i, j in enumerate(msg.get("joints", [])):
        b = pieces[j["b"]] if j["b"] >= 0 else ground
        _joint(col, i, j["at"], pieces[j["a"]], b, float(j.get("break", ON_IMPACT)), step, iterations,
               float(j.get("strength", 0.0)))

    samples = max(2, min(int(msg.get("samples", 72)), end))
    sample_frames = sorted({1 + round(k * (end - 1) / (samples - 1)) for k in range(samples)})

    scene.frame_set(1)
    start_inv = [p.matrix_world.inverted() for p in pieces]
    frames, times = [], []
    for f in range(1, end + 1):
        scene.frame_set(f)
        if f not in sample_frames:
            continue
        depsgraph = bpy.context.evaluated_depsgraph_get()
        row = []
        for obj, inv in zip(pieces, start_inv):
            m = obj.evaluated_get(depsgraph).matrix_world @ inv
            row.extend(round(m[r][c], 6) for r in range(3) for c in range(4))
        frames.append(row)
        times.append(round((f - 1) / FPS, 4))

    return {"ok": True, "count": len(pieces), "frames": frames, "times": times,
            "ms": (time.perf_counter() - t0) * 1000.0}
