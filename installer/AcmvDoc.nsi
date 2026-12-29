; AcmvDoc Revit 2025 / 2026 Per-User Windows Installer (NSIS 3.x)
; Supports selectable components per Revit version ("Documentation & Export", "Schematic", "Clash Check", and "Model Check"),
; modify (add/remove) on re-run, upgrade from v0.1.0 / v0.2.0 / v0.3.0, silent CLI switches (/COMPONENTS=doc,schematic,clash,model),
; and preserving %AppData%\AcmvDoc.
; Built cross-platform via makensis (macOS / Linux / Windows).

Unicode True

!ifndef APP_VERSION
  !define APP_VERSION "0.4.0"
!endif
!ifndef APP_NAME
  !define APP_NAME "AcmvDoc"
!endif
!ifndef APP_PUBLISHER
  !define APP_PUBLISHER "AcmvDoc contributors"
!endif
!ifndef R25_DIR
  !define R25_DIR "../src/AcmvDoc.Revit/bin/Release R25/Revit2025"
!endif
!ifndef R26_DIR
  !define R26_DIR "../src/AcmvDoc.Revit/bin/Release R26/Revit2026"
!endif
!ifndef R25_SCHEM_DIR
  !define R25_SCHEM_DIR "../src/AcmvDoc.Schematic/bin/Release R25/Revit2025"
!endif
!ifndef R26_SCHEM_DIR
  !define R26_SCHEM_DIR "../src/AcmvDoc.Schematic/bin/Release R26/Revit2026"
!endif
!ifndef R25_CLASH_DIR
  !define R25_CLASH_DIR "../src/AcmvDoc.ClashCheck/bin/Release R25/Revit2025"
!endif
!ifndef R26_CLASH_DIR
  !define R26_CLASH_DIR "../src/AcmvDoc.ClashCheck/bin/Release R26/Revit2026"
!endif
!ifndef R25_MODEL_DIR
  !define R25_MODEL_DIR "../src/AcmvDoc.ModelCheck/bin/Release R25/Revit2025"
!endif
!ifndef R26_MODEL_DIR
  !define R26_MODEL_DIR "../src/AcmvDoc.ModelCheck/bin/Release R26/Revit2026"
!endif
!ifndef OUT_FILE
  !define OUT_FILE "../dist/AcmvDoc-Setup-${APP_VERSION}.exe"
!endif

!define DEFAULT_TAB_NAME "ACMV"
!define MAX_TAB_NAME_LEN 30
!define UNINST_REG_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\AcmvDoc"
!define UNINST_DIR "$LOCALAPPDATA\AcmvDoc"
!define UNINST_EXE "${UNINST_DIR}\Uninstall.exe"
!define USER_CONFIG_DIR "$APPDATA\AcmvDoc"
!define TAB_NAME_FILE "${USER_CONFIG_DIR}\tab-name.txt"

;--------------------------------
; General Attributes
;--------------------------------

Name "${APP_NAME} ${APP_VERSION}"
OutFile "${OUT_FILE}"
RequestExecutionLevel user
SetCompressor /SOLID lzma
BrandingText "${APP_PUBLISHER} - v${APP_VERSION}"
ShowInstDetails show
ShowUnInstDetails show

VIProductVersion "${APP_VERSION}.0"
VIAddVersionKey "ProductName" "${APP_NAME}"
VIAddVersionKey "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey "FileDescription" "${APP_NAME} Installer for Autodesk Revit 2025/2026"
VIAddVersionKey "FileVersion" "${APP_VERSION}.0"
VIAddVersionKey "ProductVersion" "${APP_VERSION}"
VIAddVersionKey "LegalCopyright" "Copyright (c) ${APP_PUBLISHER}"

;--------------------------------
; Includes
;--------------------------------

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "Sections.nsh"
!include "StrFunc.nsh"
!include "nsDialogs.nsh"
!include "FileFunc.nsh"
!include "WordFunc.nsh"

; Initialize required StrFunc functions for installer and uninstaller
${StrStr}
${UnStrStr}

;--------------------------------
; Variables
;--------------------------------

Var HasRevit2025
Var HasRevit2026
Var ExistingR25Doc
Var ExistingR25Schem
Var ExistingR25Clash
Var ExistingR25Model
Var ExistingR26Doc
Var ExistingR26Schem
Var ExistingR26Clash
Var ExistingR26Model
Var PrevDisplayVersion
Var IsUpgradeFromV01
Var IsUpgradeFromV02
Var IsUpgradeFromV03
Var IsModifyMode
Var WantDoc
Var WantSchem
Var WantClash
Var WantModel
Var WantR25
Var WantR26
Var TabName
Var TabNameDialog
Var TabNameText

;--------------------------------
; Modern UI Configuration
;--------------------------------

!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_SMALLDESC

!define MUI_WELCOMEPAGE_TITLE "Welcome to ${APP_NAME} ${APP_VERSION} Setup"
!define MUI_WELCOMEPAGE_TEXT "This wizard installs, modifies, or upgrades ${APP_NAME} (${APP_VERSION}) for Autodesk Revit 2025 and/or 2026 for the current Windows user (no Administrator rights required).$\r$\n$\r$\nChoose 'Documentation & Export', 'Schematic', 'Clash Check', 'Model Check', or any combination per Revit version. Installed add-ins work independently and share one ribbon tab.$\r$\n$\r$\nPlease close Autodesk Revit before continuing."
!insertmacro MUI_PAGE_WELCOME

!define MUI_COMPONENTSPAGE_TEXT_TOP "Select the add-in component(s) to install per Revit version. Re-running Setup shows installed components so you can add or remove them. At least one component must remain selected."
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE ComponentsPageLeave
!insertmacro MUI_PAGE_COMPONENTS

Page custom TabNamePageCreate TabNamePageLeave

!insertmacro MUI_PAGE_INSTFILES

!define MUI_FINISHPAGE_TITLE "Setup Complete"
!define MUI_FINISHPAGE_TEXT "${APP_NAME} ${APP_VERSION} setup has completed.$\r$\n$\r$\nStart Autodesk Revit and open the '$TabName' ribbon tab. If prompted by Revit Security, choose 'Always Load'.$\r$\n$\r$\nEditable settings and tab-name.txt are preserved in:$\r$\n%AppData%\AcmvDoc\"
!insertmacro MUI_PAGE_FINISH

; Uninstaller pages
!define MUI_UNCONFIRMPAGE_TEXT_TOP "This will uninstall ${APP_NAME} ${APP_VERSION} and remove only the add-in files installed into your Autodesk Revit Addins folders.$\r$\n$\r$\nYour custom user settings (including acmv-doc-config.json and tab-name.txt) in %AppData%\AcmvDoc\ will be preserved."
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE un.ConfirmPageLeave
!insertmacro MUI_UNPAGE_CONFIRM

!insertmacro MUI_UNPAGE_INSTFILES

!define MUI_FINISHPAGE_TITLE "Uninstall Complete"
!define MUI_FINISHPAGE_TEXT "${APP_NAME} ${APP_VERSION} has been removed from your Autodesk Revit Addins folders.$\r$\n$\r$\nYour user configuration and tab-name.txt in %AppData%\AcmvDoc\ were kept untouched."
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "English"

