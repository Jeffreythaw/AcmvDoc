"""End-to-end verification script run inside ``freecadcmd``.

Imports ``tests/integrations/fixtures/sample_acmv.ifc`` into a fresh FreeCAD
document, runs ``apply_acmv_styling_in_freecad``, verifies every styled object
and Draft CP 83 layer, verifies the unclassified duct is untouched, and exports
and validates the CP 83 DXF and Vector PDF outputs.
"""

from __future__ import annotations

from pathlib import Path
import sys
import tempfile

import FreeCAD  # type: ignore

REPO_ROOT = Path(__file__).resolve().parents[2]
FREECAD_ROOT = REPO_ROOT / "integrations" / "freecad"
CONFIG_JSON = REPO_ROOT / "config" / "acmv-doc-config.json"
SAMPLE_IFC = REPO_ROOT / "tests" / "integrations" / "fixtures" / "sample_acmv.ifc"

if str(FREECAD_ROOT) not in sys.path:
    sys.path.insert(0, str(FREECAD_ROOT))

from acmv_doc.freecad_bridge import (  # noqa: E402
    apply_acmv_styling_in_freecad,
    export_classification_report_csv,
    export_cp83_dxf,
    export_cp83_vector_pdf,
)


def _import_ifc_into_doc(doc, ifc_path: Path) -> str:
    # Prefer NativeIFC (FreeCAD 26.3 BIM default); fall back to legacy importIFC if needed
    try:
        from nativeifc import ifc_import, ifc_tools  # type: ignore

        ifc_import.insert(str(ifc_path), doc.Name, strategy=0, shapemode=0, silent=True)
        # Expand spatial containers in headless mode so child elements become document objects
        for _ in range(4):
            expanded = False
            for obj in list(doc.Objects):
                try:
                    if ifc_tools.can_expand(obj):
                        ifc_tools.create_children(obj, recursive=True)
                        expanded = True
                except Exception:
                    continue
            if not expanded:
                break
        doc.recompute()
        # Check if physical elements were expanded
        labels = [getattr(o, "Label", "") for o in doc.Objects]
        if any("SA_Main_Duct_01" in lbl for lbl in labels):
            return "nativeifc"
    except Exception as exc:
        print(f"NativeIFC import note: {exc}")

    # Clean document and use importers.importIFC
    for obj in list(doc.Objects):
        doc.removeObject(obj.Name)
    from importers import importIFC  # type: ignore

    importIFC.insert(str(ifc_path), doc.Name)
    doc.recompute()
    return "importIFC"


