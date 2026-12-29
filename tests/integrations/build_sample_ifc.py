"""Generate a compact IFC4 test model with Supply Duct, Return Duct, CHWS Pipe,
Supply Diffuser, AHU Equipment, Architectural Wall, and an Unclassified Duct.

Run via Blender's or FreeCAD's Python (which bundle ``ifcopenshell``).
"""

from __future__ import annotations

from pathlib import Path
import sys
import ifcopenshell  # type: ignore
import ifcopenshell.api  # type: ignore


def _add_box_product(
    model,
    storey,
    body_context,
    ifc_class: str,
    name: str,
    origin: tuple[float, float, float],
    size: tuple[float, float, float],
    predefined_type: str | None = None,
):
    product = ifcopenshell.api.run(
        "root.create_entity",
        model,
        ifc_class=ifc_class,
        name=name,
        predefined_type=predefined_type,
    )
    ifcopenshell.api.run(
        "spatial.assign_container",
        model,
        relating_structure=storey,
        products=[product],
    )

    sx, sy, sz = size
    ox, oy, oz = origin

    # Extruded rectangle profile centered on X/Y, extruded along +Z
    profile = model.create_entity(
        "IfcRectangleProfileDef",
        ProfileType="AREA",
        XDim=float(sx),
        YDim=float(sy),
    )
    solid_pos = model.create_entity(
        "IfcAxis2Placement3D",
        Location=model.create_entity("IfcCartesianPoint", Coordinates=(float(sx) / 2.0, float(sy) / 2.0, 0.0)),
    )
    extrude_dir = model.create_entity("IfcDirection", DirectionRatios=(0.0, 0.0, 1.0))
    solid = model.create_entity(
        "IfcExtrudedAreaSolid",
        SweptArea=profile,
        Position=solid_pos,
        ExtrudedDirection=extrude_dir,
        Depth=float(sz),
    )
    shape_rep = model.create_entity(
        "IfcShapeRepresentation",
        ContextOfItems=body_context,
        RepresentationIdentifier="Body",
        RepresentationType="SweptSolid",
        Items=[solid],
    )
    product.Representation = model.create_entity(
        "IfcProductDefinitionShape",
        Representations=[shape_rep],
    )

    placement_3d = model.create_entity(
        "IfcAxis2Placement3D",
        Location=model.create_entity("IfcCartesianPoint", Coordinates=(float(ox), float(oy), float(oz))),
    )
    product.ObjectPlacement = model.create_entity(
        "IfcLocalPlacement",
        RelativePlacement=placement_3d,
    )
    return product


def build_sample_ifc(output_path: Path) -> Path:
    output_path.parent.mkdir(parents=True, exist_ok=True)
    model = ifcopenshell.api.run("project.create_file", version="IFC4")

    project = ifcopenshell.api.run("root.create_entity", model, ifc_class="IfcProject", name="ACMV_Sample_Project")
    ifcopenshell.api.run("unit.assign_unit", model, length={"is_metric": True, "raw": "MILLIMETERS"})

    context = ifcopenshell.api.run("context.add_context", model, context_type="Model")
    body = ifcopenshell.api.run(
        "context.add_context",
        model,
        context_type="Model",
        context_identifier="Body",
        target_view="MODEL_VIEW",
        parent=context,
    )

    site = ifcopenshell.api.run("root.create_entity", model, ifc_class="IfcSite", name="Site_01")
    building = ifcopenshell.api.run("root.create_entity", model, ifc_class="IfcBuilding", name="Block_A")
    storey = ifcopenshell.api.run("root.create_entity", model, ifc_class="IfcBuildingStorey", name="Level_01")

    ifcopenshell.api.run("aggregate.assign_object", model, relating_object=project, products=[site])
    ifcopenshell.api.run("aggregate.assign_object", model, relating_object=site, products=[building])
    ifcopenshell.api.run("aggregate.assign_object", model, relating_object=building, products=[storey])

    # Architectural Wall (muted grey)
    _add_box_product(
        model, storey, body, "IfcWall", "Wall_North_01", (0.0, 0.0, 0.0), (6000.0, 200.0, 3000.0)
    )

    # Supply Air Duct + Diffuser
    sa_duct = _add_box_product(
        model, storey, body, "IfcDuctSegment", "SA_Main_Duct_01", (500.0, 1200.0, 2600.0), (4200.0, 400.0, 300.0), "RIGIDSEGMENT"
    )
    sa_diff = _add_box_product(
        model, storey, body, "IfcAirTerminal", "SAD_01", (2400.0, 1100.0, 2400.0), (600.0, 600.0, 150.0), "DIFFUSER"
    )
    sa_sys = ifcopenshell.api.run(
        "system.add_system", model, ifc_class="IfcDistributionSystem"
    )
    sa_sys.Name = "Supply Air (SA-01)"
    sa_sys.PredefinedType = "AIRCONDITIONING"
    ifcopenshell.api.run("system.assign_system", model, products=[sa_duct, sa_diff], system=sa_sys)

    # Return Air Duct
    ra_duct = _add_box_product(
        model, storey, body, "IfcDuctSegment", "RA_Main_Duct_01", (500.0, 2200.0, 2600.0), (4200.0, 400.0, 300.0), "RIGIDSEGMENT"
    )
    ra_sys = ifcopenshell.api.run(
        "system.add_system", model, ifc_class="IfcDistributionSystem"
    )
    ra_sys.Name = "Return Air (RA-01)"
    ra_sys.PredefinedType = "AIRCONDITIONING"
    ifcopenshell.api.run("system.assign_system", model, products=[ra_duct], system=ra_sys)

    # Chilled Water Supply Pipe
    chws_pipe = _add_box_product(
        model, storey, body, "IfcPipeSegment", "CHWS_Main_Pipe_01", (500.0, 3200.0, 2700.0), (4200.0, 120.0, 120.0), "RIGIDSEGMENT"
    )
    chws_sys = ifcopenshell.api.run(
        "system.add_system", model, ifc_class="IfcDistributionSystem"
    )
    chws_sys.Name = "Chilled Water Supply (CHWS-01)"
    chws_sys.PredefinedType = "CHILLEDWATER"
    ifcopenshell.api.run("system.assign_system", model, products=[chws_pipe], system=chws_sys)

    # ACMV Equipment (AHU)
    _add_box_product(
        model, storey, body, "IfcUnitaryEquipment", "AHU_L01_01", (4900.0, 1200.0, 0.0), (1400.0, 1200.0, 1500.0), "AIRHANDLER"
    )

    # Unclassified duct with tricky false-positive substrings ("RA" inside Radiator, "EA" inside Area)
    _add_box_product(
        model, storey, body, "IfcDuctSegment", "Radiator_Area_Duct_01", (500.0, 4000.0, 2600.0), (1500.0, 300.0, 250.0), "RIGIDSEGMENT"
    )

    model.write(str(output_path))
    return output_path


if __name__ == "__main__":
    argv = sys.argv[1:]
    if "--" in argv:
        argv = argv[argv.index("--") + 1 :]
    out = Path(argv[0]) if argv else Path(__file__).resolve().parent / "fixtures" / "sample_acmv.ifc"
    written = build_sample_ifc(out)
    print(f"Wrote sample IFC: {written}")
