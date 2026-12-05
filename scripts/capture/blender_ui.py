"""Pictures of Blender's interface playing a collapse saved by "Open in Blender".

    blender --factory-startup -p 0 0 1600 940 <collapse.blend> --python scripts/capture/blender_ui.py -- --out DIR [--step 3]

Opens the saved file in a normal Blender window, then steps through the animation and
saves a screenshot of Blender's own window at each step (ui_####.png), then quits.
Blender draws the screenshots itself, so nothing else on the screen can get in.
"""

import argparse
import os
import sys

import bpy

argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
ap = argparse.ArgumentParser()
ap.add_argument("--out", required=True)
ap.add_argument("--step", type=int, default=3)
args = ap.parse_args(argv)
os.makedirs(args.out, exist_ok=True)

state = {"frame": None, "n": 0, "ready": 0}


def context():
    win = bpy.context.window_manager.windows[0]
    area = next((a for a in win.screen.areas if a.type == "VIEW_3D"), None)
    region = next((r for r in area.regions if r.type == "WINDOW"), None) if area else None
    return win, area, region


def setup():
    """Look through the file's camera, in solid mode with the heatmap colours."""
    for window in bpy.context.window_manager.windows:
        for area in window.screen.areas:
            if area.type == "VIEW_3D":
                for space in area.spaces:
                    if space.type == "VIEW_3D":
                        space.shading.type = "SOLID"
                        space.shading.color_type = "MATERIAL"
                        space.region_3d.view_perspective = "CAMERA"
                        space.overlay.show_overlays = True


def tick():
    scene = bpy.context.scene
    win, area, region = context()
    if state["ready"] < 10:                 # let the window open and draw first
        if state["ready"] == 2:
            setup()
        if state["ready"] == 5:
            with bpy.context.temp_override(window=win, area=area, region=region):
                bpy.ops.view3d.view_center_camera()      # the camera frame fills the 3D view
        state["ready"] += 1
        return 0.2
    if state["frame"] is None:
        state["frame"] = scene.frame_start
    if state["frame"] > scene.frame_end:
        print("UI frames:", state["n"], flush=True)
        bpy.ops.wm.quit_blender()
        return None
    scene.frame_set(state["frame"])
    with bpy.context.temp_override(window=win, area=area, region=region):
        bpy.ops.wm.redraw_timer(type="DRAW_WIN_SWAP", iterations=1)
        bpy.ops.screen.screenshot(filepath=os.path.join(args.out, "ui_%04d.png" % state["n"]))
    state["n"] += 1
    state["frame"] += args.step
    return 0.05


bpy.app.timers.register(tick, first_interval=1.0)
