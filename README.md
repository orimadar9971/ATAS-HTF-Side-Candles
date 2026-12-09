# HTF Side Candles Multi-TF v3.4.4 | ATAS X (Windows)

## v3.4.3: In-place upgrade installer

This update preserves the existing assembly identity and indicator class. The new UPDATE_EXISTING.bat / UPDATE_EXISTING.ps1 build the DLL first, discover matching HTF_Side_Candles assemblies in classic ATAS Indicators and Extensions folders, back up all old files, replace the original DLL and remove duplicate loaded copies (backups retained outside the ATAS scan folders). Close ATAS before running. A report is written to update-report.txt.

Use UPDATE_EXISTING.bat from the downloadable source bundle; it is not a precompiled or signed binary. Actual Windows compilation and runtime verification are still required.

## Current v3.4.2 visibility behavior

**EMA 8/24 is enabled by default for NEW indicator instances.** Existing ATAS configurations may keep the previously saved `EMA overlay = OFF` preference. In that case, open `SET > EMA` and toggle `EMA overlay = ON` (or native settings `14. HTF EMA`). For older instances the new default alone will not overwrite saved settings.

EMA is based on the Close data of each subscribed timeframe, not the current chart's candles and not just the candles drawn on the right. The calculation uses the same recurrence as ATAS's published EMA implementation, first available Close seed. A `~` before the EMA name means fewer than 40/120 closed HTF candles are available for EMA 8/24 respectively; differences to a chart with more historical data are possible. If fewer than 8/24 HTF bars exist, a small diagnostic reports the needed count instead of inventing a value. When the price is outside the visible chart range, a subtle arrow and price appear at the top or bottom of the EMA label area.

**This version is a source builder, not a precompiled DLL. It has not been built or tested against the local ATAS installation.**

## v3.4.1: compiler fix (CS0136)

- Fixed `CS0136` at `Source/HtfSideCandles.cs:2591`: the EMA-settings local `row` is now `emaRow`, avoiding a C# scope collision with the DISPLAY-settings local `row`.
- No change to native ATAS EMA 8/24 calculations, subscriptions, or visualization.
- Packaging and source reviewed statically. **Build and runtime testing requires the installed ATAS .NET 10 assemblies on Windows and has not been performed here.**

## v3.4.0: Initial EMA implementation (superseded in v3.4.2)

- Optional EMA **8** and **24** for every enabled TF group. Global **EMA overlay** is OFF by default; individual TF groups can be toggled independently in `SET > EMA` or the ATAS indicator settings.
- The ATAS built-in `ATAS.Indicators.Technical.EMA` engines are fed from **that group's own subscribed timeframe Close series**. No calculation uses the active chart timeframe and no calculation depends on the 1..24 candles displayed in the side columns.
- Each selected group shows a short line at its EMA **price**, with a `8EMA` or `24EMA` label, like the image reference. The line uses the chosen group's actual price-to-pixel scale.
- Live forming-bar values can be enabled/disabled independently; a new HTF bar recalculates its live EMA from the built-in engine without treating every tick as a new candle.
- History is requested at the maximum 30 trading days supported by the ATAS candle-series API, subject to tariff. A longer-timeframe native chart may have more historical bars and therefore a different EMA seed. **Exact numerical parity is not guaranteed if history/session definitions differ.**
- By default, EMA 8 requires at least 40 closed candles and EMA 24 requires 120 closed candles before a value is displayed. This is a *convergence guard*, not proof of exact parity. `Allow provisional EMA (short history)` is OFF by default; if enabled provisional labels are prefixed by `~`.
- A separate **ATAS.Indicators.Technical.dll** assembly reference is required and must be present in the local ATAS installation.
- EMA overlays do not create extra HTF subscriptions. UI timers and previous OHLC level logic are preserved.

## v3.3.11: Hide timeframe chooser completely until hover

