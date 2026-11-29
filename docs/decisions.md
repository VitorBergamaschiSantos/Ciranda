# Design decisions

Short records of choices that deviate from, or refine, the original specification. Newest last.

## D1 — Repository outside OneDrive
The repo lives in `C:\dev\Ciranda` (not in the OneDrive-synced folder) because `bin/obj` and ~700 MB of engines
cause sync conflicts and file locks during builds.

## D2 — FluentAssertions 7.2.2
FluentAssertions 8.x moved to a commercial license (Xceed). 7.2.2 is the last Apache-2.0 release and has the
API we need.

## D3 — Pinned engines
FFmpeg 9.1 (gyan.dev full build, GPL), Pandoc 3.14, qpdf 12.4.2 (msvc64). `engines/engines.json` pins URL +
SHA-256; `engines/fetch.ps1` refuses any mismatch. FFmpeg and Pandoc are each ~230 MB static executables.
gyan.dev publishes no win-arm64 build; an arm64 package would need BtbN's arm64 FFmpeg and has no official
Pandoc arm64 build (Pandoc x64 runs under emulation on Windows 11 arm64).

## D4 — Apple Pages
Generating `.pages` is not feasible on Windows. ODT replaces PAGES as an output in every wheel. `.pages` input
is best effort: the embedded `QuickLook/Preview.pdf` (or `preview.jpg`) is used; otherwise the user sees
"Arquivos do Pages sem prévia embutida não são suportados".

## D5 — HEIC and AVIF are capabilities, not engines
`EngineId.HeifEncoder` / `AvifEncoder` are satisfied by whichever encoder works on the machine (Magick.NET
first; then the Windows HEIF WIC encoder for HEIC, FFmpeg for AVIF). The catalog's generic Magick route
explicitly excludes HEIC/AVIF/PDF so a missing encoder disables the slice instead of falling through.

## D6 — Categories without tools
Documents, Presentations, Spreadsheets, EPUB and Subtitles have no Ctrl tools in the specification. Tapping
the tools key over them shows the Actions wheel instead of an empty wheel.

## D7 — Multi-file Ctrl wheel
With 2+ files of one category the Ctrl wheel shows only tools marked `SupportsMultiple` plus the multi-file
tools (single-file editors such as Edit or Annotate are hidden rather than disabled).

## D8 — GIF input
GIF is a target of the video wheel but the specification lists it as an input nowhere, so a dropped `.gif`
gets the Actions wheel. Adding it as an input is a one-line catalog change if desired.

## D9 — Drop catcher covers the whole virtual screen
The spec puts the probe on the wheel window itself (`#01000000` background). Instead, a dedicated Win32
window (`DropCatcher`, layered with `LWA_ALPHA = 1`, `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST`)
covers every monitor while the wheel is up, and the WPF wheel window above it is click-through
(`WS_EX_TRANSPARENT`). Reasons: (1) selection by angle must work "even outside the outer radius", so the drop
must land on Ciranda wherever the cursor is; (2) the drag source never sees another target, so Explorer
cannot move/delete the original; (3) the per-pixel-alpha wheel window stays small (fast to composite). The
catcher implements `IDropTarget` directly (OLE), returns `DROPEFFECT_COPY` (never MOVE) on a valid slice and
`DROPEFFECT_NONE` in the dead zone (OLE then calls `DragLeave` instead of `Drop`, which we classify as a
dead-zone cancel).

## D10 — OleInitialize before RegisterDragDrop
WPF initialises OLE lazily; `RegisterDragDrop` returns `E_OUTOFMEMORY` until `OleInitialize` has run on the
UI thread, so the catcher calls it explicitly.

## D11 — Images are read/written through .NET streams
The native ImageMagick file API cannot open paths longer than 260 characters (found by the long-path test).
`ImageIO` passes FileStreams to Magick.NET with an explicit format.

