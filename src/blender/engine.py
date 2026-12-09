"""Headless Gribble engine, started by the Grasshopper component.

    blender -b --factory-startup --python engine.py -- --port 28770 --parent-pid 1234 --log engine.log

Starts from an empty scene and runs until it receives "quit" or the parent
process (Rhino) exits, so no orphan Blender is ever left running.
"""

import argparse
import os
import sys
import threading
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import bpy  # noqa: E402
import gribble_engine as engine  # noqa: E402
import gribble_engine.collapse  # noqa: E402,F401  (registers the "collapse" request)


def parse_args():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    ap = argparse.ArgumentParser(prog="engine")
    ap.add_argument("--port", type=int, default=engine.DEFAULT_PORT)
    ap.add_argument("--parent-pid", type=int, default=0)
    ap.add_argument("--log", help="write Python output and errors to this file")
    return ap.parse_args(argv)


def parent_alive(pid):
    if not pid:
        return True
    if os.name == "nt":
        import ctypes
        kernel32 = ctypes.windll.kernel32
        handle = kernel32.OpenProcess(0x00100000, False, pid)  # SYNCHRONIZE
        if not handle:
            return False
        try:
            return kernel32.WaitForSingleObject(handle, 0) == 0x102  # still running
        finally:
            kernel32.CloseHandle(handle)
    try:
        os.kill(pid, 0)
        return True
    except OSError:
        return False


def empty_scene():
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj, do_unlink=True)
    for mesh in list(bpy.data.meshes):
        bpy.data.meshes.remove(mesh)


def main():
    args = parse_args()
    if args.log:
        os.makedirs(os.path.dirname(os.path.abspath(args.log)), exist_ok=True)
        sys.stdout = sys.stderr = open(args.log, "w", buffering=1, encoding="utf-8")
    empty_scene()

    error = engine.start(args.port)
    if error:
        print("Gribble engine:", error, flush=True)
        sys.exit(1)
    print("Gribble engine ready on port %d (Blender %s)" % (args.port, bpy.app.version_string), flush=True)

    # Watch Rhino on a separate thread: a long simulation keeps the main loop busy, and an
    # engine that outlives its Rhino would hold the port and block the next Rhino's engine.
    def watch_parent():
        while True:
            time.sleep(2.0)
            if not parent_alive(args.parent_pid):
                print("Gribble engine: Rhino closed, exiting", flush=True)
                os._exit(0)
    threading.Thread(target=watch_parent, daemon=True, name="ParentWatch").start()

    while not engine.state["quit"]:
        if not engine.process_pending():
            time.sleep(0.02)
    engine.stop()
    print("Gribble engine stopped", flush=True)


main()
