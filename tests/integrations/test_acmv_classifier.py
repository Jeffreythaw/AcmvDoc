"""Pure-Python unit tests for AcmvDoc Blender & FreeCAD integrations.

Runs without Blender, Bonsai, FreeCAD, or IfcOpenShell installed.
"""

from __future__ import annotations

import csv
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

REPO_ROOT = Path(__file__).resolve().parents[2]
CONFIG_JSON = REPO_ROOT / "config" / "acmv-doc-config.json"
CTB_CSV = REPO_ROOT / "config" / "CTB_Mapping_Guide.csv"
BLENDER_PKG_ROOT = REPO_ROOT / "integrations" / "blender"
FREECAD_PKG_ROOT = REPO_ROOT / "integrations" / "freecad"

if str(BLENDER_PKG_ROOT) not in sys.path:
    sys.path.insert(0, str(BLENDER_PKG_ROOT))

from acmv_doc import acmv_classifier as clf  # noqa: E402
from acmv_doc import ifc_bridge as blender_bridge  # noqa: E402


class AcmvPresetLoaderTests(unittest.TestCase):
    def test_loads_single_source_config_and_matches_ctb_csv(self) -> None:
        config = clf.load_preset_config(CONFIG_JSON)
        self.assertEqual(config.source_path, CONFIG_JSON.resolve())
        self.assertEqual(config.template_name, "ACMV_Documentation")

        rules_by_layer = {rule.cp83_layer: rule for rule in config.all_rules()}

        with CTB_CSV.open("r", encoding="utf-8", newline="") as fh:
            rows = list(csv.DictReader(fh))

        self.assertGreaterEqual(len(rows), 15)
        for row in rows:
            layer = row["CP 83 Layer Name"].strip()
            self.assertIn(layer, rules_by_layer, f"Layer {layer} missing from JSON rules")
            rule = rules_by_layer[layer]
            self.assertEqual(rule.aci_color, int(row["ACI Color ID"]))
            expected_rgb = tuple(int(p.strip()) for p in row["RGB"].split(","))
            self.assertEqual((rule.rgb.r, rule.rgb.g, rule.rgb.b), expected_rgb)
            self.assertAlmostEqual(rule.lineweight_mm, float(row["CTB Lineweight (mm)"]), places=2)
            self.assertEqual(rule.halftone, row["Halftone"].strip().lower() == "yes")

    def test_colors_are_driven_by_json_not_hardcoded(self) -> None:
        raw = json.loads(CONFIG_JSON.read_text(encoding="utf-8"))
        for sys_item in raw["AcmvSystems"]:
            if sys_item["Key"] == "SupplyAir":
                sys_item["Rgb"] = {"R": 12, "G": 34, "B": 56}
                sys_item["AciColor"] = 99
                sys_item["LineweightMm"] = 0.70

        with tempfile.TemporaryDirectory() as tmp:
            custom_json = Path(tmp) / "acmv-doc-config.json"
            custom_json.write_text(json.dumps(raw), encoding="utf-8")
            custom_cfg = clf.load_preset_config(custom_json)

        res = clf.classify_element(
            clf.IfcElementInfo(ifc_class="IfcDuctSegment", system_names=("Supply Air",)),
            custom_cfg,
        )
        self.assertEqual(res.status, "styled")
        assert res.style is not None
        self.assertEqual((res.style.rgb.r, res.style.rgb.g, res.style.rgb.b), (12, 34, 56))
        self.assertEqual(res.style.aci_color, 99)
        self.assertAlmostEqual(res.style.lineweight_mm, 0.70)


