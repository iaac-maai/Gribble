"""Live viewer: a normal Blender window that mirrors what Grasshopper shows.

Grasshopper sends, per Gribble Building component (by its id):
  live_scene  the building as coloured pieces, and, once the collapse is
              simulated, every piece's motion per sampled frame;
  live_frame  which frame to show (Scrub in Rhino);
  live_play   Play in Rhino is on or off: while on, Blender plays the collapse
              itself, in real time, looping, instead of waiting for every frame;
  live_remove the component is gone or Live Blender is off.

The motion is applied in a frame-change handler, so Blender's own timeline,
playback and rendering work too. Between two simulated samples the pieces are
interpolated, so playback is smooth at any frame rate.
"""

import bisect
import math

import bpy
from mathutils import Euler, Matrix

from . import handler
from .collapse import _box, _material

COLLECTION = "BP_Live"
# One building per Grasshopper component, by the component's id: several Gribble Building
# components each keep their own pieces and frame instead of replacing each other.
_scenes = {}
_live = {"camera": False, "auto": False}
FPS = 24


def _collection(scene, sid):
    name = COLLECTION if sid == "default" else "%s_%s" % (COLLECTION, sid[:8])
    col = bpy.data.collections.get(name)
    if col is None:
        col = bpy.data.collections.new(name)
    if col.name not in scene.collection.children:
        scene.collection.children.link(col)
    return col


def _clear(col):
    for obj in list(col.objects):
        data = obj.data
        bpy.data.objects.remove(obj, do_unlink=True)
        if isinstance(data, bpy.types.Mesh) and data.users == 0:
            bpy.data.meshes.remove(data)
    for mat in list(bpy.data.materials):
        if mat.users == 0 and mat.name.startswith("BP_"):
            bpy.data.materials.remove(mat)


def _poses(frames, rest):
    """Every piece's world matrix at every sampled frame, worked out once per scene."""
    poses = []
    n = len(rest)
    for row in frames:
        if len(row) != 12 * n:
            return []
        pose = []
        for i, r in enumerate(rest):
            o = 12 * i
            pose.append(Matrix(((row[o], row[o + 1], row[o + 2], row[o + 3]),
                                (row[o + 4], row[o + 5], row[o + 6], row[o + 7]),
                                (row[o + 8], row[o + 9], row[o + 10], row[o + 11]),
                                (0.0, 0.0, 0.0, 1.0))) @ r)
        poses.append(pose)
    return poses


def _length(entry):
    times = entry["times"]
    return times[-1] if times else 0.0


def _show_time(entry, t):
    """Move one building's pieces to where the simulation had them at time t (seconds),
    blending the two nearest samples."""
    poses, times, objs = entry["poses"], entry["times"], entry["objects"]
    if not poses or not objs:
        return
    t = min(max(t, 0.0), times[-1])
    k = min(max(bisect.bisect_right(times, t) - 1, 0), len(poses) - 1)
    a = poses[k]
    if k + 1 < len(poses) and times[k + 1] > times[k]:
        f = (t - times[k]) / (times[k + 1] - times[k])
        b = poses[k + 1]
    else:
        f, b = 0.0, a
    try:
        if f < 1e-4:
            for obj, m in zip(objs, a):
                obj.matrix_world = m
        else:
            for obj, m, n in zip(objs, a, b):
                obj.matrix_world = m.lerp(n, f)
    except ReferenceError:
        return      # the user deleted a piece; wait for the next scene
    entry["index"] = k + (1 if f > 0.5 else 0)
    entry["t"] = t


def _show(entry, index):
    """Move one building's pieces to a sampled frame (Scrub in Rhino)."""
    if entry["times"]:
        index = min(max(index, 0), len(entry["times"]) - 1)
        _show_time(entry, entry["times"][index])


def _apply(scene, *_):
    """Frame-change handler (Blender's own timeline and playback). While Rhino's Play is on,
    the playing buildings follow it and the others keep their Scrub; otherwise all follow."""
    entries = [e for e in _scenes.values() if e["play"]] or list(_scenes.values())
    t = (scene.frame_current - scene.frame_start) / float(scene.render.fps or FPS)
    for entry in entries:
        _show_time(entry, t)


