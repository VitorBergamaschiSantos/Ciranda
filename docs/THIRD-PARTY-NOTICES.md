# Third-party notices

Ciranda is distributed together with the components below. Each remains under its own license; the full
license texts are installed next to each engine (`engines/<id>/`) and in this document's sources.

## Engines shipped as separate executables (engines/)

These run as separate processes; Ciranda does not link to them. Their source code is available from the
upstream projects at the versions listed. `engines/fetch.ps1` downloads each archive and verifies its SHA-256
against `engines/engines.json`.

| Component | Version | License | Source |
|---|---|---|---|
| FFmpeg / FFprobe (gyan.dev "full" build) | 9.1 | GPL-3.0-or-later (build enables GPL components such as libx264) | https://ffmpeg.org · build: https://www.gyan.dev/ffmpeg/builds/ · https://github.com/GyanD/codexffmpeg |
| Pandoc | 3.14 | GPL-2.0-or-later | https://github.com/jgm/pandoc |
| qpdf | 12.4.2 | Apache-2.0 | https://github.com/qpdf/qpdf |

**GPL notice.** FFmpeg and Pandoc are licensed under the GNU GPL. They are distributed unmodified as separate
programs ("mere aggregation"). You may obtain their complete corresponding source code from the URLs above;
on request we will provide a copy of the exact source for the versions shipped, for at least three years from
the date of distribution.

## Optional software detected at runtime (not distributed)

| Component | Use | License |
|---|---|---|
| Microsoft Office (Word, PowerPoint, Excel) via COM | Office document conversions (best fidelity) | Proprietary, user-installed |
| LibreOffice (`soffice --headless`) | Office document conversions when Office is absent | MPL-2.0, user-installed |
| Microsoft Edge WebView2 Runtime | HTML/Markdown/EPUB → PDF | Proprietary, part of Windows 11 |
| Windows HEIF/HEVC extensions (WIC) | Writing HEIC when Magick.NET cannot | Proprietary, Microsoft Store |

## Managed libraries (NuGet)

| Package | Version | License |
|---|---|---|
| WPF-UI (lepoco/wpfui) | 4.3.0 | MIT |
| H.NotifyIcon.Wpf | 2.4.1 | MIT |
| CommunityToolkit.Mvvm | 8.4.2 | MIT |
| Microsoft.Extensions.Hosting / Logging | 10.0.15 | MIT |
| Serilog, Serilog.Extensions.Hosting, Serilog.Sinks.File | 4.4.0 / 10.0.0 / 7.0.0 | Apache-2.0 |
| Microsoft.Web.WebView2 | 1.0.4370.26 | BSD-3-Clause (SDK) |
| Magick.NET-Q16-AnyCPU (ImageMagick and bundled delegates) | 15.1.1 | Apache-2.0; ImageMagick License |
| Svg.Skia / SkiaSharp | 5.2.4 | MIT |
| UglyToad.PdfPig | 0.1.16 | Apache-2.0 |
| PDFsharp | 6.2.4 (last MIT release; 6.5+ is AGPL-3.0-only) | MIT |
| PDFtoImage (PDFium binaries by bblanchon) | 5.4.0 | MIT; PDFium: BSD-3-Clause / Apache-2.0 |
| DocumentFormat.OpenXml | 3.5.1 | MIT |
| ClosedXML | 0.105.1 | MIT |
| ExcelDataReader | 3.9.0 | MIT |
| CsvHelper | 33.1.0 | MS-PL / Apache-2.0 |
| Markdig | 1.6.0 | BSD-2-Clause |
| SharpCompress | 0.50.12 | MIT |
| Tesseract (charlesw) + tessdata_fast | 5.2.0 | Apache-2.0 |
| System.Text.Encoding.CodePages | 10.0.15 | MIT |

Fonts: Inter 4.1 (rsms/inter, `InterVariable.ttf`, embedded as the fallback for Segoe UI Variable on Windows 10) — SIL Open Font License 1.1.

Test-only: xUnit (Apache-2.0), FluentAssertions 7.2.2 (Apache-2.0 — 8.x is commercially licensed and is
intentionally not used), Xunit.SkippableFact (MS-PL), Microsoft.NET.Test.Sdk (MIT).

## Fonts and icons

- Fluent System Icons (via WPF-UI) — MIT.
- Segoe UI Variable is part of Windows and is not redistributed.