class WholeTokenMatchingTests(unittest.TestCase):
    def test_short_codes_do_not_match_inside_other_words(self) -> None:
        false_positives = [
            ("Radiator", "RA"),
            ("Drain", "RA"),
            ("Transfer Grille", "RA"),
            ("Frame", "RA"),
            ("Spray Chamber", "RA"),
            ("Area", "EA"),
            ("Header", "EA"),
            ("Beam", "EA"),
            ("Steam Pipe", "EA"),
            ("Heat Exchanger", "EA"),
            ("Clean Room", "EA"),
            ("SCDF Requirement", "CD"),
            ("ABCD Pipe", "CD"),
            ("LCD Panel", "CD"),
            ("CD123", "CD"),
            ("Sanitary Pipe", "SA"),
            ("Safety Valve", "SA"),
            ("USA Standard", "SA"),
            ("Fan Coil", "FA"),
            ("Facade", "FA"),
            ("Load Center", "OA"),
            ("Board", "OA"),
            ("ACMV System", "MV"),
        ]
        for text, token in false_positives:
            with self.subTest(text=text, token=token):
                self.assertFalse(
                    clf.match_whole_token(text, token),
                    f"Short token {token!r} must NOT match inside {text!r}",
                )

    def test_short_codes_and_phrases_match_whole_tokens(self) -> None:
        true_positives = [
            ("RA", "RA"),
            ("RA-01", "RA"),
            ("L01_RA_Duct", "RA"),
            ("Return Air (RA)", "RA"),
            ("L2/RA/03", "RA"),
            ("EA-Toilet-01", "EA"),
            ("Toilet_EA", "EA"),
            ("CD-25mm", "CD"),
            ("AHU_CD", "CD"),
            ("SA-Main-01", "SA"),
            ("SupplyAir", "Supply Air"),
            ("Supply_Air_L01", "Supply Air"),
            ("Supply-Air", "Supply Air"),
            ("ChilledWaterSupply", "Chilled Water Supply"),
            ("CHWS-DN100", "CHWS"),
            ("MV-Shaft-01", "MV"),
        ]
        for text, token in true_positives:
            with self.subTest(text=text, token=token):
                self.assertTrue(
                    clf.match_whole_token(text, token),
                    f"Token {token!r} SHOULD match {text!r}",
                )


class ElementClassificationTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.config = clf.load_preset_config(CONFIG_JSON)

    def test_acmv_duct_systems_and_priority(self) -> None:
        cases = [
            (
                clf.IfcElementInfo(ifc_class="IfcDuctSegment", system_names=("SA-01",)),
                "SupplyAir",
                "M-ACON-DUCT-SUPP",
            ),
            (
                clf.IfcElementInfo(ifc_class="IfcDuctSegment", system_names=("RA-L01",)),
                "ReturnAir",
                "M-ACON-DUCT-RETN",
            ),
            (
                clf.IfcElementInfo(
                    ifc_class="IfcDuctSegment",
                    system_names=("Toilet Exhaust",),
                    system_predefined_types=("EXHAUST",),
                ),
                "ExhaustAir",
                "M-ACON-DUCT-EXHT",
            ),
            (
                # Fresh Air takes priority over generic Supply wording
                clf.IfcElementInfo(
                    ifc_class="IfcDuctSegment",
                    system_names=("Fresh Air Supply",),
                ),
                "FreshAir",
                "M-ACON-DUCT-FRSH",
            ),
            (
                # Smoke Control takes priority over Exhaust PredefinedType
                clf.IfcElementInfo(
                    ifc_class="IfcDuctSegment",
                    system_names=("Smoke Exhaust Duct",),
                    system_predefined_types=("EXHAUST",),
                ),
                "SmokeControl",
                "M-MEVS-SMOK-SMOK",
            ),
            (
                clf.IfcElementInfo(
                    ifc_class="IfcDuctSegment",
                    system_names=("MV-Shaft-01",),
                ),
                "MechVentStructure",
                "M-MEVS-STRC-STRC",
            ),
        ]
        for info, expected_key, expected_layer in cases:
            with self.subTest(expected_key=expected_key):
                res = clf.classify_element(info, self.config)
                self.assertEqual(res.status, "styled")
                assert res.style is not None
                self.assertEqual(res.style.key, expected_key)
                self.assertEqual(res.style.cp83_layer, expected_layer)

    def test_air_terminals_split_supply_vs_return_diffusers(self) -> None:
        sad = clf.classify_element(
            clf.IfcElementInfo(
                ifc_class="IfcAirTerminal",
                predefined_type="DIFFUSER",
                system_names=("Supply Air",),
            ),
            self.config,
        )
        self.assertEqual(sad.status, "styled")
        assert sad.style is not None
        self.assertEqual(sad.style.key, "SupplyDiffusers")
        self.assertEqual(sad.style.cp83_layer, "M-ACON-SUDF-DIFF")

        rag = clf.classify_element(
            clf.IfcElementInfo(
                ifc_class="IfcAirTerminal",
                predefined_type="GRILLE",
                system_names=("Return Air",),
            ),
            self.config,
        )
        self.assertEqual(rag.status, "styled")
        assert rag.style is not None
        self.assertEqual(rag.style.key, "ReturnDiffusers")
        self.assertEqual(rag.style.cp83_layer, "M-ACON-REDF-GRIL")

    def test_acmv_pipes_and_equipment(self) -> None:
        chws = clf.classify_element(
            clf.IfcElementInfo(
                ifc_class="IfcPipeSegment",
                system_names=("CHWS-L01",),
                system_predefined_types=("CHILLEDWATER",),
            ),
            self.config,
        )
        self.assertEqual(chws.status, "styled")
        assert chws.style is not None
        self.assertEqual(chws.style.key, "ChilledWaterSupply")
        self.assertEqual(chws.style.cp83_layer, "M-CWAT-CHWS")

        chwr = clf.classify_element(
            clf.IfcElementInfo(
                ifc_class="IfcPipeSegment",
                system_names=("Chilled Water Return",),
            ),
            self.config,
        )
        self.assertEqual(chwr.status, "styled")
        assert chwr.style is not None
        self.assertEqual(chwr.style.key, "ChilledWaterReturn")
        self.assertEqual(chwr.style.cp83_layer, "M-CWAT-CHWR")

        cd = clf.classify_element(
            clf.IfcElementInfo(
                ifc_class="IfcPipeSegment",
                system_names=("CD-25",),
            ),
            self.config,
        )
        self.assertEqual(cd.status, "styled")
        assert cd.style is not None
        self.assertEqual(cd.style.key, "CondensateDrain")
        self.assertEqual(cd.style.cp83_layer, "M-CWAT-COND")

        ahu = clf.classify_element(
            clf.IfcElementInfo(ifc_class="IfcUnitaryEquipment", name="AHU-L01-01"),
            self.config,
        )
        self.assertEqual(ahu.status, "styled")
        assert ahu.style is not None
        self.assertEqual(ahu.style.key, "AcmvEquipment")
        self.assertEqual(ahu.style.cp83_layer, "M-ACON-EQPT-EQPT")

    def test_arch_struct_and_non_acmv_mep_are_muted_halftone(self) -> None:
        cases = [
            (clf.IfcElementInfo(ifc_class="IfcWall", name="Wall-01"), "Architectural", "A-BASE-LINK"),
            (clf.IfcElementInfo(ifc_class="IfcColumn", name="Col-01"), "Structural", "S-STRC-LINK"),
            (
                clf.IfcElementInfo(ifc_class="IfcSlab", predefined_type="BASESLAB", name="Slab-01"),
                "Structural",
                "S-STRC-LINK",
            ),
            (
                clf.IfcElementInfo(ifc_class="IfcCableCarrierSegment", name="CableTray-01"),
                "Electrical",
                "E-POWR",
            ),
            (
                clf.IfcElementInfo(ifc_class="IfcSanitaryTerminal", name="WC-01"),
                "Plumbing",
                "P-PLBG",
            ),
            (
                clf.IfcElementInfo(ifc_class="IfcFireSuppressionTerminal", name="Sprinkler-01"),
                "FireProtection",
                "F-FIRE",
            ),
            (
                clf.IfcElementInfo(
                    ifc_class="IfcPipeSegment",
                    system_names=("Fire Sprinkler Main",),
                    system_predefined_types=("FIREPROTECTION",),
                ),
                "FireProtection",
                "F-FIRE",
            ),
            (
                clf.IfcElementInfo(
                    ifc_class="IfcPipeSegment",
                    system_names=("Sanitary Drainage",),
                    system_predefined_types=("DRAINAGE",),
                ),
                "Plumbing",
                "P-PLBG",
            ),
        ]
        for info, expected_key, expected_layer in cases:
            with self.subTest(expected_key=expected_key, ifc_class=info.ifc_class):
                res = clf.classify_element(info, self.config)
                self.assertEqual(res.status, "styled")
                assert res.style is not None
                self.assertEqual(res.style.key, expected_key)
                self.assertEqual(res.style.cp83_layer, expected_layer)
                self.assertTrue(res.style.halftone)

    def test_unknown_elements_are_never_guessed_and_are_reported(self) -> None:
        unknowns = [
            clf.IfcElementInfo(ifc_class="IfcDuctSegment", name="Duct 400x300"),
            clf.IfcElementInfo(ifc_class="IfcDuctSegment", name="Radiator Area Duct"),
            clf.IfcElementInfo(ifc_class="IfcAirTerminal", predefined_type="DIFFUSER", name="Diffuser 600x600"),
            clf.IfcElementInfo(
                ifc_class="IfcPipeSegment",
                name="CHW Pipe",
                system_names=("Chilled Water",),
                system_predefined_types=("CHILLEDWATER",),
            ),
            clf.IfcElementInfo(ifc_class="IfcPipeSegment", name="ABCD Pipe DN50"),
            clf.IfcElementInfo(ifc_class="IfcBuildingElementProxy", name="Unknown Box"),
        ]
        summary = clf.ClassificationSummary()
        for info in unknowns:
            res = clf.classify_element(info, self.config)
            summary.record(info.name, info, res)
            with self.subTest(name=info.name):
                self.assertEqual(res.status, "unclassified")
                self.assertIsNone(res.style)

        self.assertEqual(summary.styled_total, 0)
        self.assertEqual(summary.unclassified_count, len(unknowns))
        report = summary.format_text_report(self.config.source_path)
        self.assertIn(f"Unclassified (left untouched): {len(unknowns)}", report)

    def test_non_physical_spatial_entities_are_skipped(self) -> None:
        for cls_name in ("IfcProject", "IfcSite", "IfcBuilding", "IfcBuildingStorey"):
            res = clf.classify_element(clf.IfcElementInfo(ifc_class=cls_name), self.config)
            self.assertEqual(res.status, "skipped_non_physical")
            self.assertIsNone(res.style)


