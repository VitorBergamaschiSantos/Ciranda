# Wheel performance

How to measure:

- **Frame times:** `Ciranda.exe --perf-test <file.json>` shows the real wheel at the cursor for every
  style × theme, changes the selection every 90 ms, switches wheels (Convert → Tools) and confirms. Frame
  intervals come from `CompositionTarget.Rendering` (`RenderingEventArgs.RenderingTime`), so they are what
  WPF actually presented. `Ctrl+Shift+F12` (or `--frame-stats`) shows the live overlay on the wheel.
- **Tap → wheel latency:** logged on every open ("Wheel … shown N ms after tap") and reported by the
  DragHarness (`wheel in N ms`).
- Every closed wheel logs one line: `Wheel frames: N at F fps avg (avg, p95, max, handler)`.

## 2026-11-28 — Marco 3, Debug build

Machine: Intel UHD Graphics 620 (integrated), display at **59 Hz** (one frame = 16.9 ms),
WPF render tier 2 (full hardware acceleration), wheel size M at 100 % scaling.

| Variant | Frames | Avg fps | Avg ms | p95 ms | Max ms | Our per-frame work |
|---|---|---|---|---|---|---|
| Neumorphic / light | 241 | 58.0 | 17.24 | 16.68 | 49.5 | 0.19 ms |
| Neumorphic / dark | 240 | 58.7 | 17.03 | 16.68 | 50.1 | 0.12 ms |
| Glass / light | 238 | 57.8 | 17.31 | 16.69 | 66.7 | 0.09 ms |
| Glass / dark | 239 | 58.2 | 17.17 | 16.68 | 33.4 | 0.12 ms |

- p95 equals one refresh interval: the wheel is locked to the display rate. The code that runs per frame
  (springs, tweens, transforms) costs ~0.1–0.2 ms.
- The isolated maximum (33–67 ms, one or two frames per run) happens when a new wheel's slices are
  rasterised into their `BitmapCache` for the first time (open and Convert → Tools switch). Everything else is
  cached; effects are never re-rendered per frame.
- Glass captures and blurs the backdrop once per open (downsample 4×, three box passes, saturation 1.45):
  measured < 3 ms for a 330 × 360 DIP window.

Tap → visible wheel (DragHarness, real OLE drag):

| Run | First wheel | Following wheels |
|---|---|---|
| Marco 2, before pre-warming | 121 ms | 14–25 ms |
| Marco 2, wheel pre-rendered at startup | 47 ms | 16–25 ms |
| Marco 3, final wheel (springs, caches) | 77–85 ms | 25–43 ms |

The final wheel builds more visuals per open, so the first open after startup is above the 50 ms goal on
this machine; subsequent opens are within it. Startup pre-warming renders the full wheel and JITs every
animation path. Known follow-up: build the slice visuals of the other two wheels for the same selection
ahead of time (removes the switch hitch) and reuse visuals across opens (first-open latency). Release /
ReadyToRun builds (Marco 9) are expected to cut the remaining JIT cost.
