# Universal MultiSpace Browser — Architecture Assessment (2026-12-28)

Status: assessment before implementation (spec section 11). Stable rollback point: git tag `v1.0.0`.

## 1. Existing project assessment
- Stack already matches the spec: C# / WPF / WebView2 / .NET 10, x64, self-contained publish, NSIS installer, GitHub Actions Windows build + isolation self-test (14/14 PASS).
- The hard part is already proven: one `CoreWebView2Environment` per account with its own on-disk user data folder; sessions persist across restarts; accounts never share cookies/storage; safe shutdown waits for browser process exit; deletion is guarded and never follows links; config is atomic with backup and contains no secrets.
- What is missing for a universal browser: multiple tabs per profile (today one WebView2 per account), address bar and navigation controls, arbitrary URLs/search, bookmarks, history UI, downloads UI, per-site permission prompts, clear-data options, backup/restore, workspace icons/colors, pin/mute/drag-reorder/reopen-closed-tab, fullscreen.
- Current permission policy is Muse-specific (allow devices only on muse.ai). It must become a general per-site prompt.
- Current popup policy opens a popup window. A browser should open target=_blank as a new tab in the same workspace, and keep true window.open popups (auth flows) as popup windows on the same environment.

## 2. Workspace / Profile / Tab relationship
```
App (single instance per Windows user)
└── Workspace A "Personal"  (color, icon)
│     ├── Profile folder: profiles\account-<id>   (permanent, on disk)
│     ├── CoreWebView2Environment A               (one per workspace, lazy)
│     ├── Tab 1: ChatGPT   (WebView2 control on Environment A)
│     ├── Tab 2: Claude    (WebView2 control on Environment A)  -> same cookies/session
│     ├── Bookmarks A / History A / Downloads A / Permissions A (in profile)
└── Workspace B "Work"
      ├── Profile folder: profiles\workspace-<id>
      ├── CoreWebView2Environment B               (separate browser process)
      └── Tab 1: ChatGPT (different account)      -> isolated from A
```
- One environment per workspace, created lazily when its first tab is shown, reference-counted by its tabs/popups, disposed only after all its controls are disposed and the browser process exited.
- Tabs in a workspace share cookies, localStorage, IndexedDB, cache, permissions and sign-in state. Workspaces share nothing.
- Only the active tab of the active workspace loads at startup; other restored tabs load on first selection (memory).

## 3. Persistent session design
- Profile folders are permanent: `%LOCALAPPDATA%\MuseMultiAccountManager\profiles\<id>` (folder name kept deliberately so existing sessions survive the rename to MultiSpace Browser).
- Nothing deletes or recreates a profile on startup, crash, update or reboot. A fresh folder is created only for a brand-new workspace, and the workspace is saved only after its browser initialised.
- Safe shutdown: hide window, dispose every tab/popup, wait for each workspace browser process to exit (bounded), then close. Tab/workspace state is saved on every change (debounced) and at shutdown.
- Session cookies (no expiry) end when the browser process exits — that is website behaviour, documented honestly. Persistent cookies/storage remain.
- Updates install over the app folder only; profiles and config live outside it and are untouched. Installer keeps the same per-user location and uninstall keeps data unless the user explicitly chooses deletion.

## 4. Data model and migration (no session loss)
- Config v2: `Workspaces[]` { Id, Name, Color, Icon, CreatedUtc, LastOpenedUtc, IsOpen, Tabs[] { Id, Url, Title, Pinned, Order }, ActiveTabId, Bookmarks[], History[] (capped), Settings { Zoom } }, `ActiveWorkspaceId`, app settings (theme, search engine, download folder mode).
- Migration v1 -> v2 runs once, in memory then atomic save with backup: each existing Muse account becomes a Workspace with the SAME id and SAME profile folder, one tab open at https://muse.ai/. No folder is moved, copied or renamed. If migration fails, the v1 file and profiles stay untouched and the app reports instead of guessing.
- New workspaces get `workspace-<32 hex>` ids; validation accepts both prefixes; folder-name rules stay strict (no traversal, no links on delete).
- History/bookmarks/tabs contain URLs and titles only — never cookies, tokens or passwords. History can be disabled/cleared per workspace.