class IntegrationHygieneTests(unittest.TestCase):
    def test_blender_and_freecad_classifiers_are_identical(self) -> None:
        b_file = BLENDER_PKG_ROOT / "acmv_doc" / "acmv_classifier.py"
        f_file = FREECAD_PKG_ROOT / "acmv_doc" / "acmv_classifier.py"
        self.assertEqual(b_file.read_text(encoding="utf-8"), f_file.read_text(encoding="utf-8"))

    def test_missing_bonsai_returns_clear_message(self) -> None:
        with mock.patch.dict(sys.modules, {"bonsai": None, "bonsai.tool": None}):
            installed, loaded, msg = blender_bridge.check_bonsai_status()
        self.assertFalse(installed)
        self.assertFalse(loaded)
        self.assertIn("Bonsai", msg)
        self.assertIn("Preferences", msg)

    def test_no_legacy_company_or_prefix_strings_in_integrations(self) -> None:
        # Keep the public package free of organization-specific prefixes.
        forbidden = tuple(prefix + sep + "ACMV" for prefix in ("W" + "E", "M" + "OE") for sep in ("_", " "))
        forbidden += ("W" + "E Engineering", "M" + "OE.")
        roots = (BLENDER_PKG_ROOT, FREECAD_PKG_ROOT)
        for root in roots:
            for path in root.rglob("*"):
                if not path.is_file() or path.suffix in (".zip", ".pyc", ".pdf"):
                    continue
                if "__pycache__" in path.parts:
                    continue
                text = path.read_text(encoding="utf-8", errors="ignore")
                for bad in forbidden:
                    self.assertNotIn(
                        bad,
                        text,
                        f"Forbidden string {bad!r} found in {path}",
                    )


if __name__ == "__main__":
    unittest.main()
