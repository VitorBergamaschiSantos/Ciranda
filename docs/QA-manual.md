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

## Permissions
- [ ] Run Ciranda as administrator → warning dialog; "Restart without elevation" relaunches unelevated.
- [ ] Output folder read-only (e.g. a file on a DVD or in C:\Program Files) → result saved to Downloads with a note.

## Robustness
- [ ] Leave the app running for a day with heavy typing: hooks still work (watchdog log shows reinstalls, if any).
- [ ] Sleep / resume and lock / unlock: the wheel still opens.