;--------------------------------
; Helper Macros & Functions
;--------------------------------

!macro DEFINE_CHECK_REVIT_RUNNING UN STRSTR_MACRO
Function ${UN}CheckRevitNotRunning
  Push $0
  Push $1
  Push $2
  ${Do}
    nsExec::ExecToStack '"$SYSDIR\tasklist.exe" /FI "IMAGENAME eq Revit.exe" /FO CSV /NH'
    Pop $0
    Pop $1
    ${If} $0 != 0
      ${ExitDo}
    ${EndIf}
    ${${STRSTR_MACRO}} $2 $1 '"Revit.exe"'
    ${If} $2 == ""
      ${ExitDo}
    ${EndIf}
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION \
      "Autodesk Revit is currently running.$\r$\n$\r$\nPlease save your work and close all Autodesk Revit windows, then click Retry to continue or Cancel to exit." \
      /SD IDCANCEL IDRETRY ${UN}revit_retry
    Pop $2
    Pop $1
    Pop $0
    Abort
  ${UN}revit_retry:
  ${Loop}
  Pop $2
  Pop $1
  Pop $0
FunctionEnd
!macroend

!insertmacro DEFINE_CHECK_REVIT_RUNNING "" "StrStr"
!insertmacro DEFINE_CHECK_REVIT_RUNNING "un." "UnStrStr"

Function TrimTabName
  Exch $R0
  Push $R1
  Push $R2

  IntFmt $R2 "%c" 0xFEFF

  ${Do}
    StrCpy $R1 $R0 1
    ${If} $R1 == " "
    ${OrIf} $R1 == "$\t"
    ${OrIf} $R1 == "$\r"
    ${OrIf} $R1 == "$\n"
    ${OrIf} $R1 == $R2
      StrCpy $R0 $R0 "" 1
    ${Else}
      ${ExitDo}
    ${EndIf}
  ${Loop}

  ${Do}
    StrCpy $R1 $R0 1 -1
    ${If} $R1 == " "
    ${OrIf} $R1 == "$\t"
    ${OrIf} $R1 == "$\r"
    ${OrIf} $R1 == "$\n"
      StrCpy $R0 $R0 -1
    ${Else}
      ${ExitDo}
    ${EndIf}
  ${Loop}

  Pop $R2
  Pop $R1
  Exch $R0
FunctionEnd

Function IsValidTabName
  Exch $R0
  Push $R1
  StrCpy $R1 "0"

  ${If} $R0 == ""
    Goto done
  ${EndIf}

  StrLen $R1 $R0
  ${If} $R1 > ${MAX_TAB_NAME_LEN}
    StrCpy $R1 "0"
    Goto done
  ${EndIf}

  ${StrStr} $R1 $R0 "$\r"
  ${If} $R1 != ""
    StrCpy $R1 "0"
    Goto done
  ${EndIf}

  ${StrStr} $R1 $R0 "$\n"
  ${If} $R1 != ""
    StrCpy $R1 "0"
    Goto done
  ${EndIf}

  ${StrStr} $R1 $R0 "$\t"
  ${If} $R1 != ""
    StrCpy $R1 "0"
    Goto done
  ${EndIf}

  StrCpy $R1 "1"

done:
  Exch $R1
  Exch
  Pop $R0
FunctionEnd

Function ReadExistingTabName
  Push $3
  Push $0
  Push $1
  Push $2
  StrCpy $3 ""

  SetShellVarContext current
  ${IfNot} ${FileExists} "${TAB_NAME_FILE}"
    Goto done
  ${EndIf}

  ClearErrors
  FileOpen $0 "${TAB_NAME_FILE}" r
  ${If} ${Errors}
    Goto done
  ${EndIf}

  FileReadByte $0 $1
  FileReadByte $0 $2

  ${If} $1 == 255
  ${AndIf} $2 == 254
    FileReadUTF16LE $0 $3
  ${ElseIf} $1 == 239
  ${AndIf} $2 == 187
    FileReadByte $0 $1
    ${If} $1 != 191
      FileSeek $0 0 SET
    ${EndIf}
    FileRead $0 $3
  ${Else}
    FileSeek $0 0 SET
    FileRead $0 $3
  ${EndIf}

  FileClose $0

  Push $3
  Call TrimTabName
  Pop $3

  Push $3
  Call IsValidTabName
  Pop $1
  ${If} $1 != "1"
    StrCpy $3 ""
  ${EndIf}

done:
  Pop $2
  Pop $1
  Pop $0
  Exch $3
FunctionEnd

Function DetectRevitVersion
  Exch $R0
  Push $R1
  Push $R2
  StrCpy $R1 "0"

  ${If} ${FileExists} "$PROGRAMFILES64\Autodesk\Revit $R0\Revit.exe"
    StrCpy $R1 "1"
    Goto done
  ${EndIf}

  SetRegView 64

  ClearErrors
  EnumRegKey $R2 HKLM "SOFTWARE\Autodesk\Revit\$R0" 0
  ${IfNot} ${Errors}
  ${AndIf} $R2 != ""
    StrCpy $R1 "1"
    SetRegView lastused
    Goto done
  ${EndIf}

  ClearErrors
  ReadRegStr $R2 HKLM "SOFTWARE\Autodesk\Revit\Autodesk Revit $R0" "InstallationLocation"
  ${IfNot} ${Errors}
  ${AndIf} $R2 != ""
    StrCpy $R1 "1"
    SetRegView lastused
    Goto done
  ${EndIf}

  ClearErrors
  EnumRegValue $R2 HKLM "SOFTWARE\Autodesk\Revit\Autodesk Revit $R0" 0
  ${IfNot} ${Errors}
  ${AndIf} $R2 != ""
    StrCpy $R1 "1"
    SetRegView lastused
    Goto done
  ${EndIf}

  ClearErrors
  EnumRegKey $R2 HKCU "Software\Autodesk\Revit\Autodesk Revit $R0" 0
  ${IfNot} ${Errors}
  ${AndIf} $R2 != ""
    StrCpy $R1 "1"
    SetRegView lastused
    Goto done
  ${EndIf}

  SetRegView lastused

  SetShellVarContext current
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\$R0\*.*"
    StrCpy $R1 "1"
    Goto done
  ${EndIf}

  SetShellVarContext all
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\$R0\*.*"
    StrCpy $R1 "1"
  ${EndIf}
  SetShellVarContext current

done:
  Pop $R2
  Exch $R1
  Exch
  Pop $R0
FunctionEnd

;--------------------------------
; File Removal Macros (used by Modify-Remove and Uninstall)
;--------------------------------

!macro REMOVE_DOC_COMPONENT YEAR
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc.addin"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.Revit.dll"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.Revit.deps.json"
!macroend

!macro REMOVE_SCHEM_COMPONENT YEAR
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc.Schematic.addin"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.Schematic.dll"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.Schematic.deps.json"
!macroend

!macro REMOVE_CLASH_COMPONENT YEAR
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc.ClashCheck.addin"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.ClashCheck.dll"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.ClashCheck.deps.json"
!macroend

