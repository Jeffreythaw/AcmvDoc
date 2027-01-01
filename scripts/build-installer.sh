#!/usr/bin/env bash
set -euo pipefail

APP_VERSION="${APP_VERSION:-0.5.2}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"

R25_OUT="${ROOT_DIR}/src/AcmvDoc.Revit/bin/Release R25/Revit2025"
R26_OUT="${ROOT_DIR}/src/AcmvDoc.Revit/bin/Release R26/Revit2026"
R25_SCHEM_OUT="${ROOT_DIR}/src/AcmvDoc.Schematic/bin/Release R25/Revit2025"
R26_SCHEM_OUT="${ROOT_DIR}/src/AcmvDoc.Schematic/bin/Release R26/Revit2026"
R25_CLASH_OUT="${ROOT_DIR}/src/AcmvDoc.ClashCheck/bin/Release R25/Revit2025"
R26_CLASH_OUT="${ROOT_DIR}/src/AcmvDoc.ClashCheck/bin/Release R26/Revit2026"
R25_MODEL_OUT="${ROOT_DIR}/src/AcmvDoc.ModelCheck/bin/Release R25/Revit2025"
R26_MODEL_OUT="${ROOT_DIR}/src/AcmvDoc.ModelCheck/bin/Release R26/Revit2026"
DIST_DIR="${ROOT_DIR}/dist"
NSI_SCRIPT="${ROOT_DIR}/installer/AcmvDoc.nsi"
INSTALLER_EXE="${DIST_DIR}/AcmvDoc-Setup-${APP_VERSION}.exe"

require_cmd() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "ERROR: Required command '$1' not found in PATH." >&2
    exit 1
  fi
}

sha256_file() {
  if command -v shasum >/dev/null 2>&1; then
    shasum -a 256 "$1" | awk '{print $1}'
  elif command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  else
    echo "unavailable"
  fi
}

require_cmd dotnet
require_cmd makensis

echo "==> [1/6] Building Revit 2025 (Release R25, v${APP_VERSION})..."
dotnet build "${ROOT_DIR}/AcmvDoc.sln" -c "Release R25" -p:Version="${APP_VERSION}" -p:DebugType=None -p:DebugSymbols=false --no-incremental

echo "==> [2/6] Building Revit 2026 (Release R26, v${APP_VERSION})..."
dotnet build "${ROOT_DIR}/AcmvDoc.sln" -c "Release R26" -p:Version="${APP_VERSION}" -p:DebugType=None -p:DebugSymbols=false --no-incremental

echo "==> [3/6] Running Core unit tests..."
dotnet test "${ROOT_DIR}/tests/AcmvDoc.Core.Tests/AcmvDoc.Core.Tests.csproj" -c Release

echo "==> [4/6] Verifying expected payload files and shared DLL parity for R25 and R26..."
DOC_EXPECTED_FILES=(
  "AcmvDoc.addin"
  "AcmvDoc.Revit.dll"
  "AcmvDoc.Core.dll"
  "Nice3point.Revit.Extensions.dll"
  "AcmvDoc.Revit.deps.json"
  "Config/acmv-doc-config.json"
  "Config/CTB_Mapping_Guide.csv"
)

SCHEM_EXPECTED_FILES=(
  "AcmvDoc.Schematic.addin"
  "AcmvDoc.Schematic.dll"
  "AcmvDoc.Core.dll"
  "Nice3point.Revit.Extensions.dll"
  "AcmvDoc.Schematic.deps.json"
  "Config/acmv-doc-config.json"
  "Config/CTB_Mapping_Guide.csv"
)

CLASH_EXPECTED_FILES=(
  "AcmvDoc.ClashCheck.addin"
  "AcmvDoc.ClashCheck.dll"
  "AcmvDoc.Core.dll"
  "Nice3point.Revit.Extensions.dll"
  "AcmvDoc.ClashCheck.deps.json"
  "Config/acmv-doc-config.json"
  "Config/CTB_Mapping_Guide.csv"
)

