#! python3
"""Captures the README's Rhino / Grasshopper / Blender pictures from the real plugin.

Runs inside Rhino 8 (started by capture_all.ps1). It builds the two example
definitions, moves their sliders like a user would and, at every step, saves:
  cv_####.png  the Grasshopper canvas (the whole definition)
  vp_####.png  the Rhino viewport
  bl_####.png  the live Blender window's 3D view, drawn by Blender itself (only in "live")
into one folder per sequence under BP_CAPTURE_DIR, plus meta.json (where each
slider and component sits in the canvas pictures). compose.py turns them into GIFs.
"""

import json
import os
import runpy
import time
import traceback
import ctypes
import socket
import struct

import System
import System.Drawing as sd
import System.Windows.Forms as swf
import Rhino
import scriptcontext as sc

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
RAW = os.environ.get("BP_CAPTURE_DIR") or os.path.join(ROOT, "media", "capture_raw")
os.makedirs(RAW, exist_ok=True)
VP_W, VP_H = 1280, 720
CANVAS_ZOOM = 1.0
BG = sd.Color.FromArgb(210, 212, 214)
PREVIEW_WAIT = float(os.environ.get("BP_PREVIEW_WAIT", "0.6"))
PARTS = os.environ.get("BP_PARTS", "design,remove,collapse,live,open,slab").split(",")


def log(*parts):
    line = time.strftime("%H:%M:%S ") + " ".join(str(p) for p in parts)
    print(line)
    with open(os.path.join(RAW, "log.txt"), "a", encoding="utf-8") as fh:
        fh.write(line + "\n")


def pump(seconds=0.05):
    end = time.time() + seconds
    while True:
        Rhino.RhinoApp.Wait()
        if time.time() >= end:
            break
        time.sleep(0.02)


# ------------------------------------------------------------------ Grasshopper

ghi = Rhino.RhinoApp.GetPlugInObject("Grasshopper")
ghi.LoadEditor()
ghi.ShowEditor()
pump(1)
import Grasshopper as gh  # noqa: E402
from Grasshopper.Kernel import GH_RuntimeMessageLevel as Level  # noqa: E402
from Grasshopper.Kernel.Types import GH_Boolean  # noqa: E402


def doc():
    return gh.Instances.ActiveCanvas.Document


def find(nick):
    for o in doc().Objects:
        if o.NickName == nick:
            return o
    raise Exception("no object called " + nick)


def component(name):
    for o in doc().Objects:
        if o.Name == name:
            return o
    raise Exception("no component " + name)


def settle(extra=0.15):
    # A change made from a script only expires the components: Grasshopper does not
    # re-solve on its own while the script runs, so run the solution here.
    doc().NewSolution(False)
    pump(extra)
    sc.doc.Views.Redraw()
    pump(0.05)


def set_slider(nick, value):
    find(nick).SetSliderValue(System.Decimal(float(value)))
    settle()


def set_toggle(nick, value):
    t = find(nick)
    t.Value = bool(value)
    t.ExpireSolution(True)
    settle()


def set_input(comp, index, goo):
    p = comp.Params.Input[index]
    p.PersistentData.Clear()
    p.PersistentData.Append(goo)
    p.ExpireSolution(True)
    settle()


def messages(comp):
    out = []
    for level in (Level.Error, Level.Warning, Level.Remark):
        out += [str(m) for m in comp.RuntimeMessages(level)]
    return out


def wait_for(comp, done, timeout=240, what="", resolve=False):
    t0 = time.time()
    while time.time() - t0 < timeout:
        pump(0.25)
        if resolve:
            comp.ExpireSolution(False)
            doc().NewSolution(False)
        else:
            doc().NewSolution(False)     # pick up the finished simulation
        if done(messages(comp)):
            log("  ready:", what, "%.1f s" % (time.time() - t0))
            settle(0.3)
            return True
    log("  TIMEOUT waiting for", what, messages(comp))
    return False


def canvas_region():
    r = None
    for o in doc().Objects:
        b = o.Attributes.Bounds
        r = b if r is None else sd.RectangleF.Union(r, b)
    m = 30
    return sd.RectangleF(r.X - m, r.Y - m, r.Width + 2 * m, r.Height + 2 * m)


def save_canvas(path, region, zoom=CANVAS_ZOOM):
    canvas = gh.Instances.ActiveCanvas
    canvas.Refresh()
    v = canvas.Viewport.Duplicate()
    w, h = int(region.Width * zoom), int(region.Height * zoom)
    v.Width, v.Height = w, h
    v.Zoom = zoom
    v.MidPoint = sd.PointF(region.X + region.Width / 2.0, region.Y + region.Height / 2.0)
    v.ComputeProjection()
    bmp = canvas.GenerateHiResImageTile(v, BG)
    bmp.Save(path, sd.Imaging.ImageFormat.Png)
    bmp.Dispose()


