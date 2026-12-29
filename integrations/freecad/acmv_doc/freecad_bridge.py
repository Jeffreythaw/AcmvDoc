"""FreeCAD 26.3+ bridge for ACMV IFC styling, CP 83 Draft layers, DXF & Vector PDF export.

Works in both FreeCAD GUI and headless ``freecadcmd``. Reads ALL colors, ACI
indices, lineweights, halftone flags, CP 83 layer names, and matching tokens
from ``config/acmv-doc-config.json`` via :mod:`.acmv_classifier`.
"""

from __future__ import annotations

import csv
import math
from pathlib import Path
from typing import Any, Sequence

from .acmv_classifier import (
    AcmvPresetConfig,
    ClassificationSummary,
    IfcElementInfo,
    StyleRule,
    classify_element,
    extract_relevant_pset_values,
    load_preset_config,
)


# Standard AutoCAD DXF lineweight enum values (hundredths of mm, group code 370)
_DXF_LINEWEIGHT_ENUM = (
    0,
    5,
    9,
    13,
    15,
    18,
    20,
    25,
    30,
    35,
    40,
    50,
    53,
    60,
    70,
    80,
    90,
    100,
    106,
    120,
    140,
    158,
    200,
    211,
)

# FreeCAD internal object types to skip when scanning a document
_SKIP_FREECAD_TYPES = frozenset(
    {
        "App::DocumentObjectGroup",
        "App::Origin",
        "App::Plane",
        "App::Line",
        "TechDraw::DrawPage",
        "TechDraw::DrawSVGTemplate",
        "TechDraw::DrawViewPart",
    }
)


def mm_to_dxf_lineweight(lineweight_mm: float) -> int:
    """Snap a mm lineweight (e.g. 0.35) to the nearest valid AutoCAD DXF 370 code (35)."""
    target = int(round(lineweight_mm * 100.0))
    return min(_DXF_LINEWEIGHT_ENUM, key=lambda v: abs(v - target))


def mm_to_viewport_line_width(lineweight_mm: float) -> float:
    """Convert ISO lineweight (mm) to a clear FreeCAD 3D viewport line width (px)."""
    return max(1.0, round(lineweight_mm * 8.0, 1))


def _is_draft_layer_or_container(obj: Any) -> bool:
    proxy = getattr(obj, "Proxy", None)
    proxy_type = getattr(proxy, "Type", "") if proxy is not None else ""
    if proxy_type in ("Layer", "LayerContainer"):
        return True
    if getattr(obj, "Name", "").startswith("ACMV_CP83_"):
        return True
    return False


def _extract_info_from_ifc_entity(
    entity: Any,
    fallback_label: str = "",
    source_file: str = "",
) -> IfcElementInfo:
    import ifcopenshell.util.element as ifc_element  # type: ignore
    import ifcopenshell.util.system as ifc_system  # type: ignore

    ifc_class = entity.is_a() if hasattr(entity, "is_a") else ""
    predefined_type = ""
    try:
        predefined_type = str(ifc_element.get_predefined_type(entity) or "")
    except Exception:
        predefined_type = str(getattr(entity, "PredefinedType", "") or "")

    object_type = str(getattr(entity, "ObjectType", "") or "")
    name = str(getattr(entity, "Name", "") or fallback_label or "")
    description = str(getattr(entity, "Description", "") or "")
    global_id = str(getattr(entity, "GlobalId", "") or "")

    try:
        type_obj = ifc_element.get_type(entity)
        if type_obj is not None:
            type_name = str(getattr(type_obj, "Name", "") or "")
            if type_name and type_name not in object_type:
                object_type = f"{object_type} {type_name}".strip()
            if not predefined_type or predefined_type.upper() == "NOTDEFINED":
                type_predef = str(getattr(type_obj, "PredefinedType", "") or "")
                if type_predef and type_predef.upper() != "NOTDEFINED":
                    predefined_type = type_predef
    except Exception:
        pass

    system_names: list[str] = []
    system_predefined_types: list[str] = []
    system_object_types: list[str] = []
    try:
        for sys_ent in ifc_system.get_element_systems(entity) or []:
            s_name = str(getattr(sys_ent, "Name", "") or "").strip()
            if s_name:
                system_names.append(s_name)
            s_predef = str(getattr(sys_ent, "PredefinedType", "") or "").strip()
            if s_predef and s_predef.upper() != "NOTDEFINED":
                system_predefined_types.append(s_predef)
            for attr in ("ObjectType", "Description", "LongName"):
                val = str(getattr(sys_ent, attr, "") or "").strip()
                if val:
                    system_object_types.append(val)
    except Exception:
        pass

    pset_values: tuple[str, ...] = ()
    try:
        pset_values = extract_relevant_pset_values(ifc_element.get_psets(entity))
    except Exception:
        pset_values = ()

    return IfcElementInfo(
        ifc_class=ifc_class,
        predefined_type=predefined_type,
        object_type=object_type,
        name=name,
        description=description,
        system_names=tuple(system_names),
        system_predefined_types=tuple(system_predefined_types),
        system_object_types=tuple(system_object_types),
        pset_values=pset_values,
        source_file=source_file,
        global_id=global_id,
    )


