# AcmvDoc

> **v0.1.0 pre-release. The installer and add-in have not been tested in Windows Revit.** Test on a copy of a model before issuing drawings. AutoCAD plot output also needs visual verification.

AcmvDoc uses [one ACMV preset](config/acmv-doc-config.json) for documentation and export. Check project layer requirements and the Revit line weight table before plotting.

## Windows installation

Close Revit. Download `AcmvDoc-Setup-0.1.0.exe` from the pre-release assets, double-click it, select Revit 2025 and/or 2026, choose a ribbon tab name (default `ACMV`) and finish setup. Restart Revit and open the Documentation & Export panel. Select your target views or sheets before applying the template. With no selected sheets the export uses the active sheet or falls back to the project sheet list.

The installer targets the current Windows user. Uninstall via Windows Installed Apps or `%LocalAppData%\AcmvDoc\Uninstall.exe`. Editable settings in `%AppData%\AcmvDoc` are retained. The version-specific Addins folders contain replaceable bundled defaults.

## Application support

| Application | Available | Limits |
| --- | --- | --- |
| Revit 2025 / 2026 | View template, sheet PDF and DWG, CSV register | Windows host verification pending. Some views may rasterize. |
| Blender with Bonsai | IFC materials, classification CSV and SVG CSS | No sheet PDF or DWG export |
| FreeCAD | IFC styling, Draft layers, plan DXF, PDF and CSV | Requires a separate preset copy or environment variable |
| CADCraft | Metric DXF template, layer updates and CLI generation | No in-app extension. Existing entity overrides remain. |
| AutoCAD | Two CTB alternatives | ACI 9 has one screening per plot style, either 50% or 55% |

- [Blender](integrations/blender/README.md) — Enable Bonsai. Run `python3 integrations/blender/build_extension.py` and install `integrations/blender/dist/acmv_doc-0.1.0.zip` via Extensions → Install from Disk. Open an IFC project and choose ACMV → Apply ACMV Colors.
- [FreeCAD](integrations/freecad/README.md) — Copy `integrations/freecad` to the user Mod folder as `acmv_doc`. Set `ACMV_CONFIG_PATH` to the absolute preset JSON path or copy the JSON into the workbench's config folder. Restart and select the ACMV workbench.
- [CADCraft](integrations/cadcraft/README.md) — Open `integrations/cadcraft/ACMV.dxf`, Save As a new drawing and use ByLayer. With ezdxf installed, run `python3 integrations/cadcraft/acmv.py adjusted.dxf --source existing.dxf` for an existing drawing.

Revit matches uppercase codes of up to four letters at the start/end of the value or next to spaces, hyphens, underscores or slashes on both sides. Use `FA-01` instead of `FA01`. Longer descriptions use substring matching. Review overlapping filters in Revit. Failed batches can leave successful files on disk.

## Build and test

Use .NET 8 SDK, Python 3.12 and NSIS 3 with Bash for packaging. From the repository root run

```sh
dotnet build AcmvDoc.sln -c "Release R25"
dotnet build AcmvDoc.sln -c "Release R26"
dotnet test tests/AcmvDoc.Core.Tests -c Release
python3 -m pip install ezdxf==1.4.5
python3 -m unittest discover -s tests/integrations
(cd integrations/cadcraft && python3 -m unittest)
bash scripts/build-installer.sh
```

The installer is written to `dist/`. CI skips the CADCraft CLI test when the app is absent. Blender and FreeCAD host checks live under `tests/integrations/run_*_e2e.py` and require the corresponding applications.

## Licensing

[MIT](LICENSE) applies to AcmvDoc except the [Blender extension](integrations/blender/acmv_doc/blender_manifest.toml), distributed under [GPL-3.0-or-later](integrations/blender/acmv_doc/COPYING). Shared preset data remains MIT. Distribute the extension with its corresponding source and licenses.

The installer includes Nice3point.Revit.Extensions 2025.2.6 / 2026.1.6 under [MIT](NOTICE.txt). Autodesk Revit API assemblies are compile-time references supplied at runtime by Revit. The CADCraft helper uses separately installed ezdxf (MIT). Microsoft.NET.Test.Sdk (MIT) and xUnit and its Visual Studio runner (Apache-2.0) are test dependencies. Host applications and Bonsai are installed separately.

## ACI Color ID -> Lineweight (mm) -> CP 83 Layer -> System Mapping Table

Use this table to align **Revit Print**, **Revit Vector PDF**, and **AutoCAD CTB Plot Style** (`CTB_Mapping_Guide.csv`).
> Note: Verify your project's Revit `Manage > Additional Settings > Line Weights` table at 1:100 scale matches standard ISO widths (`LW1=0.09 mm`, `LW2=0.13 mm`, `LW3=0.18 mm`, `LW4=0.25 mm`, `LW5=0.35 mm`, `LW6=0.50 mm`, `LW7=0.70 mm`). Verify project-specific CP 83 layer codes against your BIM Execution Plan (BEP) `[verify]`.