!macro REMOVE_MODEL_COMPONENT YEAR
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc.ModelCheck.addin"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.ModelCheck.dll"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.ModelCheck.deps.json"
!macroend

!macro REMOVE_SHARED_FILES YEAR
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.Core.dll"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\Nice3point.Revit.Extensions.dll"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\Config\acmv-doc-config.json"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\Config\CTB_Mapping_Guide.csv"
  RMDir "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\Config"
  RMDir "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc"
!macroend

!macro INSTALL_SHARED_FILES YEAR SRC_DIR
  SetOutPath "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc"
  File "${SRC_DIR}/AcmvDoc.Core.dll"
  File "${SRC_DIR}/Nice3point.Revit.Extensions.dll"

  SetOutPath "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\Config"
  File "${SRC_DIR}/Config/acmv-doc-config.json"
  File "${SRC_DIR}/Config/CTB_Mapping_Guide.csv"
!macroend

;--------------------------------
; Custom Page: Revit Ribbon Tab Name
;--------------------------------

Function TabNamePageCreate
  !insertmacro MUI_HEADER_TEXT "Revit Ribbon Tab Name" "Choose the shared ribbon tab name that will appear in Autodesk Revit."

  nsDialogs::Create 1018
  Pop $TabNameDialog
  ${If} $TabNameDialog == error
    Abort
  ${EndIf}

  ${NSD_CreateLabel} 0 0 100% 30u "Enter the tab name to display on the Autodesk Revit ribbon (1 to ${MAX_TAB_NAME_LEN} characters, Unicode supported).$\r$\nDefault is '${DEFAULT_TAB_NAME}'. All installed AcmvDoc components share this tab via %AppData%\AcmvDoc\tab-name.txt."
  Pop $0

  ${NSD_CreateLabel} 0 38u 100% 12u "Revit ribbon tab name:"
  Pop $0

  ${NSD_CreateText} 0 52u 100% 14u "$TabName"
  Pop $TabNameText

  ${NSD_SetFocus} $TabNameText
  nsDialogs::Show
FunctionEnd

Function TabNamePageLeave
  ${NSD_GetText} $TabNameText $0

  Push $0
  Call TrimTabName
  Pop $0

  ${If} $0 == ""
    MessageBox MB_OK|MB_ICONEXCLAMATION "Please enter a Revit ribbon tab name (cannot be empty)."
    Abort
  ${EndIf}

  StrLen $1 $0
  ${If} $1 > ${MAX_TAB_NAME_LEN}
    MessageBox MB_OK|MB_ICONEXCLAMATION "The Revit ribbon tab name must be ${MAX_TAB_NAME_LEN} characters or fewer (currently $1 characters)."
    Abort
  ${EndIf}

  Push $0
  Call IsValidTabName
  Pop $2
  ${If} $2 != "1"
    MessageBox MB_OK|MB_ICONEXCLAMATION "The Revit ribbon tab name contains invalid control characters. Please enter a single-line tab name."
    Abort
  ${EndIf}

  StrCpy $TabName $0
  Call CheckRevitNotRunning
FunctionEnd

;--------------------------------
; Installer Component Sections
;--------------------------------

SectionGroup /e "Revit 2025" SECGRP_R25

  Section "Documentation & Export" SEC_R25_DOC
    SetShellVarContext current
    DetailPrint "Installing Documentation & Export for Autodesk Revit 2025..."

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025"
    File "${R25_DIR}/AcmvDoc.addin"

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc"
    File "${R25_DIR}/AcmvDoc.Revit.dll"
    File "${R25_DIR}/AcmvDoc.Revit.deps.json"
  SectionEnd

  Section "Schematic" SEC_R25_SCHEM
    SetShellVarContext current
    DetailPrint "Installing Schematic (MEP / Electrical SLD / BMS) for Autodesk Revit 2025..."

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025"
    File "${R25_SCHEM_DIR}/AcmvDoc.Schematic.addin"

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc"
    File "${R25_SCHEM_DIR}/AcmvDoc.Schematic.dll"
    File "${R25_SCHEM_DIR}/AcmvDoc.Schematic.deps.json"
  SectionEnd

  Section "Clash Check" SEC_R25_CLASH
    SetShellVarContext current
    DetailPrint "Installing ACMV Clash Check for Autodesk Revit 2025..."

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025"
    File "${R25_CLASH_DIR}/AcmvDoc.ClashCheck.addin"

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc"
    File "${R25_CLASH_DIR}/AcmvDoc.ClashCheck.dll"
    File "${R25_CLASH_DIR}/AcmvDoc.ClashCheck.deps.json"
  SectionEnd

  Section "Model Check" SEC_R25_MODEL
    SetShellVarContext current
    DetailPrint "Installing ACMV Model Check for Autodesk Revit 2025..."

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025"
    File "${R25_MODEL_DIR}/AcmvDoc.ModelCheck.addin"

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc"
    File "${R25_MODEL_DIR}/AcmvDoc.ModelCheck.dll"
    File "${R25_MODEL_DIR}/AcmvDoc.ModelCheck.deps.json"
  SectionEnd

SectionGroupEnd

SectionGroup /e "Revit 2026" SECGRP_R26

  Section "Documentation & Export" SEC_R26_DOC
    SetShellVarContext current
    DetailPrint "Installing Documentation & Export for Autodesk Revit 2026..."

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026"
    File "${R26_DIR}/AcmvDoc.addin"

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc"
    File "${R26_DIR}/AcmvDoc.Revit.dll"
    File "${R26_DIR}/AcmvDoc.Revit.deps.json"
  SectionEnd

  Section "Schematic" SEC_R26_SCHEM
    SetShellVarContext current
    DetailPrint "Installing Schematic (MEP / Electrical SLD / BMS) for Autodesk Revit 2026..."

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026"
    File "${R26_SCHEM_DIR}/AcmvDoc.Schematic.addin"

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc"
    File "${R26_SCHEM_DIR}/AcmvDoc.Schematic.dll"
    File "${R26_SCHEM_DIR}/AcmvDoc.Schematic.deps.json"
  SectionEnd

  Section "Clash Check" SEC_R26_CLASH
    SetShellVarContext current
    DetailPrint "Installing ACMV Clash Check for Autodesk Revit 2026..."

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026"
    File "${R26_CLASH_DIR}/AcmvDoc.ClashCheck.addin"

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc"
    File "${R26_CLASH_DIR}/AcmvDoc.ClashCheck.dll"
    File "${R26_CLASH_DIR}/AcmvDoc.ClashCheck.deps.json"
  SectionEnd

  Section "Model Check" SEC_R26_MODEL
    SetShellVarContext current
    DetailPrint "Installing ACMV Model Check for Autodesk Revit 2026..."

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026"
    File "${R26_MODEL_DIR}/AcmvDoc.ModelCheck.addin"

    SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc"
    File "${R26_MODEL_DIR}/AcmvDoc.ModelCheck.dll"
    File "${R26_MODEL_DIR}/AcmvDoc.ModelCheck.deps.json"
  SectionEnd

SectionGroupEnd