MODEL_EXPECTED_FILES=(
  "AcmvDoc.ModelCheck.addin"
  "AcmvDoc.ModelCheck.dll"
  "AcmvDoc.Core.dll"
  "Nice3point.Revit.Extensions.dll"
  "AcmvDoc.ModelCheck.deps.json"
  "Config/acmv-doc-config.json"
  "Config/CTB_Mapping_Guide.csv"
)

for dir in "${R25_OUT}" "${R26_OUT}"; do
  for rel in "${DOC_EXPECTED_FILES[@]}"; do
    if [[ ! -f "${dir}/${rel}" ]]; then
      echo "ERROR: Missing expected Documentation payload file: ${dir}/${rel}" >&2
      exit 1
    fi
  done

  while IFS= read -r dll_path; do
    dll_name="$(basename "${dll_path}")"
    case "${dll_name}" in
      AcmvDoc.Revit.dll|AcmvDoc.Core.dll|Nice3point.Revit.Extensions.dll)
        ;;
      *)
        echo "ERROR: Unexpected DLL in Documentation build output (${dll_path}); add it to installer/AcmvDoc.nsi and scripts/build-installer.sh." >&2
        exit 1
        ;;
    esac
  done < <(find "${dir}" -maxdepth 1 -type f -name '*.dll' | sort)
done

for dir in "${R25_SCHEM_OUT}" "${R26_SCHEM_OUT}"; do
  for rel in "${SCHEM_EXPECTED_FILES[@]}"; do
    if [[ ! -f "${dir}/${rel}" ]]; then
      echo "ERROR: Missing expected Schematic payload file: ${dir}/${rel}" >&2
      exit 1
    fi
  done

  while IFS= read -r dll_path; do
    dll_name="$(basename "${dll_path}")"
    case "${dll_name}" in
      AcmvDoc.Schematic.dll|AcmvDoc.Core.dll|Nice3point.Revit.Extensions.dll)
        ;;
      *)
        echo "ERROR: Unexpected DLL in Schematic build output (${dll_path}); add it to installer/AcmvDoc.nsi and scripts/build-installer.sh." >&2
        exit 1
        ;;
    esac
  done < <(find "${dir}" -maxdepth 1 -type f -name '*.dll' | sort)
done

for dir in "${R25_CLASH_OUT}" "${R26_CLASH_OUT}"; do
  for rel in "${CLASH_EXPECTED_FILES[@]}"; do
    if [[ ! -f "${dir}/${rel}" ]]; then
      echo "ERROR: Missing expected Clash Check payload file: ${dir}/${rel}" >&2
      exit 1
    fi
  done

  while IFS= read -r dll_path; do
    dll_name="$(basename "${dll_path}")"
    case "${dll_name}" in
      AcmvDoc.ClashCheck.dll|AcmvDoc.Core.dll|Nice3point.Revit.Extensions.dll)
        ;;
      *)
        echo "ERROR: Unexpected DLL in Clash Check build output (${dll_path}); add it to installer/AcmvDoc.nsi and scripts/build-installer.sh." >&2
        exit 1
        ;;
    esac
  done < <(find "${dir}" -maxdepth 1 -type f -name '*.dll' | sort)
done

for dir in "${R25_MODEL_OUT}" "${R26_MODEL_OUT}"; do
  for rel in "${MODEL_EXPECTED_FILES[@]}"; do
    if [[ ! -f "${dir}/${rel}" ]]; then
      echo "ERROR: Missing expected Model Check payload file: ${dir}/${rel}" >&2
      exit 1
    fi
  done

  while IFS= read -r dll_path; do
    dll_name="$(basename "${dll_path}")"
    case "${dll_name}" in
      AcmvDoc.ModelCheck.dll|AcmvDoc.Core.dll|Nice3point.Revit.Extensions.dll)
        ;;
      *)
        echo "ERROR: Unexpected DLL in Model Check build output (${dll_path}); add it to installer/AcmvDoc.nsi and scripts/build-installer.sh." >&2
        exit 1
        ;;
    esac
  done < <(find "${dir}" -maxdepth 1 -type f -name '*.dll' | sort)
