"""Breakpoint live viewer: a normal Blender window that follows Grasshopper.

    blender --factory-startup --python live.py -- --port 28780

Started by the Breakpoint Building component when "Live Blender" is switched on.
Requests are handled on Blender's main thread by a timer, so the window stays
fully usable (orbit, play, render) while Grasshopper sends updates.
"""

import argparse
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import bpy  # noqa: E402
import breakpoint_engine as engine  # noqa: E402
import breakpoint_engine.live  # noqa: E402,F401  (registers live_scene and live_frame)

LIVE_PORT = 28780


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    ap = argparse.ArgumentParser(prog="live")
    ap.add_argument("--port", type=int, default=LIVE_PORT)
    return ap.parse_args(argv)


def _tick():
    engine.process_pending()
    if engine.state["quit"]:
        engine.stop()
        bpy.ops.wm.quit_blender()
        return None
    return 0.02     # seconds until the next check


def main():
    # No splash screen over the building (only for this session: factory settings are not saved).
    bpy.context.preferences.view.show_splash = False
    # Start from an empty scene: no default cube, camera or light.
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj, do_unlink=True)
    args = parse_args()
    error = engine.start(args.port)
    if error:
        print("Breakpoint live viewer:", error)
        return
    bpy.app.timers.register(_tick, first_interval=0.1, persistent=True)
    print("Breakpoint live viewer listening on port %d" % args.port)


main()
