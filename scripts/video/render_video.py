"""Renders the Gribble explainer video from make_video_data.ps1's data.

    blender -b --factory-startup --python scripts/video/render_video.py -- \
        --data media/video/video_data.json --out media/video/gribble_explainer.mp4 [--frames DIR] [--preview]

Story (every number comes from the plugin's analysis and Blender's physics):
  title -> heatmap (orbit) -> demolition (a column flashes red, disappears, the slab
  above turns purple) -> collapse (half speed, captions per round) -> orbit of the
  wreck (Live Blender / Open in Blender) -> how it works -> end card.
"""

import argparse
import json
import math
import os
import sys

import bpy
from mathutils import Euler, Matrix, Vector

FPS = 24
W, H = 1280, 720
TITLE, CARD, END = 5 * FPS, 13 * FPS, 5 * FPS
HEAT, DEMO, HOLD, WRECK = 12 * FPS, 9 * FPS, 1 * FPS, 8 * FPS
SLOW = 2                                  # collapse at half speed
DARK = (0.035, 0.04, 0.055, 1.0)


def args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    ap = argparse.ArgumentParser()
    ap.add_argument("--data", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--frames", help="also write PNG frames of the 3D part here (for a GIF)")
    ap.add_argument("--preview", action="store_true", help="small and fast, to check the layout")
    ap.add_argument("--stills", help="comma separated video frames to render as PNG instead of the video")
    ap.add_argument("--clip", help="render only a short 3D clip, no captions, as PNG frames into this folder")
    ap.add_argument("--short", type=float, help="render only the 3D shot, no titles or captions, as an MP4 of about "
                                                "this many seconds (heatmap, removal, collapse in real time, wreck)")
    return ap.parse_known_args(argv)[0]


def lin(c):
    c = c / 255.0
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


_mats = {}


def material(rgb):
    key = tuple(int(v) for v in rgb)
    if key not in _mats:
        m = bpy.data.materials.new("C_%02x%02x%02x" % key)
        m.diffuse_color = tuple(lin(v) for v in key) + (1.0,)
        m.roughness = 0.6
        _mats[key] = m
    return _mats[key]


def box(name, b, rot=0.0, rgb=(180, 180, 180), grow=0.0):
    x0, x1, y0, y1, z0, z1 = b
    hx, hy, hz = (x1 - x0) / 2 + grow, (y1 - y0) / 2 + grow, (z1 - z0) / 2 + grow
    verts = [(sx * hx, sy * hy, sz * hz) for sz in (-1, 1) for sx, sy in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    faces = [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7)]
    me = bpy.data.meshes.new(name)
    me.from_pydata(verts, [], faces)
    me.materials.append(material(rgb))
    obj = bpy.data.objects.new(name, me)
    cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
    c, s = math.cos(rot), math.sin(rot)
    obj.location = (cx * c - cy * s, cx * s + cy * c, (z0 + z1) / 2)
    obj.rotation_euler = (0, 0, rot)
    bpy.context.scene.collection.objects.link(obj)
    return obj


def visible(obj, ranges, total):
    """Keyframe hide_render (and viewport) so obj shows only during the given frame ranges."""
    marks = {1: True}
    for a, b in ranges:
        marks[a] = False
        marks[b] = True
    for f in sorted(marks):
        obj.hide_render = obj.hide_viewport = marks[f]
        obj.keyframe_insert("hide_render", frame=f)
        obj.keyframe_insert("hide_viewport", frame=f)


def animate(obj, keys):
    """keys: list of (frame, location, quaternion), linear."""
    obj.rotation_mode = "QUATERNION"
    for f, loc, q in keys:
        obj.location, obj.rotation_quaternion = loc, q
        obj.keyframe_insert("location", frame=f)
        obj.keyframe_insert("rotation_quaternion", frame=f)
    if obj.animation_data and obj.animation_data.action:
        try:
            curves = obj.animation_data.action.fcurves
        except AttributeError:
            from bpy_extras import anim_utils
            ad = obj.animation_data
            curves = anim_utils.action_get_channelbag_for_slot(ad.action, ad.action_slot).fcurves
        for fc in curves:
            for kp in fc.keyframe_points:
                kp.interpolation = "LINEAR"


def build_3d(data):
    scene = bpy.context.scene
    for o in list(bpy.data.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    scene.name = "Building"
    f = data["facts"]
    frames = data["frames"]
    n = len(frames)

    # Timeline of the 3D part.
    s_heat = 1
    s_demo = s_heat + HEAT
    s_gone = s_demo + DEMO // 2                     # the column disappears halfway through the demolition
    s_fall = s_demo + DEMO
    e_fall = s_fall + SLOW * (n - 1)
    s_wreck = e_fall + HOLD
    end = s_wreck + WRECK
    scene.frame_start, scene.frame_end = 1, end
    scene.render.fps = FPS

    intact = [box("I_%d" % i, p["box"], p.get("rot", 0.0), p["color"]) for i, p in enumerate(data["intact"])]
    broken = [box("R_%d" % i, p["box"], p.get("rot", 0.0), p["color"]) for i, p in enumerate(data["removed_pieces"])]
    rb = data.get("removed_box")
    if not rb:                                      # nothing removed: the design fails on its own
        s_gone = s_demo
    for o in intact:
        visible(o, [(s_heat, s_gone)], end)
    for o in broken:
        visible(o, [(s_gone, end + 1)], end)
    if rb:
        ghost = box("Removed", rb, 0.0, (255, 30, 30), grow=0.06)
        visible(ghost, [(a, a + 9) for a in range(s_demo, s_gone, 18)], end)

    # The collapse: Blender's motion of every piece, at half speed.
    rest = [(o.location.copy(), Euler(o.rotation_euler).to_quaternion()) for o in broken]
    restm = [Matrix.Translation(l) @ q.to_matrix().to_4x4() for l, q in rest]
    for i, o in enumerate(broken):
        keys = [(1, rest[i][0], rest[i][1]), (s_fall, rest[i][0], rest[i][1])]
        prev = rest[i][1]
        for k, row in enumerate(frames):
            r = row[12 * i:12 * i + 12]
            m = Matrix(((r[0], r[1], r[2], r[3]), (r[4], r[5], r[6], r[7]), (r[8], r[9], r[10], r[11]), (0, 0, 0, 1))) @ restm[i]
            loc, q, _ = m.decompose()
            if q.dot(prev) < 0:
                q.negate()
            prev = q
            keys.append((s_fall + SLOW * k, loc, q))
        animate(o, keys)

    # Ground.
    lo = Vector((min(o.location.x for o in intact), min(o.location.y for o in intact), 0))
    hi = Vector((max(o.location.x for o in intact), max(o.location.y for o in intact), max(o.location.z for o in intact)))
    centre = (lo + hi) / 2
    size = (hi - lo).length
    floor = float(data.get("floor", 0.0))
    box("Ground", [lo.x - 40, hi.x + 40, lo.y - 40, hi.y + 40, floor - 0.5, floor], 0.0, (95, 98, 104))

    # Camera orbiting a target at the building's centre.
    target = bpy.data.objects.new("Target", None)
    target.location = (centre.x, centre.y, hi.z * 0.4)
    scene.collection.objects.link(target)
    cam = bpy.data.objects.new("Camera", bpy.data.cameras.new("Camera"))
    cam.data.lens = 32
    scene.collection.objects.link(cam)
    scene.camera = cam
    track = cam.constraints.new("TRACK_TO")
    track.target = target
    track.track_axis, track.up_axis = "TRACK_NEGATIVE_Z", "UP_Y"

    def at(frame, deg, dist, height):
        a = math.radians(deg)
        cam.location = (centre.x + dist * math.cos(a), centre.y + dist * math.sin(a), height)
        cam.keyframe_insert("location", frame=frame)

    # Face the removed element, so nothing (like the core) stands between it and the camera.
    fx, fy = ((rb[0] + rb[1]) / 2, (rb[2] + rb[3]) / 2) if rb else (lo.x + (hi.x - lo.x) * 0.3, lo.y)
    face = math.degrees(math.atan2(fy - centre.y, fx - centre.x))
    d, h = size * 1.05, hi.z * 1.15
    for k in range(0, HEAT + 1, 12):                # heatmap: slow orbit, ending in front of the column
        at(s_heat + k, face + 95 - 80 * k / HEAT, d, h)
    at(s_demo, face + 15, d * 0.95, h * 0.55)       # demolition: lower, facing the removed column
    at(s_fall - 1, face + 5, d * 0.95, h * 0.55)

    def aim(frame, z):
        target.location.z = z
        target.keyframe_insert("location", index=2, frame=frame)

    aim(s_demo - 24, hi.z * 0.4)                    # aim lower, so the ground floor sits above the captions
    aim(s_demo, hi.z * 0.18)
    aim(s_fall + (e_fall - s_fall) // 2, hi.z * 0.18)
    aim(s_wreck, hi.z * 0.1)
    at(s_fall + (e_fall - s_fall) // 2, face - 10, d * 1.05, h * 0.9)
    at(s_wreck, face - 20, d * 1.05, h * 1.1)
    for k in range(0, WRECK + 1, 12):               # wreck: orbit, from above
        at(s_wreck + k, face - 20 - 90 * k / WRECK, d, h * 1.2)

    # Workbench: fast, clean, colours exactly as in Rhino.
    scene.render.engine = "BLENDER_WORKBENCH"
    sh = scene.display.shading
    sh.light = "STUDIO"
    sh.color_type = "MATERIAL"
    sh.show_shadows = True
    sh.show_cavity = True
    sh.cavity_type = "BOTH"
    scene.display.render_aa = "8"
    if scene.world is None:
        scene.world = bpy.data.worlds.new("World")
    scene.world.color = (0.03, 0.035, 0.045)
    scene.render.resolution_x, scene.render.resolution_y = W, H
    return {"heat": s_heat, "demo": s_demo, "gone": s_gone, "fall": s_fall, "fall_end": e_fall,
            "wreck": s_wreck, "end": end, "n": n}


# ------------------------------------------------------------------ editing

FONTS = {}


def font(bold):
    key = "segoeuib.ttf" if bold else "segoeui.ttf"
    if key not in FONTS:
        path = os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "Fonts", key)
        FONTS[key] = bpy.data.fonts.load(path) if os.path.exists(path) else None
    return FONTS[key]


def text(strips, name, s, start, length, size=30, y=0.07, x=0.5, channel=3, box=True, align="CENTER", bold=False,
         color=(1, 1, 1, 1), anchor_y="BOTTOM"):
    t = strips.new_effect(name=name, type="TEXT", channel=channel, frame_start=start, length=length)
    t.text = s
    t.font_size = size
    t.location = (x, y)
    t.anchor_x = align
    t.anchor_y = anchor_y
    t.alignment_x = align
    t.color = color
    f = font(bold)
    if f is not None:
        t.font = f
    else:
        t.use_bold = bold
    t.wrap_width = 0.9
    if box:
        t.use_box = True
        t.box_color = (0.0, 0.0, 0.0, 0.65)
        t.box_margin = 0.012
    return t


def card(strips, name, start, length):
    c = strips.new_effect(name=name, type="COLOR", channel=1, frame_start=start, length=length)
    c.color = DARK[:3]
    return c


def edit(data, t, out, preview):
    f = data["facts"]
    building = bpy.data.scenes["Building"]
    video = bpy.data.scenes.new("Video")
    video.render.fps = FPS
    video.render.resolution_x, video.render.resolution_y = W, H
    if preview:
        video.render.resolution_percentage = building.render.resolution_percentage = 50
    strips = video.sequence_editor_create().strips

    # Title.
    card(strips, "TitleCard", 1, TITLE)
    text(strips, "Title", "GRIBBLE", 1, TITLE, size=130, y=0.6, box=False, bold=True, anchor_y="CENTER")
    text(strips, "Sub", "See where your building is stressed, and watch it fail", 1, TITLE, size=40, y=0.42,
         box=False, anchor_y="CENTER", color=(0.85, 0.9, 1, 1))
    text(strips, "Names", "Jerome Eid  ·  Soumyajyoti Datta  ·  IAAC Computational Design 2026", 1, TITLE, size=26,
         y=0.25, box=False, anchor_y="CENTER", color=(0.7, 0.72, 0.78, 1))

    # The 3D part.
    s3 = TITLE + 1
    sc = strips.new_scene(name="Building", scene=building, channel=1, frame_start=s3)
    sc.frame_final_duration = t["end"]

    def cap(name, txt, a, b, **kw):
        text(strips, name, txt, s3 + a - 1, b - a, **kw)

    def chapter(name, txt, a, b):
        cap(name, txt, a, b, size=28, y=0.93, x=0.03, align="LEFT", anchor_y="TOP", bold=True, channel=4)

    heat, demo, gone, fall, fe, wreck, end = (t[k] for k in ("heat", "demo", "gone", "fall", "fall_end", "wreck", "end"))
    third = (demo - heat) // 3
    chapter("Ch1", "1  HEATMAP", heat, demo)
    cap("H1", "Gribble Building recognises every solid by its proportions: %d columns, %d walls, %d slabs."
        % (f["columns"], f["walls"], f["slabs"]), heat, heat + third)
    cap("H2", "It follows the load from the roof down to the ground, and checks every element "
        "(Eurocode 2: bending, punching, crushing, buckling).", heat + third, heat + 2 * third)
    cap("H3", "Blue = relaxed, green, yellow, red = at capacity, purple = fails.  Highest here: %d%% (%s, %s). It stands."
        % (f["max_util"], f["max_name"], f["max_check"]), heat + 2 * third, demo)

    chapter("Ch2", "2  DEMOLITION", demo, fall)
    cap("D1", "Remove one element with a slider: ground floor column #%d (in red)." % f["removed"], demo, gone)
    cap("D2", "The analysis runs again without it: %s %s (%d%%). The slab above can no longer span the gap."
        % (f["first_name"], f["first_how"], f["first_util"]), gone, fall)

    chapter("Ch3", "3  COLLAPSE  (physics in Blender, half speed)", fall, wreck)
    q = (fe - fall) // 3
    cap("C1", "Failures spread in rounds: broken slabs drop what stands on them, columns above lose their support.",
        fall, fall + q)
    cap("C2", "%d of %d elements fail in %d rounds. Grasshopper decides what breaks, and when."
        % (f["fail_count"], f["elements"] - 1, f["rounds"]), fall + q, fall + 2 * q)
    cap("C3", "Blender's rigid-body physics (Bullet) shows how it falls: %d pieces, %d breakable joints."
        % (f["pieces"], f["joints"]), fall + 2 * q, wreck)

    chapter("Ch4", "4  RHINO + BLENDER", wreck, end + 1)
    half = (end - wreck) // 2
    cap("B1", "Control it in Rhino: Scrub or Play shows the collapse in the Rhino viewport. Live Blender mirrors it, in sync.",
        wreck, wreck + half)
    cap("B2", "Open in Blender saves the collapse as an animation, ready to orbit and render, like this video.",
        wreck + half, end + 1)

    # How it works.
    s_card = s3 + end
    card(strips, "HowCard", s_card, CARD)
    text(strips, "HowTitle", "HOW IT WORKS", s_card, CARD, size=48, y=0.88, box=False, bold=True, anchor_y="TOP")
    lines = [
        ("1   RHINO + GRASSHOPPER   (C# plugin: the tool you use)", True),
        ("Frame makes a parametric building. Building recognises the elements, follows the load path,", False),
        ("solves every slab as a grillage and checks it to Eurocode 2. The heatmap updates in ~0.2 s.", False),
        ("2   JSON over a local TCP socket", True),
        ("Out: pieces, joints, when each element fails.   Back: the motion of every piece, frame by frame.", False),
        ("3   BLENDER, hidden   (Python, Bullet rigid-body physics)", True),
        ("Runs in the background, so Rhino never freezes. Live Blender shows it in a window, in sync;", False),
        ("Open in Blender saves the collapse as an animation.", False),
        ("A pre-design tool: gravity only, simplified checks. A structural engineer must check the design.", "note"),
    ]
    y = 0.76
    for i, (line, kind) in enumerate(lines):
        strong = kind is True
        if strong and i:
            y -= 0.03
        color = (1, 0.82, 0.35, 1) if strong else (0.6, 0.63, 0.7, 1) if kind == "note" else (0.9, 0.92, 0.96, 1)
        if kind == "note":
            y -= 0.04
        text(strips, "How%d" % i, line, s_card, CARD, size=30 if strong else 26, y=y, x=0.08, align="LEFT",
             box=False, bold=strong, anchor_y="TOP", channel=3 + i, color=color)
        y -= 0.065

    # End card.
    s_end = s_card + CARD
    card(strips, "EndCard", s_end, END)
    text(strips, "End1", "GRIBBLE", s_end, END, size=90, y=0.58, box=False, bold=True, anchor_y="CENTER")
    text(strips, "End2", "github.com/iaac-maai/Gribble", s_end, END, size=36, y=0.42, box=False, anchor_y="CENTER",
         color=(0.6, 0.8, 1, 1))
    text(strips, "End3", "Jerome Eid  ·  Soumyajyoti Datta", s_end, END, size=28, y=0.3, box=False, anchor_y="CENTER",
         color=(0.75, 0.77, 0.82, 1))

    video.frame_start, video.frame_end = 1, s_end + END - 1
    r = video.render
    if hasattr(r.image_settings, "media_type"):          # Blender 5: images and video are separate
        r.image_settings.media_type = "VIDEO"
    r.image_settings.file_format = "FFMPEG"
    r.ffmpeg.format = "MPEG4"
    r.ffmpeg.codec = "H264"
    r.ffmpeg.constant_rate_factor = "HIGH"
    r.ffmpeg.ffmpeg_preset = "GOOD"
    r.filepath = out
    return video


def clip(data, folder):
    """A short caption-free shot for the README gallery: heatmap, removal, collapse, wreck."""
    global HEAT, DEMO, HOLD, WRECK, SLOW
    HEAT, DEMO, HOLD, WRECK, SLOW = 3 * FPS, (2 * FPS if data.get("removed_box") else 0), FPS // 2, 2 * FPS, 1
    t = build_3d(data)
    scene = bpy.data.scenes["Building"]
    scene.render.resolution_x, scene.render.resolution_y, scene.render.resolution_percentage = 640, 360, 100
    if hasattr(scene.render.image_settings, "media_type"):
        scene.render.image_settings.media_type = "IMAGE"
    scene.render.image_settings.file_format = "PNG"
    scene.frame_step = 2
    scene.render.filepath = os.path.join(os.path.abspath(folder), "f_")
    bpy.ops.render.render(animation=True, scene=scene.name)
    print("CLIP", folder, t["end"], flush=True)


def short(data, out, seconds):
    """Just the building: heatmap, the element removed, the collapse in real time and the wreck.
    No title, captions or names: for a slide that the presenter talks over."""
    global HEAT, DEMO, HOLD, WRECK, SLOW
    SLOW = 1
    HEAT, HOLD = 5 * FPS, FPS
    DEMO = 4 * FPS if data.get("removed_box") else 0
    fall = len(data["frames"]) - 1
    WRECK = max(2 * FPS, int(seconds * FPS) - (HEAT + DEMO + fall + HOLD))
    t = build_3d(data)
    scene = bpy.data.scenes["Building"]
    scene.render.resolution_x, scene.render.resolution_y, scene.render.resolution_percentage = W, H, 100
    r = scene.render
    if hasattr(r.image_settings, "media_type"):          # Blender 5: images and video are separate
        r.image_settings.media_type = "VIDEO"
    r.image_settings.file_format = "FFMPEG"
    r.ffmpeg.format = "MPEG4"
    r.ffmpeg.codec = "H264"
    r.ffmpeg.constant_rate_factor = "HIGH"
    r.ffmpeg.ffmpeg_preset = "GOOD"
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    r.filepath = os.path.abspath(out)
    bpy.ops.render.render(animation=True, scene=scene.name)
    print("SHORT %s %d frames (%.1f s)" % (out, t["end"], t["end"] / FPS), flush=True)


def main():
    a = args()
    with open(a.data, encoding="utf-8") as fh:
        data = json.load(fh)
    if a.short:
        short(data, a.out, a.short)
        return
    if a.clip:
        clip(data, a.clip)
        return
    t = build_3d(data)
    video = edit(data, t, os.path.abspath(a.out), a.preview)
    os.makedirs(os.path.dirname(os.path.abspath(a.out)), exist_ok=True)
    print("VIDEO %d frames (%.0f s)" % (video.frame_end, video.frame_end / FPS), flush=True)
    if a.stills:
        if hasattr(video.render.image_settings, "media_type"):
            video.render.image_settings.media_type = "IMAGE"
        video.render.image_settings.file_format = "PNG"
        video.render.filepath = os.path.join(os.path.dirname(os.path.abspath(a.out)), "still_####")
        for fr in (int(v) for v in a.stills.split(",")):
            video.frame_start = video.frame_end = fr
            bpy.ops.render.render(animation=True, scene=video.name)
            print("STILL", fr, flush=True)
        return
    bpy.ops.render.render(animation=True, scene=video.name)
    print("WROTE", a.out, flush=True)
    if a.frames:
        b = bpy.data.scenes["Building"]
        b.render.resolution_x, b.render.resolution_y, b.render.resolution_percentage = 480, 270, 100
        if hasattr(b.render.image_settings, "media_type"):
            b.render.image_settings.media_type = "IMAGE"
        b.render.image_settings.file_format = "PNG"
        b.frame_step = 3
        b.render.filepath = os.path.join(os.path.abspath(a.frames), "f_")
        bpy.ops.render.render(animation=True, scene=b.name)
        print("FRAMES", a.frames, flush=True)


main()