done

# Verify shared DLLs match identically across Documentation, Schematic, Clash Check, and Model Check outputs per Revit year
for quartet in "${R25_OUT}:${R25_SCHEM_OUT}:${R25_CLASH_OUT}:${R25_MODEL_OUT}" "${R26_OUT}:${R26_SCHEM_OUT}:${R26_CLASH_OUT}:${R26_MODEL_OUT}"; do
  IFS=':' read -r doc_dir schem_dir clash_dir model_dir <<< "${quartet}"
  for shared_dll in "AcmvDoc.Core.dll" "Nice3point.Revit.Extensions.dll"; do
    h1="$(sha256_file "${doc_dir}/${shared_dll}")"
    h2="$(sha256_file "${schem_dir}/${shared_dll}")"
    h3="$(sha256_file "${clash_dir}/${shared_dll}")"
    h4="$(sha256_file "${model_dir}/${shared_dll}")"
    if [[ "${h1}" != "${h2}" || "${h1}" != "${h3}" || "${h1}" != "${h4}" ]]; then
      echo "ERROR: Shared DLL mismatch for ${shared_dll} across ${doc_dir} (${h1}), ${schem_dir} (${h2}), ${clash_dir} (${h3}), and ${model_dir} (${h4})." >&2
      exit 1
    fi
  done
done

echo "==> [5/6] Checking built DLLs for leaked host /Users/ paths..."
for dll_path in \
  "${R25_OUT}/AcmvDoc.Core.dll" \
  "${R25_OUT}/AcmvDoc.Revit.dll" \
  "${R25_SCHEM_OUT}/AcmvDoc.Schematic.dll" \
  "${R25_CLASH_OUT}/AcmvDoc.ClashCheck.dll" \
  "${R25_MODEL_OUT}/AcmvDoc.ModelCheck.dll" \
  "${R26_OUT}/AcmvDoc.Core.dll" \
  "${R26_OUT}/AcmvDoc.Revit.dll" \
  "${R26_SCHEM_OUT}/AcmvDoc.Schematic.dll" \
  "${R26_CLASH_OUT}/AcmvDoc.ClashCheck.dll" \
  "${R26_MODEL_OUT}/AcmvDoc.ModelCheck.dll"; do
  if LC_ALL=C grep -q "/Users/" "${dll_path}"; then
    echo "ERROR: Host path '/Users/' found embedded in ${dll_path}!" >&2
    exit 1
  fi
done

mkdir -p "${DIST_DIR}"

echo "==> [6/6] Building NSIS installer -> ${INSTALLER_EXE}..."
makensis \
  -V3 \
  -DAPP_VERSION="${APP_VERSION}" \
  -DR25_DIR="${R25_OUT}" \
  -DR26_DIR="${R26_OUT}" \
  -DR25_SCHEM_DIR="${R25_SCHEM_OUT}" \
  -DR26_SCHEM_DIR="${R26_SCHEM_OUT}" \
  -DR25_CLASH_DIR="${R25_CLASH_OUT}" \
  -DR26_CLASH_DIR="${R26_CLASH_OUT}" \
  -DR25_MODEL_DIR="${R25_MODEL_OUT}" \
  -DR26_MODEL_DIR="${R26_MODEL_OUT}" \
  -DOUT_FILE="${INSTALLER_EXE}" \
  "${NSI_SCRIPT}"

if [[ ! -f "${INSTALLER_EXE}" ]]; then
  echo "ERROR: Expected installer output was not created: ${INSTALLER_EXE}" >&2
  exit 1
fi

SIZE_BYTES="$(wc -c < "${INSTALLER_EXE}" | tr -d ' ')"
SHA256="$(sha256_file "${INSTALLER_EXE}")"

echo ""
echo "Build complete:"
echo "  Installer : ${INSTALLER_EXE}"
echo "  Size      : ${SIZE_BYTES} bytes"
echo "  SHA-256   : ${SHA256}"
