# HTF Side Candles for ATAS X

**Version 3.4.11** | Multi-timeframe candlestick overlay for ATAS X on Windows.

Display several timeframe candle groups next to the active chart, with independent countdown timers, configurable EMA 8/24 markers, and optional OHLC levels. The indicator uses ATAS timeframe subscriptions; EMA calculations use the candles of each **selected timeframe**, not the timeframe of the host chart and not the small number of HTF candles visible on screen.

## Highlights

- **Multi-TF candles:** Up to six separately configured groups with adjustable timeframe, candle count, size, spacing and positioning.
- **EMA 8 / EMA 24:** Separate values for each TF, with white 8EMA and orange 24EMA markers at their price levels. Select **OHLC4 or Close** input, and show or hide numeric prices (prices can display without decimals).
- **Cross-aware timers:** Optional green timer when EMA 8 > EMA 24, red when EMA 8 < EMA 24. Timer progress can fill or drain.
- **Timer styles:** Separate, Combined Pill, Circular Ring, Minimal Bar or Compact Dot Pill; timer size is configurable.
- **Integrated settings:** SET control sits beside the timeframe chooser rather than floating separately.
- **Candle and levels controls:** Custom candle colors/wicks/borders, visibility, group layout, and selectable HTF O/H/L/C reference lines.
- **Less clutter in v3.4.11:** Removed the duplicate `8 24` legend shown below timeframe timers. Price markers remain at their intended price positions.

## Install (ATAS X on Windows)

Requires a compatible ATAS X installation, local ATAS assemblies and a Windows .NET 10 SDK.

1. Download the source ZIP for this version or clone the repository.
2. Run **`UPDATE_ATAS_X.bat`** to compile and copy the DLL to `%APPDATA%\ATAS X\Indicators`. The script backs up existing DLL files and writes `atas-x-install-report.txt`.
3. Confirm the loaded indicator identifies itself as **HTF Side Candles Multi TF v3.4.11**. ATAS X may need an indicator reload or restart after copying.

To build without installing, run **`BUILD_DLL_ONLY.bat`**. The result is placed at `Output/HTF_Side_Candles.dll`. You can add that DLL manually through ATAS X.

**Important:** `INSTALL_TO_DISK_OK` or `COPY VERIFIED` confirms the DLL was written to disk, not that the running ATAS X chart has reloaded it. The installer may run while ATAS X is open, but active in-memory assemblies are outside the installer's control. If Windows locks the DLL, complete the pending update after closing ATAS X using `APPLY_PENDING_AFTER_CLOSE.bat`.

## EMA validation

Compare EMA against the same symbol/contract, selected timeframe, session configuration and input type in a normal ATAS chart. `Close` and `OHLC4` can produce different values, as can different available history. The source includes an optional provisional marker for short warm-up history; treat it as an approximation.

For labels that represent price, choose the price-aligned scale and marker placement. Other display scales intentionally prioritize readability and may not map to the main chart's price axis.

## Build and verification status

The source package matches v3.4.11. Full Windows compilation and live visual verification for this release have **not** been independently confirmed in this repository. Evaluate on a test chart first, especially before using it during live trading. This project is an independent custom indicator, not an official ATAS release.

See [CHANGELOG.md](CHANGELOG.md) for version highlights and [SECURITY.md](SECURITY.md) for reporting issues.
