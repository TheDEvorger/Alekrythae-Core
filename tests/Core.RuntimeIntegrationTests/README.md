# Production startup integration

Build this project and run its EXE with `--run <published Core.exe> <JOA repository>`.
The Core argument must name the actual published application, including its runtime files.

`--run-world <published Core.exe> <JOA repository>` tests the new Player from
`artifacts/unity-atlas` on the same private desktop, without repeating the WebView
lifecycle scenarios. It verifies native borderless fullscreen, viewport coverage,
distant camera movement and identical elevation/rainfall/RGB after returning.
It captures the complete Unity frame including the HUD. This is world-streaming
acceptance, not full JOA feature, save or visual parity.

`--run-workspace <Core.exe> <JOA repository> <synthetic package>` exercises normal
registry/game.db startup, character selection, inventory, saved-world opening and
return to the workspace. It copies only the explicit fixture's Data/Games and
refuses fixtures without a synthetic test marker. Database/sidecar hashes must
remain identical. The Player comes from artifacts/unity-atlas; normal user saves
and the installed runtime are not opened or changed by this test.

The runner refuses an existing Core session. It creates a private Windows desktop,
uses the established DesktopTests kill-on-close job, and never switches the input desktop.
The published host files are first copied into the disposable fixture. Existing
profiles and user data are not copied. The production Core EXE starts real WebView2
windows with disposable SQLite fixtures.
It does not run Core without an entry argument or register a new file association.
Only the fixture host's graphics preferences/profile can be created.

The host pipe exercises the same routing used by the tray's file opening handler;
this is not a trusted mouse click on the tray menu. A controllable test Player verifies
coordinator lifetimes, repeated launches, separate roots, crash reporting and restart.
Only expected dialogs owned by this test on its private desktop are dismissed.

A separate case copies JOA's generated `Runtime/Unity` bundle into the fixture and
runs the real Player smoke with GPU render captures. It deliberately supplies an
unavailable fixed WebView2 path. This is not an uninstall/clean-machine test.

Evidence lives in `test-output/runtime-<id>/`: scenario results, real Player
results/captures, error diagnostics and input-desktop isolation. Normal user saves,
normal Core sessions, browser profiles and foreground input are outside the fixture.
OS gestures, actual focus restoration and complete JOA feature/save parity remain separate.