Section -Post
  SetShellVarContext current

  ; --- Revit 2025 shared files & modify-remove reconciliation ---
  ${If} ${SectionIsSelected} ${SEC_R25_DOC}
  ${OrIf} ${SectionIsSelected} ${SEC_R25_SCHEM}
  ${OrIf} ${SectionIsSelected} ${SEC_R25_CLASH}
  ${OrIf} ${SectionIsSelected} ${SEC_R25_MODEL}
    DetailPrint "Updating shared AcmvDoc dependencies for Autodesk Revit 2025..."
    !insertmacro INSTALL_SHARED_FILES "2025" "${R25_DIR}"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25" 1
  ${Else}
    DetailPrint "Removing unselected Revit 2025 add-in files (if present)..."
    !insertmacro REMOVE_DOC_COMPONENT "2025"
    !insertmacro REMOVE_SCHEM_COMPONENT "2025"
    !insertmacro REMOVE_CLASH_COMPONENT "2025"
    !insertmacro REMOVE_MODEL_COMPONENT "2025"
    !insertmacro REMOVE_SHARED_FILES "2025"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25" 0
  ${EndIf}

  ${If} ${SectionIsSelected} ${SEC_R25_DOC}
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25Doc" 1
  ${Else}
    !insertmacro REMOVE_DOC_COMPONENT "2025"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25Doc" 0
  ${EndIf}

  ${If} ${SectionIsSelected} ${SEC_R25_SCHEM}
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25Schematic" 1
  ${Else}
    !insertmacro REMOVE_SCHEM_COMPONENT "2025"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25Schematic" 0
  ${EndIf}

  ${If} ${SectionIsSelected} ${SEC_R25_CLASH}
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25ClashCheck" 1
  ${Else}
    !insertmacro REMOVE_CLASH_COMPONENT "2025"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25ClashCheck" 0
  ${EndIf}

  ${If} ${SectionIsSelected} ${SEC_R25_MODEL}
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25ModelCheck" 1
  ${Else}
    !insertmacro REMOVE_MODEL_COMPONENT "2025"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25ModelCheck" 0
  ${EndIf}

  ; --- Revit 2026 shared files & modify-remove reconciliation ---
  ${If} ${SectionIsSelected} ${SEC_R26_DOC}
  ${OrIf} ${SectionIsSelected} ${SEC_R26_SCHEM}
  ${OrIf} ${SectionIsSelected} ${SEC_R26_CLASH}
  ${OrIf} ${SectionIsSelected} ${SEC_R26_MODEL}
    DetailPrint "Updating shared AcmvDoc dependencies for Autodesk Revit 2026..."
    !insertmacro INSTALL_SHARED_FILES "2026" "${R26_DIR}"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26" 1
  ${Else}
    DetailPrint "Removing unselected Revit 2026 add-in files (if present)..."
    !insertmacro REMOVE_DOC_COMPONENT "2026"
    !insertmacro REMOVE_SCHEM_COMPONENT "2026"
    !insertmacro REMOVE_CLASH_COMPONENT "2026"
    !insertmacro REMOVE_MODEL_COMPONENT "2026"
    !insertmacro REMOVE_SHARED_FILES "2026"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26" 0
  ${EndIf}

  ${If} ${SectionIsSelected} ${SEC_R26_DOC}
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26Doc" 1
  ${Else}
    !insertmacro REMOVE_DOC_COMPONENT "2026"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26Doc" 0
  ${EndIf}

  ${If} ${SectionIsSelected} ${SEC_R26_SCHEM}
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26Schematic" 1
  ${Else}
    !insertmacro REMOVE_SCHEM_COMPONENT "2026"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26Schematic" 0
  ${EndIf}

  ${If} ${SectionIsSelected} ${SEC_R26_CLASH}
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26ClashCheck" 1
  ${Else}
    !insertmacro REMOVE_CLASH_COMPONENT "2026"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26ClashCheck" 0
  ${EndIf}

  ${If} ${SectionIsSelected} ${SEC_R26_MODEL}
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26ModelCheck" 1
  ${Else}
    !insertmacro REMOVE_MODEL_COMPONENT "2026"
    WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26ModelCheck" 0
  ${EndIf}

  ; Save chosen Revit ribbon tab name as UTF-16LE with BOM in %AppData%\AcmvDoc\tab-name.txt
  ; Never overwrite or remove user's acmv-doc-config.json or CTB_Mapping_Guide.csv in %AppData%\AcmvDoc\.
  CreateDirectory "${USER_CONFIG_DIR}"
  ClearErrors
  FileOpen $0 "${TAB_NAME_FILE}" w
  ${IfNot} ${Errors}
    FileWriteUTF16LE /BOM $0 "$TabName"
    FileClose $0
    DetailPrint "Saved ribbon tab name '$TabName' to ${TAB_NAME_FILE}"
  ${EndIf}

  CreateDirectory "${UNINST_DIR}"
  SetOutPath "${UNINST_DIR}"
  File "../LICENSE"
  File "../NOTICE.txt"
  WriteUninstaller "${UNINST_EXE}"

  ; Compute installed size in KB (+ shared deps & uninstaller)
  StrCpy $0 280
  ${If} ${SectionIsSelected} ${SEC_R25_DOC}
    SectionGetSize ${SEC_R25_DOC} $1
    IntOp $0 $0 + $1
  ${EndIf}
  ${If} ${SectionIsSelected} ${SEC_R25_SCHEM}
    SectionGetSize ${SEC_R25_SCHEM} $1
    IntOp $0 $0 + $1
  ${EndIf}
  ${If} ${SectionIsSelected} ${SEC_R25_CLASH}
    SectionGetSize ${SEC_R25_CLASH} $1
    IntOp $0 $0 + $1
  ${EndIf}
  ${If} ${SectionIsSelected} ${SEC_R25_MODEL}
    SectionGetSize ${SEC_R25_MODEL} $1
    IntOp $0 $0 + $1
  ${EndIf}
  ${If} ${SectionIsSelected} ${SEC_R26_DOC}
    SectionGetSize ${SEC_R26_DOC} $1
    IntOp $0 $0 + $1
  ${EndIf}
  ${If} ${SectionIsSelected} ${SEC_R26_SCHEM}
    SectionGetSize ${SEC_R26_SCHEM} $1
    IntOp $0 $0 + $1
  ${EndIf}
  ${If} ${SectionIsSelected} ${SEC_R26_CLASH}
    SectionGetSize ${SEC_R26_CLASH} $1
    IntOp $0 $0 + $1
  ${EndIf}
  ${If} ${SectionIsSelected} ${SEC_R26_MODEL}
    SectionGetSize ${SEC_R26_MODEL} $1
    IntOp $0 $0 + $1
  ${EndIf}

  ; Register per-user uninstaller in Windows Settings > Apps (HKCU)
  WriteRegStr HKCU "${UNINST_REG_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "${UNINST_REG_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINST_REG_KEY}" "Publisher" "${APP_PUBLISHER}"
  WriteRegStr HKCU "${UNINST_REG_KEY}" "UninstallString" '"${UNINST_EXE}"'
  WriteRegStr HKCU "${UNINST_REG_KEY}" "QuietUninstallString" '"${UNINST_EXE}" /S'
  WriteRegStr HKCU "${UNINST_REG_KEY}" "InstallLocation" "${UNINST_DIR}"
  WriteRegStr HKCU "${UNINST_REG_KEY}" "DisplayIcon" "${UNINST_EXE}"
  WriteRegDWORD HKCU "${UNINST_REG_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINST_REG_KEY}" "NoRepair" 1
  WriteRegDWORD HKCU "${UNINST_REG_KEY}" "EstimatedSize" $0