## D12 — Automation channel for the DragHarness
`Ciranda.exe --automation` opens a named pipe that streams JSON events (probe, wheel-shown with centre and
radii in physical pixels, selection, drop, cancel, job-finished). It is off by default and costs nothing.
The harness must move the cursor with `SendInput` (absolute): `SetCursorPos` does not reach low-level hooks,
so a real mouse arms the wheel but `SetCursorPos` would not.

## D13 — First wheel latency
Measured tap → wheel visible: first show 121 ms cold (JIT + first layout), 14–25 ms afterwards. The wheel is
now pre-rendered off-screen at startup with a representative model; the first show measured 47 ms.

## D14 — Two wheel styles: Neumórfico and Vidro
Besides the specified neumorphic style, the user asked (2026-11-28) for a glass style inspired by Frutiger
Aero / recent mobile UIs. `AppearanceSettings.WheelStyle` selects it. The frosted look is real: the screen area
behind the wheel is captured with GDI right before the wheel is shown, downsampled 4×, blurred and
saturated, then clipped to the disk with a tint, a top gloss and specular rims. This avoids undocumented DWM
blur APIs, works on Windows 10, and is exact because the wheel never moves while open. No Apple assets or
names are used.

## D15 — Disabled-slice explanation in drag mode
Tooltips cannot appear while dragging (the wheel window is click-through and there is no hover). When the
cursor points at a disabled slice, the caption under the wheel shows the reason in a warning colour
("Requer Microsoft PowerPoint ou LibreOffice") and the pill shows the slice name. Slices whose
implementation is missing in the running build are disabled through `SliceGate` with
"Ainda não disponível nesta versão" instead of failing after the drop.

## D16 — Notifications
Every finished job updates the HUD. Windows toasts are sent according to `General.Notifications`:
`LongTasksAndErrors` (default: jobs over 5 s and every failure), `Always` or `Never`, so quick image
conversions do not spam the Action Center. Toasts use the registry AUMID method and protocol activation
(`file:` URIs) for "open" and "show in Explorer", so no COM activator is required.

## D17 — Frame-time overlay
`Ctrl+Shift+F12` toggles the overlay (registered with RegisterHotKey; `--frame-stats` turns it on at start
if another app owns the shortcut). `--perf-test` produces the numbers in `docs/perf.md`.