- **Mouse out:** The two-row TF chooser draws no pixels (0% opacity), including active labels, backgrounds and borders. It no longer remains visible above the chart.
- **Mouse hover:** Move the pointer over its previous two-row location to reveal the same controls (200 ms fade to 100%). Buttons remain clickable even when hidden because the hit zones are always registered.
- **Mouse out transition:** 200 ms fade out to complete invisibility. On chart leave, the ATAS mouse-leave flag is checked by the existing 1-second timer to prevent the chooser remaining visible indefinitely.
- **Unchanged:** The separate numeric timers, circular label timers, group placement, group spacing, OHLC/levels and event processing remain as before.

## v3.3.10: Clear separation between timeframe groups

The previous Compact preset multiplied the TF group gap by 0.42 (20px became around 8px),
and AutoFit could shrink it even further. This was why newly enabled TF groups looked stuck together.

- **Default minimum separation: 52px** between the timeframe group bounding boxes in Compact/Standard modes at 100% global scale.
- **Candle gap** is independent and remains compact within each timeframe.
- ATAS settings > **08. LAYOUT > Minimum TF separation (px, Compact/Standard)**: 0..160px.
- **Preferred TF group gap (px)** also remains adjustable (4..160px). Actual gap is the larger of the two in Compact/Standard.
- For a deliberately hugging layout, choose **Tight**, which explicitly allows a smaller group gap.
- **AutoFit prioritizes preserving TF separation** and scales candle bodies and their inner spacing first.
  If the pane is too narrow, it temporarily shows fewer candles without changing the saved per-TF counts.
  If even one candle per group cannot fit, the gap is reduced only as a last resort.
- Adding/removing TFs in the top chooser still automatically reflows the layout in timeframe order.
- Existing ATAS indicator instances may retain an older Preferred gap (e.g., 20px).
  The new Minimum TF separation is a separate setting and therefore still enforces the new default unless explicitly changed.

All timeframes, bar timers, label countdown, levels, Ghost UI, price scale, chart anchoring,
and mouse actions are otherwise unchanged.


## Candle appearance in ATAS settings

Open `11. CANDLES` for ATAS-style controls:
- Up candle color / Down candle color
- Draw candle border (ON by default)
- The same border/wick color as body (OFF by default)
- Candles border (shared color) and Candle border width (1..6)
- Wicks color (shared color) and Wick width (1..5)
- Use separate up/down border and wick colors (OFF by default)

When the same-as-body switch is enabled, both border and wick follow the direction's candle color.
With separate colors OFF, the shared border and wick colors apply to both directions.
With separate colors ON, individual colors under `11B. ADVANCED CANDLE COLORS` apply.
The Draw candle border toggle only affects the body outline and never removes the wick.
Older individual bullish/bearish color properties retain their original property names.

## Stable hover candle controls

- A larger 36 x 32 px clickable area surrounds each +/- glyph; the visible controls remain small.
- The active group remains hovered while the mouse crosses the controls and a padded transition corridor.
- All controls clamp inside the chart, including the rightmost TF.
- Mouse-down captures the actual clickable rectangle so redraws do not move the click target during release.
- One click triggers one +1 / -1 change. Values remain bounded to 1..24 candles.
- Existing two-row Ghost TF chooser and always-visible bar timers are unchanged.

## New in v3.3.7: Premium Minimalist / Ghost UI

- TF chooser: **0% opacity (fully hidden)** when the mouse is outside the strip, and **100% opacity** when hovering over the strip. Text, background, active borders and inactive borders all fade together.
- **200ms ease-in/ease-out** transition, driven by a short-lived 25ms redraw timer. This is a GDI-like native ATAS alpha animation, not a CSS blur effect.
- Original **two-row layout and hit rectangles unchanged**; active choices have a thin cyan edge at full hover opacity.
- The per-TF bar timers remain **fully opaque**, with a small cyan clock symbol. The **time calculation, 1-second market-time timer and timer text logic are untouched**.
- No changes to candlesticks, OHLC data, level lines, TF group arrangement, scaling or resize mechanics.
- Chooser hover is detected by chart mouse move events. The existing 1-second update also checks the ATAS mouse-leave flag so the hidden state can recover when the pointer leaves the chart entirely.