SectionEnd

;--------------------------------
; Section Descriptions
;--------------------------------

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${SECGRP_R25} "Add-in components for Autodesk Revit 2025 (%AppData%\Autodesk\Revit\Addins\2025\)."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R25_DOC} "View Template setup, Vector PDF + CP 83 DWG batch export, Drawing Register, and Config Folder commands for Revit 2025."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R25_SCHEM} "MEP Schematic, Electrical SLD, and BMS Schematic generator with pre-check and post-draw count verification for Revit 2025."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R25_CLASH} "ACMV Clash Check with link alignment pre-check, solid intersection & outer-insulation clearance, ACMV_Clash 3D zoom, local status tracking, and CSV export for Revit 2025."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R25_MODEL} "Report-only ACMV Model Check (12 QA rules, per-rule coverage, ACMV_ModelCheck 3D zoom, local status tracking, and formula-safe CSV export) for Revit 2025."
  !insertmacro MUI_DESCRIPTION_TEXT ${SECGRP_R26} "Add-in components for Autodesk Revit 2026 (%AppData%\Autodesk\Revit\Addins\2026\)."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R26_DOC} "View Template setup, Vector PDF + CP 83 DWG batch export, Drawing Register, and Config Folder commands for Revit 2026."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R26_SCHEM} "MEP Schematic, Electrical SLD, and BMS Schematic generator with pre-check and post-draw count verification for Revit 2026."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R26_CLASH} "ACMV Clash Check with link alignment pre-check, solid intersection & outer-insulation clearance, ACMV_Clash 3D zoom, local status tracking, and CSV export for Revit 2026."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R26_MODEL} "Report-only ACMV Model Check (12 QA rules, per-rule coverage, ACMV_ModelCheck 3D zoom, local status tracking, and formula-safe CSV export) for Revit 2026."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

;--------------------------------
; Installer Callbacks
;--------------------------------

