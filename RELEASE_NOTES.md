# Ałek’ryŧhæ Core | Release notes

## v2.2.0 (2026-12-20)

Ready Windows x64 package: `Alekrythae-Core-v2.2.0-Windows-x64.zip`, with its SHA-256 digest, on the GitHub Release of tag `v2.2.0`.

### Dual runtime

- `.alek` packages without a runtime header, or with `alek.runtime = webview2`, open in the WebView2 host as before.
- `alek.runtime = unity` starts the package's own Unity Player (`alek.unity.player`, optional `alek.unity.arguments`) before any browser, mutex, pipe or tray setup. Files opened through a running Core use the same routing.
- The header is read with a bounded parser and never executed. The Player must resolve inside the package and have a complete bundle; arguments are passed literally without a shell; WebView2 packages cannot inherit Unity options. A malformed header or missing Player is an explicit error.
- New sources: `Runtime/AlekRuntimeDirective.cs`, `UnityLaunchPlan.cs`, `UnityRuntimeEntry.cs`, `UnityPlayerSession.cs`. New tests: `tests/Core.RuntimeTests` (run by `BUILD_CORE.cmd`) and `tests/Core.RuntimeIntegrationTests` (production EXE on a private desktop). Design: `docs/DUAL_RUNTIME_TR.md`.

### ViodCera v0.0.5 native bridge

- `ViodCeraBridge.cs` carries every native fix of ViodCera v0.0.5; ViodCera no longer needs its own patched Core copy.
- OCR and translation popups keep the selected region's physical pixel size at any Windows DPI scale, can be dragged by the title bar and realigned with **⌖**; the main window's size, position and maximized state return on close.
- Popups follow the pointer once per rendered frame while dragged and are never activated, so the game or video below keeps focus and WebView2's power state does not switch mid-drag. The main window keeps the system move loop.
- OCR text keeps the layout of the region: wrapped lines are joined into paragraphs, while paragraph gaps and list items stay on separate lines.
- Translation requests use **HTTP/2**: the provider answered HTTP/1.1 requests with HTTP 429 ("unusual traffic") every time. Text is sent in the request body, so long OCR or pasted text no longer fails with HTTP 400.
- **Ctrl + Q** works in every app again: on 64-bit Windows the `INPUT` structure was 32 bytes instead of 40, so Windows rejected the Ctrl + C that copies the selection. A rejected input is now logged. With nothing selected, **Ctrl + Q** no longer translates older clipboard text.
- New `viodcera.speech`: read-aloud with a voice of the text's own language, fetched from the translation provider, instead of the single installed Windows voice.
- **Ctrl + Q** / **Alt + Q** registration failures are reported to the application and retried when settings are applied; held shortcuts do not repeat. Right-click cancels the OCR selection overlay.

### Privacy and release hardening

- Release builds no longer write WebView2 console output, web logs, bootstrap or crash logs to disk; Debug builds keep them.
- Unexpected bridge exceptions return fixed codes (`operation_failed`, `developer_operation_failed`) instead of exception messages.
- The uninstaller writes a diagnostic log only with `-DiagnosticLog`.
- `tools/Verify-ReleasePayload.ps1` audits the compiled package for user data, profiles, logs, symbols, keys, archives, reparse points and machine-bound strings, before and after it leaves staging.
- `Build-Core.ps1` runs Windows `tar.exe` by absolute path instead of the first `tar.exe` on `PATH`.
- Fullscreen windows restore themselves after activation, visibility or minimize changes (`CosmicGate.Fullscreen.cs`, `FullscreenPolicy.cs`).

### Repository

- The unanchored `*.core` ignore rule had hidden new files under `src/Alekrythae.Core` from Git, so `Bridge/`, `Storage/`, `Transfer/`, `Diagnostics/` and `WebView2Prerequisite.cs` were missing from GitHub and the published tree did not compile. The rule is root-anchored and all sources are included.
- License links point to `LICENSE.md`.

### Verification (Windows 10 x64, 2026-12-20)

- Source hygiene and version gates: passed (`VERSION=2.2.0`).
- `Core.RuntimeTests`: 6/6 runtime policy groups passed.
- `Core.Compatibility`: `PASS 15/15`.
- Self-contained `win-x64` publish; release payload audit: 294 files, nothing blocked.
- ViodCera v0.0.5 native checks against the published Core on an isolated desktop at 125 % DPI: 28/28 passed.
- Not covered: clean-machine prerequisite installation, Windows 11, mixed-DPI monitors, code signing, independent security review.

## v2.1.0 history

### v2.1.0 automatic WebView2 prerequisite handling (source update, 2026-10-14)

- `BUILD_CORE.cmd` now detects the WebView2 Evergreen Runtime in addition to the .NET 10 SDK. An existing valid WebView2 Runtime installation is left unchanged.
- When absent, `tools/Ensure-WebView2.ps1` fetches the official Microsoft Evergreen Bootstrapper and validates the Microsoft Authenticode signature before silent installation and registry recheck.
- Published Core carries `Ensure-WebView2.ps1` and checks the runtime when opening a new `.alek` window, not when registering the `.alek` association.
- Download, signature, installation and post-install verification failures are surfaced instead of silently continuing.
- Source changes are prepared, but first-time installation and published WPF startup still require real clean-machine Windows verification. No version change beyond **v2.1.0**.