def _timeline(scene):
    """Real time at 24 frames a second, as long as the longest collapse; Blender loops it."""
    longest = max([_length(e) for e in _scenes.values()] + [0.0])
    scene.render.fps = FPS
    scene.frame_start = 1
    scene.frame_end = max(2, 1 + int(math.ceil(longest * FPS)))
    scene.sync_mode = "FRAME_DROP"      # keep real time, never slow motion


def _window_override():
    wm = bpy.context.window_manager
    if not wm.windows:
        return None
    win = wm.windows[0]
    area = next((a for a in win.screen.areas if a.type == "VIEW_3D"), None) or win.screen.areas[0]
    return {"window": win, "screen": win.screen, "area": area}


def _playback():
    """Blender plays while any Rhino Play is on, and stops when the last one goes off
    (only if Gribble started it: a playback the user started is left alone)."""
    screen = bpy.context.screen
    if screen is None:
        wm = bpy.context.window_manager
        screen = wm.windows[0].screen if wm.windows else None
    playing = bool(screen and screen.is_animation_playing)
    want = any(e["play"] for e in _scenes.values())
    ctx = _window_override()
    if ctx is None:
        return
    with bpy.context.temp_override(**ctx):
        if want and not playing:
            bpy.context.scene.frame_set(bpy.context.scene.frame_start)
            bpy.ops.screen.animation_play()
            _live["auto"] = True
        elif not want and playing and _live["auto"]:
            bpy.ops.screen.animation_cancel(restore_frame=False)
            _live["auto"] = False


def _ensure_handler():
    handlers = bpy.app.handlers.frame_change_post
    if not any(getattr(h, "__name__", "") == "_apply" for h in handlers):
        handlers.append(_apply)


def _frame_camera(scene, objs):
    """First scene only: camera and sun at a three-quarter view, as in an exported file."""
    import math
    from mathutils import Vector
    lo = Vector((min(o.location.x for o in objs), min(o.location.y for o in objs), min(o.location.z for o in objs)))
    hi = Vector((max(o.location.x for o in objs), max(o.location.y for o in objs), max(o.location.z for o in objs)))
    centre, size = (lo + hi) / 2, max((hi - lo).length, 5.0)
    cam = bpy.data.objects.new("BP_LiveCamera", bpy.data.cameras.new("BP_LiveCamera"))
    target = centre - Vector((0.0, 0.0, 0.15 * size))
    cam.location = centre + Vector((1.15, -1.65, 0.95)) * size
    cam.rotation_euler = (target - cam.location).to_track_quat("-Z", "Y").to_euler()
    scene.collection.objects.link(cam)
    scene.camera = cam
    sun = bpy.data.objects.new("BP_LiveSun", bpy.data.lights.new("BP_LiveSun", "SUN"))
    sun.data.energy = 3.0
    sun.rotation_euler = (math.radians(50), math.radians(10), math.radians(35))
    scene.collection.objects.link(sun)
    # Point every 3D view at the building, in solid mode with material colours.
    for window in bpy.context.window_manager.windows:
        for area in window.screen.areas:
            if area.type != "VIEW_3D":
                continue
            for space in area.spaces:
                if space.type == "VIEW_3D":
                    space.shading.type = "SOLID"
                    space.shading.color_type = "MATERIAL"
                    r3d = space.region_3d
                    r3d.view_location = centre
                    r3d.view_distance = size * 1.6
                    r3d.view_rotation = Euler((math.radians(62), 0.0, math.radians(35))).to_quaternion()