def layout(region, zoom=CANVAS_ZOOM):
    """Where every named object sits in the canvas pictures (pixels)."""
    items = {}
    for o in doc().Objects:
        b = o.Attributes.Bounds
        key = o.NickName or o.Name
        items[key] = [(b.X - region.X) * zoom, (b.Y - region.Y) * zoom, b.Width * zoom, b.Height * zoom]
    return items


# ------------------------------------------------------------------ Rhino viewport

def setup_view():
    sc.doc.AdjustModelUnitSystem(Rhino.UnitSystem.Meters, False)
    view = sc.doc.Views.Find("Perspective", False)
    sc.doc.Views.ActiveView = view
    view.Maximized = True
    vp = view.ActiveViewport
    vp.ConstructionGridVisible = False
    vp.ConstructionAxesVisible = False
    vp.WorldAxesVisible = False
    mode = Rhino.Display.DisplayModeDescription.FindByName("Shaded")
    if mode is not None:
        view.ActiveViewport.DisplayMode = mode
    return view


LAST_AIM = []


def aim(view, bb, azimuth=-118.0, elevation=22.0, distance=1.5, lift=0.3):
    LAST_AIM[:] = [(bb,), {"azimuth": azimuth, "elevation": elevation, "distance": distance, "lift": lift}]
    import math
    import Rhino.Geometry as rg
    c = bb.Center
    size = bb.Diagonal.Length
    a, e = math.radians(azimuth), math.radians(elevation)
    target = rg.Point3d(c.X, c.Y, bb.Min.Z + (bb.Max.Z - bb.Min.Z) * lift)
    d = size * distance
    loc = rg.Point3d(target.X + d * math.cos(e) * math.cos(a), target.Y + d * math.cos(e) * math.sin(a),
                     target.Z + d * math.sin(e))
    vp = view.ActiveViewport
    vp.Camera35mmLensLength = 35
    vp.SetCameraLocations(target, loc)
    view.Redraw()


def save_view(view, path):
    # The view exactly as on screen, at its own size (compose.py crops it): an offscreen capture
    # at another size frames the scene wrongly once the clipping range grows during a collapse.
    if LAST_AIM:
        aim(view, *LAST_AIM[0], **LAST_AIM[1])
    view.Redraw()
    Rhino.RhinoApp.Wait()
    bmp = view.CaptureToBitmap()
    bmp.Save(path, sd.Imaging.ImageFormat.Png)
    bmp.Dispose()


def geometry_box(param):
    import Rhino.Geometry as rg
    bb = rg.BoundingBox.Empty
    for goo in param.VolatileData.AllData(True):
        g = goo.ScriptVariable()
        if hasattr(g, "GetBoundingBox"):
            bb.Union(g.GetBoundingBox(True))
    return bb


# ------------------------------------------------------------------ Blender windows

user32 = ctypes.windll.user32


def blender_windows(after):
    found = []
    for p in System.Diagnostics.Process.GetProcessesByName("blender"):
        try:
            h = p.MainWindowHandle.ToInt64()
            if h and System.DateTime.Compare(p.StartTime, after) > 0:
                found.append((p, h))
        except Exception:
            pass
    return found


def place_window(hwnd, x, y, w, h):
    user32.ShowWindow(ctypes.c_void_p(hwnd), 9)           # restore
    user32.SetWindowPos(ctypes.c_void_p(hwnd), ctypes.c_void_p(0), x, y, w, h, 0x0040)    # size it, show


LIVE_PORT = int(os.environ.get("BREAKPOINT_LIVE_PORT", "28780"))


def live_request(msg, timeout=30):
    """One request to the live Blender viewer (4-byte big-endian length + JSON, both ways)."""
    data = json.dumps(msg).encode("utf-8")
    with socket.create_connection(("127.0.0.1", LIVE_PORT), timeout) as s:
        s.settimeout(timeout)
        s.sendall(struct.pack(">I", len(data)) + data)

        def rx(n):
            buf = b""
            while len(buf) < n:
                chunk = s.recv(n - len(buf))
                if not chunk:
                    raise IOError("connection closed")
                buf += chunk
            return buf
        n = struct.unpack(">I", rx(4))[0]
        return json.loads(rx(n).decode("utf-8"))


def blender_shot(path):
    """Blender draws its own window into a file: nothing else on screen can get in."""
    return live_request({"type": "live_screenshot", "path": path})


# ------------------------------------------------------------------ sequences

