#! python3
"""Builds examples/breakpoint_demo.gh: the Breakpoint component, fully wired.

Run inside Rhino 8 (the Breakpoint plugin must be installed):
  1. Open Rhino 8 and type  Grasshopper  (so Grasshopper is loaded).
  2. In Rhino, type  _-RunPythonScript  and give the path of this file.
The definition is saved next to this script and opened in Grasshopper.

Demo slab: 9 x 6 m, internalised, so the file works on any computer.
"""

import os

import System
import System.Drawing as sd
import Rhino
import Rhino.Geometry as rg
import Grasshopper as gh
from Grasshopper.Kernel import GH_Document, GH_DocumentIO
from Grasshopper.Kernel.Parameters import Param_Curve
from Grasshopper.Kernel.Special import GH_BooleanToggle, GH_NumberSlider, GH_Panel
from Grasshopper.Kernel.Types import GH_Curve
from Grasshopper.GUI.Base import GH_SliderAccuracy

BREAKPOINT_ID = System.Guid("8a2f6c1d-4e93-4b07-b5d8-1c7e3f90a6b2")
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "breakpoint_demo.gh")

# Breakpoint input / output indices (see BreakpointComponent.cs)
OUTLINE, THICKNESS, COLUMNS, COUNT, SIZE, HEIGHT, LOAD, CONCRETE, REBAR, COLLAPSE, SCRUB = range(11)
OUT_VERDICT = 6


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


def main():
    proxy = gh.Instances.ComponentServer.EmitObject(BREAKPOINT_ID)
    if proxy is None:
        raise Exception("Breakpoint component not found: install the plugin and restart Rhino.")

    doc = GH_Document()
    comp = place(doc, proxy, 420, 200)

    # Slab outline: 9 x 6 m rectangle, converted to the document units and internalised.
    unit = Rhino.RhinoMath.UnitScale(Rhino.UnitSystem.Meters, Rhino.RhinoDoc.ActiveDoc.ModelUnitSystem)
    rect = rg.Rectangle3d(rg.Plane.WorldXY, 9 * unit, 6 * unit).ToNurbsCurve()
    outline = Param_Curve()
    outline.NickName = "Slab 9 x 6 m"
    outline.SetPersistentData(GH_Curve(rect))
    place(doc, outline, 160, 80)

    sources = {
        OUTLINE: outline,
        THICKNESS: slider(doc, "Thickness (m)", 0.10, 0.50, 0.30, 100, 130),
        COUNT: slider(doc, "Columns", 4, 12, 6, 100, 175, integer=True),
        SIZE: slider(doc, "Column size (m)", 0.08, 0.60, 0.35, 100, 220),
        HEIGHT: slider(doc, "Height (m)", 2.5, 8.0, 3.0, 100, 265, decimals=1),
        LOAD: slider(doc, "Load (kN/m2)", 0.0, 15.0, 3.0, 100, 310, decimals=1),
        COLLAPSE: toggle(doc, "Collapse", False, 100, 355),
        SCRUB: slider(doc, "Scrub", 0.0, 1.0, 0.0, 100, 400, decimals=3),
    }
    for index, source in sources.items():
        comp.Params.Input[index].AddSource(source)

    verdict = GH_Panel()
    verdict.NickName = "Verdict"
    place(doc, verdict, 620, 200)
    verdict.Properties.Fill = sd.Color.White
    verdict.Attributes.Bounds = sd.RectangleF(620, 200, 380, 150)
    verdict.AddSource(comp.Params.Output[OUT_VERDICT])

    GH_DocumentIO(doc).SaveQuiet(OUT)
    gh.Instances.DocumentServer.AddDocument(doc)
    if gh.Instances.ActiveCanvas is not None:
        gh.Instances.ActiveCanvas.Document = doc
    doc.NewSolution(False)
    print("Saved and opened " + OUT)


main()