## D18 — PDFsharp pinned to 6.2.4 (MIT)
PDFsharp 6.5.0 is licensed **AGPL-3.0-only** (with a commercial option) and refuses to run until a license is
loaded (`PdfSharpLicenseException`). The specification requires the MIT PDFsharp, so the project pins
6.2.4, the last MIT release. Every other package was re-checked on 2026-11-28 (all MIT, Apache-2.0,
BSD-2-Clause or MS-PL; WebView2 SDK under Microsoft's BSD-style license). Upgrading PDFsharp past 6.2.x
requires a licensing decision.

## D19 — PDF → PPTX text boxes are transparent
Each slide is the rendered page plus one text box per line, positioned over the rendered text. PDFium cannot
render a page without its text, so visible boxes would double every line wherever fonts differ by a pixel. The
boxes carry the real text with 0 % opacity ink: the slide looks exactly like the PDF while the text remains
selectable, searchable and editable (recolour it to show an edit).

## D20 — CSV output follows the regional list separator
CSV files are UTF-8 with BOM and use `CultureInfo.CurrentCulture.TextInfo.ListSeparator` (";" with decimal
commas in pt-BR, "," in en-US) because that is what Excel expects when the file is double-clicked. Reading
detects the separator (; , tab |) and the encoding (BOM, UTF-8, else Windows-1252).

## D21 — CsvHelper pinned to 33.1.0
CsvHelper 34 rewrote its public API (`CsvReaderOptions`, `CsvParse.*`). 33.1.0 is the last release of the
long-standing API, under the same MS-PL / Apache-2.0 license.

## D22 — Office automation
Word, PowerPoint and Excel run through late-bound COM on a dedicated STA thread per job, one job at a time per
application, with macros disabled (`AutomationSecurity = ForceDisable`), alerts off, and an OLE message filter
that retries "busy" calls (RPC_E_CALL_REJECTED). Inputs are staged in a short ASCII work folder, so long or
Unicode paths never reach Office. On timeout, the Office processes started for the job are killed (COM servers
are not children of Ciranda, so the Job Object does not cover them). Excel's own XLSX output is post-processed
to drop `pageSetup` attributes it writes as 0 (copies, DPI), which violate the schema.

## D23 — LibreOffice routes are implemented but not exercised on the development machine
The development machine has Microsoft Office and no LibreOffice, so the conversion matrix runs every Office
pair through Word/PowerPoint/Excel. The LibreOffice adapter (`soffice --headless --convert-to` with a private
profile per run) compiles and follows the documented CLI, but has no automated run here. Fallbacks that need
neither Office nor LibreOffice (Pandoc + WebView2 for DOCX/ODT/RTF, ClosedXML/ExcelDataReader + WebView2 for
spreadsheets) are covered by `DocumentTests` with Office forced "missing".

## D24 — Tool windows are code-built WPF-UI windows around an editor
Each Window-mode tool is an `IToolEditor` (preview, options, status, validation, options record, memento) hosted
by one `ToolWindow`. Editors build their option panels with small helpers (`Ui.*`) instead of XAML per tool:
22 editor classes serve the 29 (category, tool) pairs with the same spacing and controls, and the options record is exactly what the runner
executes. The last choice is a small memento record stored in `settings.json` under `ToolMemory["cat/tool"]`;
file-specific state (drawn annotations, crop rectangles, marks) is deliberately not remembered.

## D25 — Previews run the real engine
Size estimates (Compress image), edits, backgrounds, collages and the Visualize frame are produced by the same
code the runner uses (Magick.NET effects, `ImageToolRunner.CompressBytes`, the Visualize filter graph at ¼
size), so what the window shows is what is saved. Video frames in Trim/Crop/Redact/Split come from FFmpeg at the
exact timestamp; playback uses MediaElement only as a convenience (formats it cannot open disable Play).

## D26 — Video redaction areas are fixed rectangles per time range
Areas do not track motion. New areas cover the range selected on the timeline (the whole video by default);
for a moving subject the user marks short consecutive ranges. Face/text detection runs on the frame shown.
Object tracking (e.g. OpenCV trackers) would add a large native dependency for a niche case.

## D27 — Crop of a single file keeps the user's rectangle in every mode
With one file, "aspect" and "exact size" crop the rectangle the user positioned (exact size then scales it);
with a selection, each file is cropped around its centre. Video crops are rounded down to even dimensions
(4:2:0 encoders require it) and exact sizes to the next even number.

## D28 — Metadata editing writes only changed fields
The window pre-fills current values (EXIF, ffprobe container tags, PDF Info) and sends only the fields the user
changed ("" clears a field). Latitude/longitude travel together. A multi-selection offers only "remove all".

## D29 — Office instances are tracked by process and always end with the job
A full test run left hidden EXCEL.EXE instances behind: `Quit` is asynchronous, an instance that did not exit
within the wait was abandoned, and the next `CoCreateInstance` could attach to it while it shut down (that job
then hung until its timeout). Each job now records its instance's process (from `Application.Hwnd` for Excel and
PowerPoint; for Word, the hidden WINWORD started during the job) and kills it if it is still running 15 s after
`Quit`, on timeout or on cancellation. Only windowless processes started during the job are ever touched, never
an Office window the user opened. The OLE message filter now retries "busy" rejections for up to four minutes
(was one): under heavy load Excel's PDF export kept rejecting calls for more than a minute, and retrying a busy
server is harmless while the job timeout still bounds the wait.
Office jobs time out after 2 minutes plus 1 per 5 MB of input (was a flat 5 minutes) and a timed-out job is
retried once with a fresh instance. In full test runs (FFmpeg-heavy tests and the App tests in parallel) an
Excel instance occasionally stopped answering on a tiny workbook that converts in 3 s alone; the retry recovers
in about two minutes instead of failing after five.

