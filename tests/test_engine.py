"""The headless engine starts, answers, survives bad requests and quits.

    .venv\\Scripts\\python tests\\test_engine.py
"""

import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from engine_client import ROOT, Engine, check  # noqa: E402

LOG = os.path.join(ROOT, "tests", "output", "test_engine.log")

with Engine(28771, LOG) as engine:
    reply = engine.request({"type": "ping"})
    check(reply["ok"], "engine answers ping (Blender %s)" % reply.get("blender"))
    check(reply["background"], "Blender runs headless")
    reply = engine.request({"type": "nonsense"})
    check(not reply["ok"] and "unknown" in reply["error"], "unknown request answered with an error")
    check(engine.request({"type": "ping"})["ok"], "engine survives a bad request")
check(engine.proc.wait(15) == 0, "engine quits cleanly")
print("ALL ENGINE TESTS PASSED")
