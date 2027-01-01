import re
import unittest
from pathlib import Path

SRC = Path(__file__).resolve().parents[2] / "src"
# These Revit members throw on logical and other non-physical connectors.
THROWING = r"\.(?:IsConnected|AllRefs|Origin|CoordinateSystem|Flow)\b"


def body_after(code, start):
    depth, begin = 0, code.index("{", start)
    for i in range(begin, len(code)):
        depth += {"{": 1, "}": -1}.get(code[i], 0)
        if depth == 0:
            return code[begin:i]
    raise ValueError("unbalanced braces")


class ConnectorGuard(unittest.TestCase):
    def test_connectors_are_checked_before_reading_their_connection(self):
        checked = set()
        for path in SRC.glob("AcmvDoc.*/**/*.cs"):
            if "obj" in path.parts:
                continue
            code = path.read_text(encoding="utf-8-sig")
            for loop in re.finditer(r"foreach \(Connector (\w+) in [\w.]+\.Connectors\)", code):
                name, body = loop[1], body_after(code, loop.end())
                read = re.search(rf"\b{name}{THROWING}", body)
                collected = f".Add({name})" in body
                if not read and not collected:
                    continue
                checked.add(path.name)
                guard = body.find(f"{name}.IsPhysical()")
                first = read.start() if read else body.index(f".Add({name})")
                self.assertTrue(0 <= guard < first, f"{path.name}: '{name}' is read without IsPhysical()")
        self.assertEqual(checked, {
            "ClashModelExtractor.Geometry.cs", "ModelCheckConnectorExtractor.cs",
            "ModelCheckElementSnapshotBuilder.cs", "MepModelExtractor.cs", "AutoTagElementExtractor.cs"})
