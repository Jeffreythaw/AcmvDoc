# AcmvDoc

> **v0.4.0.** Installation and add-in loading were tested in Revit 2026 on Windows. The remaining workflows still need Windows verification, including Revit 2025. Test on a model copy and review drawings and reports before issue.

AcmvDoc uses [one ACMV preset](config/acmv-doc-config.json) for Revit documentation, CP 83 export, automated schematic drafting, ACMV clash checking, and report-only ACMV model QA checking. Check project layer requirements, symbol mappings, clash tolerances, model check thresholds, and the Revit line weight table before issuing deliverables.

If a command stops, it says why. Each step is also written to `%AppData%\AcmvDoc\command-log.txt` (the **Config Folder** button opens that folder); the log stays on your computer.

With the default settings, a read-only model folder sends output to `Documents\ACMV_Export`. If Documents is also unavailable, AcmvDoc tries local app data. The batch folder includes `Export_Result.txt` with sheet failures and reasons.

Clash Check and Model Check save review status, reviewer and comments in the Revit project. Other people who open the saved project can see them. Zoom requires a finding with a model element.

Both checks include elements crossing the selected level up to the next host level. For Active View without usable bounds, the checks include all eligible elements in selected links, including elements outside the view.

## Windows installation

Close Revit. Download `AcmvDoc-Setup-0.4.0.exe` from the release assets, double-click it, and choose the add-in component(s) per detected Revit version (2025 and/or 2026):

- **Documentation & Export** (`AcmvDoc.addin` / `AcmvDoc.Revit.dll`): Start Here, Auto Tag (open model and loaded links), View Template setup, Vector PDF + CP 83 DWG batch export, Drawing Register, and Config Folder.
- **Schematic** (`AcmvDoc.Schematic.addin` / `AcmvDoc.Schematic.dll`): Pre-check and Drafting View generator with **MEP Schematic** under the **Schematic** panel.
- **Clash Check** (`AcmvDoc.ClashCheck.addin` / `AcmvDoc.ClashCheck.dll`): ACMV clash & clearance checker with pre-check verification, link alignment gating, coverage reporting, dedicated `ACMV_Clash` 3D isolation, project review status, and formula-safe CSV export under the **Clash Check** panel.
- **Model Check** (`AcmvDoc.ModelCheck.addin` / `AcmvDoc.ModelCheck.dll`): Report-only ACMV model QA checker with 12 configurable rules, per-rule coverage reporting, dedicated `ACMV_ModelCheck` 3D zoom, project review status, and formula-safe CSV export under the **Model Check** panel.

All four components are selected by default and at least one component must be chosen. Any single component works independently when installed alone; when installed together, they share the same ribbon tab configured in `%AppData%\AcmvDoc\tab-name.txt` (default `ACMV`) regardless of load order and share a single aligned copy of `AcmvDoc.Core.dll` and `Nice3point.Revit.Extensions.dll` per Revit version.

### Modify, upgrade, uninstall, and silent install