def _try_get_nativeifc_entity(obj: Any) -> tuple[Any | None, str]:
    try:
        from nativeifc import ifc_tools  # type: ignore
    except Exception:
        return None, ""

    try:
        entity = ifc_tools.get_ifc_element(obj)
    except Exception:
        entity = None

    if entity is None:
        return None, ""

    source_file = ""
    try:
        proj = ifc_tools.get_project(obj)
        if proj is not None and hasattr(proj, "IfcFilePath"):
            source_file = str(getattr(proj, "IfcFilePath", "") or "")
    except Exception:
        source_file = ""
    return entity, source_file


def extract_freecad_object_info(
    obj: Any,
    sidecar_ifc: Any | None = None,
    source_file: str = "",
) -> IfcElementInfo | None:
    """Extract IFC classification info from a FreeCAD NativeIFC or Arch/importIFC object."""
    if _is_draft_layer_or_container(obj):
        return None
    if getattr(obj, "TypeId", "") in _SKIP_FREECAD_TYPES:
        return None

    label = str(getattr(obj, "Label", "") or getattr(obj, "Name", "") or "")

    # 1. NativeIFC object path (FreeCAD 1.0+ / 26.3 BIM Workbench)
    entity, native_src = _try_get_nativeifc_entity(obj)
    if entity is not None:
        return _extract_info_from_ifc_entity(
            entity,
            fallback_label=label,
            source_file=native_src or source_file,
        )

    # 2. Sidecar ifcopenshell lookup by GlobalId (supports legacy importIFC objects)
    global_id = ""
    if hasattr(obj, "GlobalId"):
        global_id = str(getattr(obj, "GlobalId", "") or "")
    if not global_id and hasattr(obj, "IfcData") and isinstance(obj.IfcData, dict):
        global_id = str(obj.IfcData.get("IfcUID", "") or "")

    if sidecar_ifc is not None and global_id:
        try:
            ent = sidecar_ifc.by_guid(global_id)
            if ent is not None:
                return _extract_info_from_ifc_entity(
                    ent,
                    fallback_label=label,
                    source_file=source_file,
                )
        except Exception:
            pass

    # 3. Legacy Arch / importIFC object properties fallback
    ifc_class = ""
    for attr in ("Class", "IfcClass", "IfcType"):
        if hasattr(obj, attr):
            raw_cls = str(getattr(obj, attr, "") or "").strip()
            if raw_cls:
                ifc_class = raw_cls if raw_cls.startswith("Ifc") else f"Ifc{raw_cls.replace(' ', '')}"
                break

    if not ifc_class:
        return None

    predefined_type = str(getattr(obj, "PredefinedType", "") or "")
    object_type = str(getattr(obj, "ObjectType", "") or "")
    description = str(getattr(obj, "Description", "") or "")

    pset_values: list[str] = []
    if hasattr(obj, "IfcProperties") and isinstance(obj.IfcProperties, dict):
        for k, v in obj.IfcProperties.items():
            key_lower = str(k).lower()
            if any(frag in key_lower for frag in ("system", "service", "classification")):
                val_str = str(v)
                if ";;" in val_str:
                    val_str = val_str.split(";;")[-1]
                val_str = val_str.strip()
                if val_str:
                    pset_values.append(val_str)

    # Check parent groups/building parts for IfcSystem names
    system_names: list[str] = []
    for parent in getattr(obj, "InList", []) or []:
        p_cls = str(getattr(parent, "Class", "") or getattr(parent, "IfcType", "") or "")
        if "System" in p_cls:
            p_label = str(getattr(parent, "Label", "") or "").strip()
            if p_label:
                system_names.append(p_label)

    return IfcElementInfo(
        ifc_class=ifc_class,
        predefined_type=predefined_type,
        object_type=object_type,
        name=label,
        description=description,
        system_names=tuple(system_names),
        pset_values=tuple(pset_values),
        source_file=source_file,
        global_id=global_id,
    )


