"""Bonsai / IfcOpenShell bridge for applying ACMV colors in Blender 5.3+.

Reads all color, ACI, lineweight, halftone, and CP 83 layer definitions at
runtime from ``config/acmv-doc-config.json`` via :mod:`.acmv_classifier`.
"""

from __future__ import annotations

import csv
from pathlib import Path
from typing import Any

from .acmv_classifier import (
    AcmvPresetConfig,
    ClassificationSummary,
    IfcElementInfo,
    StyleRule,
    classify_element,
    extract_relevant_pset_values,
    load_preset_config,
)


class BonsaiUnavailableError(RuntimeError):
    """Raised when Bonsai is not installed/enabled or no IFC model is loaded."""


def check_bonsai_status() -> tuple[bool, bool, str]:
    """Check whether Bonsai is installed and has an active IFC file open.

    Returns ``(bonsai_installed, ifc_loaded, human_message)``.
    """
    try:
        import bonsai.tool as bonsai_tool  # type: ignore
    except Exception:
        return (
            False,
            False,
            "Bonsai (IfcOpenShell) extension is not installed or not enabled in Blender. "
            "Install and enable 'Bonsai' via Edit > Preferences > Get Extensions, "
            "open an IFC file, and run Apply ACMV Colors again.",
        )

    try:
        ifc_file = bonsai_tool.Ifc.get()
    except Exception as exc:
        return (
            True,
            False,
            f"Bonsai is installed but its IFC session could not be read: {exc}",
        )

    if ifc_file is None:
        return (
            True,
            False,
            "Bonsai is enabled, but no IFC model is currently loaded. "
            "Open an IFC file with Bonsai (File > Open IFC Project) first.",
        )

    ifc_path = ""
    try:
        ifc_path = str(bonsai_tool.Ifc.get_path() or "")
    except Exception:
        ifc_path = ""
    label = Path(ifc_path).name if ifc_path else "Active Bonsai IFC model"
    return (True, True, f"Bonsai ready ({label})")


def extract_ifc_element_info(
    entity: Any,
    obj_name: str = "",
    source_file: str = "",
) -> IfcElementInfo:
    """Extract classification metadata from an IfcOpenShell entity."""
    import ifcopenshell.util.element as ifc_element  # type: ignore
    import ifcopenshell.util.system as ifc_system  # type: ignore

    ifc_class = entity.is_a() if hasattr(entity, "is_a") else ""
    predefined_type = ""
    try:
        predefined_type = str(ifc_element.get_predefined_type(entity) or "")
    except Exception:
        predefined_type = str(getattr(entity, "PredefinedType", "") or "")

    object_type = str(getattr(entity, "ObjectType", "") or "")
    name = str(getattr(entity, "Name", "") or obj_name or "")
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
        systems = ifc_system.get_element_systems(entity) or []
        for sys_ent in systems:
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
        psets = ifc_element.get_psets(entity)
        pset_values = extract_relevant_pset_values(psets)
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


def _get_or_create_material(bpy_mod: Any, rule: StyleRule, halftone_alpha: float) -> Any:
    mat_name = f"ACMV_{rule.cp83_layer}"
    mat = bpy_mod.data.materials.get(mat_name)
    if mat is None:
        mat = bpy_mod.data.materials.new(name=mat_name)

    alpha = halftone_alpha if rule.halftone else 1.0
    mat.diffuse_color = rule.rgb.as_float_rgba(alpha)

    if hasattr(mat, "use_nodes") and not mat.use_nodes:
        try:
            mat.use_nodes = True
        except Exception:
            pass

    node_tree = getattr(mat, "node_tree", None)
    if node_tree is not None:
        bsdf = None
        for node in node_tree.nodes:
            if node.type == "BSDF_PRINCIPLED":
                bsdf = node
                break
        if bsdf is not None:
            bsdf.inputs["Base Color"].default_value = rule.rgb.as_linear_rgba(alpha)
            if "Roughness" in bsdf.inputs:
                bsdf.inputs["Roughness"].default_value = 0.90 if rule.halftone else 0.45
            if "Alpha" in bsdf.inputs:
                bsdf.inputs["Alpha"].default_value = alpha

    mat["acmv_system_key"] = rule.key
    mat["acmv_display_name"] = rule.display_name
    mat["acmv_cp83_layer"] = rule.cp83_layer
    mat["acmv_aci_color"] = rule.aci_color
    mat["acmv_lineweight_mm"] = rule.lineweight_mm
    mat["acmv_halftone"] = rule.halftone
    mat["acmv_rgb_hex"] = rule.rgb.as_hex()
    return mat