def main() -> int:
    if not SAMPLE_IFC.is_file():
        raise FileNotFoundError(f"Sample IFC missing: {SAMPLE_IFC}")

    doc = FreeCAD.newDocument("ACMV_E2E_Test")
    try:
        import_mode = _import_ifc_into_doc(doc, SAMPLE_IFC)
        print(f"FREECAD_IMPORT_MODE: {import_mode} (objects={len(doc.Objects)})")

        summary, cfg, styled_pairs = apply_acmv_styling_in_freecad(
            doc=doc,
            config_path=CONFIG_JSON,
            ifc_path=SAMPLE_IFC,
            assign_layers=True,
        )
        print("FREECAD_REPORT:")
        print(summary.format_text_report(cfg.source_path))

        assert summary.styled_total == 6, f"Expected 6 styled objects, got {summary.styled_total}"
        assert summary.unclassified_count == 1, f"Expected 1 unclassified object, got {summary.unclassified_count}"

        expected = {
            "Wall_North_01": ("A-BASE-LINK", 8, "#808080", 0.09, True),
            "SA_Main_Duct_01": ("M-ACON-DUCT-SUPP", 150, "#007FFF", 0.35, False),
            "SAD_01": ("M-ACON-SUDF-DIFF", 140, "#007CA5", 0.25, False),
            "RA_Main_Duct_01": ("M-ACON-DUCT-RETN", 210, "#CC0099", 0.35, False),
            "CHWS_Main_Pipe_01": ("M-CWAT-CHWS", 5, "#0000FF", 0.35, False),
            "AHU_L01_01": ("M-ACON-EQPT-EQPT", 7, "#000000", 0.50, False),
        }

        found_expected: set[str] = set()
        found_unclassified = False

        for obj in doc.Objects:
            lbl = getattr(obj, "Label", "")
            for name_key, (exp_layer, exp_aci, exp_hex, exp_lw, exp_ht) in expected.items():
                if lbl == name_key:
                    found_expected.add(name_key)
                    assert getattr(obj, "ACMV_Cp83Layer", None) == exp_layer
                    assert getattr(obj, "ACMV_AciColor", None) == exp_aci
                    assert getattr(obj, "ACMV_RgbHex", None) == exp_hex
                    assert abs(float(getattr(obj, "ACMV_LineweightMm", 0.0)) - exp_lw) < 1e-4
                    assert bool(getattr(obj, "ACMV_Halftone", None)) == exp_ht
                    print(
                        f"VERIFIED_FREECAD_OBJ: {lbl} -> {exp_layer} ACI={exp_aci} "
                        f"RGB={exp_hex} LW={exp_lw:.2f}mm"
                    )

            if lbl == "Radiator_Area_Duct_01":
                found_unclassified = True
                assert getattr(obj, "ACMV_Status", None) == "unclassified"
                assert not hasattr(obj, "ACMV_Cp83Layer")
                print(f"VERIFIED_FREECAD_UNCLASSIFIED: {lbl} left uncolored")

        assert found_expected == set(expected.keys()), (
            f"Missing expected FreeCAD objects: {set(expected.keys()) - found_expected}"
        )
        assert found_unclassified, "Radiator_Area_Duct_01 not found in FreeCAD doc"

        # Verify Draft CP 83 layers exist in document
        layer_labels = {getattr(o, "Label", "") for o in doc.Objects}
        for exp_layer, *_ in expected.values():
            assert exp_layer in layer_labels, f"Draft layer {exp_layer} missing from document"

        # Export CP 83 DXF, Vector PDF, and CSV report into temp dir and verify contents
        with tempfile.TemporaryDirectory(prefix="acmv_freecad_out_") as tmp:
            out_dir = Path(tmp)
            dxf_path = export_cp83_dxf(styled_pairs, out_dir / "sample_acmv_CP83.dxf")
            pdf_path = export_cp83_vector_pdf(styled_pairs, out_dir / "sample_acmv_CP83.pdf")
            csv_path = export_classification_report_csv(summary, out_dir / "sample_acmv_report.csv")

            dxf_text = dxf_path.read_text(encoding="utf-8")
            assert "AC1015" in dxf_text
            assert "\nLINE\n" in dxf_text, "DXF contains no projected LINE entities"
            for exp_layer, exp_aci, _, exp_lw, _ in expected.values():
                assert f"\n2\n{exp_layer}\n" in dxf_text, f"DXF LAYER table missing {exp_layer}"
                assert f"\n8\n{exp_layer}\n" in dxf_text, f"DXF ENTITIES missing lines on {exp_layer}"
                assert f"\n62\n{exp_aci}\n" in dxf_text, f"DXF missing ACI {exp_aci}"

            pdf_bytes = pdf_path.read_bytes()
            assert pdf_bytes.startswith(b"%PDF-1.4")
            assert b"M-ACON-DUCT-SUPP" in pdf_bytes
            assert b"M-ACON-DUCT-RETN" in pdf_bytes
            assert b"M-CWAT-CHWS" in pdf_bytes
            assert b"A-BASE-LINK" in pdf_bytes
            assert csv_path.is_file() and csv_path.stat().st_size > 100

            print(
                f"VERIFIED_FREECAD_EXPORTS: dxf={dxf_path.stat().st_size}B "
                f"pdf={pdf_path.stat().st_size}B csv={csv_path.stat().st_size}B"
            )
    finally:
        FreeCAD.closeDocument(doc.Name)

    print("FREECAD_E2E_PASS")
    return 0


if __name__ in ("__main__", "run_freecad_e2e"):
    rc = main()
    if rc != 0:
        raise SystemExit(rc)