- **Modify**: Re-run `AcmvDoc-Setup-0.4.0.exe` to see currently installed components, add missing ones, or uncheck components to remove them.
- **Upgrade from v0.1.0 / v0.2.0 / v0.3.0**: Run `AcmvDoc-Setup-0.4.0.exe` directly over v0.1.0, v0.2.0, or v0.3.0. Previous component choices are preserved, newly added components are preselected for active Revit versions, `%AppData%\AcmvDoc\` is preserved, and existing `acmv-doc-config.json` files without newer sections automatically use built-in defaults.
- **Uninstall**: Uninstall via Windows Installed Apps or `%LocalAppData%\AcmvDoc\Uninstall.exe`. Editable settings (`acmv-doc-config.json`, `CTB_Mapping_Guide.csv`, `tab-name.txt`) in `%AppData%\AcmvDoc\` are never deleted.
- **Silent install examples**:

```bat
AcmvDoc-Setup-0.4.0.exe /S
AcmvDoc-Setup-0.4.0.exe /S /COMPONENTS=doc
AcmvDoc-Setup-0.4.0.exe /S /COMPONENTS=schematic /REVIT=2026
AcmvDoc-Setup-0.4.0.exe /S /COMPONENTS=clash /REVIT=2025
AcmvDoc-Setup-0.4.0.exe /S /COMPONENTS=model /REVIT=2025,2026
AcmvDoc-Setup-0.4.0.exe /S /COMPONENTS=all /REVIT=2025,2026 /TABNAME=ACMV
```

## Start Here (`Documentation & Export` panel)

Click **Start Here** first on any open Revit project. It is read-only and makes no changes. It checks the open model, active view, linked models, sheets, MEP systems, and loaded tag families, then shows whether each tool is **Ready** or **Needs something** and what it will change or create. Click **Save report** to write a plain text report (`ACMV_Report_yyyyMMdd_HHmmss.txt`) to your Desktop (or Documents, then `%AppData%\AcmvDoc`) and open its folder. Nothing is sent anywhere; your Windows user name, full project paths, and project address are left out, while view and link names are included.

## Auto Tag (`Documentation & Export` panel)

1. Open a floor plan, ceiling plan, section, or elevation view.
2. Click **Auto Tag** on the **ACMV** tab.
3. If linked models hold visible ACMV elements, tick the models you want under **Models** (defaults on for models with untagged elements).
4. Review the ticked categories, missing tag family warnings, and tag types (tick **Selected elements only** to tag only your current selection in the open model), then click **Tag now**.
5. Review the summary. New tags stay selected, and one **Ctrl+Z** undoes all tags added in that run.

Auto Tag tags visible ACMV elements in the open model and loaded Revit links (not unloaded or nested links), respects design options, phases, and demolished status, groups inline duct and pipe runs per model (one tag per run, plus another about every 15 m on long untagged runs), skips vertical/end-on and very short pieces, avoids overlapping existing tag heads, flags wholly blank and partly blank (`?`) tags separately, and never moves model elements or loads families.

## Schematic add-in (`Schematic` panel)

The **MEP Schematic** command runs a **pre-check before opening any Revit transaction**, renders through a Drafting View engine using native detail lines, arcs, filled regions, and text notes (no external Revit families required), tags every generated element with **Extensible Storage** so re-running updates only add-in-owned geometry and keeps separately added user notes and lines (dimensions attached to generated lines are removed with them; an existing Drafting View not made by the add-in is never drawn over), and verifies drawn equipment/terminal counts after rendering. Place any generated Drafting View onto a Sheet to export with the existing **Export PDF + DWG Pack** command.

### Pre-check and post-draw verification

- **Errors** (block drawing by default): unconnected MEP connectors, disconnected/broken system fragments, missing source equipment, or empty selection.
- **Warnings** (advisory): missing Mark, missing Size, missing Flow, duplicate Marks, missing Level, flow direction conflicts (`In`-`In` / `Out`-`Out`), flow balance mismatches beyond `Schematic.FlowBalanceTolerancePercent` in `acmv-doc-config.json` (default `5%`), and unknown-system elements.
- All findings export to CSV. Only findings with a model element support selection and zoom.
- If errors exist, the user must explicitly choose **Draw anyway**; broken locations and the header are stamped **`INCOMPLETE - see check report`**.
- After rendering, the add-in compares the graph's total equipment/terminal count (including grouped items) against the drawn Drafting View count and alerts the user on any mismatch.

### MEP Schematic

- Dynamically lists all `PipingSystem` and `MechanicalSystem` instances from the active Revit model (no hardcoded system names): CHWS/CHWR, condenser water, condensate, refrigerant, supply/return/exhaust/fresh air, smoke control, domestic water, sanitary, fire protection, and custom systems.
- Draws one or multiple systems together (e.g. supply + return) in one band per level. Inside a level, each network reads left to right as a tree from its source to its terminals, so every connection can be followed. Risers and loop connections (such as supply and return between the same equipment) run in their own columns on the left. Large selections make large drawings, so start with one or two systems.
- Uses project-unit labels: pipes show size + flow (plus slope on drain/sloped runs); ducts show `W×H` or `Ø` + airflow. Missing values are always marked `TBC` and never guessed.
- Selects symbols by category / PartType / keywords from `Schematic.SymbolMappings` in `acmv-doc-config.json` (`Equipment`, `Pump`, `Fan`, `Valve`, `Damper`, `AirTerminal`, `Sprinkler`, `PlumbingFixture`). Unknown categories render as a plain labeled box (`GenericBox`) without guessing.
- Groups repeated branch terminals by default (e.g. `SAD x 12`, `SPR x 8`), configurable per run or via `Schematic.GroupRepeatedTerminalsByDefault`.
- Resolves line colors and weights from matching `AcmvSystems` rules in `acmv-doc-config.json` first, falling back to the Revit `MEPSystemType` line graphics when no config rule matches.

## Updates

Each installed add-in shows an **Updates** panel on the shared tab. Once a day, when Revit starts, it asks GitHub for the latest release. When a newer one exists, the button changes to `Update vX.Y.Z` and a message appears once, with a link to the [download page](https://github.com/Jeffreythaw/AcmvDoc/releases/latest). Nothing is downloaded or installed by itself, and no model, project or user data is sent. To turn the daily check off, set `"CheckForUpdates": false` in `%AppData%\AcmvDoc\acmv-doc-config.json`. Versions before 0.4.0 do not have this and must be updated by hand.

## Clash Check add-in (`Clash Check` panel)

Checks selectable **ACMV services** (ducts, duct fittings/accessories, air terminals, flex ducts, ACMV pipes, pipe fittings/accessories, mechanical equipment) against selectable **target categories** (structural framing, columns, floors, walls, ceilings, sprinklers, cable trays, conduits, other pipes, and Generic Models) across the host model and selected `RevitLinkInstance` links, scoped to **Whole Model**, **Active View**, or **Selected Level(s)**. **The add-in never moves or edits ducts, pipes, or any model geometry.**

### Running and reviewing a check

- In Setup, **Self-test** runs eight in-memory solid checks without a transaction. Check the expected and actual values for 100 mm overlap, 30/50/60 mm gaps, touching, a pipe inside a beam, a rotated duct and a translated link.
- Side A excludes pipe runs, fittings and accessories classified as Fire Protection*, Sanitary, Vent or Domestic*. An ACMV token in the system name or abbreviation keeps them in (condensate, CD, CDP, chilled, CHW*, CW*, refrigerant). Unknown classifications stay in. Side B retains other services. Results and CSV show the Side A exclusion count.
- Linked elements in a plan use the crop's XY bounds at all heights. Read progress covers boxes and nearby solids. Cancel during reading stops without a report. Checked totals include elements cleared by box separation, with that count shown separately. Missing boxes are Not Checked.
- Keep Results open while working. It shows a snapshot. Run again after model edits to replace it. Switch back to the checked project before using Zoom or Save. Closing the project closes Results.
- Click a column header to sort. Double-click a row in Clashes, Groups or Duplicates to zoom. Host A is red and host B blue in the managed view only. The next zoom clears prior colours. Linked elements are identified by link and ElementId. The **Opening / sleeve?** filter shows potential penetrations through walls, floors and roofs. Confirmed overlaps stay in the main list.
- Select one or more clashes to save a review together. Rows change only after Revit commits the save. Damaged history stops the check or save. If history changed while Results was open, run again before saving.

### Pre-check and link verification

- Detects **unloaded links** and **closed worksets** before running and carries them into the **Not Checked** coverage summary.
- Displays every linked model's **file name and modification date** and requires user confirmation before checking.
- Compares matching **Grid** and **Level** names between host and transformed links against `ClashCheck.LinkAlignmentToleranceMm` (default `5 mm`).
  - If a link is **misaligned**, the check **stops by default** (`Cancel` is default); only if the user explicitly chooses to continue does it proceed, marking **all findings involving that link as `Uncertain`**.
  - If no matching grid or level names exist, alignment is explicitly reported as **`Cannot verify`**.
- Warns when the clearance setting is abnormal (`< 0 mm` or `> 300 mm`, configurable via `ClashCheck.ClearanceWarningMinMm` / `ClearanceWarningMaxMm`; default clearance is `50 mm`).

### Detection, classification, and coverage guarantees

- **Two-stage check**: Link-transformed bounding-box broad-phase followed by solid boolean intersection and surface distance narrow-phase. Any check that falls back to bounding boxes alone is **never marked `Confirmed`** — it is always marked **`Uncertain`**.
- **Outer-insulation clearance**: Clearance is measured from the outside of modeled insulation (`gap < clearanceMm` = Clearance issue, e.g., `49 mm` fails a `50 mm` clearance check while `50 mm` and `51 mm` pass). For missing insulation the default assumption is 25 mm per applicable side. `ClashCheck.NotInsulatedClassifications` defaults to Exhaust Air, Fire Protection*, Sanitary and Vent. The ACMV token exception above retains the assumption, as does a blank classification. A trailing * matches a prefix. Assumed clearance findings are uncertain. A real intersection shows measured overlap only, with the assumption in Notes.
- **Four result classes**: `Confirmed` (verified solid intersection), `Clearance` (separated, strictly below required clearance), `Uncertain` (assumed insulation, Generic Model with uncertain category, box-only fallback, or user-continued misaligned link), and `Not Checked` (unloaded link, closed workset, no 3D solid, CAD import, or user cancellation mid-run).
- **Exclusions & duplicates**: Directly connected MEP elements and insulation paired with its own host are excluded. Overlapping elements of the same category, size, and location are separated into a dedicated **Duplicates** list.
- **Coverage first**: The top of both the results window and CSV report displays total / checked / not-checked counts and reasons. **Whenever any item is `Not Checked` (or unloaded/closed/cancelled), the tool never displays `"0 clash"` or `"No clashes"`.**
- **Scope**: the chosen view or levels limit the ACMV side. The other side is taken by position around it, so a beam from the level above or one hidden in the view is still compared.
- **Not reported by design**: air terminals against ceilings, connected elements, clearance (not overlap) between parts joined through the same duct, pipe or fitting, demolished elements, and non-primary design options. Nested links are listed as `Not Checked`.
- **Gap accuracy**: gaps are measured between triangulated surfaces. Round ducts and pipes can differ by a few mm, so review results near the limit.
- **Grouping & 3D isolation**: Nearby clashes sharing the same level, category pair, and cause are grouped (`GRP-001`, etc.) with level, nearest grid, sizes, element IDs, link names, and overlap/shortfall mm. Clicking a clash isolates it in a dedicated add-in-owned 3D view (`ACMV_Clash`) with a padded section box without modifying any user views.
- **Project review status & CSV export**: Stores `New` / `Reviewed` / `Accepted` (reason mandatory for `Accepted`), local username, date, and geometry snapshot inside `ProjectInformation` Extensible Storage (keyed by canonical `ModelKey + UniqueId`). Moving or resizing either element automatically resets status back to `New`. CSV exports guard against Excel formula injection (`=`, `+`, `-`, `@`, Tab, CR).

### Model vs site limitation

> **Important limitation:** This tool can only evaluate geometry modeled in Revit. Unmodeled elements (hangers, supports, brackets, access clearances, flanges, valves/fittings omitted from the model) and site as-built deviations are unknown to this tool and must still be verified during coordination and on site.

## Model Check add-in (`Model Check` panel)

**Report-only QA checker:** The Model Check add-in never edits, moves, or auto-fixes model elements. The only allowed project changes are the add-in-owned 3D inspection view (`ACMV_ModelCheck`) and review statuses stored in `ProjectInformation` Extensible Storage.

### Rules (configurable in `ModelCheck` section of `acmv-doc-config.json`)

1. **FAMILY**: Checks family/type against `AllowedFamilyTypes` (empty by default -> `Not checked`, never a pass) and flags Generic Models or in-place families used as ACMV parts.
2. **ELBOW**: Computes centreline radius from connector axes (`R = L / tan(turning angle / 2)`) divided by duct width in the plane of the bend (or round diameter); default minimum ratio `1.5`. Unequal `L`, non-meeting axes, or missing data report `Uncertain`. Square/mitred elbows report `Uncertain` (`check turning vanes`). Pipe elbows are off by default (`CheckPipeElbows: false`). A family with straight necks before the bend measures larger than its real radius, so check such families by eye.
3. **SIZE**: Checks fitting connector size against connected duct/pipe, flags aspect ratios above `4.0:1` as `Warning`, and flags zero or missing sizes.
4. **CONNECTION**: Checks open HVAC and piping connectors; pairs of open connectors within `50.0 mm` (configurable) are reported separately as likely disconnected.
5. **SYSTEM**: Checks none/undefined system classifications, missing system names, and conflicting classifications joined across non-equipment elements.
6. **FLOW**: Checks air terminals for zero/missing airflow (converted via `UnitUtils`, never parsed from formatted text) and missing duct connection.
7. **PARAMETER**: Checks configured required parameters per category across both instance and type, separating `does not exist` (`Error`) from `empty` (`Warning`).
8. **INSULATION**: Checks missing insulation only for classifications listed in config (default `Supply Air`, `Return Air`, `Hydronic Supply`, `Hydronic Return`) and checks minimum thickness only when supplied in config.
9. **LEVEL**: Checks missing reference levels and vertical offsets over `6000.0 mm` (configurable) from `Level.ProjectElevation`.
10. **TAG**: Checks untagged visible ACMV elements in user-chosen plan views (supports multi-reference tags via `IndependentTag.GetTaggedElementIds()`). Reports `Not checked` if no plan view is chosen.
11. **DUPLICATE**: Reuses Core duplicate detection to flag co-located same-category, same-size duplicates.
12. **MATERIAL**: Flags missing material where a material parameter exists; checks `AllowedMaterials` only when supplied (otherwise `Not checked`).

### Coverage, scope, UI, and CSV export

- **Four result classes**: `Error`, `Warning`, `Uncertain`, and `Not checked`.
- **Coverage first**: Displays per-rule coverage with reasons at the top of both the results window and CSV report. Never reports `"no issues"` when any selected rule or element was not checked, when the scope is empty, when links are unloaded or worksets are closed, or when cancelled mid-run.
- **Scope & exclusions**: Default scope is the Host model; linked models are optional. Supports **Whole Model**, **Active View**, and **Selected Level(s)** (matching link levels by name or `ProjectElevation`). Demolished elements and non-primary design options are skipped and counted in the report.
- **Grouping, navigation, status, and CSV**: Groups findings by same rule + same family/type, supports filtering, host element selection, 3D zoom in `ACMV_ModelCheck`, `New` / `Reviewed` / `Accepted` statuses (reason required for `Accepted`; auto-resets to `New` when measured values change), and Excel formula-safe CSV export.

## Application support

| Application | Available | Limits |
| --- | --- | --- |
| Revit 2025 / 2026 | Auto Tag, View template, sheet PDF & CP 83 DWG, CSV register, MEP Schematic + Pre-Check, ACMV Clash Check, ACMV Model Check (report-only) | Windows workflow verification pending. Some 3D/shaded views may rasterize. Unmodeled/site items cannot be checked. |
| Blender with Bonsai | IFC materials, classification CSV and SVG CSS | No sheet PDF or DWG export |
| FreeCAD | IFC styling, Draft layers, plan DXF, PDF and CSV | Requires a separate preset copy or environment variable |
| CADCraft | Metric DXF template, layer updates and CLI generation | No in-app extension. Existing entity overrides remain. |
| AutoCAD | Two CTB alternatives | ACI 9 has one screening per plot style, either 50% or 55% |

- [Blender](integrations/blender/README.md) — Enable Bonsai. Run `python3 integrations/blender/build_extension.py` and install the generated zip via Extensions → Install from Disk. Open an IFC project and choose ACMV → Apply ACMV Colors.
- [FreeCAD](integrations/freecad/README.md) — Copy `integrations/freecad` to the user Mod folder as `acmv_doc`. Set `ACMV_CONFIG_PATH` to the absolute preset JSON path or copy the JSON into the workbench's config folder. Restart and select the ACMV workbench.
- [CADCraft](integrations/cadcraft/README.md) — Open `integrations/cadcraft/ACMV.dxf`, Save As a new drawing and use ByLayer. With ezdxf installed, run `python3 integrations/cadcraft/acmv.py adjusted.dxf --source existing.dxf` for an existing drawing.

Revit matches uppercase codes of up to four letters at the start/end of the value or next to spaces, hyphens, underscores or slashes on both sides. Use `FA-01` instead of `FA01`. Longer descriptions use substring matching. Review overlapping filters in Revit. Failed batches can leave successful files on disk.

## Build and test

Use .NET 8 SDK, Python 3.12 and NSIS 3 with Bash for packaging. From the repository root run:

```sh
dotnet build AcmvDoc.sln -c "Release R25"
dotnet build AcmvDoc.sln -c "Release R26"
dotnet test tests/AcmvDoc.Core.Tests -c Release
python3 -m pip install ezdxf==1.4.5
python3 -m unittest discover -s tests/integrations
(cd integrations/cadcraft && python3 -m unittest)
bash scripts/build-installer.sh
```

The installer is written to `dist/AcmvDoc-Setup-0.4.0.exe`. CI skips the CADCraft CLI test when the app is absent. Blender and FreeCAD host checks live under `tests/integrations/run_*_e2e.py` and require the corresponding applications.

## Licensing

[MIT](LICENSE) applies to AcmvDoc except the [Blender extension](integrations/blender/acmv_doc/blender_manifest.toml), distributed under [GPL-3.0-or-later](integrations/blender/acmv_doc/COPYING). Shared preset data remains MIT. Distribute the extension with its corresponding source and licenses.

The installer includes `Nice3point.Revit.Extensions` 2025.2.6 / 2026.1.6 under [MIT](NOTICE.txt). Autodesk Revit API assemblies are compile-time references supplied at runtime by Revit. The Schematic, Clash Check, and Model Check UIs use the .NET 8 Windows Desktop (`System.Windows.Forms`) runtime shipped with Revit 2025 / 2026 (no additional runtime NuGet packages). The CADCraft helper uses separately installed `ezdxf` (MIT). `Microsoft.NET.Test.Sdk` (MIT) and `xUnit` and its Visual Studio runner (Apache-2.0) are test dependencies. Host applications and Bonsai are installed separately.

## ACI Color ID -> Lineweight (mm) -> CP 83 Layer -> System Mapping Table

DWG export assigns colours by category (ducts or pipes), not by individual system. The system colours below are reference values for Revit and the CTB guide. Check actual DWG colours before plotting.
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

1. **Apply View Template**: Open an ACMV Revit model containing Arch/Struct links, non-ACMV MEP services, and ACMV systems. Select target sheets or floor plans and click **`Setup & Apply View Template`**.
   - Verify Arch/Struct links and Electrical/Plumbing/Fire categories display thin muted grey halftone.
   - Verify Supply Air, Return Air, Exhaust Air, Fresh Air, Smoke Control, CHWS/CHWR, Condensate, and ACMV Equipment display sharp colored linework.
   - Verify `DisplayStyle = HiddenLine` and Shadows, Depth Cueing, and Sketchy Lines are all OFF.
2. **Generate Schematic & Place on Sheet**: Click **`MEP Schematic`**, review the Pre-Check window, draw into a Drafting View, confirm post-draw count verification matches, add a manual note to test Extensible Storage regeneration, and place the Drafting View onto a Sheet.
3. **Verify Revit Line Weights Table**: In Revit, open `Manage > Additional Settings > Line Weights` and verify scale `1:100` matches ISO pen widths (`LW1=0.09`, `LW4=0.25`, `LW5=0.35`, `LW6=0.50`, `LW7=0.70 mm`).
4. **Run Batch Export**: Select 2–3 sheets (including the schematic sheet) and click **`Export PDF + DWG Pack`**.
5. **Check Vector PDF Sharpness & File Size**:
   - Open an exported PDF in Adobe Acrobat / Bluebeam / Chrome and zoom to **800%–1600%**. Lines, duct edges, schematic symbols, and tags must remain crisp vectors (no pixelation).
   - Check `Drawing_Register.csv` -> `PDF Size (KB)` column to confirm compact vector file size.
6. **Check AutoCAD DWG Layers & CTB Parity**:
   - Open the exported `.dwg` in AutoCAD (or DWG TrueView).
   - Run `LAYER` and compare category colours and layer names with the project requirements. Duct and pipe colours are assigned by category.
   - Plot the DWG using a CTB configured with the pen widths & screening in `CTB_Mapping_Guide.csv` and overlay/compare side-by-side against the Revit Vector PDF and direct Revit Print.