def _apply_material_to_object(
    bpy_mod: Any,
    obj: Any,
    rule: StyleRule,
    reason: str,
    halftone_alpha: float,
    material_cache: dict[str, Any],
) -> None:
    alpha = halftone_alpha if rule.halftone else 1.0
    obj.color = rule.rgb.as_float_rgba(alpha)

    if getattr(obj, "data", None) is not None and hasattr(obj.data, "materials"):
        mat = material_cache.get(rule.cp83_layer)
        if mat is None:
            mat = _get_or_create_material(bpy_mod, rule, halftone_alpha)
            material_cache[rule.cp83_layer] = mat
        obj.data.materials.clear()
        obj.data.materials.append(mat)

    obj["acmv_status"] = "styled"
    obj["acmv_system_key"] = rule.key
    obj["acmv_display_name"] = rule.display_name
    obj["acmv_cp83_layer"] = rule.cp83_layer
    obj["acmv_aci_color"] = rule.aci_color
    obj["acmv_lineweight_mm"] = rule.lineweight_mm
    obj["acmv_halftone"] = rule.halftone
    obj["acmv_rgb_hex"] = rule.rgb.as_hex()
    obj["acmv_reason"] = reason


def apply_acmv_styling_in_blender(
    config_path: str | Path | None = None,
    halftone_alpha: float = 1.0,
    configure_viewport: bool = True,
) -> tuple[ClassificationSummary, AcmvPresetConfig]:
    """Classify and color Bonsai IFC objects in the active Blender scene.

    Unclassified elements are NEVER colored; they are counted and returned in
    :class:`ClassificationSummary`.
    """
    import bpy  # type: ignore

    installed, loaded, status_msg = check_bonsai_status()
    if not installed or not loaded:
        raise BonsaiUnavailableError(status_msg)

    import bonsai.tool as bonsai_tool  # type: ignore

    search_roots = [Path(__file__).resolve().parent]
    if bpy.data.filepath:
        search_roots.insert(0, Path(bpy.data.filepath).resolve().parent)

    config = load_preset_config(config_path=config_path, search_roots=search_roots)

    source_file = ""
    try:
        source_file = str(bonsai_tool.Ifc.get_path() or "")
    except Exception:
        source_file = ""

    summary = ClassificationSummary()
    material_cache: dict[str, Any] = {}

    for obj in list(bpy.context.scene.objects):
        try:
            entity = bonsai_tool.Ifc.get_entity(obj)
        except Exception:
            entity = None

        if entity is None:
            continue

        info = extract_ifc_element_info(entity, obj_name=obj.name, source_file=source_file)
        result = classify_element(info, config)
        summary.record(obj.name, info, result)

        if result.status == "styled" and result.style is not None:
            _apply_material_to_object(
                bpy,
                obj,
                result.style,
                result.reason,
                halftone_alpha,
                material_cache,
            )
        elif result.status == "unclassified":
            # Strictly do NOT color unknown/unclassified elements; only record audit metadata.
            obj["acmv_status"] = "unclassified"
            obj["acmv_reason"] = result.reason

    if configure_viewport and not bpy.app.background:
        for window in bpy.context.window_manager.windows:
            for area in window.screen.areas:
                if area.type == "VIEW_3D":
                    for space in area.spaces:
                        if space.type == "VIEW_3D":
                            space.shading.color_type = "MATERIAL"

    return summary, config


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


def export_bonsai_svg_css(config: AcmvPresetConfig, output_path: str | Path) -> Path:
    """Generate a Bonsai 2D drawing SVG CSS file driven by acmv-doc-config.json."""
    target = Path(output_path).expanduser().resolve()
    target.parent.mkdir(parents=True, exist_ok=True)
    lines = [
        "/* Auto-generated from acmv-doc-config.json — do not edit colors manually */",
        f"/* Standard: {config.standard_reference} */",
        "",
    ]
    for rule in config.all_rules():
        css_class = rule.cp83_layer.lower()
        opacity = "0.55" if rule.halftone else "1.0"
        lines.append(f"/* {rule.display_name} (ACI {rule.aci_color}) */")
        lines.append(f".{css_class} {{")
        lines.append(f"  stroke: {rule.rgb.as_hex()};")
        lines.append(f"  stroke-width: {rule.lineweight_mm:.2f}mm;")
        lines.append(f"  stroke-opacity: {opacity};")
        lines.append("  fill: none;")
        lines.append("}")
        lines.append("")
    target.write_text("\n".join(lines), encoding="utf-8")
    return target