## 5. Browser features design
- Address bar: full URL always visible (anti-spoofing), text that is not a URL goes to the chosen search engine; back/forward/reload/stop; zoom per workspace; fullscreen via ContainsFullScreenElementChanged.
- New tab page: site shortcuts (ChatGPT, Claude, Muse, Google, Gmail, GitHub, Supabase, Figma) as plain links the user can edit/remove — no hardcoded integration, any URL works.
- Popups: target=_blank and user-initiated new windows without window features open as a tab in the same workspace; window.open with size/position (auth) opens a popup window on the same environment with visible address bar.
- Permissions: prompt per site and kind (microphone, camera, notifications, clipboard, geolocation, autoplay...), decision saved in that workspace profile, reviewable/resettable in Workspace settings. Deny by default until the user answers.
- Downloads: DownloadStarting routed to `Downloads\<Workspace name>` (configurable), progress list, open file/folder, filename sanitised, collisions renamed. Uploads use the standard file picker.
- Clear data per workspace, clearly separated: (a) cache only, (b) cookies + site storage (signs out), (c) history/bookmarks. Each with its own warning; nothing is cleared without explicit consent.
- Password autosave: opt-in per workspace (default off, as today). When on, WebView2 stores credentials inside the profile, protected by Windows DPAPI; the app never reads them.
- Pin tab, mute tab (CoreWebView2.IsMuted), drag-reorder, reopen closed tab (Ctrl+Shift+T, per workspace stack), restore closed workspace (closed workspaces keep profiles and tabs).

## 6. Backup and restore strategy
- Type 1 — Settings export (plain JSON, safe to share): workspace names/colors/icons, tabs, bookmarks, app settings. NO cookies, NO sessions, NO passwords. Import creates new workspaces with fresh profiles; user signs in again.
- Type 2 — Full workspace backup (encrypted file `.msbackup`): only while that workspace is closed; profile folder zipped, then AES-256-GCM encrypted with a key derived from a user password (PBKDF2, random salt/nonce). Restore decrypts into a NEW workspace id; never overwrites an existing profile.
- Honest limit: Chromium protects cookie/password encryption keys with Windows DPAPI tied to the Windows user. A full backup restored for the same Windows user on the same PC normally keeps sessions; after reinstalling Windows or under a different user, some sessions may not decrypt and sites may ask to sign in again. The UI must say this before backup and restore.
- Wrong password or tampered file fails authentication (GCM tag) and restores nothing.

## 7. Security risk assessment
- Site compatibility: Google/Gmail sign-in commonly refuses embedded browsers; ChatGPT/Claude may challenge WebView2. Report honestly, never bypass MFA/CAPTCHA/auth policies, never spoof user-agent to evade a block.
- Profile folder = session keys: anyone with the Windows user session can copy profiles. Mitigation: per-user folders, no export of secrets in plain text, encrypted full backups, clear warnings. No protection against malware running as the user — stated plainly.
- Address-bar spoofing/IDN: show full URL, never hide the host; popups keep a visible address bar.
- Downloads: route to a known folder, show source host, rely on Windows SmartScreen/Defender; never auto-open executables.
- Deletion: confirm with workspace name, close browsers first, rename-then-delete, refuse links, finish interrupted deletions at next start (already implemented and tested).
- Config integrity: atomic writes + backup + corrupt-file quarantine (already implemented); duplicate/invalid ids reject the file rather than merge profiles.
- No telemetry, no script injection into sites, host objects and web messaging stay off, dev tools off.

## 8. Windows testing plan
- Automated (CI, windows-latest): unit tests for migration v1->v2, tab/workspace state restore, backup encryption round-trip and wrong-password failure, clear-data kind mapping, URL/search parsing; extended WebView2 self-test: two workspaces isolated, two tabs in one workspace share cookie/localStorage, popup inherits workspace session, persistence after browser restart, delete one workspace leaves the other, file: navigation blocked.
- Manual on the user's Windows 11 PC (real accounts, spec section 10): ChatGPT account A in Workspace A and account B in Workspace B, independence, multiple tabs sharing session, close app, restart Windows, reopen and confirm sessions + tabs restored, install update over the top and confirm sessions, delete one workspace, backup/restore, kill the app process and confirm recovery without data loss.
- Simulated tests are never presented as proof of real website login persistence; the report separates the two.

## 9. Implementation stages
0. Rollback point: tag v1.0.0 + delivered Setup/Portable (done).
1. Core model v2 + migration + workspace/tab UI + address bar/navigation + new-tab page + session/tab restore + popup-to-tab policy. CI + self-test extended. Deliver for real-site check.
2. Bookmarks, history, downloads, permission prompts + settings, clear-data options, pin/mute/drag/reopen-closed.
3. Backup/restore (settings export + encrypted full backup), workspace icons/colors, fullscreen, password-autosave opt-in, docs.
4. Hardening: crash recovery checks, update-over-install test, final docs, hashes, acceptance report.

## 10. Decisions needed from the owner
- Product name shown in the window/installer: "MultiSpace Browser" (data folder name stays for session safety).
- Search engine default for address-bar text (e.g. DuckDuckGo / Google / Bing).
- Password autosave opt-in per workspace: acceptable?
- Downloads default: `Downloads\<Workspace name>` subfolder: acceptable?