## New in v3.3.7

### TF quick-select strip
- Twelve small toggle chips above the candlestick groups: 1m, 3m, 5m, 10m, 15m, 30m, 1H, 2H, 4H, 6H, D, W.
- Click an inactive timeframe to enable it; click the active chip again to disable it.
- Groups reflow automatically in ascending timeframe order. Six concurrent TF subscriptions maximum.
- You can hide the strip from `08. LAYOUT > Show TF quick-select strip`.

### Lightweight direct manipulation
- Hover over a TF group to show subtle `- 4 +` candle-count controls and a diagonal resize grip.
- Drag inside the group (including its label) to move all groups horizontally. No large MOVE button required.
- Drag the lower-right corner grip of a group to change its own width and gap, maintaining their ratio.
- The global SIZE button is hidden by default. The subtle MOVE chip is visible by default and can be hidden in ATAS settings or SET.
- `Group N Visual size (%)` settings preserve independent size choices.

### Readability and scale: four display modes
- `PriceAligned` (default): exact vertical alignment to the main chart's price axis. A low-TF candle may be a few pixels high. This is not a bug: the chart scale determines its height.
- `AutoReadable`: uses exact price alignment when readable; when a group's price range is too short or outside the visible region, temporarily uses a local band for that group and shows `LOCAL`. This changes *rendering position*, not OHLC values.
- `PerGroupFocus`: each TF group uses its own visible min/max to show body and wick proportions clearly, with `LOCAL` indicators. Such candles are **not** vertically price-aligned to the main chart.
- `FitAllGroups`: all TF groups share a common local scale. This is not the main chart price scale.
- Change mode in `07. DATA & SCALE > Candles display mode`, or press the `Scale` row in SET to cycle options.
- The `PriceAligned` default from prior versions is retained. Use `AutoReadable` when comparing low TFs that otherwise look tiny.

### Levels now begin at the source candle on the MAIN chart
- Enable `SET > LEVELS > Levels selection`, then click any HTF side candle.
- For H/L, the indicator searches visible *main-chart* bars in the selected TF interval for the bar whose High/Low matches the selected candle.
- For Open/Close, it uses the opening/closing chart bar only when the corresponding OHLC price matches.
- A 1H HIGH on a 15m chart therefore starts at the 15m bar that made that 1H high, not in the HTF side box.
- Lines extend to the right from this true source and are bounded by the existing configurable line length.
- If the source bar cannot be proven using visible chart candles, no guessed line is drawn. This can occur when history is off-screen, the main timeframe is too high, or feeds differ.
- Levels remain real-price aligned in every display mode; local zoom changes only the side-candle depiction.

### Existing features preserved
- Native live HTF candles; per-TF timers; chosen candle selection; selectable H/O/L/C lines; rounded badges, price/above-candle tag placement; candle/wick/border colors; separators and compact background; SET popover; optional HTF-native EMA overlay.

## Build on Windows

### DLL_ONLY
1. Extract ZIP to a writable folder.
2. Run `BUILD_DLL_ONLY.bat`.
3. The resulting `Output\HTF_Side_Candles.dll` is **not** installed anywhere.

### AUTO_INSTALL
1. Exit ATAS completely and extract the other ZIP to a writable folder.
2. Run `BUILD_AND_INSTALL.bat`.
3. The script builds and copies the DLL to `%APPDATA%\ATAS\Indicators` (classic ATAS).

Uses the installed ATAS API libraries at `C:\Program Files (x86)\ATAS Platform`, Windows .NET 10 SDK and `net10.0-windows`. If compilation fails, consult `build.log`.

### Test status
The C# code and ZIP files have been checked statically, but cannot be compiled and run against the proprietary ATAS installation on this computer. Verify the build and chart interactions on your ATAS installation. No DLL binary is bundled.