class Sequence:
    def __init__(self, name, region, view):
        self.dir = os.path.join(RAW, name)
        os.makedirs(self.dir, exist_ok=True)
        self.region, self.view, self.n, self.steps = region, view, 0, []
        self.blender = None
        self.bview = None

    def shot(self, note="", canvas=True):
        i = self.n
        pump(PREVIEW_WAIT)          # Grasshopper builds its preview meshes a moment after the solution
        if os.environ.get("BP_DEBUG"):
            v = self.view.ActiveViewport
            f = v.GetFrustum()
            log("   cam", i, v.Size, v.CameraLocation, v.CameraTarget, round(v.Camera35mmLensLength, 1),
                [round(x, 3) for x in f[1:]] if hasattr(f, "__len__") else f, self.view.Maximized)
        save_view(self.view, os.path.join(self.dir, "vp_%04d.png" % i))
        if canvas:
            save_canvas(os.path.join(self.dir, "cv_%04d.png" % i), self.region)
        if self.blender:
            reply = blender_shot(os.path.join(self.dir, "bl_%04d.png" % i))
            self.bview = reply.get("view")
            note = "%s|blender frame %s" % (note, reply.get("frame"))
        self.steps.append(note)
        self.n += 1

    def close(self, extra=None):
        meta = {"steps": self.steps, "layout": layout(self.region), "zoom": CANVAS_ZOOM, "blender_view": self.bview}
        meta.update(extra or {})
        with open(os.path.join(self.dir, "meta.json"), "w", encoding="utf-8") as fh:
            json.dump(meta, fh, indent=1)
        log("  %s: %d frames" % (os.path.basename(self.dir), self.n))


def part(name):
    def wrap(fn):
        def run(*a):
            log("==", name)
            try:
                return fn(*a)
            except Exception:
                log("FAILED", name, traceback.format_exc())
        return run
    return wrap


REMOVE, SCRUB_NICK = "Remove (-1 = none)", "Scrub"
LABELS, B_PLAY, B_LIVE = 7, 9, 11


@part("building: canvas and heatmap")
def building_intro(view):
    runpy.run_path(os.path.join(ROOT, "examples", "build_building_demo.py"), run_name="__main__")
    settle(1)
    frame, building = component("Breakpoint Frame"), component("Breakpoint Building")
    frame.Hidden = True                      # show only the heatmap, not the grey Breps
    set_input(building, LABELS, GH_Boolean(False))
    bb = geometry_box(frame.Params.Output[0])
    aim(view, bb)
    region = canvas_region()
    save_canvas(os.path.join(RAW, "building_canvas.png"), region, 2.0)
    for comp in (frame, building):
        b = comp.Attributes.Bounds
        r = sd.RectangleF(b.X - 40, b.Y - 25, b.Width + 80, b.Height + 50)
        save_canvas(os.path.join(RAW, comp.Name.replace(" ", "_").lower() + ".png"), r, 3.0)
    save_view(view, os.path.join(RAW, "building_heatmap.png"))
    return region, bb


@part("building: design with sliders")
def building_design(view, region):
    s = Sequence("design", region, view)
    s.shot("start")
    for v in (5, 6, 7):
        set_slider("Storeys", v); s.shot("Storeys")
    for v in (0.28, 0.26, 0.24, 0.22, 0.20, 0.18):
        set_slider("Slab (m)", v); s.shot("Slab (m)")
    for v in (0.30,):
        set_slider("Slab (m)", v); s.shot("Slab (m)")
    for v in (0.35, 0.30, 0.25, 0.22):
        set_slider("Column (m)", v); s.shot("Column (m)")
    set_slider("Column (m)", 0.45)
    for v in (8.0, 9.0, 10.0):
        set_slider("Span X (m)", v); s.shot("Span X (m)")
    set_slider("Span X (m)", 6.0)
    set_slider("Storeys", 4)
    set_slider("Slab (m)", 0.30)
    s.shot("back")
    s.close()


@part("building: remove a column")
def building_remove(view, region):
    building = component("Breakpoint Building")
    set_input(building, LABELS, GH_Boolean(True))
    s = Sequence("remove", region, view)
    s.shot("labels")
    for r in (1, 5, 6, 2, 1):
        set_slider(REMOVE, r); s.shot(REMOVE)
    set_input(building, LABELS, GH_Boolean(False))
    s.shot("no labels")
    s.close()


@part("building: collapse in Rhino")
def building_collapse(view, region):
    building = component("Breakpoint Building")
    set_slider(REMOVE, 1)
    set_slider(SCRUB_NICK, 0.0)
    set_toggle("Collapse", True)
    wait_for(building, lambda m: not any("Simulating" in x for x in m), what="collapse simulation")
    s = Sequence("collapse", region, view)
    for k in range(0, 61):
        set_slider(SCRUB_NICK, k / 60.0); s.shot(SCRUB_NICK)
    s.close()