def _set_custom_prop(obj: Any, prop_type: str, prop_name: str, value: Any) -> None:
    try:
        if not hasattr(obj, prop_name):
            obj.addProperty(prop_type, prop_name, "ACMV", f"ACMV metadata: {prop_name}")
        setattr(obj, prop_name, value)
    except Exception:
        pass


def _ensure_draft_layer(doc: Any, rule: StyleRule, layer_cache: dict[str, Any]) -> Any | None:
    if rule.cp83_layer in layer_cache:
        return layer_cache[rule.cp83_layer]

    for existing in doc.Objects:
        if _is_draft_layer_or_container(existing) and getattr(existing, "Label", "") == rule.cp83_layer:
            layer_cache[rule.cp83_layer] = existing
            return existing

    try:
        import Draft  # type: ignore
        import FreeCAD  # type: ignore

        layer = Draft.make_layer(
            name=rule.cp83_layer,
            line_color=rule.rgb.as_float_rgb(),
            shape_color=rule.rgb.as_float_rgb(),
            line_width=mm_to_viewport_line_width(rule.lineweight_mm),
        )
        layer.Label = rule.cp83_layer
        _set_custom_prop(layer, "App::PropertyString", "ACMV_Cp83Layer", rule.cp83_layer)
        _set_custom_prop(layer, "App::PropertyInteger", "ACMV_AciColor", rule.aci_color)
        _set_custom_prop(layer, "App::PropertyFloat", "ACMV_LineweightMm", rule.lineweight_mm)
        if getattr(FreeCAD, "GuiUp", False) and getattr(layer, "ViewObject", None) is not None:
            vo = layer.ViewObject
            try:
                vo.LineColor = rule.rgb.as_float_rgb()
                vo.ShapeColor = rule.rgb.as_float_rgb()
                vo.LineWidth = mm_to_viewport_line_width(rule.lineweight_mm)
            except Exception:
                pass
        layer_cache[rule.cp83_layer] = layer
        return layer
    except Exception:
        return None


def _apply_style_to_freecad_object(
    doc: Any,
    obj: Any,
    rule: StyleRule,
    reason: str,
    layer_cache: dict[str, Any],
    assign_layers: bool = True,
) -> None:
    import FreeCAD  # type: ignore

    _set_custom_prop(obj, "App::PropertyString", "ACMV_Status", "styled")
    _set_custom_prop(obj, "App::PropertyString", "ACMV_SystemKey", rule.key)
    _set_custom_prop(obj, "App::PropertyString", "ACMV_DisplayName", rule.display_name)
    _set_custom_prop(obj, "App::PropertyString", "ACMV_Cp83Layer", rule.cp83_layer)
    _set_custom_prop(obj, "App::PropertyInteger", "ACMV_AciColor", rule.aci_color)
    _set_custom_prop(obj, "App::PropertyFloat", "ACMV_LineweightMm", rule.lineweight_mm)
    _set_custom_prop(obj, "App::PropertyString", "ACMV_RgbHex", rule.rgb.as_hex())
    _set_custom_prop(obj, "App::PropertyBool", "ACMV_Halftone", rule.halftone)
    _set_custom_prop(obj, "App::PropertyString", "ACMV_Reason", reason)

    if getattr(FreeCAD, "GuiUp", False) and getattr(obj, "ViewObject", None) is not None:
        vo = obj.ViewObject
        rgb = rule.rgb.as_float_rgb()
        lw = mm_to_viewport_line_width(rule.lineweight_mm)
        for attr, val in (("ShapeColor", rgb), ("LineColor", rgb), ("LineWidth", lw)):
            if hasattr(vo, attr):
                try:
                    setattr(vo, attr, val)
                except Exception:
                    pass
        # FreeCAD 1.0+ / 26.3 Material ShapeAppearance support
        if hasattr(vo, "ShapeAppearance"):
            try:
                mat = FreeCAD.Material()
                mat.DiffuseColor = rule.rgb.as_float_rgba(1.0)
                vo.ShapeAppearance = (mat,)
            except Exception:
                pass

    if assign_layers:
        layer = _ensure_draft_layer(doc, rule, layer_cache)
        if layer is not None and hasattr(layer, "Proxy") and hasattr(layer.Proxy, "addObject"):
            try:
                group_list = list(getattr(layer, "Group", []) or [])
                if obj not in group_list:
                    layer.Proxy.addObject(layer, obj)
            except Exception:
                pass