| ACI Color ID | RGB (Revit/PDF) | Revit Proj LW | Revit Cut LW | CTB Lineweight (mm) | Screening | Halftone | CP 83 Layer Name | System / Discipline |
|---:|---|---:|---:|---:|---:|---|---|---|
| 8 | `128,128,128` | 1 | 1 | 0.09 | 50% | Yes | `A-BASE-LINK` | Architectural Link (`RevitLinkInstance`) |
| 8 | `128,128,128` | 1 | 1 | 0.09 | 50% | Yes | `S-STRC-LINK` | Structural Link (`RevitLinkInstance`) |
| 9 | `168,168,168` | 1 | 1 | 0.13 | 50–55% | Yes | `M-COOR-LINK` / `E-POWR` / `P-PLBG` / `F-FIRE` | Other MEP Coordination (Electrical, Plumbing, Fire) |
| 150 | `0,127,255` | 5 | 6 | 0.35 | 100% | No | `M-ACON-DUCT-SUPP` | Supply Air (SA) Ductwork |
| 140 | `0,124,165` | 4 | 4 | 0.25 | 100% | No | `M-ACON-SUDF-DIFF` | Supply Air Diffusers (SAD) |
| 210 | `204,0,153` | 5 | 6 | 0.35 | 100% | No | `M-ACON-DUCT-RETN` | Return Air (RA) Ductwork |
| 220 | `165,0,124` | 4 | 4 | 0.25 | 100% | No | `M-ACON-REDF-GRIL` | Return / Exhaust Air Grilles (RAG/EAG) |
| 32 | `165,82,0` | 5 | 6 | 0.35 | 100% | No | `M-ACON-DUCT-EXHT` | Exhaust Air (EA) Ductwork |
| 92 | `0,153,76` | 5 | 6 | 0.35 | 100% | No | `M-ACON-DUCT-FRSH` | Fresh / Outdoor Air (FA/OA) Ductwork |
| 1 | `255,0,0` | 6 | 7 | 0.50 | 100% | No | `M-MEVS-SMOK-SMOK` | Smoke Control / Pressurization (SCDF) |
| 170 | `0,63,255` | 4 | 5 | 0.25 | 100% | No | `M-MEVS-STRC-STRC` | Mechanical Ventilation Plenums / Supports |
| 5 | `0,0,255` | 5 | 6 | 0.35 | 100% | No | `M-CWAT-CHWS` | Chilled Water Supply (CHWS) Piping |
| 130 | `0,165,165` | 5 | 6 | 0.35 | 100% | No | `M-CWAT-CHWR` | Chilled Water Return (CHWR) Piping |
| 42 | `165,124,0` | 4 | 5 | 0.25 | 100% | No | `M-CWAT-COND` | Condensate Drain (CD) Piping |
| 7 | `0,0,0` | 5 | 6 | 0.50 | 100% | No | `M-ACON-EQPT-EQPT` | ACMV Equipment (AHU, FCU, Chiller, Fans) |

---

## Print / Vector PDF / AutoCAD CTB Consistency Test Steps

1. **Apply View Template**: Open an ACMV Revit model containing Arch/Struct links, non-ACMV MEP services, and ACMV systems. Select target sheets or floor plans and click **`1. Setup & Apply View Template`**.
   - Verify Arch/Struct links and Electrical/Plumbing/Fire categories display thin muted grey halftone.
   - Verify Supply Air, Return Air, Exhaust Air, Fresh Air, Smoke Control, CHWS/CHWR, Condensate, and ACMV Equipment display sharp colored linework.
   - Verify `DisplayStyle = HiddenLine` and Shadows, Depth Cueing, and Sketchy Lines are all OFF.
2. **Verify Revit Line Weights Table**: In Revit, open `Manage > Additional Settings > Line Weights` and verify scale `1:100` matches ISO pen widths (`LW1=0.09`, `LW4=0.25`, `LW5=0.35`, `LW6=0.50`, `LW7=0.70 mm`).
3. **Run Batch Export**: Select 2–3 sheets and click **`2. Export PDF + DWG Pack`**.
4. **Check Vector PDF Sharpness & File Size**:
   - Open an exported PDF in Adobe Acrobat / Bluebeam / Chrome and zoom to **800%–1600%**. Lines, duct edges, and tags must remain crisp vectors (no pixelation).
   - Check `Drawing_Register.csv` -> `PDF Size (KB)` column to confirm compact vector file size.
5. **Check AutoCAD DWG Layers & CTB Parity**:
   - Open the exported `.dwg` in AutoCAD (or DWG TrueView).
   - Run `LAYER` and verify CP 83 layers (`M-ACON-DUCT-*`, `M-ACON-EQPT-*`, `M-ACON-SUDF-*`, `M-ACON-REDF-*`, `M-CWAT-*`, `M-MEVS-SMOK-*`, `M-MEVS-STRC-*`) use **Index Colors (ACI 1–255)** matching `CTB_Mapping_Guide.csv`.
   - Plot the DWG using a CTB configured with the pen widths & screening in `CTB_Mapping_Guide.csv` and overlay/compare side-by-side against the Revit Vector PDF and direct Revit Print.
