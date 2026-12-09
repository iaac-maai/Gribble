"""Live Blender: a normal Blender window that follows Grasshopper.

Opens the live viewer (a real Blender window, for a few seconds) on its own port,
sends a scene with a collapse, moves the frame like Scrub does, and checks that
the pieces in Blender are where the simulation had them.
"""

import os
import subprocess
import sys
import time

from engine_client import ROOT, find_blender, request

PORT = 28781
LIVE = os.path.join(ROOT, "src", "blender", "live.py")


def check(cond, label):
    print(("PASS  " if cond else "FAIL  ") + label)
    if not cond:
        sys.exit(1)


def motion(dz):
    """3x4 row-major motion: move down by dz."""
    return [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, -dz]


def main():
    proc = subprocess.Popen([find_blender(), "--factory-startup", "--python", LIVE, "--", "--port", str(PORT)],
                            stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        t0 = time.time()
        while True:
            try:
                request({"type": "ping"}, PORT, timeout=2)
                break
            except OSError:
                if proc.poll() is not None or time.time() - t0 > 90:
                    check(False, "live viewer window opens")
                time.sleep(0.5)
        check(True, "live viewer window opens and answers (%.1f s)" % (time.time() - t0))

        # At rest: a column and a slab, coloured.
        pieces = [{"box": [-0.2, 0.2, -0.2, 0.2, 0.0, 3.0], "color": [40, 80, 200]},
                  {"box": [-2, 2, -2, 2, 3.0, 3.3], "color": [225, 45, 35], "rot": 0.4}]
        r = request({"type": "live_scene", "pieces": pieces, "floor": 0.0}, PORT)
        s = request({"type": "live_status"}, PORT)
        check(r["ok"] and s["pieces"] == 2 and s["frames"] == 0, "building at rest shows (2 pieces)")
        check(abs(s["z"][1] - 3.15) < 1e-3, "slab at its height (z %.3f)" % s["z"][1])

        # The collapse: 5 frames, the slab drops 0, 1, 2, 3, 3 m.
        frames = [motion(0) + motion(d) for d in (0, 1, 2, 3, 3)]
        r = request({"type": "live_scene", "pieces": pieces, "floor": 0.0,
                     "frames": frames, "times": [0, 0.5, 1, 1.5, 2]}, PORT)
        check(r["ok"] and r["frames"] == 5, "collapse motion received (5 frames)")
        request({"type": "live_frame", "index": 2}, PORT)
        s = request({"type": "live_status"}, PORT)
        check(s["frame"] == 3 and abs(s["z"][1] - 1.15) < 1e-3, "Scrub to frame 3: slab 2 m lower (z %.3f)" % s["z"][1])
        request({"type": "live_frame", "index": 99}, PORT)
        s = request({"type": "live_status"}, PORT)
        check(s["frame"] == 5 and abs(s["z"][0] - 1.5) < 1e-3, "frame clamped to the end, column did not move")

        # Back to rest (Collapse switched off in Grasshopper).
        request({"type": "live_scene", "pieces": pieces, "floor": 0.0}, PORT)
        s = request({"type": "live_status"}, PORT)
        check(s["frames"] == 0 and abs(s["z"][1] - 3.15) < 1e-3, "back to rest when the collapse is switched off")

        # Two components: each keeps its own building and its own frame.
        request({"type": "live_scene", "id": "a", "pieces": pieces, "floor": 0.0,
                 "frames": frames, "times": [0, 0.5, 1, 1.5, 2]}, PORT)
        r = request({"type": "live_scene", "id": "b", "pieces": pieces, "floor": 0.0,
                     "frames": frames, "times": [0, 0.5, 1, 1.5, 2]}, PORT)
        check(r["buildings"] == 3, "a second and third component add their own buildings (%d shown)" % r["buildings"])
        request({"type": "live_frame", "id": "a", "index": 3}, PORT)
        request({"type": "live_frame", "id": "b", "index": 0}, PORT)
        sa = request({"type": "live_status", "id": "a"}, PORT)
        sb = request({"type": "live_status", "id": "b"}, PORT)
        check(abs(sa["z"][1] - 0.15) < 1e-3 and abs(sb["z"][1] - 3.15) < 1e-3,
              "each building follows its own Scrub (a: z %.2f, b: z %.2f)" % (sa["z"][1], sb["z"][1]))
        r = request({"type": "live_remove", "id": "b"}, PORT)
        check(r["buildings"] == 2, "a deleted component's building goes away")

        # Between two samples the pieces are blended: half way from 1 m to 2 m down.
        request({"type": "live_frame", "id": "a", "time": 0.75}, PORT)
        sa = request({"type": "live_status", "id": "a"}, PORT)
        check(abs(sa["z"][1] - 1.65) < 1e-3, "Scrub between samples is smooth (z %.3f)" % sa["z"][1])

        # Play in Rhino: Blender plays the collapse by itself, and stops when Play goes off.
        r = request({"type": "live_play", "id": "a", "play": True}, PORT)
        check(r["playing"], "Play on: Blender plays the collapse itself")
        time.sleep(1.0)
        moved = request({"type": "live_status", "id": "a"}, PORT)["z"][1]
        check(moved < 3.15 - 1e-3, "pieces move while Blender plays (z %.3f)" % moved)
        r = request({"type": "live_play", "id": "a", "play": False}, PORT)
        check(not r["playing"], "Play off: Blender stops")

        request({"type": "quit"}, PORT)
        proc.wait(timeout=30)
        check(True, "window closes on quit")
        print("ALL LIVE TESTS PASSED")
    finally:
        if proc.poll() is None:
            proc.kill()


if __name__ == "__main__":
    main()
