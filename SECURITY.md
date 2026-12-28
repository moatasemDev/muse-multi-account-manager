# Security and session isolation — MultiSpace Browser

## How accounts are separated
For each workspace the app calls `CoreWebView2Environment.CreateAsync(null, profiles\<workspace-id>, options)` and passes that environment to `EnsureCoreWebView2Async` of that workspace's own tabs. A different user data folder means a separate browser process with its own cookies, localStorage, IndexedDB, cache and service workers. Nothing is shared or copied.

Safeguards:
- Windows single sign-on into web pages is off.
- `WEBVIEW2_*` override variables are cleared, and the app refuses to start an account if the runtime reports a folder outside the requested one (for example because of a policy).
- One running instance per Windows user.

## Popups, navigation, permissions
- target=_blank links open as a tab in the same workspace. Auth-style `window.open` popups are created by the app on the SAME environment as their workspace, in a window that always shows the address. Closing the workspace closes its popups. A popup or tab can never land in another workspace's session.
- Navigation is limited to http/https (plus about:blank/blob/data). file: and custom schemes are refused; a clicked mailto:/tel: link is handed to Windows.
- Microphone, camera, clipboard-read, notifications, geolocation and multiple downloads prompt the user per site; the decision is remembered in that workspace profile only. Autoplay and persistent storage are allowed; everything else is denied.

## Lifecycle
- A browser starts when its tab is first selected. At most one per account.
- WebView2 environments have no Dispose. Closing disposes the control, then waits for `BrowserProcessExited` so data is written and files are unlocked.
- Removal: confirm, close the browser, mark the folder, update the config, rename, delete. Locked files are deleted at a later start.
- A new account is saved only after its browser initialised.

## What the app never does
Read, copy or export cookies or tokens; collect passwords; inject scripts into Muse; send data anywhere. (The self-test reads a cookie and localStorage value that it wrote itself on its own local page, and clears them in a throwaway profile.) Password autosave, autofill, developer tools, host objects and web messaging are off.

## Files
Ids are `account-` plus 32 hex characters and are validated before any path is built. Links are not followed when deleting. The config is written atomically with a backup; a damaged file is copied aside and profiles are never deleted because of it.
