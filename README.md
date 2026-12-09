# HTF Side Candles for ATAS

Multi-timeframe candlestick overlay for ATAS. Display multiple higher or lower timeframe candle groups beside a chart, choose individual candles, and optionally project their Open, High, Low and Close prices onto the main chart.

> **Status:** Community source distribution for v3.3.11. This package has **not** been independently audited or compiled/tested in a running ATAS installation by the publisher of this GitHub-ready package. Test on a separate chart and avoid using it during active trading until verified on your own setup.

## Features

- Up to six simultaneous timeframe groups, selected through a two-row, hover-to-reveal chooser.
- Native timeframe subscriptions from ATAS, including developing candles.
- Per-timeframe countdown timers and optional perimeter progress indicators on labels.
- Configurable candle bodies, borders, wicks, spacing, labels, dividers and backgrounds.
- Price-aligned and alternate readability-focused display modes (alternate modes are *not* price-axis aligned).
- Select an HTF candle to draw optional O/H/L/C levels on the main chart; the indicator may omit a line if the main chart lacks sufficient history to identify its origin.
- Horizontal placement and resizing, compact layout, SET settings, and floating MOVE affordance.
- No EMA calculations.

More detailed feature-by-feature notes are preserved in [original release notes](docs/ORIGINAL_NOTES.md).

## Requirements

- Windows and a compatible ATAS installation with its required assemblies installed locally.
- .NET 10 SDK (`net10.0-windows`).
- The project references ATAS libraries from the locally installed ATAS Platform folder. **ATAS DLLs are not redistributed here.**

## Build without installing

1. Download the repository using **Code > Download ZIP** and extract it.
2. Close ATAS while testing replacement DLLs.
3. Run `BUILD_DLL_ONLY.bat` in the repository root.
4. The compiled DLL is copied to `Output/HTF_Side_Candles.dll` if the build succeeds.

The script locates ATAS in `C:\Program Files (x86)\ATAS Platform`, or asks for the installation folder. It creates `build.log` locally and does not copy the resulting DLL into the ATAS indicators directory.

## Build and install automatically

Run `BUILD_AND_INSTALL.bat` from the repository root. After a successful build it backs up the previous DLL (if any) and copies the new one into the current user's ATAS indicators directory. **Review the PowerShell script before running it**, especially if your ATAS installation uses a custom path.

## What to check before reporting a bug

- ATAS version and .NET SDK version
- Chart symbol, main-chart timeframe, and enabled HTF groups
- Whether the problem occurs during move/resize, timeframe change or historical scrolling
- `build.log` for compilation failures; ATAS logs for runtime crashes

Please remove account information, trading details and personal data before sharing logs publicly.

## Source, redistribution and licensing

This repository makes the source visible for inspection. **No license has been selected or granted as part of this package.** Publishing a repository does not automatically give others permission to redistribute or modify it. The repository owner should choose and add an appropriate `LICENSE` file before inviting contributions or permitting reuse.

This is an independent third-party project and is not presented as an official ATAS product.
