# AcmvDoc — Blender 5.3+ Extension (Bonsai IFC)

Applies Singapore CP 83 ACMV/MEP system colors from the single repository preset `config/acmv-doc-config.json` to IFC models opened in Blender via **Bonsai** (`bonsai` / `ifcopenshell`).

Maintainer: AcmvDoc contributors

## Features

- Reads all RGB colors, ACI indices, ISO lineweights, halftone flags, CP 83 layer codes, and matching tokens dynamically from `config/acmv-doc-config.json`.
- Classifies ducts, fittings, dampers, air terminals, chilled water / condensate pipes, and ACMV equipment from IFC systems (`IfcDistributionSystem`), `PredefinedType`, and property sets (`Pset_*`).
- Mutes Architectural, Structural, and Non-ACMV MEP (Electrical, Plumbing, Fire Protection) elements in grey halftone materials.
- Uses whole-token matching so short codes (`RA`, `EA`, `CD`, `SA`, `FA`, `OA`, `MV`) never match inside unrelated words (`Radiator`, `Area`, `Head`, `Beam`, `SCDF`, `ACMV`).
- Never guesses unknown systems: leaves unclassified elements uncolored and reports their exact count.
- Shows a clear diagnostic message if Bonsai is not installed/enabled or no IFC model is loaded.
- Optional export of a CP 83 classification CSV report and Bonsai SVG CSS stylesheet.

## Installation (Blender 5.3.1+)

1. Ensure **Bonsai** is installed and enabled (`Edit > Preferences > Get Extensions > Bonsai`).
2. Open `Edit > Preferences > Extensions` -> click the top-right dropdown menu (`v`) -> **Install from Disk...**.
3. Select `integrations/blender/dist/acmv_doc-0.1.0.zip`.
4. Open an IFC model in Bonsai (`File > Open IFC Project`).
5. In the 3D Viewport press `N` -> open the **`ACMV`** tab -> click **`Apply ACMV Colors (Bonsai IFC)`**.

## Rebuilding the `.zip` Package

```bash
python3 integrations/blender/build_extension.py
```

This bundles `config/acmv-doc-config.json` and `config/CTB_Mapping_Guide.csv` directly from `config/` and validates the resulting `.zip` using `Blender --command extension build` and `validate`.
