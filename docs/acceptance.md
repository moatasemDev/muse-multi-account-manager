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

## Audit findings on v1.4.0 (2026-12-29) — fixes in PR, v1.4.0 NOT final
1. Crash test only checked session.lock + self-test bypass. Fixed: CI seeds a
   workspace/tabs through the normal path, kills the app, relaunches normally,
   verifies detection, restored workspace/tabs, recovery notice, and lock removal
   after clean shutdown.
2. Update test installed the same version twice. Fixed: CI installs real v1.3.0,
   seeds isolated workspace/profile/bookmark data, installs current build over it,
   verifies ids/paths/data, and tests a failed update (app running) leaving the
   previous version working with data intact.
3. Settings export included AppSettings that import ignored. Fixed: import applies
   validated theme/search/zoom/autofill; profile-storage path is never imported.
4. Backup hardening: unreadable files abort backup unless the user explicitly
   consents to a partial backup listing excluded files; atomic temp-then-move
   write; archive limits (entries/total/single-file); absolute/drive/UNC/traversal/
   duplicate/symlink/unexpected entries rejected; restore extracts to temp first
   so failure leaves no partial workspace/profile.
No new release until independent PR review and green Windows CI.

## Second review of PR #1 (2026-12-29) — three more fixes, still no merge/release
1. Installer now stages to a sibling folder, verifies the payload, then swaps
   directories with rollback; the old EXE is never deleted first. CI injects a
   failure after staging/copy began (marker file hook) and proves the previous
   version still runs, staging is cleaned, and user data is unchanged.
2. Partial backup: each file is read completely to a temp file before its ZIP
   entry is created, so a mid-read failure leaves no partial entry. A unit test
   simulates failure after some bytes were read, asserts the excluded file is
   absent from the archive, and restores the partial archive cleanly.
3. Crash-recovery notice is a real dialog window; the CI UI test verifies the
   visible window and its text, then dismisses it via its OK button, instead of
   trusting a boolean set before display.

## Third review (2026-12-29) — rollback and ZIP-write fixes, still no merge/release
1. Separate fault injection (`multispace-fail-rollback`) fires after the old
   install moved to `.backup` and before staging lands, exercising the real
   rollback. The installer verifies the rollback itself (rename result + EXE
   present) and reports failure honestly, keeping the backup folder, instead of
   claiming success. CI asserts restored exe hash, runnable self-test, data
   intact, staging and backup cleaned.
2. ZIP write failures are separated from source-read failures: a read failure
   before entry creation may be excluded with consent, but a write failure after
   entry creation aborts the whole archive (`BackupWriteException`) and returns
   no partial backup. Unit test injects a write failure after some bytes.

## Fourth review (2026-12-29) — rollback proof
The rollback test previously ran over the same version, so an unchanged EXE hash
could not prove rollback executed. CI now plants a uniquely-named proof file with
unique content inside the old install (asserted absent from the new build),
activates the rollback fault, and requires the proof file back with its original
content — impossible after a normal successful update. The installer also writes
an explicit `multispace-rollback-done.txt` signal after verified restoration,
which CI requires. ZIP write-failure fix accepted, not reopened.
