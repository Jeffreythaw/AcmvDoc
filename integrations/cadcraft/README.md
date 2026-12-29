# ACMV for CADCraft

Open ACMV.dxf as a blank metric template and Save As a new drawing.
Use ByLayer for colour and lineweight. ACI palette display can differ from the
Revit RGB preview. The template has 18 preset layers plus 0 and Defpoints.

From this directory with Python 3.10+ and uv:

```sh
uv venv .venv
uv pip install ezdxf==1.4.5
.venv/bin/python acmv.py new.dxf
.venv/bin/python acmv.py adjusted.dxf --source existing.dxf
.venv/bin/python acmv.py new.ctb --screen9 55
.venv/bin/python -B -m unittest -v
```

New templates use the CADCraft 0.22.1 headless command API. Override the macOS
path with --cli /path/to/cadcraft-cli. See the [matching CLI docs](https://github.com/storytold/cadcraft/blob/298515c692d8e90ad93683275c3fbb76b3a4a687/docs/cli.md)
and installed commands catalog (layer.new, layer.set). No GUI connection or
in-process plugin installation is needed.

The portable source mode uses ezdxf for R2000+ DXF. It adds missing layers,
updates matching names case-insensitively, removes layer true colour and leaves
entity overrides alone. Review complex proprietary objects after conversion.
Outputs require unused paths. Keep the repository config directory in place.

AutoCAD colour-dependent plots use one CTB at a time. ACMV_9_50.ctb matches
M-COOR-LINK, ACMV_9_55.ctb matches E-POWR, P-PLBG and F-FIRE. All four
use ACI 9 at 0.13 mm. CSV rows 4–7 cannot all have their own screening in
one CTB. Other mapped pens agree. Object colours are retained. Unmapped pens
use ezdxf defaults. Check Plot Preview in AutoCAD before issuing.
