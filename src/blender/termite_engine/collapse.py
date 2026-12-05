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
import os
import time

import bpy
from mathutils import Vector

from . import handler

COLLECTION = "BP_Collapse"
JOINTS = "BP_Joints"      # the rigid-body world's constraint collection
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
    # Left over from an export: keyframes, colours, camera and sun.
    for block in (bpy.data.actions, bpy.data.materials, bpy.data.cameras, bpy.data.lights):
        for item in list(block):
            if item.users == 0 and item.name.startswith("BP_"):
                block.remove(item)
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


def _add_bodies(scene, objs, kind):
    """Rigid bodies for many objects in one operator call.

    One call per object is O(n) each (Blender rebuilds the world's object list every
    time): 850 pieces took about 2 minutes that way, in bulk well under a second.
    """
    with bpy.context.temp_override(scene=scene, view_layer=bpy.context.view_layer, object=objs[0],
                                   active_object=objs[0], selected_objects=objs,
                                   selected_editable_objects=objs):
        bpy.ops.rigidbody.objects_add(type=kind)


def _rigid_body(obj, kind, mass=1.0):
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


def _joint(col, joints, index, at, a, b, break_time, step, iterations, strength=0.0):
    empty = bpy.data.objects.new("BP_Joint_%d" % index, None)
    empty.location = at
    col.objects.link(empty)
    # Linking it into the world's constraint collection gives it constraint settings at
    # once. (constraint_add, one operator call per joint, made big buildings take minutes.)
    joints.objects.link(empty)
    c = empty.rigid_body_constraint
    c.type = "FIXED"
    c.object1, c.object2 = a, b
    # A piece and the ground must always collide: a joint that switches collisions off
    # keeps them off after it breaks, and the column would fall through the floor.
    c.disable_collisions = b.rigid_body is None or b.rigid_body.type != "PASSIVE"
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

    _add_bodies(scene, pieces, "ACTIVE")
    _add_bodies(scene, [ground], "PASSIVE")
    for obj, p in zip(pieces, msg["pieces"]):
        d = obj.dimensions
        _rigid_body(obj, "ACTIVE", float(p.get("mass", DENSITY * d.x * d.y * d.z)))
    _rigid_body(ground, "PASSIVE")

    joints = bpy.data.collections.get(JOINTS) or bpy.data.collections.new(JOINTS)
    world.constraints = joints

    step = 1.0 / (FPS * substeps)
    iterations = int(msg.get("joint_iterations", JOINT_ITERATIONS))
    for i, j in enumerate(msg.get("joints", [])):
        b = pieces[j["b"]] if j["b"] >= 0 else ground
        _joint(col, joints, i, j["at"], pieces[j["a"]], b, float(j.get("break", ON_IMPACT)), step, iterations,
               float(j.get("strength", 0.0)))

    samples = max(2, min(int(msg.get("samples", 72)), end))
    sample_frames = sorted({1 + round(k * (end - 1) / (samples - 1)) for k in range(samples)})

    export = msg.get("export")
    record = [] if export else None     # every frame, for the .blend file

    scene.frame_set(1)
    start_inv = [p.matrix_world.inverted() for p in pieces]
    frames, times = [], []
    for f in range(1, end + 1):
        scene.frame_set(f)
        if record is not None:
            depsgraph = bpy.context.evaluated_depsgraph_get()
            record.append([obj.evaluated_get(depsgraph).matrix_world.copy() for obj in pieces])
        if f not in sample_frames:
            continue
        depsgraph = bpy.context.evaluated_depsgraph_get()
        row = []
        for obj, inv in zip(pieces, start_inv):
            m = obj.evaluated_get(depsgraph).matrix_world @ inv
            row.extend(round(m[r][c], 6) for r in range(3) for c in range(4))
        frames.append(row)
        times.append(round((f - 1) / FPS, 4))

    reply = {"ok": True, "count": len(pieces), "frames": frames, "times": times}
    if export:
        _save_blend(scene, col, pieces, ground, msg, record, end, export)
        reply["file"] = export
    reply["ms"] = (time.perf_counter() - t0) * 1000.0
    return reply


# ---------------------------------------------------------------- export to a .blend

def _srgb_to_linear(c):
    c = c / 255.0
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def _material(rgb, cache):
    key = tuple(int(v) for v in rgb)
    if key not in cache:
        mat = bpy.data.materials.new("BP_%02x%02x%02x" % key)
        colour = tuple(_srgb_to_linear(v) for v in key) + (1.0,)
        mat.diffuse_color = colour                      # solid viewport
        if hasattr(mat, "use_nodes") and not mat.use_nodes:
            mat.use_nodes = True
        bsdf = mat.node_tree.nodes.get("Principled BSDF") if mat.node_tree else None
        if bsdf is not None:
            bsdf.inputs["Base Color"].default_value = colour
            bsdf.inputs["Roughness"].default_value = 0.85
        cache[key] = mat
    return cache[key]