def apply_acmv_styling_in_freecad(
    doc: Any | None = None,
    config_path: str | Path | None = None,
    ifc_path: str | Path | None = None,
    assign_layers: bool = True,
) -> tuple[ClassificationSummary, AcmvPresetConfig, list[tuple[Any, StyleRule]]]:
    """Classify and style IFC-imported objects in a FreeCAD document.

    Unclassified elements are NEVER colored; their count and details are
    returned in :class:`ClassificationSummary`.
    """
    import FreeCAD  # type: ignore

    if doc is None:
        doc = FreeCAD.ActiveDocument
    if doc is None:
        raise RuntimeError("No active FreeCAD document. Open or import an IFC file first.")

    search_roots = [Path(__file__).resolve().parent]
    if getattr(doc, "FileName", ""):
        search_roots.insert(0, Path(doc.FileName).resolve().parent)

    config = load_preset_config(config_path=config_path, search_roots=search_roots)

    sidecar_ifc = None
    source_file = str(ifc_path) if ifc_path else ""
    if ifc_path:
        try:
            import ifcopenshell  # type: ignore

            sidecar_ifc = ifcopenshell.open(str(ifc_path))
        except Exception:
            sidecar_ifc = None

    summary = ClassificationSummary()
    layer_cache: dict[str, Any] = {}
    styled_pairs: list[tuple[Any, StyleRule]] = []

    for obj in list(doc.Objects):
        info = extract_freecad_object_info(obj, sidecar_ifc=sidecar_ifc, source_file=source_file)
        if info is None:
            continue

        label = str(getattr(obj, "Label", "") or getattr(obj, "Name", "") or "")
        result = classify_element(info, config)
        summary.record(label, info, result)

        if result.status == "styled" and result.style is not None:
            _apply_style_to_freecad_object(
                doc,
                obj,
                result.style,
                result.reason,
                layer_cache,
                assign_layers=assign_layers,
            )
            styled_pairs.append((obj, result.style))
        elif result.status == "unclassified":
            # Strictly do NOT color unknown/unclassified elements
            _set_custom_prop(obj, "App::PropertyString", "ACMV_Status", "unclassified")
            _set_custom_prop(obj, "App::PropertyString", "ACMV_Reason", result.reason)

    doc.recompute()
    return summary, config, styled_pairs


def _extract_plan_segments_for_object(
    obj: Any,
    direction: tuple[float, float, float] = (0.0, 0.0, 1.0),
) -> list[tuple[float, float, float, float]]:
    """Project a FreeCAD Part.Shape to 2D XY line segments using OpenCASCADE HLR."""
    import FreeCAD  # type: ignore
    import TechDraw  # type: ignore

    shape = getattr(obj, "Shape", None)
    if shape is None or shape.isNull():
        return []

    edges: list[Any] = []
    try:
        proj = TechDraw.projectEx(shape, FreeCAD.Vector(*direction))
        # Groups 0..4 are visible edges (hard, smooth, sewn, outline, iso)
        for group in proj[:5]:
            if group is not None and not group.isNull():
                edges.extend(list(group.Edges))
    except Exception:
        edges = []

    if not edges:
        try:
            edges = list(shape.Edges)
        except Exception:
            return []

    segments: list[tuple[float, float, float, float]] = []
    for edge in edges:
        try:
            curve_type = type(edge.Curve).__name__ if hasattr(edge, "Curve") else ""
            if "Line" in curve_type and len(edge.Vertexes) >= 2:
                p1 = edge.Vertexes[0].Point
                p2 = edge.Vertexes[-1].Point
                if math.hypot(p2.x - p1.x, p2.y - p1.y) > 1e-4:
                    segments.append((float(p1.x), float(p1.y), float(p2.x), float(p2.y)))
            else:
                pts = edge.discretize(Deflection=5.0)
                if len(pts) < 2:
                    pts = edge.discretize(Number=16)
                for p1, p2 in zip(pts, pts[1:]):
                    if math.hypot(p2.x - p1.x, p2.y - p1.y) > 1e-4:
                        segments.append((float(p1.x), float(p1.y), float(p2.x), float(p2.y)))
        except Exception:
            continue
    return segments


