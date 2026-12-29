import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
import unittest

import acmv


class Tests(unittest.TestCase):
    def test_template(self):
        path = Path("ACMV.dxf")
        acmv.verify(path)
        doc = acmv.ezdxf.readfile(path)
        self.assertEqual((doc.units, len(doc.modelspace()), len(doc.layers)), (4, 0, 20))
        self.assertEqual(len(acmv.preset()), 18)

    @unittest.skipUnless(Path(acmv.CLI).exists(), "CADCraft CLI unavailable")
    def test_headless(self):
        with TemporaryDirectory(dir=".") as folder:
            path = Path(folder) / "new.dxf"
            acmv.drawing(path)
            layers = json.loads(subprocess.check_output([acmv.CLI, "run", path, "--cmd", "layer"]))["layers"]
            self.assertEqual({x["name"] for x in layers}, set(acmv.preset()) | {"0", "Defpoints"})
            for item in layers:
                if item["name"] in acmv.preset():
                    self.assertAlmostEqual(float(item["lineweight"].split()[0]), acmv.preset()[item["name"]][1]/100)

    def test_copy(self):
        with TemporaryDirectory(dir=".") as folder:
            src, dst = [Path(folder) / s for s in ("in.dxf", "out.dxf")]
            doc = acmv.ezdxf.new()
            layer = doc.layers.add("m-cwat-chws", color=2)
            layer.rgb = (1, 2, 3)
            layer.off()
            doc.layers.add("OTHER", color=4)
            doc.modelspace().add_line((0, 0), (12, 0), dxfattribs={"layer":"OTHER"})
            doc.saveas(src)
            before = src.read_bytes()
            acmv.drawing(dst, src)
            result = acmv.ezdxf.readfile(dst)
            self.assertTrue(result.layers.get("M-CWAT-CHWS").is_off())
            self.assertEqual(result.layers.get("OTHER").color, 4)
            self.assertEqual(result.modelspace()[0].dxf.end.x, 12)
            with self.assertRaises(FileExistsError):
                acmv.drawing(src, src)
            self.assertEqual(src.read_bytes(), before)

    def test_ctb(self):
        for screen in (50, 55):
            with TemporaryDirectory(dir=".") as folder:
                tmp = Path(folder) / "test.ctb"
                acmv.plot(tmp, screen)
                for path in (tmp, Path(f"ACMV_9_{screen}.ctb")):
                    table = acmv.acadctb.load(str(path))
                    for aci, weight in acmv.preset().values():
                        self.assertAlmostEqual(table[aci].get_lineweight(), weight/100)
                        self.assertEqual(table[aci].screen, {8:50, 9:screen}.get(aci, 100))
