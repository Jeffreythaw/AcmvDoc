"""ACMV Documentation Styling — Blender 5.3+ Extension.

Applies Singapore CP 83 ACMV/MEP system colors from ``config/acmv-doc-config.json``
to IFC models opened via Bonsai, muting Architectural, Structural, and Non-ACMV
MEP elements in grey while leaving unclassified elements untouched and reported.
"""

from __future__ import annotations

from pathlib import Path

try:
    import bpy  # type: ignore
    from bpy.props import FloatProperty, IntProperty, StringProperty  # type: ignore
    from bpy.types import Operator, Panel, PropertyGroup  # type: ignore

    _HAS_BPY = True
except ImportError:  # pragma: no cover - allows pure-Python unit tests outside Blender
    bpy = None  # type: ignore
    _HAS_BPY = False

from .ifc_bridge import (
    BonsaiUnavailableError,
    apply_acmv_styling_in_blender,
    check_bonsai_status,
    export_bonsai_svg_css,
    export_classification_report_csv,
)


if _HAS_BPY:

    class AcmvDocProperties(PropertyGroup):
        config_path: StringProperty(
            name="Config JSON",
            description=(
                "Path to acmv-doc-config.json. Leave blank to auto-discover "
                "config/acmv-doc-config.json or ACMV_CONFIG_PATH."
            ),
            default="",
            subtype="FILE_PATH",
        )
        halftone_alpha: FloatProperty(
            name="Halftone Alpha",
            description="Opacity applied to halftone Arch/Struct/Other MEP materials (1.0 = solid muted grey)",
            default=1.0,
            min=0.15,
            max=1.0,
        )
        report_output_dir: StringProperty(
            name="Report Folder",
            description="Folder for exported CSV report and Bonsai SVG CSS stylesheet",
            default="//ACMV_Blender_Report",
            subtype="DIR_PATH",
        )
        last_styled_count: IntProperty(name="Styled", default=0)
        last_unclassified_count: IntProperty(name="Unclassified", default=0)
        last_report: StringProperty(name="Last Report", default="")


    class ACMV_OT_apply_colors(Operator):
        bl_idname = "acmv_doc.apply_colors"
        bl_label = "Apply ACMV Colors (Bonsai IFC)"
        bl_description = (
            "Classify Bonsai IFC elements using config/acmv-doc-config.json, color ACMV "
            "systems, mute Arch/Struct/Other MEP in grey, and report unclassified items"
        )
        bl_options = {"REGISTER", "UNDO"}

        def execute(self, context):
            props = context.scene.acmv_doc
            raw_cfg = bpy.path.abspath(props.config_path).strip() if props.config_path else None
            try:
                summary, config = apply_acmv_styling_in_blender(
                    config_path=raw_cfg or None,
                    halftone_alpha=props.halftone_alpha,
                    configure_viewport=True,
                )
            except BonsaiUnavailableError as exc:
                props.last_report = str(exc)
                self.report({"ERROR"}, str(exc))
                return {"CANCELLED"}
            except Exception as exc:
                props.last_report = f"Failed to apply ACMV colors: {exc}"
                self.report({"ERROR"}, f"ACMV failed: {exc}")
                return {"CANCELLED"}

            props.last_styled_count = summary.styled_total
            props.last_unclassified_count = summary.unclassified_count
            props.last_report = summary.format_text_report(config.source_path)

            level = "WARNING" if summary.unclassified_count > 0 else "INFO"
            self.report(
                {level},
                f"ACMV: styled {summary.styled_total} elements; "
                f"unclassified (left untouched): {summary.unclassified_count}. "
                f"Preset: {config.source_path.name}",
            )
            return {"FINISHED"}


    class ACMV_OT_export_report(Operator):
        bl_idname = "acmv_doc.export_report"
        bl_label = "Export Report + SVG CSS"
        bl_description = (
            "Re-run classification and export CP 83 CSV report and Bonsai SVG CSS "
            "directly from acmv-doc-config.json"
        )

        def execute(self, context):
            props = context.scene.acmv_doc
            raw_cfg = bpy.path.abspath(props.config_path).strip() if props.config_path else None
            try:
                summary, config = apply_acmv_styling_in_blender(
                    config_path=raw_cfg or None,
                    halftone_alpha=props.halftone_alpha,
                    configure_viewport=False,
                )
                out_dir = Path(bpy.path.abspath(props.report_output_dir)).expanduser()
                if not out_dir.is_absolute():
                    out_dir = Path.home() / "ACMV_Blender_Report"
                csv_path = export_classification_report_csv(
                    summary, out_dir / "ACMV_Blender_Report.csv"
                )
                css_path = export_bonsai_svg_css(
                    config, out_dir / "ACMV_CP83_Bonsai.css"
                )
            except BonsaiUnavailableError as exc:
                props.last_report = str(exc)
                self.report({"ERROR"}, str(exc))
                return {"CANCELLED"}
            except Exception as exc:
                self.report({"ERROR"}, f"Export failed: {exc}")
                return {"CANCELLED"}

            props.last_styled_count = summary.styled_total
            props.last_unclassified_count = summary.unclassified_count
            props.last_report = summary.format_text_report(config.source_path)
            self.report({"INFO"}, f"Exported {csv_path.name} and {css_path.name} to {out_dir}")
            return {"FINISHED"}


    class ACMV_PT_panel(Panel):
        bl_label = "ACMV Documentation"
        bl_idname = "ACMV_PT_panel"
        bl_space_type = "VIEW_3D"
        bl_region_type = "UI"
        bl_category = "ACMV"

        def draw(self, context):
            layout = self.layout
            props = context.scene.acmv_doc

            installed, loaded, status_msg = check_bonsai_status()
            status_box = layout.box()
            if not installed:
                status_box.label(text="Bonsai Not Installed", icon="ERROR")
                for chunk in _wrap_lines(status_msg, 38):
                    status_box.label(text=chunk)
            elif not loaded:
                status_box.label(text="No IFC Loaded in Bonsai", icon="INFO")
                for chunk in _wrap_lines(status_msg, 38):
                    status_box.label(text=chunk)
            else:
                status_box.label(text=status_msg, icon="CHECKMARK")

            layout.prop(props, "config_path")
            layout.prop(props, "halftone_alpha", slider=True)

            row = layout.row()
            row.scale_y = 1.3
            row.operator(ACMV_OT_apply_colors.bl_idname, icon="COLOR")

            layout.separator()
            layout.prop(props, "report_output_dir")
            layout.operator(ACMV_OT_export_report.bl_idname, icon="EXPORT")

            if props.last_report:
                report_box = layout.box()
                report_box.label(
                    text=f"Styled: {props.last_styled_count} | Unclassified: {props.last_unclassified_count}",
                    icon="WARNING_LARGE" if props.last_unclassified_count else "INFO",
                )
                for line in props.last_report.splitlines()[:12]:
                    report_box.label(text=line[:64])


    _CLASSES = (
        AcmvDocProperties,
        ACMV_OT_apply_colors,
        ACMV_OT_export_report,
        ACMV_PT_panel,
    )
else:
    _CLASSES = ()


def _wrap_lines(text: str, width: int) -> list[str]:
    words = text.split()
    lines: list[str] = []
    cur = ""
    for word in words:
        if len(cur) + len(word) + 1 <= width:
            cur = f"{cur} {word}".strip()
        else:
            if cur:
                lines.append(cur)
            cur = word
    if cur:
        lines.append(cur)
    return lines


def register():
    if not _HAS_BPY:
        return
    for cls in _CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Scene.acmv_doc = bpy.props.PointerProperty(type=AcmvDocProperties)


def unregister():
    if not _HAS_BPY:
        return
    if hasattr(bpy.types.Scene, "acmv_doc"):
        del bpy.types.Scene.acmv_doc
    for cls in reversed(_CLASSES):
        bpy.utils.unregister_class(cls)