def collect_plan_geometry(
    styled_pairs: Sequence[tuple[Any, StyleRule]],
) -> list[tuple[StyleRule, list[tuple[float, float, float, float]]]]:
    """Collect 2D XY HLR projected segments grouped per styled object."""
    out: list[tuple[StyleRule, list[tuple[float, float, float, float]]]] = []
    for obj, rule in styled_pairs:
        segs = _extract_plan_segments_for_object(obj)
        if segs:
            out.append((rule, segs))
    return out


def export_cp83_dxf(
    styled_pairs: Sequence[tuple[Any, StyleRule]],
    output_path: str | Path,
) -> Path:
    """Export 2D XY plan DXF (AC1015 / R2000) with CP 83 layers, ACI colors & lineweights.

    All entities use BYLAYER color (62=256) and BYLAYER lineweight (370=-1),
    with each CP 83 layer's ACI color and lineweight derived directly from
    ``config/acmv-doc-config.json``.
    """
    target = Path(output_path).expanduser().resolve()
    target.parent.mkdir(parents=True, exist_ok=True)

    plan_items = collect_plan_geometry(styled_pairs)
    layers_by_name: dict[str, StyleRule] = {}
    for rule, _ in plan_items:
        layers_by_name[rule.cp83_layer] = rule

    # Sort halftone background layers first, foreground ACMV layers second
    ordered_items = sorted(plan_items, key=lambda pair: (not pair[0].halftone, pair[0].cp83_layer))

    dxf: list[str] = []

    def _pair(code: int, value: Any) -> None:
        dxf.append(str(code))
        dxf.append(str(value))

    # HEADER (R2000 / AC1015, Millimeters)
    _pair(0, "SECTION")
    _pair(2, "HEADER")
    _pair(9, "$ACADVER")
    _pair(1, "AC1015")
    _pair(9, "$INSUNITS")
    _pair(70, 4)  # Millimeters
    _pair(9, "$LWDISPLAY")
    _pair(290, 1)
    _pair(0, "ENDSEC")

    # TABLES -> LTYPE + LAYER
    _pair(0, "SECTION")
    _pair(2, "TABLES")

    # LTYPE table
    _pair(0, "TABLE")
    _pair(2, "LTYPE")
    _pair(5, "5")
    _pair(100, "AcDbSymbolTable")
    _pair(70, 1)
    _pair(0, "LTYPE")
    _pair(5, "14")
    _pair(100, "AcDbSymbolTableRecord")
    _pair(100, "AcDbLinetypeTableRecord")
    _pair(2, "CONTINUOUS")
    _pair(70, 0)
    _pair(3, "Solid line")
    _pair(72, 65)
    _pair(73, 0)
    _pair(40, 0.0)
    _pair(0, "ENDTAB")

    # LAYER table
    _pair(0, "TABLE")
    _pair(2, "LAYER")
    _pair(5, "2")
    _pair(100, "AcDbSymbolTable")
    _pair(70, 1 + len(layers_by_name))

    # Layer 0
    _pair(0, "LAYER")
    _pair(5, "10")
    _pair(100, "AcDbSymbolTableRecord")
    _pair(100, "AcDbLayerTableRecord")
    _pair(2, "0")
    _pair(70, 0)
    _pair(62, 7)
    _pair(6, "CONTINUOUS")
    _pair(370, 25)

    handle_id = 0x100
    for layer_name in sorted(layers_by_name.keys()):
        rule = layers_by_name[layer_name]
        handle_id += 1
        _pair(0, "LAYER")
        _pair(5, f"{handle_id:X}")
        _pair(100, "AcDbSymbolTableRecord")
        _pair(100, "AcDbLayerTableRecord")
        _pair(2, layer_name)
        _pair(70, 0)
        _pair(62, rule.aci_color)
        _pair(6, "CONTINUOUS")
        _pair(370, mm_to_dxf_lineweight(rule.lineweight_mm))

    _pair(0, "ENDTAB")
    _pair(0, "ENDSEC")

    # ENTITIES
    _pair(0, "SECTION")
    _pair(2, "ENTITIES")
    for rule, segments in ordered_items:
        for x1, y1, x2, y2 in segments:
            handle_id += 1
            _pair(0, "LINE")
            _pair(5, f"{handle_id:X}")
            _pair(100, "AcDbEntity")
            _pair(8, rule.cp83_layer)
            _pair(62, 256)  # BYLAYER
            _pair(370, -1)  # BYLAYER
            _pair(100, "AcDbLine")
            _pair(10, f"{x1:.4f}")
            _pair(20, f"{y1:.4f}")
            _pair(30, "0.0")
            _pair(11, f"{x2:.4f}")
            _pair(21, f"{y2:.4f}")
            _pair(31, "0.0")
    _pair(0, "ENDSEC")
    _pair(0, "EOF")

    target.write_text("\n".join(dxf) + "\n", encoding="utf-8")
    return target


