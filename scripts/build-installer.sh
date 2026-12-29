#!/usr/bin/env bash
set -euo pipefail

APP_VERSION="${APP_VERSION:-0.1.0}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"

R25_OUT="${ROOT_DIR}/src/AcmvDoc.Revit/bin/Release R25/Revit2025"
R26_OUT="${ROOT_DIR}/src/AcmvDoc.Revit/bin/Release R26/Revit2026"
DIST_DIR="${ROOT_DIR}/dist"
NSI_SCRIPT="${ROOT_DIR}/installer/AcmvDoc.nsi"
INSTALLER_EXE="${DIST_DIR}/AcmvDoc-Setup-${APP_VERSION}.exe"

require_cmd() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "ERROR: Required command '$1' not found in PATH." >&2
    exit 1
  fi
}

require_cmd dotnet
require_cmd makensis

echo "==> [1/5] Building Revit 2025 (Release R25, v${APP_VERSION})..."
dotnet build "${ROOT_DIR}/AcmvDoc.sln" -c "Release R25" -p:Version="${APP_VERSION}" -p:DebugType=None -p:DebugSymbols=false --no-incremental

echo "==> [2/5] Building Revit 2026 (Release R26, v${APP_VERSION})..."
dotnet build "${ROOT_DIR}/AcmvDoc.sln" -c "Release R26" -p:Version="${APP_VERSION}" -p:DebugType=None -p:DebugSymbols=false --no-incremental

echo "==> [3/5] Running Core unit tests..."
dotnet test "${ROOT_DIR}/tests/AcmvDoc.Core.Tests/AcmvDoc.Core.Tests.csproj" -c Release

echo "==> [4/5] Verifying expected payload files for R25 and R26..."
EXPECTED_FILES=(
  "AcmvDoc.addin"
  "AcmvDoc.Revit.dll"
  "AcmvDoc.Core.dll"
  "Nice3point.Revit.Extensions.dll"
  "AcmvDoc.Revit.deps.json"
  "Config/acmv-doc-config.json"
  "Config/CTB_Mapping_Guide.csv"
)

for dir in "${R25_OUT}" "${R26_OUT}"; do
  for rel in "${EXPECTED_FILES[@]}"; do
    if [[ ! -f "${dir}/${rel}" ]]; then
      echo "ERROR: Missing expected payload file: ${dir}/${rel}" >&2
      exit 1
    fi
  done

  # Guard against newly added runtime DLLs not yet listed in AcmvDoc.nsi
  while IFS= read -r dll_path; do
    dll_name="$(basename "${dll_path}")"
    case "${dll_name}" in
      AcmvDoc.Revit.dll|AcmvDoc.Core.dll|Nice3point.Revit.Extensions.dll)
        ;;
      *)
        echo "ERROR: Unexpected DLL in build output (${dll_path}); add it to installer/AcmvDoc.nsi and scripts/build-installer.sh." >&2
        exit 1
        ;;
    esac
  done < <(find "${dir}" -maxdepth 1 -type f -name '*.dll' | sort)
done

mkdir -p "${DIST_DIR}"

echo "==> [5/5] Building NSIS installer -> ${INSTALLER_EXE}..."
makensis \
  -V3 \
  -DAPP_VERSION="${APP_VERSION}" \
  -DR25_DIR="${R25_OUT}" \
  -DR26_DIR="${R26_OUT}" \
  -DOUT_FILE="${INSTALLER_EXE}" \
  "${NSI_SCRIPT}"

if [[ ! -f "${INSTALLER_EXE}" ]]; then
  echo "ERROR: Expected installer output was not created: ${INSTALLER_EXE}" >&2
  exit 1
fi

SIZE_BYTES="$(wc -c < "${INSTALLER_EXE}" | tr -d ' ')"
if command -v shasum >/dev/null 2>&1; then
  SHA256="$(shasum -a 256 "${INSTALLER_EXE}" | awk '{print $1}')"
elif command -v sha256sum >/dev/null 2>&1; then
  SHA256="$(sha256sum "${INSTALLER_EXE}" | awk '{print $1}')"
else
  SHA256="(unavailable)"
fi

echo ""
echo "Build complete:"
echo "  Installer : ${INSTALLER_EXE}"
echo "  Size      : ${SIZE_BYTES} bytes"
echo "  SHA-256   : ${SHA256}"