Function .onInit
  SetShellVarContext current
  Call CheckRevitNotRunning

  ; 1. Initialize ribbon tab name from existing %AppData%\AcmvDoc\tab-name.txt or default "ACMV"
  Call ReadExistingTabName
  Pop $TabName
  ${If} $TabName == ""
    StrCpy $TabName "${DEFAULT_TAB_NAME}"
  ${EndIf}

  ; 2. Read CLI parameters: /TABNAME=..., /COMPONENTS=doc,schematic,clash,model|all, /REVIT=2025,2026|2025|2026|all
  ${GetParameters} $R0

  ClearErrors
  ${GetOptions} $R0 "/TABNAME=" $R1
  ${IfNot} ${Errors}
    Push $R1
    Call TrimTabName
    Pop $R1
    Push $R1
    Call IsValidTabName
    Pop $R2
    ${If} $R2 == "1"
      StrCpy $TabName $R1
    ${ElseIfNot} ${Silent}
      StrCpy $TabName $R1
    ${EndIf}
  ${EndIf}

  ; 3. Detect installed Revit 2025 / 2026
  Push "2025"
  Call DetectRevitVersion
  Pop $HasRevit2025

  Push "2026"
  Call DetectRevitVersion
  Pop $HasRevit2026

  ${If} $HasRevit2025 == "1"
    SectionSetText ${SECGRP_R25} "Revit 2025 (Detected)"
  ${EndIf}
  ${If} $HasRevit2026 == "1"
    SectionSetText ${SECGRP_R26} "Revit 2026 (Detected)"
  ${EndIf}

  ; 4. Detect existing AcmvDoc installation (v0.1.0 / v0.2.0 / v0.3.0 upgrade, or v0.4.0 modify)
  StrCpy $ExistingR25Doc "0"
  StrCpy $ExistingR25Schem "0"
  StrCpy $ExistingR25Clash "0"
  StrCpy $ExistingR25Model "0"
  StrCpy $ExistingR26Doc "0"
  StrCpy $ExistingR26Schem "0"
  StrCpy $ExistingR26Clash "0"
  StrCpy $ExistingR26Model "0"
  StrCpy $IsUpgradeFromV01 "0"
  StrCpy $IsUpgradeFromV02 "0"
  StrCpy $IsUpgradeFromV03 "0"
  StrCpy $IsModifyMode "0"

  ClearErrors
  ReadRegStr $PrevDisplayVersion HKCU "${UNINST_REG_KEY}" "DisplayVersion"
  ${If} ${Errors}
    StrCpy $PrevDisplayVersion ""
  ${Else}
    ${VersionCompare} "$PrevDisplayVersion" "${APP_VERSION}" $0
    ${If} $0 == 1
      MessageBox MB_YESNO|MB_DEFBUTTON2|MB_ICONEXCLAMATION "AcmvDoc $PrevDisplayVersion is installed. Replace it with the older version ${APP_VERSION}?" /SD IDNO IDYES +2
      Abort
    ${EndIf}
  ${EndIf}

  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc.addin"
    StrCpy $ExistingR25Doc "1"
  ${EndIf}
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc.Schematic.addin"
    StrCpy $ExistingR25Schem "1"
  ${EndIf}
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc.ClashCheck.addin"
    StrCpy $ExistingR25Clash "1"
  ${EndIf}
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc.ModelCheck.addin"
    StrCpy $ExistingR25Model "1"
  ${EndIf}
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc.addin"
    StrCpy $ExistingR26Doc "1"
  ${EndIf}
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc.Schematic.addin"
    StrCpy $ExistingR26Schem "1"
  ${EndIf}
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc.ClashCheck.addin"
    StrCpy $ExistingR26Clash "1"
  ${EndIf}
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc.ModelCheck.addin"
    StrCpy $ExistingR26Model "1"
  ${EndIf}

  ; Classify existing install: upgrade from v0.1.0, v0.2.0, v0.3.0, or modify v0.4.0
  ${If} $PrevDisplayVersion == "0.1.0"
    StrCpy $IsUpgradeFromV01 "1"
  ${ElseIf} $PrevDisplayVersion == "0.2.0"
    StrCpy $IsUpgradeFromV02 "1"
  ${ElseIf} $PrevDisplayVersion == "0.3.0"
    StrCpy $IsUpgradeFromV03 "1"
  ${ElseIf} $ExistingR25Doc == "1"
  ${OrIf} $ExistingR25Schem == "1"
  ${OrIf} $ExistingR25Clash == "1"
  ${OrIf} $ExistingR25Model == "1"
  ${OrIf} $ExistingR26Doc == "1"
  ${OrIf} $ExistingR26Schem == "1"
  ${OrIf} $ExistingR26Clash == "1"
  ${OrIf} $ExistingR26Model == "1"
    StrCpy $IsModifyMode "1"
  ${EndIf}

  ; Mark currently installed components clearly in the Components tree
  ${If} $ExistingR25Doc == "1"
    ${If} $IsUpgradeFromV01 == "1"
      SectionSetText ${SEC_R25_DOC} "Documentation & Export (Installed v0.1.0 - Upgrade)"
    ${ElseIf} $IsUpgradeFromV02 == "1"
      SectionSetText ${SEC_R25_DOC} "Documentation & Export (Installed v0.2.0 - Upgrade)"
    ${ElseIf} $IsUpgradeFromV03 == "1"
      SectionSetText ${SEC_R25_DOC} "Documentation & Export (Installed v0.3.0 - Upgrade)"
    ${Else}
      SectionSetText ${SEC_R25_DOC} "Documentation & Export (Installed)"
    ${EndIf}
  ${EndIf}
  ${If} $ExistingR25Schem == "1"
    ${If} $IsUpgradeFromV02 == "1"
      SectionSetText ${SEC_R25_SCHEM} "Schematic (Installed v0.2.0 - Upgrade)"
    ${ElseIf} $IsUpgradeFromV03 == "1"
      SectionSetText ${SEC_R25_SCHEM} "Schematic (Installed v0.3.0 - Upgrade)"
    ${Else}
      SectionSetText ${SEC_R25_SCHEM} "Schematic (Installed)"
    ${EndIf}
  ${EndIf}
  ${If} $ExistingR25Clash == "1"
    ${If} $IsUpgradeFromV03 == "1"
      SectionSetText ${SEC_R25_CLASH} "Clash Check (Installed v0.3.0 - Upgrade)"
    ${Else}
      SectionSetText ${SEC_R25_CLASH} "Clash Check (Installed)"
    ${EndIf}
  ${EndIf}
  ${If} $ExistingR25Model == "1"
    SectionSetText ${SEC_R25_MODEL} "Model Check (Installed)"
  ${EndIf}

  ${If} $ExistingR26Doc == "1"
    ${If} $IsUpgradeFromV01 == "1"
      SectionSetText ${SEC_R26_DOC} "Documentation & Export (Installed v0.1.0 - Upgrade)"
    ${ElseIf} $IsUpgradeFromV02 == "1"
      SectionSetText ${SEC_R26_DOC} "Documentation & Export (Installed v0.2.0 - Upgrade)"
    ${ElseIf} $IsUpgradeFromV03 == "1"
      SectionSetText ${SEC_R26_DOC} "Documentation & Export (Installed v0.3.0 - Upgrade)"
    ${Else}
      SectionSetText ${SEC_R26_DOC} "Documentation & Export (Installed)"
    ${EndIf}
  ${EndIf}
  ${If} $ExistingR26Schem == "1"
    ${If} $IsUpgradeFromV02 == "1"
      SectionSetText ${SEC_R26_SCHEM} "Schematic (Installed v0.2.0 - Upgrade)"
    ${ElseIf} $IsUpgradeFromV03 == "1"
      SectionSetText ${SEC_R26_SCHEM} "Schematic (Installed v0.3.0 - Upgrade)"
    ${Else}
      SectionSetText ${SEC_R26_SCHEM} "Schematic (Installed)"
    ${EndIf}
  ${EndIf}
  ${If} $ExistingR26Clash == "1"
    ${If} $IsUpgradeFromV03 == "1"
      SectionSetText ${SEC_R26_CLASH} "Clash Check (Installed v0.3.0 - Upgrade)"
    ${Else}
      SectionSetText ${SEC_R26_CLASH} "Clash Check (Installed)"
    ${EndIf}
  ${EndIf}
  ${If} $ExistingR26Model == "1"
    SectionSetText ${SEC_R26_MODEL} "Model Check (Installed)"
  ${EndIf}

  ; 5. Determine initial component selection:
  ;    - Modify (v0.4.0): preserve exact current component selection
  ;    - Upgrade from v0.3.0: keep Doc/Schematic/Clash choices + preselect new Model Check for active Revit version(s)
  ;    - Upgrade from v0.2.0: keep Doc/Schematic choices + preselect Clash Check & Model Check for active Revit version(s)
  ;    - Upgrade from v0.1.0: keep Doc choices + preselect Schematic, Clash Check & Model Check for active Revit version(s)
  ;    - Fresh install: default-select all four components for detected Revit version(s)
  ${If} $IsModifyMode == "1"
    ${If} $ExistingR25Doc == "1"
      !insertmacro SelectSection ${SEC_R25_DOC}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_DOC}
    ${EndIf}
    ${If} $ExistingR25Schem == "1"
      !insertmacro SelectSection ${SEC_R25_SCHEM}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_SCHEM}
    ${EndIf}
    ${If} $ExistingR25Clash == "1"
      !insertmacro SelectSection ${SEC_R25_CLASH}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_CLASH}
    ${EndIf}
    ${If} $ExistingR25Model == "1"
      !insertmacro SelectSection ${SEC_R25_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_MODEL}
    ${EndIf}
    ${If} $ExistingR26Doc == "1"
      !insertmacro SelectSection ${SEC_R26_DOC}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_DOC}
    ${EndIf}
    ${If} $ExistingR26Schem == "1"
      !insertmacro SelectSection ${SEC_R26_SCHEM}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_SCHEM}
    ${EndIf}
    ${If} $ExistingR26Clash == "1"
      !insertmacro SelectSection ${SEC_R26_CLASH}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_CLASH}
    ${EndIf}
    ${If} $ExistingR26Model == "1"
      !insertmacro SelectSection ${SEC_R26_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_MODEL}
    ${EndIf}
  ${ElseIf} $IsUpgradeFromV03 == "1"
    ${If} $ExistingR25Doc == "1"
      !insertmacro SelectSection ${SEC_R25_DOC}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_DOC}
    ${EndIf}
    ${If} $ExistingR25Schem == "1"
      !insertmacro SelectSection ${SEC_R25_SCHEM}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_SCHEM}
    ${EndIf}
    ${If} $ExistingR25Clash == "1"
      !insertmacro SelectSection ${SEC_R25_CLASH}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_CLASH}
    ${EndIf}
    ${If} $ExistingR25Doc == "1"
    ${OrIf} $ExistingR25Schem == "1"
    ${OrIf} $ExistingR25Clash == "1"
    ${OrIf} $HasRevit2025 == "1"
      !insertmacro SelectSection ${SEC_R25_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_MODEL}
    ${EndIf}

    ${If} $ExistingR26Doc == "1"
      !insertmacro SelectSection ${SEC_R26_DOC}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_DOC}
    ${EndIf}
    ${If} $ExistingR26Schem == "1"
      !insertmacro SelectSection ${SEC_R26_SCHEM}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_SCHEM}
    ${EndIf}
    ${If} $ExistingR26Clash == "1"
      !insertmacro SelectSection ${SEC_R26_CLASH}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_CLASH}
    ${EndIf}
    ${If} $ExistingR26Doc == "1"
    ${OrIf} $ExistingR26Schem == "1"
    ${OrIf} $ExistingR26Clash == "1"
    ${OrIf} $HasRevit2026 == "1"
      !insertmacro SelectSection ${SEC_R26_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_MODEL}
    ${EndIf}
  ${ElseIf} $IsUpgradeFromV02 == "1"
    ${If} $ExistingR25Doc == "1"
      !insertmacro SelectSection ${SEC_R25_DOC}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_DOC}
    ${EndIf}
    ${If} $ExistingR25Schem == "1"
      !insertmacro SelectSection ${SEC_R25_SCHEM}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_SCHEM}
    ${EndIf}
    ${If} $ExistingR25Doc == "1"
    ${OrIf} $ExistingR25Schem == "1"
    ${OrIf} $HasRevit2025 == "1"
      !insertmacro SelectSection ${SEC_R25_CLASH}
      !insertmacro SelectSection ${SEC_R25_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_CLASH}
      !insertmacro UnselectSection ${SEC_R25_MODEL}
    ${EndIf}

    ${If} $ExistingR26Doc == "1"
      !insertmacro SelectSection ${SEC_R26_DOC}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_DOC}
    ${EndIf}
    ${If} $ExistingR26Schem == "1"
      !insertmacro SelectSection ${SEC_R26_SCHEM}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_SCHEM}
    ${EndIf}
    ${If} $ExistingR26Doc == "1"
    ${OrIf} $ExistingR26Schem == "1"
    ${OrIf} $HasRevit2026 == "1"
      !insertmacro SelectSection ${SEC_R26_CLASH}
      !insertmacro SelectSection ${SEC_R26_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_CLASH}
      !insertmacro UnselectSection ${SEC_R26_MODEL}
    ${EndIf}
  ${ElseIf} $IsUpgradeFromV01 == "1"
    ${If} $ExistingR25Doc == "1"
      !insertmacro SelectSection ${SEC_R25_DOC}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_DOC}
    ${EndIf}
    ${If} $ExistingR25Doc == "1"
    ${OrIf} $HasRevit2025 == "1"
      !insertmacro SelectSection ${SEC_R25_SCHEM}
      !insertmacro SelectSection ${SEC_R25_CLASH}
      !insertmacro SelectSection ${SEC_R25_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_SCHEM}
      !insertmacro UnselectSection ${SEC_R25_CLASH}
      !insertmacro UnselectSection ${SEC_R25_MODEL}
    ${EndIf}

    ${If} $ExistingR26Doc == "1"
      !insertmacro SelectSection ${SEC_R26_DOC}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_DOC}
    ${EndIf}
    ${If} $ExistingR26Doc == "1"
    ${OrIf} $HasRevit2026 == "1"
      !insertmacro SelectSection ${SEC_R26_SCHEM}
      !insertmacro SelectSection ${SEC_R26_CLASH}
      !insertmacro SelectSection ${SEC_R26_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_SCHEM}
      !insertmacro UnselectSection ${SEC_R26_CLASH}
      !insertmacro UnselectSection ${SEC_R26_MODEL}
    ${EndIf}
  ${Else}
    ; Fresh install: default all four components for detected Revit version(s)
    StrCpy $WantR25 "0"
    StrCpy $WantR26 "0"
    ${If} $HasRevit2025 == "1"
      StrCpy $WantR25 "1"
    ${EndIf}
    ${If} $HasRevit2026 == "1"
      StrCpy $WantR26 "1"
    ${EndIf}
    ${If} $WantR25 == "0"
    ${AndIf} $WantR26 == "0"
      StrCpy $WantR25 "1"
      StrCpy $WantR26 "1"
    ${EndIf}

    ${If} $WantR25 == "1"
      !insertmacro SelectSection ${SEC_R25_DOC}
      !insertmacro SelectSection ${SEC_R25_SCHEM}
      !insertmacro SelectSection ${SEC_R25_CLASH}
      !insertmacro SelectSection ${SEC_R25_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25_DOC}
      !insertmacro UnselectSection ${SEC_R25_SCHEM}
      !insertmacro UnselectSection ${SEC_R25_CLASH}
      !insertmacro UnselectSection ${SEC_R25_MODEL}
    ${EndIf}

    ${If} $WantR26 == "1"
      !insertmacro SelectSection ${SEC_R26_DOC}
      !insertmacro SelectSection ${SEC_R26_SCHEM}
      !insertmacro SelectSection ${SEC_R26_CLASH}
      !insertmacro SelectSection ${SEC_R26_MODEL}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26_DOC}
      !insertmacro UnselectSection ${SEC_R26_SCHEM}
      !insertmacro UnselectSection ${SEC_R26_CLASH}
      !insertmacro UnselectSection ${SEC_R26_MODEL}
    ${EndIf}
  ${EndIf}

  ; 6. Apply optional silent/CLI /REVIT= and /COMPONENTS= overrides
  ClearErrors
  ${GetOptions} $R0 "/REVIT=" $R1
  ${IfNot} ${Errors}
    StrCpy $WantR25 "0"
    StrCpy $WantR26 "0"
    ${StrStr} $R2 $R1 "all"
    ${If} $R2 != ""
      StrCpy $WantR25 "1"
      StrCpy $WantR26 "1"
    ${Else}
      ${StrStr} $R2 $R1 "2025"
      ${If} $R2 != ""
        StrCpy $WantR25 "1"
      ${EndIf}
      ${StrStr} $R2 $R1 "2026"
      ${If} $R2 != ""
        StrCpy $WantR26 "1"
      ${EndIf}
    ${EndIf}

    ${If} $WantR25 == "0"
      !insertmacro UnselectSection ${SEC_R25_DOC}
      !insertmacro UnselectSection ${SEC_R25_SCHEM}
      !insertmacro UnselectSection ${SEC_R25_CLASH}
      !insertmacro UnselectSection ${SEC_R25_MODEL}
    ${Else}
      !insertmacro SelectSection ${SEC_R25_DOC}
      !insertmacro SelectSection ${SEC_R25_SCHEM}
      !insertmacro SelectSection ${SEC_R25_CLASH}
      !insertmacro SelectSection ${SEC_R25_MODEL}
    ${EndIf}

    ${If} $WantR26 == "0"
      !insertmacro UnselectSection ${SEC_R26_DOC}
      !insertmacro UnselectSection ${SEC_R26_SCHEM}
      !insertmacro UnselectSection ${SEC_R26_CLASH}
      !insertmacro UnselectSection ${SEC_R26_MODEL}
    ${Else}
      !insertmacro SelectSection ${SEC_R26_DOC}
      !insertmacro SelectSection ${SEC_R26_SCHEM}
      !insertmacro SelectSection ${SEC_R26_CLASH}
      !insertmacro SelectSection ${SEC_R26_MODEL}
    ${EndIf}
  ${EndIf}

  ClearErrors
  ${GetOptions} $R0 "/COMPONENTS=" $R1
  ${IfNot} ${Errors}
    StrCpy $WantDoc "0"
    StrCpy $WantSchem "0"
    StrCpy $WantClash "0"
    StrCpy $WantModel "0"
    ${StrStr} $R2 $R1 "all"
    ${If} $R2 != ""
      StrCpy $WantDoc "1"
      StrCpy $WantSchem "1"
      StrCpy $WantClash "1"
      StrCpy $WantModel "1"
    ${Else}
      ${StrStr} $R2 $R1 "doc"
      ${If} $R2 != ""
        StrCpy $WantDoc "1"
      ${EndIf}
      ${StrStr} $R2 $R1 "schematic"
      ${If} $R2 != ""
        StrCpy $WantSchem "1"
      ${EndIf}
      ${StrStr} $R2 $R1 "clash"
      ${If} $R2 != ""
        StrCpy $WantClash "1"
      ${EndIf}
      ${StrStr} $R2 $R1 "model"
      ${If} $R2 != ""
        StrCpy $WantModel "1"
      ${EndIf}
    ${EndIf}

    ; Apply component mask to whichever Revit versions are active
    ${If} ${SectionIsSelected} ${SEC_R25_DOC}
    ${OrIf} ${SectionIsSelected} ${SEC_R25_SCHEM}
    ${OrIf} ${SectionIsSelected} ${SEC_R25_CLASH}
    ${OrIf} ${SectionIsSelected} ${SEC_R25_MODEL}
      ${If} $WantDoc == "1"
        !insertmacro SelectSection ${SEC_R25_DOC}
      ${Else}
        !insertmacro UnselectSection ${SEC_R25_DOC}
      ${EndIf}
      ${If} $WantSchem == "1"
        !insertmacro SelectSection ${SEC_R25_SCHEM}
      ${Else}
        !insertmacro UnselectSection ${SEC_R25_SCHEM}
      ${EndIf}
      ${If} $WantClash == "1"
        !insertmacro SelectSection ${SEC_R25_CLASH}
      ${Else}
        !insertmacro UnselectSection ${SEC_R25_CLASH}
      ${EndIf}
      ${If} $WantModel == "1"
        !insertmacro SelectSection ${SEC_R25_MODEL}
      ${Else}
        !insertmacro UnselectSection ${SEC_R25_MODEL}
      ${EndIf}
    ${EndIf}

    ${If} ${SectionIsSelected} ${SEC_R26_DOC}
    ${OrIf} ${SectionIsSelected} ${SEC_R26_SCHEM}
    ${OrIf} ${SectionIsSelected} ${SEC_R26_CLASH}
    ${OrIf} ${SectionIsSelected} ${SEC_R26_MODEL}
      ${If} $WantDoc == "1"
        !insertmacro SelectSection ${SEC_R26_DOC}
      ${Else}
        !insertmacro UnselectSection ${SEC_R26_DOC}
      ${EndIf}
      ${If} $WantSchem == "1"
        !insertmacro SelectSection ${SEC_R26_SCHEM}
      ${Else}
        !insertmacro UnselectSection ${SEC_R26_SCHEM}
      ${EndIf}
      ${If} $WantClash == "1"
        !insertmacro SelectSection ${SEC_R26_CLASH}
      ${Else}
        !insertmacro UnselectSection ${SEC_R26_CLASH}
      ${EndIf}
      ${If} $WantModel == "1"
        !insertmacro SelectSection ${SEC_R26_MODEL}
      ${Else}
        !insertmacro UnselectSection ${SEC_R26_MODEL}
      ${EndIf}
    ${EndIf}
  ${EndIf}

  ; Guard silent mode against invalid CLI arguments that leave 0 components selected
  ${If} ${Silent}
    ${IfNot} ${SectionIsSelected} ${SEC_R25_DOC}
    ${AndIfNot} ${SectionIsSelected} ${SEC_R25_SCHEM}
    ${AndIfNot} ${SectionIsSelected} ${SEC_R25_CLASH}
    ${AndIfNot} ${SectionIsSelected} ${SEC_R25_MODEL}
    ${AndIfNot} ${SectionIsSelected} ${SEC_R26_DOC}
    ${AndIfNot} ${SectionIsSelected} ${SEC_R26_SCHEM}
    ${AndIfNot} ${SectionIsSelected} ${SEC_R26_CLASH}
    ${AndIfNot} ${SectionIsSelected} ${SEC_R26_MODEL}
      SetErrorLevel 2
      Abort
    ${EndIf}
  ${EndIf}
