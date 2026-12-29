"""FreeCAD GUI Workbench registration for AcmvDoc (ACMV Workbench).

Author: AcmvDoc contributors
"""

from __future__ import annotations

import os
from pathlib import Path
import FreeCAD  # type: ignore
import FreeCADGui  # type: ignore


class ACMVApplyColorsCommand:
    """Apply Singapore CP 83 ACMV colors, line widths, and Draft layers."""

    def GetResources(self):
        return {
            "MenuText": "Apply ACMV Colors",
            "ToolTip": (
                "Classify IFC-imported objects from config/acmv-doc-config.json, "
                "apply ACMV colors and line widths, mute Arch/Struct/Other MEP, "
                "and report unclassified elements."
            ),
        }

    def IsActive(self):
        return FreeCAD.ActiveDocument is not None

    def Activated(self):
        from PySide6 import QtWidgets  # type: ignore
        from acmv_doc.freecad_bridge import apply_acmv_styling_in_freecad

        config_path = None
        try:
            summary, config, _ = apply_acmv_styling_in_freecad(
                doc=FreeCAD.ActiveDocument,
                config_path=config_path,
                assign_layers=True,
            )
        except FileNotFoundError:
            selected, _ = QtWidgets.QFileDialog.getOpenFileName(
                None,
                "Select acmv-doc-config.json",
                str(Path.home()),
                "JSON Files (*.json)",
            )
            if not selected:
                return
            summary, config, _ = apply_acmv_styling_in_freecad(
                doc=FreeCAD.ActiveDocument,
                config_path=selected,
                assign_layers=True,
            )

        report = summary.format_text_report(config.source_path)
        FreeCAD.Console.PrintMessage(report + "\n")
        if summary.unclassified_count > 0:
            QtWidgets.QMessageBox.warning(None, "ACMV Styling Complete", report)
        else:
            QtWidgets.QMessageBox.information(None, "ACMV Styling Complete", report)


class ACMVExportDxfPdfCommand:
    """Export CP 83 layered DXF and Vector PDF from the styled FreeCAD model."""

    def GetResources(self):
        return {
            "MenuText": "Export CP 83 DXF + PDF",
            "ToolTip": (
                "Apply ACMV classification and export 2D plan DXF (CP 83 layers, "
                "ACI colors, lineweights) and Vector PDF."
            ),
        }

    def IsActive(self):
        return FreeCAD.ActiveDocument is not None

    def Activated(self):
        from PySide6 import QtWidgets  # type: ignore
        from acmv_doc.freecad_bridge import (
            apply_acmv_styling_in_freecad,
            export_classification_report_csv,
            export_cp83_dxf,
            export_cp83_vector_pdf,
        )

        out_dir = QtWidgets.QFileDialog.getExistingDirectory(
            None,
            "Select Output Folder for CP 83 DXF + Vector PDF",
            str(Path.home()),
        )
        if not out_dir:
            return

        summary, config, styled_pairs = apply_acmv_styling_in_freecad(
            doc=FreeCAD.ActiveDocument,
            assign_layers=True,
        )
        base_name = FreeCAD.ActiveDocument.Name or "ACMV_Plan"
        out = Path(out_dir)
        dxf_path = export_cp83_dxf(styled_pairs, out / f"{base_name}_CP83.dxf")
        pdf_path = export_cp83_vector_pdf(
            styled_pairs,
            out / f"{base_name}_CP83.pdf",
            title=f"{base_name} — {config.standard_reference}",
        )
        csv_path = export_classification_report_csv(
            summary, out / f"{base_name}_ACMV_Report.csv"
        )
        msg = (
            f"{summary.format_text_report(config.source_path)}\n\n"
            f"DXF: {dxf_path}\nPDF: {pdf_path}\nReport CSV: {csv_path}"
        )
        FreeCAD.Console.PrintMessage(msg + "\n")
        QtWidgets.QMessageBox.information(None, "ACMV CP 83 Export Complete", msg)


class ACMVWorkbench(FreeCADGui.Workbench):
    """ACMV Documentation Workbench for Singapore CP 83 styling & export."""

    MenuText = "ACMV"
    ToolTip = "Singapore CP 83 ACMV/MEP IFC styling and DXF/PDF export"

    def Initialize(self):
        FreeCADGui.addCommand("ACMV_ApplyColors", ACMVApplyColorsCommand())
        FreeCADGui.addCommand("ACMV_ExportDxfPdf", ACMVExportDxfPdfCommand())
        cmd_list = ["ACMV_ApplyColors", "ACMV_ExportDxfPdf"]
        self.appendToolbar("ACMV", cmd_list)
        self.appendMenu("ACMV", cmd_list)

    def GetClassName(self):
        return "Gui::PythonWorkbench"


FreeCADGui.addWorkbench(ACMVWorkbench())
