; Per-user installer, no administrator rights. Build: makensis /DSOURCE=<publish folder> /DOUTFILE=<setup.exe> setup.nsi
Unicode true
!include LogicLib.nsh
!define NAME "Muse Multi-Account Manager"
!define KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\MuseMultiAccountManager"
!define WV2 "Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
Name "${NAME}"
OutFile "${OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\MuseMultiAccountManager"
RequestExecutionLevel user
Icon "${__FILEDIR__}\..\src\MuseMultiAccount\app.ico"
UninstallIcon "${__FILEDIR__}\..\src\MuseMultiAccount\app.ico"
Page instfiles
UninstPage uninstConfirm
UninstPage instfiles

Section
  ; Fails if the app is running, before anything is half replaced.
  ${If} ${FileExists} "$INSTDIR\MuseMultiAccount.exe"
    ClearErrors
    Delete "$INSTDIR\MuseMultiAccount.exe"
    ${If} ${Errors}
      MessageBox MB_ICONEXCLAMATION "Close ${NAME} first, then run setup again." /SD IDOK
      Abort
    ${EndIf}
  ${EndIf}
  SetOutPath "$INSTDIR"
  File /r "${SOURCE}\*.*"
  WriteUninstaller "$INSTDIR\uninstall.exe"
  CreateDirectory "$SMPROGRAMS\${NAME}"
  CreateShortcut "$SMPROGRAMS\${NAME}\${NAME}.lnk" "$INSTDIR\MuseMultiAccount.exe"
  CreateShortcut "$SMPROGRAMS\${NAME}\Isolation self-test.lnk" "$INSTDIR\MuseMultiAccount.exe" "--selftest"
  CreateShortcut "$DESKTOP\${NAME}.lnk" "$INSTDIR\MuseMultiAccount.exe"
  WriteRegStr HKCU "${KEY}" "DisplayName" "${NAME}"
  WriteRegStr HKCU "${KEY}" "DisplayVersion" "1.0.0"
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
