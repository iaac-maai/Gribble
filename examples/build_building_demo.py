#! python3
"""Builds examples/building_demo.gh: a parametric building, analysed and breakable.

Everything lives in Grasshopper: sliders -> Breakpoint Frame (the building) ->
Breakpoint Building (heatmap and collapse). Nothing is modelled in Rhino.

Run inside Rhino 8 (the Breakpoint plugin must be installed):
  1. Open Rhino 8 and type  Grasshopper.
  2. In Rhino, type  _-RunPythonScript  and give the path of this file.
The definition is saved next to this script and opened in Grasshopper.

Demo: change Storeys / Span / Column, then drag "Remove" to take a column out,
switch Collapse on, and drag Scrub or switch "Play in Rhino" on. "Open in Blender"
saves the collapse as a .blend and opens it in Blender (press Space there to play).
"Live Blender" opens a Blender window that follows Grasshopper in sync.
"""

import os

import System
import System.Drawing as sd
import Grasshopper as gh
from Grasshopper.Kernel import GH_Document, GH_DocumentIO
from Grasshopper.Kernel.Special import GH_BooleanToggle, GH_NumberSlider, GH_Panel
from Grasshopper.GUI.Base import GH_SliderAccuracy

FRAME_ID = System.Guid("b7c41e93-2f6a-4d58-9e07-3a8d5c1f6e24")
BUILDING_ID = System.Guid("5d1e7b42-9c3a-4f6e-8b21-7a4c0e9d3f58")
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "building_demo.gh")

# Breakpoint Frame inputs / outputs (see FrameComponent.cs)
BAYS_X, BAYS_Y, SPAN_X, SPAN_Y, STOREYS, STOREY_H, COLUMN, SLAB, CORE = range(9)
FRAME_BUILDING, FRAME_INFO = 0, 1
# Breakpoint Building inputs / outputs (see BuildingComponent.cs)
BUILDING, REMOVE, LOAD, CONCRETE, REBAR, COLLAPSE, SCRUB, LABELS, DETAIL, PLAY, BLENDER, LIVE = range(12)
OUT_VERDICT = 5


def place(doc, obj, x, y):
    obj.CreateAttributes()
    obj.Attributes.Pivot = sd.PointF(x, y)
    doc.AddObject(obj, False)
    return obj


def slider(doc, name, lo, hi, value, x, y, integer=False, decimals=2):
    s = GH_NumberSlider()
    s.NickName = name
    s.Slider.Minimum = System.Decimal(lo)
    s.Slider.Maximum = System.Decimal(hi)
    s.Slider.Type = GH_SliderAccuracy.Integer if integer else GH_SliderAccuracy.Float
    s.Slider.DecimalPlaces = 0 if integer else decimals
    place(doc, s, x, y)
    s.SetSliderValue(System.Decimal(value))
    return s


def toggle(doc, name, value, x, y):
    t = GH_BooleanToggle()
    t.NickName = name
    t.Value = value
    return place(doc, t, x, y)


def panel(doc, name, x, y, w, h, source):
    p = GH_Panel()
    p.NickName = name
    place(doc, p, x, y)
    p.Properties.Fill = sd.Color.White
    p.Attributes.Bounds = sd.RectangleF(x, y, w, h)
    p.AddSource(source)
    return p


def component(guid, name):
    c = gh.Instances.ComponentServer.EmitObject(guid)
    if c is None:
        raise Exception(name + " not found: install the Breakpoint plugin and restart Rhino.")
    return c


def main():
    doc = GH_Document()
    frame = place(doc, component(FRAME_ID, "Breakpoint Frame"), 400, 170)
    building = place(doc, component(BUILDING_ID, "Breakpoint Building"), 1060, 230)
    frame.Hidden = True             # its grey Breps would hide the heatmap

    # The building: designed with sliders.
    design = {
        BAYS_X: slider(doc, "Bays X", 1, 8, 3, 60, 60, integer=True),
        BAYS_Y: slider(doc, "Bays Y", 1, 6, 2, 60, 105, integer=True),
        SPAN_X: slider(doc, "Span X (m)", 3.0, 12.0, 6.0, 60, 150, decimals=1),
        SPAN_Y: slider(doc, "Span Y (m)", 3.0, 12.0, 6.0, 60, 195, decimals=1),
        STOREYS: slider(doc, "Storeys", 1, 12, 4, 60, 240, integer=True),
        STOREY_H: slider(doc, "Storey height (m)", 2.5, 5.0, 3.2, 60, 285, decimals=1),
        COLUMN: slider(doc, "Column (m)", 0.15, 0.80, 0.45, 60, 330, decimals=2),
        SLAB: slider(doc, "Slab (m)", 0.12, 0.50, 0.30, 60, 375, decimals=2),
        CORE: toggle(doc, "Core walls", True, 60, 420),
    }
    for index, source in design.items():
        frame.Params.Input[index].AddSource(source)

    # The test: what to remove, how much load, and the collapse.
    test = {
        REMOVE: slider(doc, "Remove (-1 = none)", -1, 150, -1, 700, 230, integer=True),
        LOAD: slider(doc, "Load (kN/m2)", 0.0, 15.0, 3.0, 700, 275, decimals=1),
        REBAR: slider(doc, "Rebar (%)", 0.2, 1.5, 0.8, 700, 320, decimals=2),
        COLLAPSE: toggle(doc, "Collapse", False, 700, 365),
        SCRUB: slider(doc, "Scrub", 0.0, 1.0, 0.0, 700, 410, decimals=3),
        PLAY: toggle(doc, "Play in Rhino", False, 700, 455),
        BLENDER: toggle(doc, "Open in Blender", False, 700, 500),
        LIVE: toggle(doc, "Live Blender", False, 700, 545),
    }
    building.Params.Input[BUILDING].AddSource(frame.Params.Output[FRAME_BUILDING])
    for index, source in test.items():
        building.Params.Input[index].AddSource(source)

    panel(doc, "Frame info", 360, 470, 280, 110, frame.Params.Output[FRAME_INFO])
    panel(doc, "Verdict", 1260, 230, 520, 160, building.Params.Output[OUT_VERDICT])

    GH_DocumentIO(doc).SaveQuiet(OUT)
    gh.Instances.DocumentServer.AddDocument(doc)
    if gh.Instances.ActiveCanvas is not None:
        gh.Instances.ActiveCanvas.Document = doc
    doc.NewSolution(False)
    print("Saved and opened " + OUT)


main()