@handler("live_scene")
def live_scene(msg):
    scene = bpy.context.scene
    sid = str(msg.get("id") or "default")
    col = _collection(scene, sid)
    _clear(col)
    cache, objs, rest = {}, [], []
    for i, p in enumerate(msg["pieces"]):
        x0, x1, y0, y1, z0, z1 = p["box"]
        rot = float(p.get("rot", 0.0))
        obj = _box(col, "BP_Live_%d" % i, x0, x1, y0, y1, z0, z1, rot)
        obj.data.materials.append(_material(p.get("color", (180, 180, 180)), cache))
        objs.append(obj)
        rest.append(Matrix.Translation(obj.location) @ Euler((0.0, 0.0, rot)).to_matrix().to_4x4())

    if objs:
        floor = float(msg.get("floor", 0.0))
        lo_x = min(o.location.x for o in objs) - 10
        hi_x = max(o.location.x for o in objs) + 10
        lo_y = min(o.location.y for o in objs) - 10
        hi_y = max(o.location.y for o in objs) + 10
        ground = _box(col, "BP_LiveGround", lo_x, hi_x, lo_y, hi_y, floor - 0.5, floor)
        ground.data.materials.append(_material((120, 120, 120), cache))

    frames = msg.get("frames") or []
    times = [float(t) for t in (msg.get("times") or [])]
    poses = _poses(frames, rest)
    if len(times) != len(poses):
        times = [k / float(FPS) for k in range(len(poses))]
    old = _scenes.get(sid)
    entry = {"objects": objs, "rest": rest, "poses": poses, "times": times,
             "index": old["index"] if old else 0, "t": old["t"] if old else 0.0,
             "play": old["play"] if old else False}
    _scenes[sid] = entry
    _ensure_handler()
    _timeline(scene)
    if objs and not _live["camera"]:
        _frame_camera(scene, objs)
        _live["camera"] = True
    _show_time(entry, entry["t"])
    return {"ok": True, "pieces": len(objs), "frames": len(poses), "buildings": len(_scenes)}


@handler("live_frame")
def live_frame(msg):
    """Show one building at a frame (Scrub / Play in Rhino). Only its own pieces move:
    no timeline change, so the other buildings keep their own frames."""
    entry = _scenes.get(str(msg.get("id") or "default"))
    if entry:
        if "time" in msg:
            _show_time(entry, float(msg["time"]))
        else:
            _show(entry, int(msg.get("index", 0)))
    return {"ok": True}


@handler("live_play")
def live_play(msg):
    """Play in Rhino switched on or off for one building."""
    entry = _scenes.get(str(msg.get("id") or "default"))
    if entry:
        entry["play"] = bool(msg.get("play"))
    _playback()
    return {"ok": True, "playing": any(e["play"] for e in _scenes.values())}


@handler("live_remove")
def live_remove(msg):
    """A component was deleted or its Live Blender switched off: take its building away."""
    sid = str(msg.get("id") or "default")
    entry = _scenes.pop(sid, None)
    if entry is not None:
        col = _collection(bpy.context.scene, sid)
        _clear(col)
        bpy.data.collections.remove(col)
        _timeline(bpy.context.scene)
        _playback()
    return {"ok": True, "buildings": len(_scenes)}


@handler("live_status")
def live_status(msg):
    """What the viewer shows now (for tests): piece count, frames, current frame, piece heights."""
    entries = [_scenes[msg["id"]]] if msg.get("id") in _scenes else list(_scenes.values())
    objs = [o for e in entries for o in e["objects"]]
    return {"ok": True, "buildings": len(_scenes), "pieces": len(objs),
            "frames": max([len(e["poses"]) for e in entries] + [0]),
            "frame": 1 + max([e["index"] for e in entries] + [0]),
            "z": [round(o.matrix_world.translation.z, 4) for o in objs]}


@handler("live_screenshot")
def live_screenshot(msg):
    """Saves a picture of the viewer's own window; the reply says where its 3D view is in it.

    Blender draws it itself, so nothing else on the screen can end up in the picture.
    """
    win = bpy.context.window_manager.windows[0]
    area = next((a for a in win.screen.areas if a.type == "VIEW_3D"), None)
    region = next((r for r in area.regions if r.type == "WINDOW"), None) if area else None
    with bpy.context.temp_override(window=win, area=area, region=region):
        bpy.ops.wm.redraw_timer(type="DRAW_WIN_SWAP", iterations=1)
        bpy.ops.screen.screenshot(filepath=msg["path"])
    # The 3D view, in pixels from the window's top left corner.
    view = [region.x, win.height - region.y - region.height, region.width, region.height] if region else None
    return {"ok": True, "path": msg["path"], "view": view, "window": [win.width, win.height],
            "frame": bpy.context.scene.frame_current}
