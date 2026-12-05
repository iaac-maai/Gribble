#! python3
"""Builds examples/building_demo.gh: a 4-storey building wired to Breakpoint Building.

Run inside Rhino 8 (the Breakpoint plugin must be installed):
  1. Open Rhino 8 (Meters template is easiest) and type  Grasshopper.
  2. In Rhino, type  _-RunPythonScript  and give the path of this file.
The definition is saved next to this script and opened in Grasshopper. The building
is internalised, so the .gh works on any computer.

Demo: drag the "Remove" slider to take a column out, switch Collapse on, play Scrub.
"""

import math
import os

import System
import System.Drawing as sd
import Rhino
import Rhino.Geometry as rg
import Grasshopper as gh
from Grasshopper.Kernel import GH_Document, GH_DocumentIO
from Grasshopper.Kernel.Parameters import Param_Brep
from Grasshopper.Kernel.Special import GH_BooleanToggle, GH_NumberSlider, GH_Panel
from Grasshopper.Kernel.Types import GH_Brep
from Grasshopper.GUI.Base import GH_SliderAccuracy

BUILDING_ID = System.Guid("5d1e7b42-9c3a-4f6e-8b21-7a4c0e9d3f58")
HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "building_demo.gh")

# Inputs / outputs of Breakpoint Building (see BuildingComponent.cs)
BUILDING, REMOVE, LOAD, CONCRETE, REBAR, COLLAPSE, SCRUB, LABELS, DETAIL = range(9)
OUT_VERDICT = 5

# The building, in metres: 3 x 2 bays of 6 m, 4 storeys of 3.2 m.
BAYS_X, BAYS_Y, SPAN, STOREYS, STOREY = 3, 2, 6.0, 4, 3.2
SLAB, COLUMN, WALL = 0.30, 0.45, 0.25


def building(unit):
    """Breps in document units: columns, a core (two walls), a curved wall, one slab per floor."""
    breps = []

    def box(x0, x1, y0, y1, z0, z1):
        b = rg.BoundingBox(x0 * unit, y0 * unit, z0 * unit, x1 * unit, y1 * unit, z1 * unit)
        breps.append(rg.Brep.CreateFromBox(b))

    for s in range(STOREYS):
        z = s * STOREY
        top = z + STOREY - SLAB
        for j in range(BAYS_Y + 1):
            for i in range(BAYS_X + 1):
                if (i, j) in ((BAYS_X, 0), (BAYS_X, 1)):
                    continue        # the core walls stand here instead
                x, y = i * SPAN, j * SPAN
                box(x - COLUMN / 2, x + COLUMN / 2, y - COLUMN / 2, y + COLUMN / 2, z, top)
        # Core: two walls at the east end.
        x = BAYS_X * SPAN
        box(x - WALL / 2, x + WALL / 2, -COLUMN / 2, SPAN + WALL / 2, z, top)
        box(x - SPAN / 2, x - WALL / 2, SPAN - WALL / 2, SPAN + WALL / 2, z, top)
        # A curved wall at the west end (half a ring): any solid works, not only boxes.
        ro, ri, cy = SPAN / 2 + WALL / 2, SPAN / 2 - WALL / 2, SPAN
        outer = rg.ArcCurve(rg.Arc(rg.Point3d(0, cy - ro, z), rg.Point3d(-ro, cy, z), rg.Point3d(0, cy + ro, z)))
        inner = rg.ArcCurve(rg.Arc(rg.Point3d(0, cy + ri, z), rg.Point3d(-ri, cy, z), rg.Point3d(0, cy - ri, z)))
        outline = rg.PolyCurve()
        outline.Append(outer)
        outline.Append(rg.Line(outer.PointAtEnd, inner.PointAtStart))
        outline.Append(inner)
        outline.Append(rg.Line(inner.PointAtEnd, outer.PointAtStart))
        outline.Transform(rg.Transform.Scale(rg.Point3d.Origin, unit))
        tol = Rhino.RhinoDoc.ActiveDoc.ModelAbsoluteTolerance
        side = rg.Surface.CreateExtrusion(outline, rg.Vector3d(0, 0, (top - z) * unit))
        wall = side.ToBrep().CapPlanarHoles(tol) if side is not None else None
        if wall is not None:
            if wall.IsSolid and wall.GetVolume() < 0:
                wall.Flip()
            breps.append(wall)
        # Slab over the whole floor (plus the curved bay, under its bounding box).
        box(-SPAN / 2, BAYS_X * SPAN + COLUMN / 2, -COLUMN / 2, BAYS_Y * SPAN + COLUMN / 2, top, top + SLAB)
    return breps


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
    comp = gh.Instances.ComponentServer.EmitObject(BUILDING_ID)
    if comp is None:
        raise Exception("Breakpoint Building not found: install the plugin and restart Rhino.")

    unit = Rhino.RhinoMath.UnitScale(Rhino.UnitSystem.Meters, Rhino.RhinoDoc.ActiveDoc.ModelUnitSystem)
    breps = building(unit)

    doc = GH_Document()
    place(doc, comp, 460, 220)

    geometry = Param_Brep()
    geometry.NickName = "Building ({0} solids)".format(len(breps))
    for b in breps:
        geometry.PersistentData.Append(GH_Brep(b))
    place(doc, geometry, 200, 80)

    sources = {
        BUILDING: geometry,
        REMOVE: slider(doc, "Remove (-1 = none)", -1, len(breps) - 1, -1, 120, 140, integer=True),
        LOAD: slider(doc, "Load (kN/m2)", 0.0, 15.0, 3.0, 120, 180, decimals=1),
        REBAR: slider(doc, "Rebar (%)", 0.2, 1.5, 0.8, 120, 220, decimals=2),
        COLLAPSE: toggle(doc, "Collapse", False, 180, 270),
        SCRUB: slider(doc, "Scrub", 0.0, 1.0, 0.0, 120, 310, decimals=3),
    }
    for index, source in sources.items():
        comp.Params.Input[index].AddSource(source)

    verdict = GH_Panel()
    verdict.NickName = "Verdict"
    place(doc, verdict, 680, 220)
    verdict.Properties.Fill = sd.Color.White
    verdict.Attributes.Bounds = sd.RectangleF(680, 220, 460, 220)
    verdict.AddSource(comp.Params.Output[OUT_VERDICT])

    GH_DocumentIO(doc).SaveQuiet(OUT)
    gh.Instances.DocumentServer.AddDocument(doc)
    if gh.Instances.ActiveCanvas is not None:
        gh.Instances.ActiveCanvas.Document = doc
    doc.NewSolution(False)
    print("Saved and opened " + OUT)


main()