FunctionEnd

Function ComponentsPageLeave
  ${IfNot} ${SectionIsSelected} ${SEC_R25_DOC}
  ${AndIfNot} ${SectionIsSelected} ${SEC_R25_SCHEM}
  ${AndIfNot} ${SectionIsSelected} ${SEC_R25_CLASH}
  ${AndIfNot} ${SectionIsSelected} ${SEC_R25_MODEL}
  ${AndIfNot} ${SectionIsSelected} ${SEC_R26_DOC}
  ${AndIfNot} ${SectionIsSelected} ${SEC_R26_SCHEM}
  ${AndIfNot} ${SectionIsSelected} ${SEC_R26_CLASH}
  ${AndIfNot} ${SectionIsSelected} ${SEC_R26_MODEL}
    MessageBox MB_OK|MB_ICONEXCLAMATION "Please select at least one component ('Documentation & Export', 'Schematic', 'Clash Check', or 'Model Check') for Revit 2025 or Revit 2026."
    Abort
  ${EndIf}
  Call CheckRevitNotRunning
FunctionEnd

;--------------------------------
; Uninstaller Callbacks & Section
;--------------------------------

Function un.onInit
  SetShellVarContext current
  Call un.CheckRevitNotRunning
FunctionEnd

Function un.ConfirmPageLeave
  Call un.CheckRevitNotRunning