def _fcurves(obj):
    """F-curve collection of a new action on obj (Blender 4.4+ slotted actions, or the old API)."""
    action = bpy.data.actions.new("BP_" + obj.name)
    anim = obj.animation_data_create()
    anim.action = action
    try:
        from bpy_extras import anim_utils
        slot = anim.action_slot or action.slots.new(id_type="OBJECT", name=obj.name)
        anim.action_slot = slot
        return anim_utils.action_ensure_channelbag_for_slot(action, slot).fcurves
    except (ImportError, AttributeError):
        return action.fcurves


def _animate(obj, channels):
    """Keyframe every frame in bulk: one call per curve instead of one per key (5-10x faster)."""
    try:
        curves = _fcurves(obj)
        for path, values, size in channels:
            for k in range(size):
                fc = curves.new(path, index=k)
                fc.keyframe_points.add(len(values))
                co = [0.0] * (2 * len(values))
                for f, v in enumerate(values):
                    co[2 * f], co[2 * f + 1] = f + 1, v[k]
                fc.keyframe_points.foreach_set("co", co)
                for kp in fc.keyframe_points:
                    kp.interpolation = "LINEAR"
                fc.update()
    except Exception:
        # Fallback, any Blender version: one key at a time.
        if obj.animation_data is not None:
            obj.animation_data.action = None
        for path, values, size in channels:
            for f, v in enumerate(values):
                setattr(obj, path, v)
                obj.keyframe_insert(data_path=path, frame=f + 1)


def _save_blend(scene, col, pieces, ground, msg, record, end, path):
    """Freeze the simulation into keyframes and save it, ready to play and render.

    Physics is removed first (joints, then rigid bodies, then the world: the same
    order as _reset, or Blender crashes), so the file plays the recorded motion
    exactly instead of re-simulating it.
    """
    view_layer = bpy.context.view_layer
    for obj in [o for o in col.objects if o.type == "EMPTY"]:
        bpy.data.objects.remove(obj, do_unlink=True)
    bodies = [o for o in pieces + [ground] if o.rigid_body is not None]
    if bodies:
        with bpy.context.temp_override(scene=scene, view_layer=view_layer, object=bodies[0],
                                       active_object=bodies[0], selected_objects=bodies,
                                       selected_editable_objects=bodies):
            bpy.ops.rigidbody.objects_remove()
    if scene.rigidbody_world is not None:
        with bpy.context.temp_override(scene=scene, view_layer=view_layer):
            bpy.ops.rigidbody.world_remove()

    for i, obj in enumerate(pieces):
        obj.rotation_mode = "QUATERNION"
        locs, quats = [], []
        for matrices in record:
            loc, rot, _ = matrices[i].decompose()
            if quats and rot.dot(quats[-1]) < 0:
                rot.negate()            # keep quaternions continuous, or the piece spins between frames
            locs.append(loc)
            quats.append(rot)
        obj.location, obj.rotation_quaternion = locs[0], quats[0]
        _animate(obj, (("location", locs, 3), ("rotation_quaternion", quats, 4)))

    # Heatmap colours, a grey ground.
    cache = {}
    for obj, p in zip(pieces, msg["pieces"]):
        obj.data.materials.append(_material(p.get("color", (180, 180, 180)), cache))
    ground.data.materials.append(_material((120, 120, 120), cache))

    # Camera at a three-quarter view of the whole building, and a sun.
    lo = Vector((min(o.location.x for o in pieces), min(o.location.y for o in pieces), min(o.location.z for o in pieces)))
    hi = Vector((max(o.location.x for o in pieces), max(o.location.y for o in pieces), max(o.location.z for o in pieces)))
    centre, size = (lo + hi) / 2, max((hi - lo).length, 5.0)
    cam = bpy.data.objects.new("BP_Camera", bpy.data.cameras.new("BP_Camera"))
    target = centre - Vector((0.0, 0.0, 0.15 * size))     # a little low: the debris ends on the ground
    cam.location = centre + Vector((1.15, -1.65, 0.95)) * size
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    col.objects.link(cam)
    scene.camera = cam
    sun = bpy.data.objects.new("BP_Sun", bpy.data.lights.new("BP_Sun", "SUN"))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(50), math.radians(10), math.radians(35))
    col.objects.link(sun)

    scene.frame_start, scene.frame_end = 1, end
    scene.frame_set(1)
    folder = os.path.dirname(path)
    if folder:
        os.makedirs(folder, exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=path, copy=True)
