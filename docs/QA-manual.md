# Manual QA checklist

Things the automated tests (unit tests, conversion matrix, DragHarness) cannot fully cover. Run before every
release; record date, build and result next to each item.

## Drag sources
- [ ] Explorer: drag one file, tap Shift → wheel; drop on PNG → output next to the original; original intact.
- [ ] Explorer: while the wheel is open, Explorer must NOT switch to "Move" (status text / cursor badge).
- [ ] Explorer: hold Shift for > 0.5 s during a drag → normal Explorer move behaviour (no wheel).
- [ ] Desktop: drag an icon from the desktop, tap Ctrl → Tools wheel.
- [ ] Chrome / Edge: drag a finished download from the downloads bubble, tap Shift.
- [ ] Chrome / Edge: drag an image out of a web page (virtual file) → output saved to Downloads.
- [ ] Outlook (classic and new): drag an attachment (FileGroupDescriptorW/FileContents) → output in Downloads.
- [ ] 7-Zip File Manager: drag a file out of an archive.
- [ ] Text selection drag in a browser + Shift tap → nothing happens, text selection unaffected.
- [ ] Moving a window by its title bar + Shift tap → nothing happens.

## Keys
- [ ] After a tap, no modifier is stuck (type in Notepad: no capitals / shortcuts firing).
- [ ] Alt tap during a drag does not open any menu bar.
- [ ] Win key configured as a wheel key: tap does not open Start.
- [ ] Tapping another wheel key switches wheels; tapping the same key does nothing.
- [ ] Esc closes the wheel and cancels the drag in the source.

## Displays
- [ ] Two monitors with different scaling (100 % + 150 %): wheel is crisp and centred on the cursor on both.
- [ ] Wheel near each screen edge/corner: it shifts inside the work area; selection still follows the angle.
- [ ] Taskbar on the left/top: wheel avoids it.

## Appearance
- [ ] Light and dark Windows theme (switch while Ciranda runs).
- [ ] "Show animations in Windows" off → only short fades.
- [ ] Custom accent colour from Settings applies to the selected slice and the waveform.
- [ ] Every style (Neumórfico, Vidro fosco, Vidro líquido), light and dark: only the wheel and the caption
      capsule are visible — no square or rectangle around it — over Explorer, the desktop and a browser.
- [ ] Vidro líquido over a photo, over text and over a white page: the background is sharp through the glass and
      bends at the rims; slice labels stay readable (dark on bright backgrounds, light on dark ones).
- [ ] Convert wheel: each format lights up in its own colour (DOCX blue, XLSX green, PPTX orange, PDF red);
      turning "Cores por formato" off brings back the accent colour.
- [ ] 125 % / 150 % / 175 % scaling with Vidro líquido: no seams or offsets between the glass and the screen.

## Permissions
- [ ] Run Ciranda as administrator → warning dialog; "Restart without elevation" relaunches unelevated.
- [ ] Output folder read-only (e.g. a file on a DVD or in C:\Program Files) → result saved to Downloads with a note.

## Robustness
- [ ] Leave the app running for a day with heavy typing: hooks still work (watchdog log shows reinstalls, if any).
- [ ] Sleep / resume and lock / unlock: the wheel still opens.

