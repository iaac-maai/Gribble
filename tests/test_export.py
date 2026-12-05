"""Open in Blender: a simulated collapse saved as a .blend must play by itself.

Runs its own engine on port 28772 (so it never disturbs an engine Rhino is using),
simulates a small structure that breaks, saves it, then opens the file in a second
Blender and checks the animation, colours, camera, and that the physics is gone.
"""

import os
import subprocess
import sys
import tempfile

from engine_client import Engine, find_blender, request

PORT = 28772
OUT = os.path.join(tempfile.gettempdir(), "breakpoint", "test_export.blend")
LOG = os.path.join(tempfile.gettempdir(), "breakpoint", "test_export.log")

INSPECT = r'''
import bpy
s = bpy.context.scene
o = [x for x in bpy.data.objects if x.name.startswith("BP_Piece")]
start = {x.name: x.matrix_world.translation.z for x in o}
s.frame_set(s.frame_end)
fell = sum(1 for x in o if start[x.name] - x.matrix_world.translation.z > 1.0)
print("RESULT", len(o),
      sum(1 for x in o if x.animation_data and x.animation_data.action),
      sum(1 for x in o if len(x.data.materials) > 0),
      int(s.camera is not None), int(s.rigidbody_world is None), fell, s.frame_end)
'''


def check(cond, label):
    print(("PASS  " if cond else "FAIL  ") + label)
    if not cond:
        sys.exit(1)


def main():
    # A column of two segments on the ground, a slab on top. The column's middle
    # joint breaks at 0.3 s, so the slab and the top segment fall about 2 m.
    msg = {
        "type": "collapse", "floor": 0.0, "time": 3.0, "samples": 24,
        "pieces": [
            {"box": [-0.2, 0.2, -0.2, 0.2, 0.0, 1.5], "color": [40, 80, 200]},
            {"box": [-0.2, 0.2, -0.2, 0.2, 1.5, 3.0], "color": [225, 45, 35]},
            {"box": [-1.5, 1.5, -1.5, 1.5, 3.0, 3.3], "color": [110, 20, 90], "rot": 0.3},
        ],
        "joints": [
            {"a": 0, "b": -1, "at": [0, 0, 0], "break": -2},
            {"a": 0, "b": 1, "at": [0, 0, 1.5], "break": 0.3},
            {"a": 1, "b": 2, "at": [0, 0, 3.0], "break": -1},
        ],
        "export": OUT,
    }
    if os.path.exists(OUT):
        os.remove(OUT)
    with Engine(PORT, LOG):
        reply = request(msg, PORT, timeout=300)
        check(reply.get("ok"), "collapse simulated and saved (%s)" % reply.get("error", "%.1f s" % (reply["ms"] / 1000)))
        check(os.path.exists(OUT) and os.path.getsize(OUT) > 0, "file written: " + OUT)
        # The engine keeps working after an export (the scene is reset next time).
        again = request(dict(msg, export=None), PORT, timeout=300)
        check(again.get("ok"), "engine simulates again after an export")

    script = os.path.join(os.path.dirname(OUT), "inspect_export.py")
    with open(script, "w", encoding="utf-8") as f:
        f.write(INSPECT)
    out = subprocess.run([find_blender(), "-b", OUT, "--factory-startup", "--python", script],
                         capture_output=True, text=True, timeout=300).stdout
    line = next((l for l in out.splitlines() if l.startswith("RESULT")), None)
    check(line is not None, "the saved file opens in Blender")
    pieces, animated, coloured, camera, no_physics, fell, last = map(int, line.split()[1:])
    check(pieces == 3 and animated == 3, "every piece is animated with keyframes (%d of %d)" % (animated, pieces))
    check(coloured == 3, "pieces keep their heatmap colours")
    check(camera == 1 and no_physics == 1, "camera set, physics removed (the file plays the recorded motion)")
    check(fell == 2, "the slab and the top of the column fall in the saved animation (%d pieces fell > 1 m by frame %d)" % (fell, last))
    print("ALL EXPORT TESTS PASSED")


if __name__ == "__main__":
    main()
