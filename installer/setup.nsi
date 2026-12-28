; Per-user installer, no administrator rights. Build: makensis /DSOURCE=<publish folder> /DOUTFILE=<setup.exe> setup.nsi
Unicode true
!include LogicLib.nsh
!define NAME "MultiSpace Browser"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseMultiAccountManager"
!define WV2 "Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
Name "${NAME}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\MuseMultiAccountManager"
RequestExecutionLevel user
!ifndef ICON
  !define ICON "..\src\MuseMultiAccount\app.ico"
!endif
Icon "${ICON}"
UninstallIcon "${ICON}"
Page instfiles
UninstPage uninstConfirm
UninstPage instfiles

Section
  ; Safe update: stage beside the install folder, verify, then swap with rollback.
  ; The previous version is never deleted before the new files are proven present.
  StrCpy $0 "$INSTDIR.staging"
  StrCpy $1 "$INSTDIR.backup"
  RMDir /r "$0"
  SetOutPath "$0"
  File /r "${SOURCE}\*.*"
  ; Verify the staged payload before touching the current install.
  ${Unless} ${FileExists} "$0\MuseMultiAccount.exe"
    SetOutPath "$TEMP"
    RMDir /r "$0"
    MessageBox MB_ICONEXCLAMATION "The new files could not be verified. Your current version was not changed." /SD IDOK
    Abort
  ${EndUnless}
  ; CI fault-injection hook: simulate a failure after staging/copy has begun.
  ${If} ${FileExists} "$TEMP\multispace-fail-update"
    SetOutPath "$TEMP"
    RMDir /r "$0"
    MessageBox MB_ICONEXCLAMATION "Update failed during staging (injected). Your current version was not changed." /SD IDOK
    Abort
  ${EndIf}
  RMDir /r "$1"
  ${If} ${FileExists} "$INSTDIR\*.*"
    ClearErrors
    Rename "$INSTDIR" "$1"
    ${If} ${Errors}
      SetOutPath "$TEMP"
      RMDir /r "$0"
      MessageBox MB_ICONEXCLAMATION "Close ${NAME} first, then run setup again. Your current version was not changed." /SD IDOK
      Abort
    ${EndIf}
  ${EndIf}
  ; CI fault-injection hook: fail AFTER the old install moved to backup,
  ; BEFORE staging moves into place, to exercise the real rollback path.
  ${If} ${FileExists} "$TEMP\multispace-fail-rollback"
    Goto rollback
  ${EndIf}
  ClearErrors
  Rename "$0" "$INSTDIR"
  ${If} ${Errors}
    Goto rollback
  ${EndIf}
  Goto swapped
  rollback:
    ; Restore the previous version and VERIFY the rollback itself.
    ${If} ${FileExists} "$1\*.*"
      ClearErrors
      Rename "$1" "$INSTDIR"
      ${If} ${Errors}
        SetOutPath "$TEMP"
        RMDir /r "$0"
        MessageBox MB_ICONSTOP "The update failed AND the previous version could not be restored automatically. Your previous files are kept in: $1" /SD IDOK
        Abort
      ${EndIf}
      ${Unless} ${FileExists} "$INSTDIR\MuseMultiAccount.exe"
        SetOutPath "$TEMP"
        RMDir /r "$0"
        MessageBox MB_ICONSTOP "The update failed and the restored folder is incomplete. Your previous files may still be in: $1" /SD IDOK
        Abort
      ${EndUnless}
    ${EndIf}
    SetOutPath "$TEMP"
    RMDir /r "$0"
    ; Explicit signal that the rollback path ran and restoration was verified.
    FileOpen $2 "$TEMP\multispace-rollback-done.txt" w
    FileWrite $2 "rollback completed and verified"
    FileClose $2
    MessageBox MB_ICONEXCLAMATION "The update could not be completed. The previous version was restored and verified." /SD IDOK
    Abort
  swapped:
  RMDir /r "$1"
  SetOutPath "$INSTDIR"
  WriteUninstaller "$INSTDIR\uninstall.exe"
  CreateDirectory "$SMPROGRAMS\${NAME}"
  CreateShortcut "$SMPROGRAMS\${NAME}\${NAME}.lnk" "$INSTDIR\MuseMultiAccount.exe"
  CreateShortcut "$SMPROGRAMS\${NAME}\Isolation self-test.lnk" "$INSTDIR\MuseMultiAccount.exe" "--selftest"
  CreateShortcut "$DESKTOP\${NAME}.lnk" "$INSTDIR\MuseMultiAccount.exe"
  WriteRegStr HKCU "${KEY}" "DisplayName" "${NAME}"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "1.4.0"
  WriteRegStr HKCU "${KEY}" "UninstallString" '"$INSTDIR\uninstall.exe"'

  ReadRegStr $0 HKLM "SOFTWARE\WOW6432Node\${WV2}" "pv"
  ${If} $0 == ""
    ReadRegStr $0 HKCU "Software\${WV2}" "pv"
  ${EndIf}
  ${If} $0 == ""
    MessageBox MB_ICONINFORMATION "Microsoft Edge WebView2 Runtime was not found. Install it from https://developer.microsoft.com/microsoft-edge/webview2/ before starting the app." /SD IDOK
  ${EndIf}
SectionEnd

Section "Uninstall"
  ClearErrors
  Delete "$INSTDIR\MuseMultiAccount.exe"
  ${If} ${Errors}
    MessageBox MB_ICONEXCLAMATION "Close ${NAME} first, then uninstall again." /SD IDOK
    Abort
  ${EndIf}
  RMDir /r "$INSTDIR"
  Delete "$DESKTOP\${NAME}.lnk"
  RMDir /r "$SMPROGRAMS\${NAME}"
  DeleteRegKey HKCU "${KEY}"
  ; Sessions are kept unless the user says otherwise. A custom profile folder is never touched.
  MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 "Also delete all saved account sign-ins and settings?$\n$LOCALAPPDATA\MuseMultiAccountManager" /SD IDNO IDNO keep
    RMDir /r "$LOCALAPPDATA\MuseMultiAccountManager"
  keep:
SectionEnd