def _pdf_escape(text: str) -> str:
    return text.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)")


def export_cp83_vector_pdf(
    styled_pairs: Sequence[tuple[Any, StyleRule]],
    output_path: str | Path,
    title: str = "ACMV CP 83 Plan View",
) -> Path:
    """Export a crisp 2D Vector PDF (A3 landscape) with exact RGB colors & ISO mm lineweights.

    Works identically in headless ``freecadcmd`` and FreeCAD GUI without any
    external PDF library or display server. Halftone background layers are drawn
    underneath ACMV foreground layers.
    """
    target = Path(output_path).expanduser().resolve()
    target.parent.mkdir(parents=True, exist_ok=True)

    plan_items = collect_plan_geometry(styled_pairs)

    # A3 landscape in PDF points (1 mm = 72 / 25.4 pt)
    pt_per_mm = 72.0 / 25.4
    page_w = 420.0 * pt_per_mm
    page_h = 297.0 * pt_per_mm
    margin = 18.0 * pt_per_mm
    legend_h = 34.0 * pt_per_mm

    draw_x0 = margin
    draw_y0 = margin + legend_h
    draw_w = page_w - 2.0 * margin
    draw_h = page_h - 2.0 * margin - legend_h - 14.0

    # Compute world extents
    xs: list[float] = []
    ys: list[float] = []
    for _, segs in plan_items:
        for x1, y1, x2, y2 in segs:
            xs.extend((x1, x2))
            ys.extend((y1, y2))

    if xs and ys:
        min_x, max_x = min(xs), max(xs)
        min_y, max_y = min(ys), max(ys)
    else:
        min_x, max_x, min_y, max_y = 0.0, 1000.0, 0.0, 1000.0

    span_x = max(max_x - min_x, 1.0)
    span_y = max(max_y - min_y, 1.0)
    scale = min(draw_w / span_x, draw_h / span_y) * 0.94
    offset_x = draw_x0 + (draw_w - span_x * scale) * 0.5
    offset_y = draw_y0 + (draw_h - span_y * scale) * 0.5

    def _tx(x: float) -> float:
        return offset_x + (x - min_x) * scale

    def _ty(y: float) -> float:
        return offset_y + (y - min_y) * scale

    # Halftone background first, ACMV systems on top
    ordered_items = sorted(plan_items, key=lambda pair: (not pair[0].halftone, pair[0].cp83_layer))

    ops: list[str] = [
        "1 J 1 j",  # Round line cap & join for crisp CAD corners
        # Outer frame
        "0.25 0.25 0.25 RG 0.5 w",
        f"{margin:.2f} {margin:.2f} {page_w - 2 * margin:.2f} {page_h - 2 * margin:.2f} re S",
        # Title header
        "BT /F1 11 Tf 0 0 0 rg",
        f"{margin + 6:.2f} {page_h - margin - 12:.2f} Td ({_pdf_escape(title)}) Tj ET",
    ]

    # Geometry strokes
    for rule, segs in ordered_items:
        r, g, b = rule.rgb.as_float_rgb()
        lw_pt = max(0.15, rule.lineweight_mm * pt_per_mm)
        ops.append(f"{r:.4f} {g:.4f} {b:.4f} RG {lw_pt:.3f} w")
        for x1, y1, x2, y2 in segs:
            ops.append(f"{_tx(x1):.2f} {_ty(y1):.2f} m {_tx(x2):.2f} {_ty(y2):.2f} l S")

    # Legend separator & swatches
    legend_top = margin + legend_h - 4.0
    ops.append("0.6 0.6 0.6 RG 0.4 w")
    ops.append(f"{margin:.2f} {legend_top:.2f} m {page_w - margin:.2f} {legend_top:.2f} l S")

    unique_rules: list[StyleRule] = []
    seen_layers: set[str] = set()
    for rule, _ in ordered_items:
        if rule.cp83_layer not in seen_layers:
            seen_layers.add(rule.cp83_layer)
            unique_rules.append(rule)

    col_w = (page_w - 2.0 * margin - 12.0) / 4.0
    for idx, rule in enumerate(unique_rules[:12]):
        col = idx % 4
        row = idx // 4
        lx = margin + 8.0 + col * col_w
        ly = legend_top - 14.0 - row * 22.0
        r, g, b = rule.rgb.as_float_rgb()
        lw_pt = max(0.4, rule.lineweight_mm * pt_per_mm)
        ops.append(f"{r:.4f} {g:.4f} {b:.4f} RG {lw_pt:.3f} w")
        ops.append(f"{lx:.2f} {ly + 3:.2f} m {lx + 18:.2f} {ly + 3:.2f} l S")
        label = f"{rule.cp83_layer} (ACI {rule.aci_color}, {rule.lineweight_mm:.2f}mm)"
        ops.append("BT /F1 7.5 Tf 0.1 0.1 0.1 rg")
        ops.append(f"{lx + 22:.2f} {ly:.2f} Td ({_pdf_escape(label)}) Tj ET")

    stream_bytes = ("\n".join(ops) + "\n").encode("latin-1", errors="replace")

    objects: list[bytes] = [
        b"1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
        b"2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
        (
            f"3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {page_w:.2f} {page_h:.2f}] "
            f"/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>\nendobj\n"
        ).encode("ascii"),
        b"4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
        (
            f"5 0 obj\n<< /Length {len(stream_bytes)} >>\nstream\n".encode("ascii")
            + stream_bytes
            + b"endstream\nendobj\n"
        ),
    ]

    pdf = bytearray(b"%PDF-1.4\n%\xe2\xe3\xcf\xd3\n")
    offsets: list[int] = [0]
    for obj_bytes in objects:
        offsets.append(len(pdf))
        pdf.extend(obj_bytes)

    xref_pos = len(pdf)
    pdf.extend(f"xref\n0 {len(objects) + 1}\n".encode("ascii"))
    pdf.extend(b"0000000000 65535 f \n")
    for off in offsets[1:]:
        pdf.extend(f"{off:010d} 00000 n \n".encode("ascii"))
    pdf.extend(
        (
            f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\n"
            f"startxref\n{xref_pos}\n%%EOF\n"
        ).encode("ascii")
    )

    target.write_bytes(bytes(pdf))
    return target


