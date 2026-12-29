; AcmvDoc Revit 2025 / 2026 Per-User Windows Installer (NSIS 3.x)
; Built cross-platform via makensis (macOS / Linux / Windows).

Unicode True

!ifndef APP_VERSION
  !define APP_VERSION "0.1.0"
!endif
!ifndef APP_NAME
  !define APP_NAME "ACMV Documentation & Export"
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

; Initialize required StrFunc functions for installer and uninstaller
${StrStr}
${UnStrStr}

;--------------------------------
; Variables
;--------------------------------

Var HasRevit2025
Var HasRevit2026
Var TabName
Var TabNameDialog
Var TabNameText

;--------------------------------
; Modern UI Configuration
;--------------------------------

!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_SMALLDESC

!define MUI_WELCOMEPAGE_TITLE "Welcome to ${APP_NAME} ${APP_VERSION} Setup"
!define MUI_WELCOMEPAGE_TEXT "This wizard will install ${APP_NAME} (${APP_VERSION}) for Autodesk Revit 2025 and/or 2026 for the current Windows user (no Administrator rights required).$\r$\n$\r$\nPlease close Autodesk Revit before continuing."
!insertmacro MUI_PAGE_WELCOME

!define MUI_COMPONENTSPAGE_TEXT_TOP "Select the Autodesk Revit version(s) to install the add-in for. Versions detected on this computer are pre-selected automatically."
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE ComponentsPageLeave
!insertmacro MUI_PAGE_COMPONENTS

Page custom TabNamePageCreate TabNamePageLeave

!insertmacro MUI_PAGE_INSTFILES

!define MUI_FINISHPAGE_TITLE "Installation Complete"
!define MUI_FINISHPAGE_TEXT "${APP_NAME} ${APP_VERSION} has been installed.$\r$\n$\r$\nStart Autodesk Revit and open the '$TabName' ribbon tab. If prompted by Revit Security, choose 'Always Load'.$\r$\n$\r$\nEditable settings and tab-name.txt are stored in:$\r$\n%AppData%\AcmvDoc\"
!insertmacro MUI_PAGE_FINISH

; Uninstaller pages
!define MUI_UNCONFIRMPAGE_TEXT_TOP "This will uninstall ${APP_NAME} ${APP_VERSION} and remove only the add-in files installed into your Autodesk Revit Addins folders.$\r$\n$\r$\nYour custom user settings (including tab-name.txt) in %AppData%\AcmvDoc\ will be preserved."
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

; Checks whether Revit.exe is currently running using Windows tasklist.exe.
; Loops with Retry/Cancel until closed or user cancels.
!macro DEFINE_CHECK_REVIT_RUNNING UN STRSTR_MACRO
Function ${UN}CheckRevitNotRunning
  Push $0
  Push $1
  Push $2
  ${Do}
    nsExec::ExecToStack '"$SYSDIR\tasklist.exe" /FI "IMAGENAME eq Revit.exe" /FO CSV /NH'
    Pop $0 ; exit code
    Pop $1 ; stdout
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

; Trims leading UTF-16 BOM (U+FEFF) and leading/trailing spaces, tabs, CR, LF.
; Input (stack): string
; Output (stack): trimmed string
Function TrimTabName
  Exch $R0
  Push $R1
  Push $R2

  IntFmt $R2 "%c" 0xFEFF

  ; Trim left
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

  ; Trim right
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

; Checks whether a trimmed tab name is valid (1..30 chars, no interior CR/LF/TAB).
; Input (stack): trimmed string
; Output (stack): "1" if valid, "0" otherwise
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

; Reads existing %AppData%\AcmvDoc\tab-name.txt (UTF-16LE BOM, UTF-8 BOM, or plain text).
; Output (stack): valid trimmed tab name, or "" if missing/invalid.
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
    ; UTF-16LE BOM (FF FE): file pointer is already at offset 2
    FileReadUTF16LE $0 $3
  ${ElseIf} $1 == 239
  ${AndIf} $2 == 187
    ; Possible UTF-8 BOM (EF BB BF)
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

