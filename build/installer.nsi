; The installer of Soulmate, for the current user. build/publish.ps1 runs it with VERSION, SOURCE, OUTPUT, SIZE, and
; REMOVE, a list of the installed files, so that uninstalling deletes nothing else.
Unicode true
SetCompressor /SOLID lzma
RequestExecutionLevel user
ManifestDPIAware true

!include MUI2.nsh
!include x64.nsh
!include WinVer.nsh
!include FileFunc.nsh
!include Sections.nsh

!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Soulmate"

Name "Soulmate"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\Soulmate"
InstallDirRegKey HKCU "${KEY}" "InstallLocation"

VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Soulmate"
VIAddVersionKey "FileDescription" "Soulmate installer"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "LGPL 2.1"

!define MUI_ICON "..\src\Soulmate\Soulmate.ico"
!define MUI_UNICON "..\src\Soulmate\Soulmate.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\Soulmate.exe"
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_LICENSE "..\LICENSE"
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

; Whether Soulmate updates itself with /S /UPDATE: it is about to close, and wants to be started again.
Var Updating
Var Tries

; A running program cannot be opened for writing.
!macro CheckRunning un
Function ${un}CheckRunning
  StrCpy $Tries 0
  again:
    IfFileExists "$INSTDIR\Soulmate.exe" 0 done
    ClearErrors
    FileOpen $0 "$INSTDIR\Soulmate.exe" a
    IfErrors 0 closed
    ${If} $Updating == 1
    ${AndIf} $Tries < 60
      IntOp $Tries $Tries + 1
      Sleep 500
      Goto again
    ${EndIf}
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Soulmate is running. Save your work, close it, and try again." /SD IDCANCEL IDRETRY again
    SetErrorLevel 2
    Quit
  closed:
    FileClose $0
  done:
FunctionEnd
!macroend
!insertmacro CheckRunning ""
!insertmacro CheckRunning "un."

Section "Soulmate" Main
  SectionIn RO
  Call CheckRunning
  ; The files of an older version would otherwise stay.
  ReadRegStr $1 HKCU "${KEY}" "InstallLocation"
  ${If} $1 != ""
  ${AndIf} ${FileExists} "$1\uninstall.exe"
    ExecWait '"$1\uninstall.exe" /S _?=$1' $0
    ${If} $0 != 0
      MessageBox MB_OK|MB_ICONSTOP "The previous version of Soulmate could not be removed." /SD IDOK
      SetErrorLevel 2
      Quit
    ${EndIf}
    ; An uninstaller that runs in its folder cannot delete itself.
    Delete "$1\uninstall.exe"
    RMDir "$1"
  ${EndIf}
  SetOutPath "$INSTDIR"
  File /r "${SOURCE}\*"
  WriteUninstaller "$INSTDIR\uninstall.exe"
  CreateShortcut "$SMPROGRAMS\Soulmate.lnk" "$INSTDIR\Soulmate.exe"
  WriteRegStr HKCU "${KEY}" "DisplayName" "Soulmate"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${KEY}" "DisplayIcon" "$INSTDIR\Soulmate.exe"
  WriteRegStr HKCU "${KEY}" "Publisher" "DrSounds"
  WriteRegStr HKCU "${KEY}" "URLInfoAbout" "https://github.com/drsounds/soulmate"
  WriteRegStr HKCU "${KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'
  WriteRegStr HKCU "${KEY}" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
  WriteRegDWORD HKCU "${KEY}" "EstimatedSize" ${SIZE}
  WriteRegDWORD HKCU "${KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${KEY}" "NoRepair" 1
SectionEnd

Section "Open with Soulmate in Explorer" Explorer
  !macro Verb class argument
    WriteRegStr HKCU "Software\Classes\${class}\shell\Soulmate" "" "Open with Soulmate"
    WriteRegStr HKCU "Software\Classes\${class}\shell\Soulmate" "Icon" "$INSTDIR\Soulmate.exe"
    WriteRegStr HKCU "Software\Classes\${class}\shell\Soulmate\command" "" '"$INSTDIR\Soulmate.exe" "${argument}"'
  !macroend
  !insertmacro Verb "*" "%1"
  !insertmacro Verb "Directory" "%1"
  !insertmacro Verb "Directory\Background" "%V"
SectionEnd

Section /o "Desktop shortcut" Desktop
  CreateShortcut "$DESKTOP\Soulmate.lnk" "$INSTDIR\Soulmate.exe"
SectionEnd

Section "-Start"
  ${If} $Updating == 1
    Exec '"$INSTDIR\Soulmate.exe"'
  ${EndIf}
SectionEnd

; After the sections, whose numbers it needs.
Function .onInit
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "Soulmate needs 64-bit Windows 10 or later." /SD IDOK
    SetErrorLevel 2
    Quit
  ${EndIf}
  ${GetParameters} $R0
  ClearErrors
  ${GetOptions} $R0 "/UPDATE" $R1
  ${IfNot} ${Errors}
    StrCpy $Updating 1
    ; An update keeps what the user has chosen.
    ${If} ${FileExists} "$DESKTOP\Soulmate.lnk"
      !insertmacro SelectSection ${Desktop}
    ${EndIf}
    ReadRegStr $R1 HKCU "Software\Classes\Directory\shell\Soulmate" ""
    ${If} $R1 == ""
      !insertmacro UnselectSection ${Explorer}
    ${EndIf}
  ${EndIf}
FunctionEnd

!insertmacro MUI_FUNCTION_DESCRIPTION_BEGIN
  !insertmacro MUI_DESCRIPTION_TEXT ${Main} "The editor, with everything that it needs."
  !insertmacro MUI_DESCRIPTION_TEXT ${Explorer} "Adds a command to the menu of files and folders."
  !insertmacro MUI_DESCRIPTION_TEXT ${Desktop} "Adds a shortcut to the desktop."
!insertmacro MUI_FUNCTION_DESCRIPTION_END

; The settings and extensions of the user, in %APPDATA%\Soulmate, stay.
Section "Uninstall"
  Call un.CheckRunning
  SetOutPath "$TEMP"
  !include "${REMOVE}"
  Delete "$INSTDIR\uninstall.exe"
  RMDir "$INSTDIR"
  Delete "$SMPROGRAMS\Soulmate.lnk"
  Delete "$DESKTOP\Soulmate.lnk"
  DeleteRegKey HKCU "Software\Classes\*\shell\Soulmate"
  DeleteRegKey HKCU "Software\Classes\Directory\shell\Soulmate"
  DeleteRegKey HKCU "Software\Classes\Directory\Background\shell\Soulmate"
  DeleteRegKey HKCU "${KEY}"
SectionEnd
