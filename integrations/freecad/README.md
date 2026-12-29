# AcmvDoc — FreeCAD 26.3+ Workbench & Macro (IFC -> CP 83 Styling, DXF & PDF)

Applies Singapore CP 83 ACMV/MEP system colors, line widths, and Draft layers from the single repository preset `config/acmv-doc-config.json` to IFC-imported objects in FreeCAD, and exports 2D plan DXF (with CP 83 layers, ACI color indices, and DXF lineweights) plus Vector PDF.

Author: AcmvDoc contributors

## Features

- Reads all RGB colors, ACI indices, ISO lineweights, halftone flags, CP 83 layer codes, and matching tokens dynamically from `config/acmv-doc-config.json`.
- Supports both **NativeIFC** (`nativeifc`) and legacy **Arch / `importers.importIFC`** objects.
- Applies `ShapeColor`, `LineColor`, `LineWidth`, and `Draft` CP 83 layers (`M-ACON-DUCT-SUPP`, `M-ACON-DUCT-RETN`, `M-CWAT-CHWS`, `A-BASE-LINK`, etc.).
- Mutes Architectural, Structural, and Non-ACMV MEP services in grey.
- Never guesses unknown systems: leaves unclassified elements uncolored and reports their exact count.
- Exports:
  - **2D Plan DXF (R2000 / AC1015)** using OpenCASCADE HLR projection (`TechDraw.projectEx`) with CP 83 layer table, ACI color IDs, DXF lineweights (1/100 mm), and `BYLAYER` entities.
  - **2D Vector PDF (A3 landscape)** with exact RGB colors, ISO mm lineweights, background-first draw order, and CP 83 legend.
  - **CSV Classification Report** listing styled counts and unclassified elements.

## Installation (FreeCAD 26.3.0+)

### Option 1: Install as the `ACMV` Workbench (Recommended)

1. Locate your FreeCAD user `Mod` folder:
   - macOS: `~/Library/Application Support/FreeCAD/Mod/`
   - Windows: `%AppData%\FreeCAD\Mod\`
   - Linux: `~/.local/share/FreeCAD/Mod/`
2. Copy the `integrations/freecad/` folder to `Mod/acmv_doc/` (so `Mod/acmv_doc/Init.py`, `Mod/acmv_doc/InitGui.py`, and `Mod/acmv_doc/acmv_doc/` are inside it).
3. Copy or link `config/acmv-doc-config.json` to `Mod/acmv_doc/config/acmv-doc-config.json` (or set environment variable `ACMV_CONFIG_PATH` to your repo's `config/acmv-doc-config.json`).
4. Restart FreeCAD -> switch to the **`ACMV`** workbench -> use **`Apply ACMV Colors`** and **`Export CP 83 DXF + PDF`**.

### Option 2: Run as a Standalone Macro

1. Copy `integrations/freecad/AcmvDocStyle.FCMacro` and the `integrations/freecad/acmv_doc/` folder into your FreeCAD Macro folder.
2. Set `ACMV_CONFIG_PATH` (or place `config/acmv-doc-config.json` alongside the macro).
3. Open/import an IFC model in FreeCAD -> `Macro > Macros...` -> run `AcmvDocStyle.FCMacro`.
