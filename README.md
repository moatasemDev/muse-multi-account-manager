# MultiSpace Browser (Windows)

A universal multi-workspace browser for Windows 11 x64 (C# / WPF / WebView2 / .NET 10).
Each **Workspace** is an isolated browser identity with its own persistent profile:
cookies, sign-ins, localStorage, IndexedDB, permissions and history. Tabs inside a
workspace share its sessions; workspaces never share anything. Sign in once and stay
signed in across restarts whenever the website itself keeps the session valid.

Evolved from Muse Multi-Account Manager: existing accounts migrate to workspaces with
the same profile folders, so their sign-ins are preserved. Stable rollback: tag `v1.0.0`.
Architecture assessment: `docs/multispace-architecture.md`.

> **Status: Phase 3** — Phase 2 plus backup and restore: settings export/import (no
> secrets) and encrypted full-workspace backup (.msbackup, AES-256-GCM, your password).
> See TESTING.md.

## Install on Windows 11 (x64)
You first need a build (BUILD.md). It produces:
- `MultiSpaceBrowser-Setup.exe` (needs NSIS): per user, no administrator rights.
  Installs over the previous version; profiles and sign-ins are preserved.
- `MultiSpaceBrowser-portable-x64.exe`: one file, run it anywhere.
- `MultiSpaceBrowser-portable-x64.zip`: unzip anywhere and run `MuseMultiAccount.exe`
  (the executable name is kept for upgrade compatibility).

Builds include .NET. They need the Microsoft Edge WebView2 Runtime (normally already on
Windows 11; the app checks and links to the download). Data lives in
`%LOCALAPPDATA%\MuseMultiAccountManager` (folder name kept so existing sessions survive),
not beside the EXE. An unsigned EXE can trigger a SmartScreen warning.

## Use
- **+ New workspace** (left rail) creates an isolated workspace. Right-click it to
  rename, close (keeps sign-ins) or remove (deletes its data after asking).
- **+** on the tab bar, or Ctrl+T, opens a tab in the current workspace.
  Ctrl+W closes a tab, Ctrl+Shift+T reopens it, Ctrl+Tab switches tabs, Ctrl+L focuses
  the address bar, F5/Ctrl+R reloads.
- Type any URL or a search in the address bar. The new-tab page has site shortcuts;
  no website is hardcoded or required.
- target=_blank links open as tabs in the same workspace; auth-style popups open in a
  window with a visible address bar, inside the same workspace session.
- Sites ask before using microphone/camera/clipboard/notifications/location; the choice
  is remembered per workspace.
- **Closed workspaces** reopens a closed workspace with its tabs and sign-ins.
- **☆ / Ctrl+D** bookmarks the page in this workspace; the bookmarks bar opens them.
  **🕘** shows this workspace's history. **⬇** shows downloads.
- Right-click a tab to pin, mute, duplicate or close it; drag tabs to reorder.
- Right-click a workspace for **Workspace settings**: icon, colour, remembered site
  permissions, and clear-data choices kept clearly separate.
- **💾 Backup and restore**: export settings (safe to share, no sign-ins), import them
  as fresh workspaces, back up a closed workspace encrypted with your password, and
  restore it as a new workspace without touching existing ones. After reinstalling
  Windows some sites may still ask you to sign in again (Windows protects session keys
  per Windows user) — the app says so before you rely on it.
- **Settings**: theme, zoom, search engine, password autofill opt-in, profile location
  (only while there are no workspaces), version.

Run the **Isolation self-test** first (Start menu, or `MuseMultiAccount.exe --selftest`).
It uses a local test page and throwaway profiles.

## Data
    %LOCALAPPDATA%\MuseMultiAccountManager\
      config\accounts.json     workspaces, tabs, bookmarks, history, settings (no secrets)
      profiles\<id>\           one WebView2 user data folder per workspace
      logs\                    14 days, no cookies or tokens

## Known limitations
- Some sites refuse sign-in inside embedded browsers. Google/Gmail commonly does
  ("This browser or app may not be secure"); ChatGPT/Claude may challenge WebView2.
  The app reports this honestly and never bypasses MFA, CAPTCHA or site policies.
- Sites decide how long a sign-in lasts; session-only cookies end when the browser
  process exits, and sites may expire or revoke sessions at any time.
- Isolation is between workspaces, not against someone using your Windows login.
  Sites can still see the same PC and IP address.
- Memory: several hundred MB per loaded workspace (estimate). Only the active tab
  loads at startup; background tabs are asked to use less.