## v3.3.7: discreet selection and Levels origin

- Selected HTF candle: muted cyan/gray tint and thin outline around its BODY, not the full wick range.
- `13. LEVELS > Selected candle highlight`: `SoftTintAndOutline` (default), `SoftTintOnly`, or `ThinOutlineOnly`.
- `13. LEVELS > Level line origin`: `SourceCandle` (default) or `AfterCloseMidpoint`.
- `SourceCandle` originates each High/Open/Low/Close line at its actual generating candle on the PRIMARY chart.
- `AfterCloseMidpoint` starts all enabled OHLC levels halfway between the centers of the last main-chart candle INSIDE the chosen HTF period and the first main-chart candle AFTER that HTF period. Both source bars must be visible/loaded, otherwise no line is drawn.
- Both origin and selection-style controls are also available under SET > LEVELS.
- The Levels line length, colors, timer, Multi-TF layout, and existing chart settings are unchanged.
- Build the DLL on Windows with .NET 10 and the installed ATAS libraries. No ATAS compile/runtime test was possible here.



## Crash diagnostics

If ATAS still exits when dragging, temporarily remove earlier DLL copies from Indicators/Extensions, try the update on a separate chart, and send the platform logs in `%APPDATA%\ATAS\Logs` (classic ATAS). A complete application exit may require a crash dump; ordinary indicator logs may not capture the cause. The package was not compiled or run inside ATAS in this environment.


## v3.3.7: Candle count controls below TF label

- The `- count +` hover editor is now placed immediately below the actual TF badge, whether `FixedTop` or `PriceLevel` is selected.
- On a very low badge near the lower screen edge, it flips above the badge so the editor remains clickable.
- Its larger invisible click areas and continuous hover corridor prevent vanishing while moving the cursor to the controls.
- TF badge position, candlesticks, levels, bar timers, grouping, scaling and mouse-drag safety measures are unchanged.
- Clicking + or - increments/decrements once, limited to 1-24 candles.

## v3.3.7: Ghost MOVE instead of LOCK / UNLOCK

- Removed the layout lock UI, lock interaction gate and persistent LOCK/UNLOCK button.
- A small **MOVE** chip now appears by default near the first candle group.
- The MOVE chip is approximately 20% opacity at rest, rises on hover and has a larger invisible drag hit area.
- Drag MOVE horizontally to reposition all TF groups; no separate unlock step.
- All TF group editing, scaling, and Levels selection remain usable.
- `08. LAYOUT > Show subtle MOVE handle` and `SET > Move button` can hide/show it.
- Presets saved with `LockLayout=true` are accepted but ignored, so no old preset can leave the chart stuck locked.
- Safety measures from v3.3.4, including immutable hit snapshots and throttled drag redraws, are retained.


## v3.3.7 defaults and in-chart candle editor

- Default DISPLAY: RoundedBadge / PriceLevel / VerticalLines / background OFF / timer ON / forming ON / PriceAligned / MOVE ON / position -91 px / size 100%.
- Default LEVELS: ON; High, Open, Low, Close and price labels ON; AfterCloseMidpoint origin; ThinOutlineOnly selection. No historical candle is pre-selected.
- SET popup now offers three tabs: DISPLAY, LEVELS and CANDLES.
- CANDLES tab: edit bullish/bearish body colors, shared border/wick colors using 12 presets and 1-unit RGB adjustment, toggle borders, body-matched outlines, separate outlines, change border/wick thickness. For separate up/down border/wick colors and arbitrary alpha, use standard ATAS indicator settings.
- The popup X hides both the popup and floating SET button. To restore SET, open the native ATAS indicator properties, 12. FLOATING SETTINGS > Floating settings icon = true. Click SET itself to merely close the popup.
- Both archive variants contain the same C# source; DLL_ONLY never copies anything into ATAS.
- Source-level QA performed; a compilation against local ATAS libraries is still required.

## v3.3.11: TF badge perimeter countdown