; Detects if a given Revit year (e.g. "2025" or "2026") is present on the machine.
; Input (stack): year string
; Output (stack): "1" if detected, "0" otherwise
Function DetectRevitVersion
  Exch $R0 ; $R0 = year
  Push $R1
  Push $R2
  StrCpy $R1 "0"

  ; 1. Standard 64-bit Program Files install path
  ${If} ${FileExists} "$PROGRAMFILES64\Autodesk\Revit $R0\Revit.exe"
    StrCpy $R1 "1"
    Goto done
  ${EndIf}

  ; 2. 64-bit Registry keys (HKLM and HKCU)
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

  ; 3. Existing per-user Addins folder
  SetShellVarContext current
  ${If} ${FileExists} "$APPDATA\Autodesk\Revit\Addins\$R0\*.*"
    StrCpy $R1 "1"
    Goto done
  ${EndIf}

  ; 4. Existing all-users ProgramData Addins folder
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
; Custom Page: Revit Ribbon Tab Name
;--------------------------------

Function TabNamePageCreate
  !insertmacro MUI_HEADER_TEXT "Revit Ribbon Tab Name" "Choose the ribbon tab name that will appear in Autodesk Revit."

  nsDialogs::Create 1018
  Pop $TabNameDialog
  ${If} $TabNameDialog == error
    Abort
  ${EndIf}

  ${NSD_CreateLabel} 0 0 100% 30u "Enter the tab name to display on the Autodesk Revit ribbon (1 to ${MAX_TAB_NAME_LEN} characters, Unicode supported).$\r$\nDefault is '${DEFAULT_TAB_NAME}'. You can change it later in %AppData%\AcmvDoc\tab-name.txt."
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
; Installer Sections
;--------------------------------

Section "Revit 2025 Add-in" SEC_R25
  SetShellVarContext current
  DetailPrint "Installing AcmvDoc for Autodesk Revit 2025..."

  SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025"
  File "${R25_DIR}/AcmvDoc.addin"

  SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc"
  File "${R25_DIR}/AcmvDoc.Revit.dll"
  File "${R25_DIR}/AcmvDoc.Core.dll"
  File "${R25_DIR}/Nice3point.Revit.Extensions.dll"
  File "${R25_DIR}/AcmvDoc.Revit.deps.json"

  SetOutPath "$APPDATA\Autodesk\Revit\Addins\2025\AcmvDoc\Config"
  File "${R25_DIR}/Config/acmv-doc-config.json"
  File "${R25_DIR}/Config/CTB_Mapping_Guide.csv"

  WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR25" 1
SectionEnd

Section "Revit 2026 Add-in" SEC_R26
  SetShellVarContext current
  DetailPrint "Installing AcmvDoc for Autodesk Revit 2026..."

  SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026"
  File "${R26_DIR}/AcmvDoc.addin"

  SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc"
  File "${R26_DIR}/AcmvDoc.Revit.dll"
  File "${R26_DIR}/AcmvDoc.Core.dll"
  File "${R26_DIR}/Nice3point.Revit.Extensions.dll"
  File "${R26_DIR}/AcmvDoc.Revit.deps.json"

  SetOutPath "$APPDATA\Autodesk\Revit\Addins\2026\AcmvDoc\Config"
  File "${R26_DIR}/Config/acmv-doc-config.json"
  File "${R26_DIR}/Config/CTB_Mapping_Guide.csv"

  WriteRegDWORD HKCU "${UNINST_REG_KEY}" "InstalledR26" 1
SectionEnd

