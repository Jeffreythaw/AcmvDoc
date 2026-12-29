"""End-to-end verification script run inside ``Blender --background``.

Loads ``tests/integrations/fixtures/sample_acmv.ifc`` in Bonsai, registers the
``acmv_doc`` extension in-memory (without touching user preferences), executes
the ``acmv_doc.apply_colors`` operator, and asserts every material/color/CP 83
layer assignment plus strict non-coloring of the unclassified duct.
"""

from __future__ import annotations

from pathlib import Path
import sys
import tempfile

import bpy  # type: ignore

REPO_ROOT = Path(__file__).resolve().parents[2]
BLENDER_ROOT = REPO_ROOT / "integrations" / "blender"
CONFIG_JSON = REPO_ROOT / "config" / "acmv-doc-config.json"
SAMPLE_IFC = REPO_ROOT / "tests" / "integrations" / "fixtures" / "sample_acmv.ifc"

if str(BLENDER_ROOT) not in sys.path:
    sys.path.insert(0, str(BLENDER_ROOT))

import acmv_doc  # noqa: E402
from acmv_doc.ifc_bridge import (  # noqa: E402
    export_bonsai_svg_css,
    export_classification_report_csv,
    apply_acmv_styling_in_blender,
)


def main() -> int:
    if not SAMPLE_IFC.is_file():
        raise FileNotFoundError(f"Sample IFC missing: {SAMPLE_IFC}")

    # Load the IFC project via Bonsai
    res = bpy.ops.bim.load_project(filepath=str(SAMPLE_IFC))
    if "FINISHED" not in res:
        raise RuntimeError(f"Bonsai failed to load sample IFC: {res}")

    # Register extension temporarily in memory (never writes user preferences)
    acmv_doc.register()
    try:
        bpy.context.scene.acmv_doc.config_path = str(CONFIG_JSON)
        op_res = bpy.ops.acmv_doc.apply_colors()
        if "FINISHED" not in op_res:
            raise RuntimeError(f"acmv_doc.apply_colors did not finish: {op_res}")

        props = bpy.context.scene.acmv_doc
        print("BLENDER_OPERATOR_REPORT:")
        print(props.last_report)

        assert props.last_styled_count == 6, f"Expected 6 styled objects, got {props.last_styled_count}"
        assert props.last_unclassified_count == 1, f"Expected 1 unclassified object, got {props.last_unclassified_count}"

        expected_layers = {
            "Wall_North_01": ("A-BASE-LINK", "#808080", True),
            "SA_Main_Duct_01": ("M-ACON-DUCT-SUPP", "#007FFF", False),
            "SAD_01": ("M-ACON-SUDF-DIFF", "#007CA5", False),
            "RA_Main_Duct_01": ("M-ACON-DUCT-RETN", "#CC0099", False),
            "CHWS_Main_Pipe_01": ("M-CWAT-CHWS", "#0000FF", False),
            "AHU_L01_01": ("M-ACON-EQPT-EQPT", "#000000", False),
        }

        found_expected: set[str] = set()
        found_unclassified = False

        for obj in bpy.context.scene.objects:
            for name_key, (exp_layer, exp_hex, exp_halftone) in expected_layers.items():
                if name_key in obj.name:
                    found_expected.add(name_key)
                    actual_layer = obj.get("acmv_cp83_layer")
                    actual_hex = obj.get("acmv_rgb_hex")
                    actual_ht = bool(obj.get("acmv_halftone"))
                    mat_names = [m.name for m in getattr(obj.data, "materials", []) if m]
                    assert actual_layer == exp_layer, f"{obj.name}: expected layer {exp_layer}, got {actual_layer}"
                    assert actual_hex == exp_hex, f"{obj.name}: expected hex {exp_hex}, got {actual_hex}"
                    assert actual_ht == exp_halftone, f"{obj.name}: expected halftone={exp_halftone}, got {actual_ht}"
                    assert f"ACMV_{exp_layer}" in mat_names, f"{obj.name}: material ACMV_{exp_layer} not assigned ({mat_names})"
                    print(f"VERIFIED_BLENDER_OBJ: {obj.name} -> {actual_layer} ({actual_hex}) mats={mat_names}")

            if "Radiator_Area_Duct_01" in obj.name:
                found_unclassified = True
                assert obj.get("acmv_status") == "unclassified", f"Expected unclassified on {obj.name}"
                assert obj.get("acmv_cp83_layer") is None, f"Unclassified object {obj.name} must NOT get a CP 83 layer"
                mat_names = [m.name for m in getattr(obj.data, "materials", []) if m]
                assert not any(m.startswith("ACMV_") for m in mat_names), (
                    f"Unclassified object {obj.name} must NOT receive an ACMV material: {mat_names}"
                )
                print(f"VERIFIED_BLENDER_UNCLASSIFIED: {obj.name} left uncolored (mats={mat_names})")

        assert found_expected == set(expected_layers.keys()), (
            f"Missing expected objects: {set(expected_layers.keys()) - found_expected}"
        )
        assert found_unclassified, "Radiator_Area_Duct_01 was not found in Blender scene"

        # Verify CSV & SVG CSS export helpers
        summary, cfg = apply_acmv_styling_in_blender(config_path=CONFIG_JSON, configure_viewport=False)
        with tempfile.TemporaryDirectory(prefix="acmv_blender_out_") as tmp:
            csv_p = export_classification_report_csv(summary, Path(tmp) / "report.csv")
            css_p = export_bonsai_svg_css(cfg, Path(tmp) / "cp83.css")
            assert csv_p.is_file() and csv_p.stat().st_size > 100
            assert css_p.is_file() and ".m-acon-duct-supp" in css_p.read_text(encoding="utf-8")
            print(f"VERIFIED_BLENDER_EXPORTS: csv={csv_p.stat().st_size}B css={css_p.stat().st_size}B")

    finally:
        acmv_doc.unregister()

    print("BLENDER_E2E_PASS")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
