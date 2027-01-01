import re
import struct
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path


class RibbonIcons(unittest.TestCase):
    def test_embedded_button_images(self):
        src = Path(__file__).resolve().parents[2] / "src"
        apps = list(src.glob("AcmvDoc.*/*Application.cs"))
        self.assertEqual(len(apps), 4)
        for app in apps:
            project = ET.parse(next(app.parent.glob("*.csproj")))
            resources = {path.name: path
                         for item in project.iter("EmbeddedResource")
                         if item.get("LogicalName") == "%(Filename)%(Extension)"
                         for pattern in item.get("Include").split(";")
                         for path in app.parent.glob(pattern)}
            for source in (app, src / "Shared/UpdateRibbon.cs"):
                code = source.read_text()
                names = re.findall(r'new PushButtonData\(\s*(?:name:\s*)?"([^"]+)"', code)
                self.assertEqual(len(names), code.count("new PushButtonData("))
                for name in names:
                    for size in (16, 32):
                        key = f"{name}.{size}.png"
                        self.assertIn(key, resources, app.name)
                        png = resources[key].read_bytes()
                        self.assertEqual(struct.unpack(">II", png[16:24]), (size, size))
                        self.assertIn(b"pHYs" + struct.pack(">IIB", 3780, 3780, 1), png)