Section -Post
  SetShellVarContext current

  ; Save chosen Revit ribbon tab name as UTF-16LE with BOM in %AppData%\AcmvDoc\tab-name.txt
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

  ; Compute installed size in KB from selected sections (+ ~100 KB for uninstaller)
  StrCpy $0 100
  ${If} ${SectionIsSelected} ${SEC_R25}
    SectionGetSize ${SEC_R25} $1
    IntOp $0 $0 + $1
  ${EndIf}
  ${If} ${SectionIsSelected} ${SEC_R26}
    SectionGetSize ${SEC_R26} $1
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
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R25} "Installs AcmvDoc.addin and assemblies for Autodesk Revit 2025 into %AppData%\Autodesk\Revit\Addins\2025\."
  !insertmacro MUI_DESCRIPTION_TEXT ${SEC_R26} "Installs AcmvDoc.addin and assemblies for Autodesk Revit 2026 into %AppData%\Autodesk\Revit\Addins\2026\."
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

  ; 2. Check optional command-line /TABNAME=... override (useful for silent install /S)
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
      ; In interactive mode, show the passed value in the textbox so TabNamePageLeave explains why it is invalid
      StrCpy $TabName $R1
    ${EndIf}
  ${EndIf}

  ; 3. Auto-detect installed Autodesk Revit 2025 / 2026
  Push "2025"
  Call DetectRevitVersion
  Pop $HasRevit2025

  Push "2026"
  Call DetectRevitVersion
  Pop $HasRevit2026

  ${If} $HasRevit2025 == "1"
    SectionSetText ${SEC_R25} "Revit 2025 Add-in (Detected)"
  ${EndIf}
  ${If} $HasRevit2026 == "1"
    SectionSetText ${SEC_R26} "Revit 2026 Add-in (Detected)"
  ${EndIf}

  ${If} $HasRevit2025 == "1"
  ${OrIf} $HasRevit2026 == "1"
    ${If} $HasRevit2025 == "1"
      !insertmacro SelectSection ${SEC_R25}
    ${Else}
      !insertmacro UnselectSection ${SEC_R25}
    ${EndIf}
    ${If} $HasRevit2026 == "1"
      !insertmacro SelectSection ${SEC_R26}
    ${Else}
      !insertmacro UnselectSection ${SEC_R26}
    ${EndIf}
  ${Else}
    ; Neither version found in standard paths: select both so user can pick or run silent install
    !insertmacro SelectSection ${SEC_R25}
    !insertmacro SelectSection ${SEC_R26}
  ${EndIf}
FunctionEnd

Function ComponentsPageLeave
  ${IfNot} ${SectionIsSelected} ${SEC_R25}
  ${AndIfNot} ${SectionIsSelected} ${SEC_R26}
    MessageBox MB_OK|MB_ICONEXCLAMATION "Please select at least one Autodesk Revit version (Revit 2025 or Revit 2026) to install."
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

!macro REMOVE_INSTALLED_ADDIN YEAR
  DetailPrint "Removing AcmvDoc files for Autodesk Revit ${YEAR}..."
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc.addin"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.Revit.dll"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.Core.dll"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\Nice3point.Revit.Extensions.dll"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\AcmvDoc.Revit.deps.json"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\Config\acmv-doc-config.json"
  Delete "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\Config\CTB_Mapping_Guide.csv"
  ; Non-recursive RMDir removes directories only if completely empty
  RMDir "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc\Config"
  RMDir "$APPDATA\Autodesk\Revit\Addins\${YEAR}\AcmvDoc"
!macroend

Section "Uninstall"
  SetShellVarContext current

  ; Remove only files installed by this installer for Revit 2025
  ClearErrors
  ReadRegDWORD $0 HKCU "${UNINST_REG_KEY}" "InstalledR25"
  ${IfNot} ${Errors}
  ${AndIf} $0 == 1
    !insertmacro REMOVE_INSTALLED_ADDIN "2025"
  ${EndIf}

  ; Remove only files installed by this installer for Revit 2026
  ClearErrors
  ReadRegDWORD $0 HKCU "${UNINST_REG_KEY}" "InstalledR26"
  ${IfNot} ${Errors}
  ${AndIf} $0 == 1
    !insertmacro REMOVE_INSTALLED_ADDIN "2026"
  ${EndIf}

  ; Never touch %AppData%\AcmvDoc\ (Roaming AppData user config & tab-name.txt are preserved;
  ; uninstaller lives separately under %LocalAppData%\AcmvDoc\)
  DetailPrint "Preserving user configuration and tab-name.txt in ${USER_CONFIG_DIR}\"

  ; Remove uninstaller and empty LocalAppData metadata folder
  Delete "${UNINST_DIR}\LICENSE"
  Delete "${UNINST_DIR}\NOTICE.txt"
  Delete "${UNINST_EXE}"
  RMDir "${UNINST_DIR}"

  DeleteRegKey HKCU "${UNINST_REG_KEY}"
SectionEnd
