# MultiSpace Browser — Final Acceptance (2026-12-28)

Against the product specification, section by section. "Proven" means automated
evidence on Windows; "owner check" means it needs real accounts on the owner's PC.

| Spec | Requirement | Status |
|---|---|---|
| 1 | Universal sites, not hardcoded to Muse | Done. Any http/https URL or search; shortcuts are plain links. |
| 2 | Workspace = isolated profile, cookies, storage, history, permissions, bookmarks, downloads, tabs | Done. Downloads to `Downloads\<Workspace name>`. |
| 3 | Persistent login across restart/reboot whenever the site allows | Proven for profile persistence (self-test). Real-site lifetime is the site's decision; owner check pending. No false guarantee, no bypass. |
| 4 | Workspace/tab management | Create/rename/icon/colour/delete-with-confirmation/restore closed; tabs close without deleting data; restore tabs + last active; reopen closed tab (Ctrl+Shift+T); pin; mute; drag reorder; main + = workspace, tab + = tab. |
| 5 | Universal website support | URL entry, back/forward/reload, links to tabs, popups, redirects, OAuth popups, permission prompts, downloads/uploads, camera/mic when authorised, zoom, fullscreen. |
| 6 | Profile/session management | One profile per workspace, shared by its tabs, never shared across; deletion only after browsers close; upgrades preserve storage; clear cache vs cookies/storage vs history kept separate; nothing cleared without consent. |
| 7 | Backup and restore | Settings export/import (no secrets); full workspace backup AES-256-GCM encrypted; restore to a new workspace; DPAPI limit explained in UI and docs. |
| 8 | UI | Workspace rail, grouped tabs, address bar, navigation, new workspace/tab, bookmarks bar, downloads panel, history, workspace settings. |
| 9 | Security | Isolation, guarded deletion, atomic config, no plain-text secrets, safe shutdown, crash detection + recovery, popup/redirect policy, per-site permissions, encrypted backup, delete warnings. No MFA/CAPTCHA bypass. |
| 10 | Windows testing | Automated: 33 unit tests, 15-check WebView2 self-test on two builds, crash-kill recovery, install/update-over/uninstall keeping data. Real-account matrix (ChatGPT A/B, reboot, update) is the owner's check, still pending. |
| 11 | Process | Architecture assessment first, rollback tag v1.0.0, staged delivery, profiles never overwritten in migration. |
| 12 | Deliverables | Source, Portable EXE, Portable ZIP, Setup EXE, install instructions (README), architecture docs, test reports, backup docs, SHA256, known limitations — in each GitHub Release. |
| 13A | Universal website support | Done (owner check for specific sites). |
| 13B | Independent workspaces | Proven. |
| 13C | Persistent login sessions | Proven at profile level; real-site check pending. |
| 13D | Shared sessions within a workspace | Proven (second tab shares cookie/localStorage). |
| 13E | Complete isolation between workspaces | Proven. |
| 13F | Safe updates and recovery | Proven in CI (update-over keeps data, uninstall keeps data, crash detected and recovered). |

## Known limitations (honest list)
- Google/Gmail commonly refuse sign-in inside embedded browsers; ChatGPT/Claude may
  challenge WebView2. Reported, never bypassed.
- Session-only cookies end when the browser process exits; sites may expire/revoke
  sessions or require MFA again at any time.
- Full-backup restore after reinstalling Windows may not keep every session
  (Windows DPAPI protects session keys per Windows user).
- Unsigned EXE: SmartScreen may warn. Needs WebView2 Runtime (normal on Windows 11).
- No extensions, no sync, no protection against malware running as your Windows user.
- Several hundred MB of memory per loaded workspace (estimate).

Verdict: READY WITH CONDITIONS — everything provable without the owner's accounts is
proven; the real-account matrix in spec section 10 remains the owner's check.