## D30 — Share uses a 1×1 owner window at the cursor
`DataTransferManagerInterop` needs a top-level window to own the share sheet. A transparent 1×1 window is shown
at the cursor (the sheet appears there), provides the files as `StorageFile`/`StorageFolder` items, and closes
60 s after a target is chosen (or after 5 minutes), giving the target time to read the files.

## D31 — The shelf is an always-on-top layered window that docks to the left or right edge
Dragged within 48 px of a side it docks there, remembers its height on that side and folds into a 20 px tab
when the mouse leaves; hovering or dragging files over the tab opens it. Files dragged out are offered as
copy/move/link (the target decides); items moved away by the target leave the shelf. Positions are set in
physical pixels (SetWindowPos) so mixed-DPI monitors do not drift. Top/bottom docking was left out: a vertical
list does not fit a horizontal strip.

## D32 — "Mover" runs as a job; across volumes it copies, then deletes
Same volume: a rename (instant, atomic). Across volumes: the item is copied to a hidden temporary name in the
destination, renamed into place, and only then is the source deleted, so cancelling or a failure never loses
data. Conflicts follow the output naming rule ("nome (2)" by default). Moving a folder into itself is refused.
Recent destinations (up to 8) are offered first; keys 1–9 pick them.

## D33 — Terminal preference falls back gracefully
Windows Terminal (`wt -d`, with ";" escaped because wt treats it as a command separator) → PowerShell 7 →
Windows PowerShell, or cmd when chosen. Arguments go through `ArgumentList`; PowerShell receives
`Set-Location -LiteralPath '…'` with quotes doubled, so brackets, quotes and Unicode in folder names work.

## D34 — Focus mode (wheel without a drag) reads the keyboard through the low-level hook
The wheel window never takes activation (it must not steal focus during drags), so in focus mode — global
shortcut, tray "Abrir arquivo…", "Abrir na Ciranda" — the keyboard hook captures and swallows arrows, Enter,
Space, Esc, Tab and 1–9 while the wheel is open; the wheel keys switch wheels; the mouse still selects by angle
(only after it moves, so it never fights the keyboard) and a click outside closes. Enter on a disabled slice opens
the "Como instalar" page of the missing engine.

## D35 — Windows integration is written only on an explicit choice
"Iniciar com o Windows" (HKCU Run) and "Abrir na Ciranda" (HKCU\Software\Classes\*\shell and Directory\shell)
are written when the user flips the switch in Settings or by the installer (milestone 9) — never just because
the app ran, so development builds and test runs do not register themselves. The context-menu entry is a classic
verb, which Windows 11 lists under "Mostrar mais opções"; the compact menu only shows packaged IExplorerCommand
handlers (MSIX/sparse package), out of scope for a per-user installer. Explorer may launch one process per
selected item: the running instance gathers `--open` paths for 350 ms and opens one wheel for all of them.

## D36 — Global shortcut conflicts are reported once
RegisterHotKey fails when another app owns the gesture (on the development machine Ctrl+Alt+Space is taken). The
user gets one notification per gesture pointing to Settings → Shortcuts, where the recorder rejects taken
gestures and explains why. Automation runs pass `--global-hotkey` (not saved) to use a free gesture.

## D37 — Language changes need a restart
Strings are resolved from .resx at startup (pt-BR / en / follow Windows). Switching live would require every open
window to rebuild; instead Settings offers "Reiniciar agora", which starts a new instance with `--wait-pid` (it
waits for the old one to release the single-instance mutex) and reopens Settings.

## D38 — Tesseract is not bundled
OCR uses Windows.Media.Ocr, present on every supported Windows; it needs the OCR language capability, which
Windows installs with the display language (others via Settings → Time & language). A Tesseract fallback would
add native binaries plus ~15–40 MB per language for a case Windows already covers; when no OCR language is
available the job finishes with a note explaining how to add one.

