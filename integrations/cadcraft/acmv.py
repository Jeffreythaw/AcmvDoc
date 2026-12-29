"""CADCraft headless command integration and portable DXF/CTB tools."""
import argparse
import io
import struct
import csv
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

import ezdxf
from ezdxf.addons import acadctb

CONFIG = Path(__file__).resolve().parents[2] / "config"
CLI = "/Applications/CADCraft.app/Contents/MacOS/cadcraft-cli"


def preset():
    data = json.loads((CONFIG / "acmv-doc-config.json").read_text(encoding="utf-8-sig"))
    layers = {}
    for row in [*data["Links"].values(), *data["NonAcmvMepServices"], *data["AcmvSystems"]]:
        name = (row["Cp83LayerBase"] + row.get("Cp83SystemModifier", "")).rstrip("-")
        if name in layers:
            raise ValueError(f"Duplicate layer {name}")
        layers[name] = row["AciColor"], round(row["LineweightMm"] * 100)
    return layers


def verify(path):
    doc = ezdxf.readfile(path)
    if doc.audit().has_issues:
        raise ValueError("DXF audit reported errors or repairs")
    for name, expected in preset().items():
        layer = doc.layers.get(name)
        if (layer.color, layer.dxf.lineweight) != expected or layer.rgb is not None:
            raise ValueError(f"Layer mismatch: {name}")


def drawing(output, source=None, cli=CLI):
    with TemporaryDirectory(dir=output.parent) as folder:
        tmp = Path(folder) / "result.dxf"
        if source is None:
            args = [cli, "run", "--metric"]
            for name, (aci, weight) in preset().items():
                params = dict(name=name, color=aci, lineweight=weight / 100)
                args.extend(["--cmd", "layer.new " + json.dumps(params)])
            subprocess.run([*args, "--save", tmp], check=True)
        else:
            doc = ezdxf.readfile(source)
            if doc.dxfversion < "AC1015":
                raise ValueError("Save a separate R2000 or newer DXF first")
            for name, (aci, weight) in preset().items():
                layer = doc.layers.get(name) if name in doc.layers else doc.layers.add(name)
                layer.dxf.discard("true_color")
                layer.color = aci
                layer.dxf.lineweight = weight
            doc.saveas(tmp)
        verify(tmp)
        with output.open("xb") as stream:
            stream.write(tmp.read_bytes())


def plot(output, screen9):
    table = acadctb.new_ctb()
    table.description = f"ACMV - ACI 9 screening {screen9}%"
    layers = preset()
    pens = {}
    with (CONFIG / "CTB_Mapping_Guide.csv").open(encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f):
            name = row["CP 83 Layer Name"]
            aci, weight = layers.pop(name)
            if (int(row["ACI Color ID"]), round(float(row["CTB Lineweight (mm)"]) * 100)) != (aci, weight):
                raise ValueError(f"CSV mismatch: {name}")
            screen = screen9 if aci == 9 else int(row["Screening (%)"])
            if pens.setdefault(aci, (weight, screen)) != (weight, screen):
                raise ValueError(f"Conflicting ACI {aci}")
    if layers:
        raise ValueError(f"Missing CSV rows: {list(layers)}")
    for aci, (weight, screen) in pens.items():
        table[aci].lineweight = next(i for i, mm in enumerate(table.lineweights) if round(mm * 100) == weight)
        table[aci].screen = screen
    # ezdxf 1.4.5 packs native unsigned longs (8 bytes on macOS).
    # CTB readers require three little-endian 32-bit fields at offset 48.
    buffer = io.BytesIO()
    table.write(buffer)
    raw = buffer.getvalue()
    header = struct.Struct("LLL")
    fields = header.unpack_from(raw, 48)
    with output.open("xb") as stream:
        stream.write(raw[:48] + struct.pack("<III", *fields) + raw[48 + header.size:])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("output", type=Path)
    parser.add_argument("--source", type=Path)
    parser.add_argument("--cli", default=CLI)
    parser.add_argument("--screen9", type=int, choices=[50, 55])
    args = parser.parse_args()
    if args.output.exists():
        parser.error("Choose an unused output path")
    if args.output.suffix.lower() == ".ctb" and args.screen9 and not args.source:
        plot(args.output, args.screen9)
    elif args.output.suffix.lower() == ".dxf" and not args.screen9:
        drawing(args.output, args.source, args.cli)
    else:
        parser.error("Use output.dxf [--source input.dxf] or output.ctb --screen9 50|55")
