#!/usr/bin/env python3
"""Build and validate the installable Blender 5.3+ extension .zip.

Copies ``config/acmv-doc-config.json`` and ``config/CTB_Mapping_Guide.csv`` from
the single repository ``config/`` folder into the staging package at build time
so no color tables are duplicated in source code.
"""

from __future__ import annotations

import argparse
from pathlib import Path
import shutil
import subprocess
import tempfile
import zipfile


REPO_ROOT = Path(__file__).resolve().parents[2]
EXT_SRC_DIR = Path(__file__).resolve().parent / "acmv_doc"
CONFIG_SRC_DIR = REPO_ROOT / "config"
DEFAULT_DIST_DIR = Path(__file__).resolve().parent / "dist"
DEFAULT_BLENDER_BIN = "/Applications/Blender.app/Contents/MacOS/Blender"


def build_extension_zip(
    output_dir: Path = DEFAULT_DIST_DIR,
    blender_bin: str | None = DEFAULT_BLENDER_BIN,
    validate: bool = True,
) -> Path:
    config_json = CONFIG_SRC_DIR / "acmv-doc-config.json"
    ctb_csv = CONFIG_SRC_DIR / "CTB_Mapping_Guide.csv"
    if not config_json.is_file():
        raise FileNotFoundError(f"Missing single-source config JSON: {config_json}")

    output_dir.mkdir(parents=True, exist_ok=True)
    zip_path = output_dir / "acmv_doc-0.1.0.zip"

    with tempfile.TemporaryDirectory(prefix="acmv_doc_blender_ext_") as tmp:
        stage_dir = Path(tmp) / "acmv_doc"
        shutil.copytree(
            EXT_SRC_DIR,
            stage_dir,
            ignore=shutil.ignore_patterns("__pycache__", "*.pyc", ".DS_Store"),
        )
        shutil.copy2(REPO_ROOT / "LICENSE", stage_dir / "LICENSE-MIT.txt")
        bundled_cfg = stage_dir / "config"
        bundled_cfg.mkdir(parents=True, exist_ok=True)
        shutil.copy2(config_json, bundled_cfg / config_json.name)
        if ctb_csv.is_file():
            shutil.copy2(ctb_csv, bundled_cfg / ctb_csv.name)

        blender_exe = Path(blender_bin) if blender_bin else None
        if blender_exe and blender_exe.is_file():
            cmd = [
                str(blender_exe),
                "--command",
                "extension",
                "build",
                "--source-dir",
                str(stage_dir),
                "--output-filepath",
                str(zip_path),
            ]
            proc = subprocess.run(cmd, capture_output=True, text=True, check=False)
            if proc.returncode != 0:
                raise RuntimeError(
                    f"Blender extension build failed ({proc.returncode}):\n"
                    f"STDOUT:\n{proc.stdout}\nSTDERR:\n{proc.stderr}"
                )
            if validate:
                val_cmd = [
                    str(blender_exe),
                    "--command",
                    "extension",
                    "validate",
                    str(zip_path),
                ]
                val_proc = subprocess.run(val_cmd, capture_output=True, text=True, check=False)
                if val_proc.returncode != 0:
                    raise RuntimeError(
                        f"Blender extension validate failed ({val_proc.returncode}):\n"
                        f"STDOUT:\n{val_proc.stdout}\nSTDERR:\n{val_proc.stderr}"
                    )
        else:
            with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
                for file_path in sorted(stage_dir.rglob("*")):
                    if file_path.is_file():
                        arcname = file_path.relative_to(stage_dir)
                        zf.write(file_path, arcname.as_posix())

    return zip_path


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Build AcmvDoc Blender extension .zip")
    parser.add_argument("--output-dir", type=Path, default=DEFAULT_DIST_DIR)
    parser.add_argument("--blender", default=DEFAULT_BLENDER_BIN)
    parser.add_argument("--no-validate", action="store_true")
    args = parser.parse_args(argv)

    zip_path = build_extension_zip(
        output_dir=args.output_dir,
        blender_bin=args.blender,
        validate=not args.no_validate,
    )
    print(f"Built Blender extension: {zip_path}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