### v2.1.0 targeted security hardening (source candidate, 2026-10-10)

- On `dev.workspace.release`, revoke and dispose associated ConPTY terminal sessions; warn that native terminals are not sandboxed and require a separate prompt for administrator elevation.
- Deny unreadable workspace path attributes and revalidate the shell starting directory; preserve existing `dev.*` operation names.
- Exclude junction/symlink entries from `fs.list`; revalidate root-scoped file destinations immediately before supported atomic writes.
- Apply SQLite `trusted_schema = OFF` to ordinary DB connections and both `trusted_schema = OFF` and `query_only = ON` to transfer read-only connections.
- Harden `.alekdata` ZIP extraction against repeated/case-alias paths, Windows device names, dot/space suffixes and ZIP symlink entries; validate the actual streamed uncompressed bytes against declared limits.
- Reject undeclared content in version 2 manifests; reject oversized portable JSON/manifest files; exclude reparse points during export.
- Add adversarial archive and junction-listing regression fixtures. **These tests have been written but not executed successfully here because the Windows .NET 10 toolchain is unavailable.**
- This does **not** fix or verify the earlier Windows startup failure. See `docs/SECURITY_HARDENING_v2.1.0_TR.md`.

### v2.1.0 source metadata alignment — 2026-10-10

- Align `VERSION`, `.csproj` `Version`/`AssemblyVersion`/`FileVersion`/`InformationalVersion`, and Windows `Program.DisplayName`/`DisplayVersion`.
- Align the release packaging filename and metadata verification gate with v2.1.0.
- Refresh the README showroom, security policy and source/release hygiene documentation.
- The original version-alignment work preserved implementation behavior. A subsequent security-hardening pass introduced the targeted boundary changes listed above while retaining public bridge operation names.
- **Release status:** source archive only. No new Windows x64 binary build, integration pass, code-signature or clean-machine launch has been verified as part of this version-alignment work.

## Engineering baseline — 2026-09-25

Storage work leaves the UI thread and drains before shutdown. File/database paths share a sandbox policy; long Unicode Windows paths are supported. Registry, documents, folders, SQLite, bridge parsing/client, logging and file selection have separate responsibilities. Existing APIs, SQLite schemas and R9 data remain compatible in the regression suite. Builds produce a new release folder instead of deleting installed profiles. See [engineering details and limits](ENGINEERING_NOTES_TR.md).

Earlier hotfix work was part of the v2.0.0 lineage. The present source includes subsequent storage and lifecycle improvements; no fresh Windows release test is implied by these notes.

## Highlights

- Native Windows host for `.alek` applications
- WebView2 application runtime
- Unity Player runtime for packages that declare `alek.runtime = unity`
- Portable SQLite-backed application and Adventure data
- Root-scoped filesystem bridge with traversal/reparse-point checks
- Atomic write protection on supported write paths
- `.alekdata` export/import safeguards with snapshot, verification and rollback handling
- GPU adapter discovery and Windows graphics preference integration
- Controlled external media selection, approval and probing
- Developer workspace APIs and Windows ConPTY terminal support
- External AI workspace window coordination
- ViodCera native bridge for resident hotkeys, OCR selection and popup lifecycle
- Explicit host lifecycle support through `app.exit`
- R7 recovery for abandoned single-instance mutexes after hard Core termination
- R7 single-instance identity separated from R6 so a stale R6 process cannot block the repaired runtime
- `.alek` association registration only when Core is launched directly, preventing temporary/debug copies from silently hijacking the file association
- WebView2 startup/close race guards to prevent disposed-object callbacks during shutdown
- `OperationCanceled` navigation noise filtered when WebView2 replaces its initial blank navigation

## Build

Extract the archive, then run:

```bat
BUILD_CORE.cmd
```

The build produces:

```text
release/Alekrythae-Core-v2.2.0-Windows-x64/
release/Alekrythae-Core-v2.2.0-Windows-x64.zip
release/Alekrythae-Core-v2.2.0-Windows-x64.zip.sha256
```

## Release identity

- Project/source version: `v2.2.0`
- Binary label: file version `2.2.0.0`, product version `2.2.0+<commit>`
- Platform: Windows x64, self-contained .NET 10; WebView2 Evergreen Runtime required for WebView2 packages

See `README.md` for full architecture documentation and `SECURITY.md` for private vulnerability reporting.

## Maintainer validation notice (2026-10-10)

The version alignment alone did not alter runtime algorithms; the additional security-hardening pass **does** change selected runtime boundaries and must pass Windows compatibility and launch testing. Build/test evidence and a verified user-launch scenario are still required before a new binary is announced. See [Release Checklist](docs/SECURITY_CHECKLIST.md).