## D39 — Per-user Inno Setup installer, compiler fetched from NuGet
`build/package.ps1` publishes self-contained (ReadyToRun; the 56 MB Windows SDK projection stays IL-only; no
symbol files) and compiles `installer/Ciranda.iss` with Inno Setup 6.7.3 from the NuGet package Tools.InnoSetup
(pinned SHA-256, unpacked under `artifacts/tools`), so building an installer installs nothing on the machine.
The installer is per user (`%LOCALAPPDATA%\Programs\Ciranda`, no UAC), bundles FFmpeg/Pandoc/qpdf under
`engines\`, creates the Start menu shortcut, offers "Iniciar com o Windows" and "Abrir na Ciranda" (same registry
values the app's Settings write) and asks running instances to close through a fixed-name mutex. Uninstall
removes every registry entry the app may have created (Run, context menu, toast identity) and, when the user
agrees, the settings and logs; a silent uninstall keeps them. MSIX was not chosen: sideloading needs a trusted
signing certificate, and the compact Windows 11 context menu (its main advantage) is not worth that here.

## D40 — The installer is not code-signed
There is no signing certificate in this project, so SmartScreen warns on first run ("Mais informações →
Executar assim mesmo"). Signing is a one-line `SignTool=` addition to the script once a certificate exists.

## D41 — arm64
The app publishes for win-arm64 (Magick.NET, SkiaSharp/PDFium and WebView2 ship arm64 natives) and the script
builds an arm64 installer, but it was not run on ARM hardware. The bundled FFmpeg/Pandoc/qpdf are x64 builds:
Windows 11 on ARM runs them through emulation; Windows 10 on ARM cannot, so the arm64 installer requires
Windows 11 (build 22000).

## D42 — The wheel window is never Application.MainWindow
WPF makes the first window created `Application.MainWindow`, and WPF-UI's `ApplicationThemeManager.Apply` paints
the theme background (and backdrop) onto `MainWindow`. The first window was the prewarmed, transparent wheel
overlay, so after the theme was applied at startup the wheel sat inside an opaque #202020 square. A window
that is never shown is now created first and assigned as `MainWindow`, and `WheelWindow` coerces its
`Background` to transparent whatever anyone sets. A unit test applies WPF-UI's background to a wheel window, and
the DragHarness scenario `wheel-transparent-around-disk` reads screen pixels just outside the disk and expects
the harness window's flat colour there. The bug was invisible to the offscreen renders and to the earlier
harness scenarios (they check behaviour, not pixels) and appeared in M8, when the theme started being applied.

## D43 — "Vidro líquido": clear glass with refraction, computed on the CPU
A third wheel style imitates the clear "liquid glass" of recent iOS: what is behind the wheel stays sharp and
visible, and only the rounded rims bend it. Just before the wheel appears the screen area behind it is copied
(as the frosted style already did), and each piece of glass — the plate, every slice and the centre lens — is
rendered from those pixels: a signed distance field gives each pixel its depth and normal; inside the rim the
background is reproduced exactly, across the rim it is sampled further in along the normal (with a little
chromatic dispersion), and the rim gets a highlight from the top left. Slices refract the plate (glass over
glass), the centre magnifies 1.18×. WPF pixel shaders would need the HLSL compiler at build time; the CPU path
runs once per opening on a few hundred thousand pixels in parallel (a few milliseconds) and the result is an
ordinary bitmap, so the frame loop is unchanged. Slice distances are exact (sector shrunk by the fillet radius,
then grown back), and a test checks them against the drawn slice geometry. Legibility over arbitrary
backgrounds: slice labels pick dark or light text from the brightness behind them, with a soft halo, and the
slices carry a slightly stronger tint than the plate.

## D44 — Colours per target format
On the Convert wheel each target format has its own colour (`FormatColors`): the slice lights up in it and a
short bar of it sits under the label at rest. Word blue, Excel green, PowerPoint orange and PDF red are the
familiar ones; the rest were picked by a small search so that, in every category's wheel, any two colours differ
by CIEDE2000 ≥ 10 (≥ 15 between neighbours) and white text on each has ≥ 4.5:1 contrast — both checked by a
test. Tools and actions keep the accent colour. Settings → Aparência → "Cores por formato" turns it off.
The caption under the wheel now sits in a capsule, because without the old square it floated over whatever
was underneath.