@part("building: live Blender")
def building_live(view, region):
    building = component("Breakpoint Building")
    started = System.DateTime.Now.AddSeconds(-2)
    set_slider(SCRUB_NICK, 0.0)
    set_toggle("Live Blender", True)
    wait_for(building, lambda m: any("Live in Blender" in x for x in m), timeout=150, what="live viewer", resolve=True)
    wins = []
    for _ in range(100):
        wins = blender_windows(started)
        if wins:
            break
        pump(0.3)
    if not wins:
        log("  no Blender window found")
        return None
    proc, hwnd = wins[0]
    area = swf.Screen.PrimaryScreen.WorkingArea
    w = min(1600, area.Width)
    h = min(1000, area.Height)
    rect = (area.Right - w, area.Top, w, h)
    place_window(hwnd, *rect)
    pump(3)
    s = Sequence("live", region, view)
    s.blender = True
    for k in range(0, 49):
        set_slider(SCRUB_NICK, k / 48.0)
        pump(0.25)                          # the Blender window redraws on its own timer
        s.shot(SCRUB_NICK)
    set_slider(SCRUB_NICK, 0.62)
    pump(1.5)
    log("  live status:", live_request({"type": "live_status"}).get("frame"))
    log("  blender_live:", blender_shot(os.path.join(RAW, "blender_live.png")))
    s.close()
    return proc


@part("building: open in Blender")
def building_open(view, region):
    folder = os.path.join(os.path.expanduser("~"), "Documents", "Breakpoint")
    before = set(os.listdir(folder)) if os.path.isdir(folder) else set()
    started = System.DateTime.Now.AddSeconds(-2)
    set_toggle("Open in Blender", True)
    t0 = time.time()
    new = []
    while time.time() - t0 < 180 and not new:
        pump(0.5)
        if os.path.isdir(folder):
            new = [f for f in os.listdir(folder) if f.endswith(".blend") and f not in before]
    log("  saved:", new)
    # It opens the file in Blender: give it a moment, then close that window again
    # (blender_ui.py makes the pictures of a saved file).
    wins = []
    t1 = time.time()
    while time.time() - t1 < 60 and not wins:
        pump(0.5)
        wins = blender_windows(started)
    set_toggle("Open in Blender", False)
    result = {"blend": os.path.join(folder, new[0]) if new else "", "opened": bool(wins)}
    pump(3)
    for proc, hwnd in wins:
        proc.Kill()
    with open(os.path.join(RAW, "open_in_blender.json"), "w") as fh:
        json.dump(result, fh)


@part("slab component")
def slab(view):
    runpy.run_path(os.path.join(ROOT, "examples", "build_demo_gh.py"), run_name="__main__")
    settle(1)
    comp = component("Breakpoint")
    region = canvas_region()
    save_canvas(os.path.join(RAW, "slab_canvas.png"), region, 2.0)
    b = comp.Attributes.Bounds
    save_canvas(os.path.join(RAW, "breakpoint_slab.png"), sd.RectangleF(b.X - 40, b.Y - 25, b.Width + 80, b.Height + 50), 3.0)
    import Rhino.Geometry as rg
    bb = rg.BoundingBox.Empty
    for i in (0, 1):
        bb.Union(geometry_box(comp.Params.Output[i]))
    aim(view, bb, azimuth=-125, elevation=30, distance=1.25, lift=0.3)
    save_view(view, os.path.join(RAW, "slab_heatmap.png"))
    s = Sequence("slab", region, view)
    s.shot("start")
    for v in (0.27, 0.24, 0.21, 0.18, 0.16, 0.14):
        set_slider("Thickness (m)", v); s.shot("Thickness (m)")
    for v in (4, 6, 9):
        set_slider("Columns", v); s.shot("Columns")
    set_slider("Columns", 6)
    set_slider("Scrub", 0.0)
    set_toggle("Collapse", True)
    wait_for(comp, lambda m: not any("Simulating" in x for x in m), what="slab collapse")
    for k in range(0, 41):
        set_slider("Scrub", k / 40.0); s.shot("Scrub")
    s.close()


def main():
    log("capture start ->", RAW)
    view = setup_view()
    got = building_intro(view)
    live = None
    if got:
        region, bb = got
        if "design" in PARTS:
            building_design(view, region)
        if "remove" in PARTS:
            building_remove(view, region)
        if "collapse" in PARTS or "live" in PARTS:
            building_collapse(view, region)
        if "live" in PARTS:
            live = building_live(view, region)
        if "open" in PARTS:
            building_open(view, region)
        try:
            set_toggle("Live Blender", False)
            if live is not None and not live.HasExited:
                live.Kill()
        except Exception:
            log(traceback.format_exc())
    if "slab" in PARTS:
        slab(view)
    log("capture done")
    with open(os.path.join(RAW, "done.txt"), "w") as fh:
        fh.write("done")


main()
