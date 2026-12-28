# Muse Multi-Account Manager (desktop)

Several Muse (https://muse.ai) accounts as tabs in one Windows window, each with its own sign-in.

> **Status: built and isolation-tested on a Windows runner; real Muse sign-in still needs your check.** See TESTING.md.

## Install on Windows 11 (x64)
You first need a build (BUILD.md). It produces:
- `MuseMultiAccountManager-Setup.exe` (needs NSIS): run it. Per user, no administrator rights.
- `MuseMultiAccountManager-portable-x64.exe`: one file, run it anywhere.
- `MuseMultiAccountManager-portable-x64.zip`: unzip anywhere and run `MuseMultiAccount.exe`.

The builds include .NET. They **do** need the Microsoft Edge WebView2 Runtime (normally already on Windows 11; the app checks and links to the download). The zip is not fully portable: accounts are saved in `%LOCALAPPDATA%\MuseMultiAccountManager`, not beside the EXE. An unsigned EXE can trigger a SmartScreen warning.

## Use
- **+** adds an account. Sign in by hand with your Meta account.
- Right-click a tab: Rename, Muse Home, Reload, Close tab (keeps sign-in), Remove (deletes this PC's data after asking).
- **Closed accounts** reopens a closed tab.
- **Settings**: theme, default zoom, profile location (only while there are no accounts), version.
- Popups (sign-in windows, target=_blank links) open in their own window with a visible address bar, inside the same account's session.
- Shortcuts: Ctrl+Tab / Ctrl+Shift+Tab switch tabs, Ctrl+T adds, Ctrl+W closes the tab (keeps sign-in), F5 / Ctrl+R reloads. Tab shortcuts work when the tab bar has focus; F5/Ctrl+R also inside the page.

Run the **Isolation self-test** first (Start menu, or `MuseMultiAccount.exe --selftest`). It uses a local test page and throwaway profiles.

## Data
    %LOCALAPPDATA%\MuseMultiAccountManager\
      config\accounts.json     ids, names, dates, settings (no passwords or tokens)
      profiles\account-<id>\   one WebView2 user data folder per account
      logs\                    14 days, no cookies or tokens

## Known limitations
- **Sign-in inside WebView2 is unverified.** Meta has blocked Facebook Login in some embedded browsers (documented for Android). If Muse refuses to sign in, the app will not work around it. The simplest alternative is a separate Microsoft Edge profile per account.
- Services you connect inside Muse may refuse embedded browsers (Google does for its OAuth sign-in).
- Meta decides how long a sign-in lasts. Cookies meant to last only for one browser session end when the app closes.
- Memory: expect several hundred MB per loaded account (an estimate, not measured). Accounts load only when first opened; background tabs are asked to use less.
- Isolation is between accounts, not against someone using your Windows login.
- Meta can still see the same PC and IP address, and Accounts Center may link accounts.
- Meta's terms allow multiple Meta accounts in general. Do not create accounts in bulk or by automation: https://muse.ai/terms
- The reference screenshot was not supplied, so the design follows the written description.
- Sign-ins from the earlier browser extension are not imported. Sign in again. Its folder is left alone.