- A thin cyan countdown runs **around each rounded/simple timeframe badge**.
- At candle open the border is fully traced; as time passes the highlighted
  portion shrinks and the small leading tip moves clockwise around the label.
- Each timeframe calculates its own progress from the last native ATAS HTF candle
  opening time and the timeframe duration. No wall-clock modulo calculations.
- The existing textual Bar Timer (100% opacity), session handling, and 1-second
  refresh logic are left unchanged.
- In a session break, with stale/no source data, or after the expected bar end,
  the perimeter countdown is hidden rather than displaying misleading progress.
- Daily and weekly progress is marked as an estimate by a dimmer stroke; the
  existing numeric timer retains the EST prefix.
- **10. BAR TIMER > Countdown around TF label** toggles the ring; ON by default.
  `Tags = Hidden` or `TextOnly` omits the ring (there is no badge outline).
- No change to labels' positions, candle layout, level lines, hover controls,
  TF chooser, drawing colors or the numeric Bar Timer.

Build status: structure and archive checks only, not compiled or run against
the user's installed ATAS API libraries.


## v3.3.11: Compact layout and chart-time anchoring

Two independent controls under `08. LAYOUT` (and in the SET > DISPLAY quick settings):

- `Spacing preset`: Standard, Compact (new default), Tight. Compact/Tight shrink candle width, candle-to-candle gaps, and inter-group gaps together. The underlying candle OHLC, vertical price coordinates, per-TF timer logic and levels do NOT change. Compact modes show short per-group countdown text (no oversized NEXT prefix). Standard mode retains the full timer text.
- `Horizontal anchoring`: Screen (original FollowViewport behavior) or Chart time (ChartAnchored). When set to Chart time, the indicator captures the currently rightmost visible *primary chart* candle timestamp and anchors the right edge of its TF row to that bar coordinate. Panning to older data causes the whole row to scroll offscreen; panning back restores it. Zooming moves it with the chosen time. It does not remain glued to the viewport edge.

To reposition the chart-time anchor at the current viewport, switch to Screen and back to Chart time. Anchor resets to the currently visible bar when indicator is reopened or chart history is rebuilt without the old timestamp. The actual bar is never guessed if the timestamp is absent; the pinned panel stays hidden instead.

Note: compact is only a layout mode, not an alteration of price scale. The existing PriceAligned default is unchanged. This is a source builder, not a precompiled DLL. Runtime behavior must be validated in ATAS with the installed libraries.

## v3.4.2: EMA visibility fix

- EMA overlay ON for newly added instances. Existing saved ATAS configurations can override this: use SET > EMA > EMA overlay, or native 14. HTF EMA > Enable EMA overlay.
- 8 EMA and 24 EMA independently enabled for each TF; the overlay uses all available subscribed HTF closes, not displayed candle count and NOT the parent chart TF.
- Calculation recurrence matches published ATAS EMA source: first Close seed and alpha=2/(period+1). It runs directly on native subscribed HTF Close snapshots to avoid detached EMA indicator lifecycle issues.
- Short-history output is visible by default with a `~` prefix until the convergence thresholds (8EMA 40 / 24EMA 120 closed bars) are met. `~` does NOT imply the value matches an ATAS chart loaded with longer history.
- No fabricated 8/24 EMA before 8/24 subscribed TF bars respectively: the chart displays the required count.
- Limited to the actual historical data returned by the ATAS subscription. No guarantee of exact match to a TF chart with a longer loaded history.
- This source builder has NOT been compiled or run against local ATAS libraries here.



## ATAS X Windows installer

Run `UPDATE_ATAS_X.bat` to build and update only `%APPDATA%\ATAS X\Indicators`. It backs up existing DLLs and does not modify classic ATAS folders. The previous v3.4.3 updater was classic-only. The same `net10.0-windows` build is supported by ATAS X through its documented compatible WPF type conversion. See [ATAS X details](https://docs.atas.net/en/publishing/atas-x.html).
