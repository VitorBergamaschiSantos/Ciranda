# Ciranda — rules for working in this repo

Ciranda is an offline, "no-click" file converter for Windows 11 (minimum Windows 10 22H2). The user starts
dragging files, taps a modifier key, a radial wheel appears at the cursor, and dropping on a slice converts
the files in the background, saving the result next to the original.

## Non-negotiables

- **Never modify or delete the original file**, except in the "Mover" action.
- **Atomic output**: engines write to a hidden temp file in the destination folder (`AtomicFile` /
  `AtomicDirectory` in `Ciranda.Core.Output`); rename only on success, delete on error or cancel.
- **Output names**: `foto.png` next to `foto.jpg`; conflicts become `foto (2).png`; tools add a suffix
  (`foto (comprimida).jpg`, `video (aparado).mp4`). Use `OutputNamer`, never build names by hand.
- **External processes** (ffmpeg, soffice, pandoc, qpdf) are started through `ProcessRunner`: arguments go
  through `ArgumentList` (never string concatenation) and every child is assigned to the Job Object with
  `KILL_ON_JOB_CLOSE`, so nothing survives the app.
- **Nothing fails silently**: a missing optional engine disables the slice with a tooltip and an install hint;
  every failure becomes a `CirandaException` with a human pt-BR/en message plus details for "Copiar detalhes".
- **The catalog is the single source of truth**: formats, wheel order, tools and engine routes live only in
  `src/Ciranda.Core/Catalog/FormatCatalog.cs`. The wheel, the Formats settings page and the conversion test
  matrix are generated from it. Do not duplicate format lists anywhere else.
- No stubs and no TODOs in main flows. Do not call anything "done" without building and testing it.

## Hooks and the wheel (critical path)

- `WH_MOUSE_LL` / `WH_KEYBOARD_LL` live on a dedicated thread with its own message loop. Callbacks must
  return in < 1 ms: they only update a tiny state machine and post events. A watchdog reinstalls the hooks if
  Windows silently removes them (`LowLevelHooksTimeout`).
- Armed = left button down and moved more than `SM_CXDRAG`/`SM_CYDRAG`. A tap = press and release of the
  configured key within 400 ms with no other key in between. While armed, the hotkey's down/up events are
  swallowed so Explorer does not switch the drag effect; if it turns out not to be a tap, the key-down is
  re-injected. Injected events carry `CirandaInputMarker` in `dwExtraInfo` and are ignored by the hooks.
- Never let a modifier get stuck: reconcile with `GetAsyncKeyState` after every tap.
- The drop catcher returns `DROPEFFECT_COPY` (never MOVE) so the drag source never deletes the original.
- Selection is by angle from the real wheel centre; the dead zone (radius < inner radius) cancels.
- The wheel window is created at startup and kept hidden; it must appear < 50 ms after the tap.

## Stack

- .NET 10 (`net10.0-windows10.0.22621.0` for WinRT: OCR, FaceDetector, Share, notifications). Core is plain `net10.0`.
- WPF for the wheel (layered window, per-pixel alpha) and tool windows; WPF-UI (Fluent, Mica) for tool and
  settings windows; CommunityToolkit.Mvvm; Microsoft.Extensions.Hosting/DI; Serilog (file logs in
  `%LOCALAPPDATA%\Ciranda\logs`).
- Tests: xUnit 2 + FluentAssertions **7.x** (8.x is commercially licensed) + Xunit.SkippableFact.
- Animations use springs driven by `CompositionTarget.Rendering` (stiffness ~420, damping ~32), not linear
  Storyboards. Respect `SPI_GETCLIENTAREAANIMATION`. Never animate Effects per frame; cache shadows.

## Layout

```
src/Ciranda.Core      catalog, wheel model, output naming, atomic output, job queue, settings (net10.0)
src/Ciranda.Interop   low-level hooks, drop catcher (OLE IDropTarget), shell: Explorer, Share, clipboard
src/Ciranda.Engines   EngineLocator + adapters: Ffmpeg, Magick, Pdf, Office, Pandoc, Archive, Subtitle, WebView2Pdf
src/Ciranda.App       WPF app: tray, wheel, HUD, tool windows, settings
tests/                Core.Tests, Engines.Tests (conversion matrix), Fixtures (deterministic sample files)
tools/DragHarness     real DoDragDrop + SendInput driver that exercises the wheel end to end
tools/IconGen         renders the brand icon into src/Ciranda.App/Assets
engines/              third-party binaries (git-ignored); engines/fetch.ps1 downloads and verifies SHA-256
docs/                 decisions, THIRD-PARTY-NOTICES, perf, manual QA checklist
```

## Commands

```powershell
powershell -ExecutionPolicy Bypass -File engines\fetch.ps1   # once, downloads FFmpeg/Pandoc/qpdf
dotnet build Ciranda.sln -warnaserror
dotnet test Ciranda.sln
dotnet run --project tools/DragHarness                        # end-to-end wheel check (moves the real mouse)
powershell -ExecutionPolicy Bypass -File build\package.ps1    # self-contained publish + installers (artifacts\installer)
```

The harness can target any build: `DragHarness --ciranda <path>\Ciranda.exe [--only <scenario>]` (used to check
the installed Release build). Kill running `Ciranda.exe` instances before building (the exe is locked).

Run `dotnet build -warnaserror` and `dotnet test` at the end of every milestone and do not move on with
failing tests. Tests that depend on Office/LibreOffice use `[SkippableFact]`/`[SkippableTheory]` and must be
reported as skipped, never as passed.

## Conventions

- UI strings: pt-BR is the neutral language, English in `*.en.resx`. Core strings live in
  `Ciranda.Core/Localization/Strings*.resx` and are read through `L`.
- Long paths, Unicode and spaces must work everywhere (tests cover accents, emoji and > 260 chars).
- One commit per milestone.