def export_classification_report_csv(
    summary: ClassificationSummary,
    output_path: str | Path,
) -> Path:
    """Write a CSV breakdown of styled CP 83 layers and unclassified elements."""
    target = Path(output_path).expanduser().resolve()
    target.parent.mkdir(parents=True, exist_ok=True)
    with target.open("w", encoding="utf-8", newline="") as fh:
        writer = csv.writer(fh)
        writer.writerow(
            [
                "Category",
                "Key",
                "DisplayName",
                "CP83Layer",
                "ACI",
                "RGB",
                "LineweightMm",
                "Halftone",
                "Count",
                "Notes",
            ]
        )
        for key, count in sorted(summary.counts_by_key.items()):
            rule = summary.rules_by_key[key]
            writer.writerow(
                [
                    "Styled",
                    rule.key,
                    rule.display_name,
                    rule.cp83_layer,
                    rule.aci_color,
                    f"{rule.rgb.r},{rule.rgb.g},{rule.rgb.b}",
                    f"{rule.lineweight_mm:.2f}",
                    "Yes" if rule.halftone else "No",
                    count,
                    rule.notes,
                ]
            )
        for item in summary.unclassified_items:
            writer.writerow(
                [
                    "Unclassified",
                    "",
                    item["label"],
                    "",
                    "",
                    "",
                    "",
                    "",
                    1,
                    f"{item['ifc_class']}: {item['reason']}",
                ]
            )
    return target