FunctionEnd

Section "Uninstall"
  SetShellVarContext current

  ; Remove Revit 2025 installed add-in files (if installed under v0.1.0, v0.2.0, v0.3.0, or v0.4.0)
  DetailPrint "Removing AcmvDoc files for Autodesk Revit 2025 (if present)..."
  !insertmacro REMOVE_DOC_COMPONENT "2025"
  !insertmacro REMOVE_SCHEM_COMPONENT "2025"
  !insertmacro REMOVE_CLASH_COMPONENT "2025"
  !insertmacro REMOVE_MODEL_COMPONENT "2025"
  !insertmacro REMOVE_SHARED_FILES "2025"

  ; Remove Revit 2026 installed add-in files (if installed under v0.1.0, v0.2.0, v0.3.0, or v0.4.0)
  DetailPrint "Removing AcmvDoc files for Autodesk Revit 2026 (if present)..."
  !insertmacro REMOVE_DOC_COMPONENT "2026"
  !insertmacro REMOVE_SCHEM_COMPONENT "2026"
  !insertmacro REMOVE_CLASH_COMPONENT "2026"
  !insertmacro REMOVE_MODEL_COMPONENT "2026"
  !insertmacro REMOVE_SHARED_FILES "2026"

  ; Never touch %AppData%\AcmvDoc\ (user config, custom symbols & tab-name.txt are preserved)
  DetailPrint "Preserving user configuration and tab-name.txt in ${USER_CONFIG_DIR}\"

  Delete "${UNINST_DIR}\LICENSE"
  Delete "${UNINST_DIR}\NOTICE.txt"
  Delete "${UNINST_EXE}"
  RMDir "${UNINST_DIR}"

  DeleteRegKey HKCU "${UNINST_REG_KEY}"
SectionEnd