## Tool windows (milestone 6)
- [ ] Each window opens beside the cursor, inside the monitor's work area, with Mica and the accent colour.
- [ ] Enter saves, Esc cancels; Save is disabled (with the reason in the footer) until the options are valid.
- [ ] The last choice is remembered per tool (reopen Compress image: same mode/preset).
- [ ] Compress image: the footer shows the real size estimate; "target size" too small says why.
- [ ] Compress video: a size goal that cannot be met says the minimum size before saving.
- [ ] Edit: sliders update the preview smoothly; "before and after" divider moves.
- [ ] Annotate: arrows/boxes/text/numbers land exactly where drawn in the saved file; Ctrl+Z / Ctrl+Y.
- [ ] Crop: corners resize, inside drags; fixed ratios hold; video crop shows exact frames while scrubbing.
- [ ] Redact (image): faces detected and preselected; text areas suggested (dashed) and toggled by click.
- [ ] Redact (video): areas drawn while a range is selected only cover that range in the result.
- [ ] Trim: handles, I/O keys, ←/→ frame steps, Space plays (formats MediaElement can't play disable Play).
- [ ] Split / Frame / Beep: marks appear on the timeline, list items jump to the time, × removes.
- [ ] Normalize: shows the measured loudness of the first file and the gain to the target.
- [ ] Visualize: preview frame follows layout/colour/background choices.
- [ ] Organize PDF: Ctrl/Shift selection, drag reorder (multi-selection moves together), R / Shift+R rotate,
      Delete removes, duplicate; thumbnails fill progressively on large PDFs.
- [ ] Merge PDFs / Join videos / Collage: drag to reorder and up/down buttons; output follows the list order.
- [ ] Metadata: single file shows current values (photo location warning); multi-selection offers strip only.
- [ ] Output folder rules apply ("ask every time" shows the picker after Save).

## File actions (milestone 7)
- [ ] Alt over any file, folder or mixed selection shows SHARE, FLOAT, COPY, MOVE, COPY PATH, TERMINAL.
- [ ] Share opens the Windows share sheet beside the cursor (Nearby Share lists nearby PCs when enabled).
- [ ] Float: the shelf appears; drag items out to Explorer, an e-mail or a chat app; drag files in; Delete
      removes the selection; "Drag all" carries everything; docked at an edge it folds into a tab and opens on
      hover or when files are dragged over it; the pin button docks/undocks; tray → Shelf toggles it.
- [ ] Copy: "Copiado" appears by the cursor; Ctrl+V in Explorer pastes copies (not shortcuts, not a move).
- [ ] Move: recent folders listed (1–9 pick them), "Choose folder…" works, name conflicts become "nome (2)",
      a move to another drive shows progress in the HUD and the source disappears only at the end.
- [ ] Copy path: one full path per line in Notepad.
- [ ] Terminal: opens Windows Terminal in the folder (or the file's folder); without it, PowerShell.

## Tray, Settings, first run (milestone 8)
- [ ] Tray menu: Abrir arquivo… (wheel centred on the monitor, keyboard works), Pausar atalhos (checked state,
      tooltip changes, taps do nothing), Prateleira, Configurações, Sair; left click opens Settings.
- [ ] Launching Ciranda again brings Settings forward; `Ciranda.exe --settings` too.
- [ ] Settings pages: every change applies at once (theme live; wheel style/size/accent on the next wheel and in
      the preview; output folder; naming; terminal; qualities); duplicate wheel keys are refused with a message;
      the shortcut recorder refuses gestures used by other apps; language → "Reiniciar agora" restarts in it.
- [ ] Mecanismos lists every engine with state, version/path; missing ones show "Como instalar".
- [ ] Formatos: one expander per category generated from the catalog.
- [ ] Sobre: version, logs/settings folders, third-party licenses text.
- [ ] First run (delete `FirstRunCompleted` from settings.json): the tutorial opens; dragging the sample and
      tapping Shift/Ctrl/Alt ticks each step; Skip/Finish never show it again; Settings → Ver de novo.
- [ ] Global shortcut with files selected in Explorer (and on the desktop): the focused wheel opens at the
      cursor; arrows, Enter, 1–9, Tab, Esc; a click outside closes; nothing selected → "Selecione arquivos…".
- [ ] Settings → "Abrir na Ciranda" on: right-click a file (Windows 11: Mostrar mais opções) → the wheel opens;
      with several files selected, one wheel for all; off removes the entry.
- [ ] "Iniciar com o Windows" on/off adds/removes the Run entry (check Task Manager → Startup apps).

## Installer (milestone 9)
- [ ] `Ciranda-Setup-<version>-x64.exe` on a clean Windows 10 22H2 and 11 (no .NET installed): no UAC prompt,
      pt-BR or English wizard by system language, tasks "Iniciar com o Windows" and "Abrir na Ciranda" work.
- [ ] Start menu → Ciranda starts; the tray icon appears; Settings → Mecanismos shows FFmpeg/Pandoc/qpdf as
      "Incluído" from `%LOCALAPPDATA%\Programs\Ciranda\engines`.
- [ ] Installing over a running Ciranda asks to close it first.
- [ ] Uninstall (Settings → Apps): Start menu entry, Run value, context menu and toast identity disappear; the
      "remove settings" question deletes `%APPDATA%\Ciranda` and `%LOCALAPPDATA%\Ciranda` only when answered Yes.
- [ ] SmartScreen shows the unsigned-publisher warning (expected until the installer is signed).
- [ ] arm64 installer on Windows 11 ARM (untested on hardware so far).
