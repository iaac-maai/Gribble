"""Turns capture_rhino.py's raw pictures into the README's GIFs and images.

    .venv/Scripts/python scripts/capture/compose.py <raw folder> media/readme [<blender_ui.py folder>]

Every frame is the real Grasshopper canvas, Rhino viewport or Blender window: this
only crops, places them side by side, labels them, and outlines the slider that moves.
"""

import glob
import json
import os
import sys

from PIL import Image, ImageDraw, ImageFont

ORANGE = (255, 140, 0)
BAR = (28, 31, 38)
FONT_DIR = os.path.join(os.environ.get("WINDIR", "C:/Windows"), "Fonts")


def font(size, bold=False):
    try:
        return ImageFont.truetype(os.path.join(FONT_DIR, "segoeuib.ttf" if bold else "segoeui.ttf"), size)
    except OSError:
        return ImageFont.load_default()


def labelled(img, text, height=34):
    """A dark bar with a title above a panel."""
    out = Image.new("RGB", (img.width, img.height + height), BAR)
    out.paste(img, (0, height))
    ImageDraw.Draw(out).text((12, height // 2), text, fill=(235, 238, 245), font=font(18, True), anchor="lm")
    return out


def fit(img, width=None, height=None):
    if width:
        return img.resize((width, round(img.height * width / img.width)), Image.LANCZOS)
    return img.resize((round(img.width * height / img.height), height), Image.LANCZOS)


def side(*panels, gap=6):
    h = max(p.height for p in panels)
    out = Image.new("RGB", (sum(p.width for p in panels) + gap * (len(panels) - 1), h), BAR)
    x = 0
    for p in panels:
        out.paste(p, (x, 0))
        x += p.width + gap
    return out


def stack(*panels, gap=6):
    w = max(p.width for p in panels)
    out = Image.new("RGB", (w, sum(p.height for p in panels) + gap * (len(panels) - 1)), BAR)
    y = 0
    for p in panels:
        out.paste(p, (0, y))
        y += p.height + gap
    return out


class Seq:
    def __init__(self, raw, name):
        self.dir = os.path.join(raw, name)
        with open(os.path.join(self.dir, "meta.json"), encoding="utf-8") as fh:
            self.meta = json.load(fh)
        self.n = len(self.meta["steps"])

    def img(self, kind, i):
        return Image.open(os.path.join(self.dir, "%s_%04d.png" % (kind, i))).convert("RGB")

    def note(self, i):
        return self.meta["steps"][i].split("|")[0]

    def canvas(self, i, box, highlight=()):
        """The canvas cropped to box (x0, y0, x1, y1 in canvas pixels), with objects outlined."""
        im = self.img("cv", i)
        d = ImageDraw.Draw(im)
        for name in highlight:
            r = self.meta["layout"].get(name)
            if r:
                x, y, w, h = r
                d.rounded_rectangle([x - 5, y - 5, x + w + 5, y + h + 5], radius=6, outline=ORANGE, width=4)
        return im.crop(box)

    def viewport(self, i, aspect=16 / 9.0):
        im = self.img("vp", i)
        w, h = im.size
        if w / h < aspect:          # taller than wide enough: trim the sky and the floor evenly
            nh = round(w / aspect)
            top = (h - nh) // 2
            im = im.crop((0, top, w, top + nh))
        return im

    def blender(self, i):
        im = self.img("bl", i)
        v = self.meta.get("blender_view")
        if v:
            x, y, w, h = v
            im = im.crop((x, y, x + w, y + h))
        return im


def bounds(meta, names, margin=24):
    rs = [meta["layout"][n] for n in names if n in meta["layout"]]
    x0 = min(r[0] for r in rs) - margin
    y0 = min(r[1] for r in rs) - margin - 18      # room for the object's name above it
    x1 = max(r[0] + r[2] for r in rs) + margin
    y1 = max(r[1] + r[3] for r in rs) + margin
    return (max(0, int(x0)), max(0, int(y0)), int(x1), int(y1))


def save_gif(frames, durations, path, width):
    frames = [fit(f, width=width) for f in frames]
    # One palette for all frames (taken from a few of them) keeps the colours steady.
    probe = Image.new("RGB", (frames[0].width, frames[0].height * 3))
    for k, f in enumerate((frames[0], frames[len(frames) // 2], frames[-1])):
        probe.paste(f, (0, frames[0].height * k))
    pal = probe.quantize(colors=200, method=Image.Quantize.MEDIANCUT)
    q = [f.quantize(palette=pal, dither=Image.Dither.NONE) for f in frames]
    q[0].save(path, save_all=True, append_images=q[1:], duration=durations, loop=0, optimize=True)
    print("%-28s %3d frames %5.1f s %5.1f MB" % (os.path.basename(path), len(q), sum(durations) / 1000.0,
                                                 os.path.getsize(path) / 1e6))


DESIGN_SLIDERS = ["Bays X", "Bays Y", "Span X (m)", "Span Y (m)", "Storeys", "Storey height (m)", "Column (m)",
                  "Slab (m)", "Core walls", "Frame"]
TEST = ["Remove (-1 = none)", "Load (kN/m2)", "Rebar (%)", "Collapse", "Scrub", "Play in Rhino",
        "Open in Blender", "Live Blender", "Building"]


def design(raw, out):
    s = Seq(raw, "design")
    box = bounds(s.meta, DESIGN_SLIDERS)
    frames, durations = [], []
    for i in range(s.n):
        canvas = labelled(s.canvas(i, box, [s.note(i)]), "Grasshopper: Breakpoint Frame")
        view = labelled(fit(s.viewport(i, aspect=1.0), height=canvas.height - 34), "Rhino: Breakpoint Building heatmap")
        frames.append(side(canvas, view))
        durations.append(1400 if i in (0, s.n - 1) else 700)
    save_gif(frames, durations, os.path.join(out, "rhino_design.gif"), 1100)


def remove(raw, out):
    s = Seq(raw, "remove")
    box = bounds(s.meta, TEST[:3] + ["Building", "Verdict"])
    frames = []
    for i in range(s.n):
        canvas = labelled(s.canvas(i, box, ["Remove (-1 = none)"]), "Grasshopper: pick an element to remove")
        view = labelled(fit(s.viewport(i), width=canvas.width), "Rhino: the heatmap without it")
        frames.append(stack(view, canvas))
    save_gif(frames, [1300] * len(frames), os.path.join(out, "rhino_remove.gif"), 900)


def collapse(raw, out):
    s = Seq(raw, "collapse")
    box = bounds(s.meta, TEST + ["Verdict"])
    frames = []
    for i in range(s.n):
        canvas = labelled(s.canvas(i, box, ["Collapse", "Scrub"]), "Grasshopper: Collapse on, drag Scrub")
        view = labelled(fit(s.viewport(i), width=canvas.width), "Rhino: the collapse, simulated by Blender")
        frames.append(stack(view, canvas))
    durations = [900] + [90] * (len(frames) - 2) + [1800]
    save_gif(frames, durations, os.path.join(out, "rhino_collapse.gif"), 960)
    frames[len(frames) // 2].save(os.path.join(out, "rhino_collapse.png"))


def live(raw, out):
    s = Seq(raw, "live")
    frames = []
    for i in range(s.n):
        left = labelled(fit(s.viewport(i, aspect=s.blender(i).width / s.blender(i).height), height=420),
                        "Rhino + Grasshopper: Scrub")
        right = labelled(fit(s.blender(i), height=420), "Blender: Live Blender window, in sync")
        frames.append(side(left, right))
    durations = [1000] + [110] * (len(frames) - 2) + [1800]
    save_gif(frames, durations, os.path.join(out, "live_sync.gif"), 1200)


def slab(raw, out):
    s = Seq(raw, "slab")
    names = [n for n in s.meta["layout"] if n != "Verdict"]
    box = bounds(s.meta, names)
    frames, durations = [], []
    for i in range(s.n):
        note = s.note(i)
        hl = [note] if note in s.meta["layout"] else []
        if note == "Scrub":
            hl = ["Collapse", "Scrub"]
        canvas = labelled(s.canvas(i, box, hl), "Grasshopper: Breakpoint (one slab)")
        view = labelled(fit(s.viewport(i), height=canvas.height - 34), "Rhino: slab heatmap, then the collapse")
        frames.append(side(canvas, view))
        durations.append(110 if note == "Scrub" else 800)
    durations[-1] = 1800
    save_gif(frames, durations, os.path.join(out, "rhino_slab.gif"), 1200)


def stills(raw, out):
    def copy(name, target, width=None, crop_aspect=None):
        p = os.path.join(raw, name)
        if not os.path.exists(p):
            print("missing", name)
            return
        im = Image.open(p).convert("RGB")
        if crop_aspect and im.width / im.height < crop_aspect:
            nh = round(im.width / crop_aspect)
            top = (im.height - nh) // 2
            im = im.crop((0, top, im.width, top + nh))
        if width and im.width > width:
            im = fit(im, width=width)
        im.save(os.path.join(out, target), optimize=True)
        print("%-28s %dx%d" % (target, im.width, im.height))
    copy("building_canvas.png", "gh_building_definition.png", 2400)
    copy("slab_canvas.png", "gh_slab_definition.png", 2000)
    copy("breakpoint_frame.png", "gh_frame_component.png")
    copy("breakpoint_building.png", "gh_building_component.png")
    copy("breakpoint_slab.png", "gh_slab_component.png")
    copy("building_heatmap.png", "rhino_heatmap.png", 1600, 16 / 9.0)
    copy("slab_heatmap.png", "rhino_slab_heatmap.png", 1600, 16 / 9.0)
    copy("blender_live.png", "blender_live_window.png", 1600)


def blender_ui(folder, out):
    files = sorted(glob.glob(os.path.join(folder, "ui_*.png")))
    if not files:
        print("skipped blender_ui: no frames")
        return
    frames = [Image.open(f).convert("RGB") for f in files]
    frames[len(frames) // 2].save(os.path.join(out, "blender_open_file.png"), optimize=True)
    durations = [1200] + [90] * (len(frames) - 2) + [1800]
    save_gif(frames, durations, os.path.join(out, "blender_open_file.gif"), 960)


def main(raw, out, ui=None):
    os.makedirs(out, exist_ok=True)
    if ui:
        blender_ui(ui, out)
    stills(raw, out)
    for fn in (design, remove, collapse, live, slab):
        try:
            fn(raw, out)
        except FileNotFoundError as e:
            print("skipped", fn.__name__, e)


if __name__ == "__main__":
    main(*sys.argv[1:4])
