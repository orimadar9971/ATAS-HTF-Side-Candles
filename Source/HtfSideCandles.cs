using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Threading;
using ATAS.Indicators;
using OFT.Rendering.Context;
using OFT.Rendering.Control;
using OFT.Rendering.Tools;
using DrawingColor = System.Drawing.Color;
using UiColor = System.Windows.Media.Color;

namespace SideHtfCandles;

public enum HtfSelection { M1, M3, M5, M10, M15, M30, H1, H2, H4, H6, D1, W1 }
public enum HtfScaleMode { PriceAligned, FitAllGroups, AutoReadable, PerGroupFocus }
public enum HtfTagStyle { RoundedBadge, SimpleBadge, TextOnly, Hidden }
// Append members to preserve serialized numeric values of existing layouts.
public enum HtfSeparationStyle { DashedFrames, SolidFrames, VerticalLines, None, DottedLines, DashedLines }
public enum HtfTagPlacement { FixedTop, PriceLevel }
public enum HtfBackgroundMode { FullGroup, AroundCandles }
// Compact mode changes horizontal layout only; the vertical price scale is untouched.
public enum HtfLayoutDensity { Standard, Compact, Tight }
// FollowViewport remains the original behavior. ChartAnchored follows a stable time/bar.
public enum HtfHorizontalPlacement { FollowViewport, ChartAnchored }
// Where Levels lines begin on the PRIMARY price chart.
public enum HtfLevelOriginMode { SourceCandle, AfterCloseMidpoint }
// Low-distraction highlight; never a bright white full-range selection frame.
public enum HtfSelectedCandleStyle { SoftTintAndOutline, SoftTintOnly, ThinOutlineOnly }
// New values are appended and are independent of the legacy TF badge style.
public enum HtfTimerVisualStyle { Separate, CombinedPill, CircularRing, MinimalBar, CompactDotPill }
public enum HtfTimerProgressMode { Drain, Fill }
public enum HtfEmaPlacement { PriceAligned, NearTfTag }
public enum HtfEmaMarkerStyle { LineAndLabel, DotAndLabel, LineOnly }
// Append-only source choice. Match the EMA's Input setting on the comparison chart.
public enum HtfEmaPriceSource { Close, OHLC4 }

/// <summary>
/// ATAS 8.0.15+ Multi-TF HTF candles, live bar timers and
/// a self-contained chart settings popup. The popup is deliberately implemented
/// with ATAS mouse/drawing APIs, not an unsupported native settings-window call.
/// </summary>
[DisplayName("HTF Side Candles Multi TF v3.4.11")]
public sealed class HtfSideCandles : Indicator
{
    private static readonly TimeSpan ClockPeriod = TimeSpan.FromSeconds(1);
    private const int ChooserFadeDurationMs = 200;
    private const int ChooserFrameIntervalMs = 25;
    private const double ChooserIdleOpacity = 0.0; // Completely invisible outside the chooser hover zone.
    private const double ChooserHoverOpacity = 1.0;
    private static readonly DrawingColor PanelFill = DrawingColor.FromArgb(238, 10, 22, 47);
    private static readonly DrawingColor Cyan = DrawingColor.FromArgb(0, 218, 255);
    private static readonly DrawingColor White = DrawingColor.FromArgb(236, 243, 255);
    private static readonly DrawingColor Muted = DrawingColor.FromArgb(163, 187, 213);
    private static readonly DrawingColor Positive = DrawingColor.FromArgb(39, 218, 172);
    private static readonly DrawingColor Negative = DrawingColor.FromArgb(247, 79, 142);

    private sealed class CandleSnapshot
    {
        public readonly DateTime Time;
        public readonly decimal Open, High, Low, Close;
        public CandleSnapshot(IndicatorCandle candle)
        {
            Time = candle.Time;
            Open = candle.Open; High = candle.High; Low = candle.Low; Close = candle.Close;
        }
    }

    private sealed class GroupConfig
    {
        public bool Enabled;
        public HtfSelection Timeframe;
        public int Count;
        public int ScalePercent = 100;
        public bool ShowEmas = true;
        public GroupConfig(bool enabled, HtfSelection timeframe, int count)
        {
            Enabled = enabled; Timeframe = timeframe; Count = count;
        }
    }

    // Immutable snapshot published to the rendering thread.
    private sealed class GroupFrame
    {
        public readonly CandleSnapshot[] Bars;
        public readonly EmaState Emas;
        public GroupFrame(CandleSnapshot[] bars,EmaState emas)
        {
            Bars=bars;
            Emas=emas;
        }
    }

    // Computed from the subscribed timeframe's *full available history*, not
    // from the 1..24 candles chosen for display. See the 30-day ATAS API limit.
    private readonly record struct EmaState(
        int ClosedBars, bool Developing,
        decimal? Closed8, decimal? Closed24,
        decimal? Live8, decimal? Live24);

    private const int Ema8WarmupBars = 40;
    private const int Ema24WarmupBars = 120;
    private const int EmaLegendWidth = 126;
    private static readonly DrawingColor Ema8Paint = DrawingColor.FromArgb(255,255,255); // white
    private static readonly DrawingColor Ema24Paint = DrawingColor.FromArgb(255,156,36); // orange

    private sealed class GroupFeed
    {
        public readonly int Index;
        public ICandleSeriesSubscription? Subscription;
        public Action<ICandleSeriesSubscription>? Reloaded;
        public Action<IndicatorCandle>? CandleChanged;
        public CandleSnapshot[] Bars = Array.Empty<CandleSnapshot>();
        public GroupFrame? Frame;
        // Protect the cached closed-bar EMA seed against simultaneous callbacks.
        public readonly object EmaSync = new();
        // Incrementally cached EMA values for the subscribed HTF series.
        // Only the latest two indices are recalculated for live HTF changes.
        public decimal[] Ema8History = Array.Empty<decimal>();
        public decimal[] Ema24History = Array.Empty<decimal>();
        public DateTime FirstCalculatedTime;
        public DateTime LastCalculatedTime;
        public string Status = "Loading...";
        public GroupFeed(int index) => Index = index;
    }

    private sealed class LayoutGroup
    {
        public readonly int Index;
        public readonly GroupConfig Config;
        public readonly GroupFrame? Frame;
        public readonly string Status;
        public int Left, Width, VisibleCount, Start, ActuallyVisible;
        public int CandleWidth, CandleGap;
        // The count editor follows this group's actual TF label position.
        public Rectangle TagRect;
        public bool LocalFocus;
        public decimal MinPrice, MaxPrice;
        public LayoutGroup(int index, GroupConfig cfg, GroupFrame? frame, string status)
        {
            Index = index; Config = cfg; Frame = frame; Status = status;
            VisibleCount = cfg.Count;
        }
    }

    // Hit targets refer to the exact candle timestamp, not its changing array index.
    private readonly record struct CandleHit(int GroupIndex, DateTime Time, CandleSnapshot Snapshot, Rectangle Rect);
    private sealed class HitMap
    {
        public readonly Rectangle Icon, Menu, StripBounds, MoveHandle, ResizeHandle;
        public readonly Rectangle HoverMinus, HoverPlus, HoverResize, HoverControls, HoverResizeKeepAlive;
        public readonly Rectangle[] TagZones;
        public readonly (Rectangle Rect, HtfSelection Tf)[] TfHits;
        public readonly (Rectangle Rect, int Index)[] GroupAreas;
        public readonly CandleHit[] CandleHits;
        public HitMap(Rectangle icon, Rectangle menu, Rectangle strip, Rectangle move,
            Rectangle resize, Rectangle minus, Rectangle plus, Rectangle groupResize,
            Rectangle hoverControls, Rectangle hoverResizeKeepAlive, Rectangle[] tagZones,
            (Rectangle Rect,HtfSelection Tf)[] tfHits, (Rectangle Rect,int Index)[] groupAreas,
            CandleHit[] candleHits)
        {
            Icon=icon;Menu=menu;StripBounds=strip;MoveHandle=move;ResizeHandle=resize;
            HoverMinus=minus;HoverPlus=plus;HoverResize=groupResize;
            HoverControls=hoverControls;HoverResizeKeepAlive=hoverResizeKeepAlive;
            TagZones=tagZones;TfHits=tfHits;GroupAreas=groupAreas;CandleHits=candleHits;
        }
        public static readonly HitMap Empty = new(Rectangle.Empty, Rectangle.Empty,
            Rectangle.Empty,Rectangle.Empty,Rectangle.Empty,Rectangle.Empty,Rectangle.Empty,
            Rectangle.Empty,Rectangle.Empty,Rectangle.Empty,Array.Empty<Rectangle>(),
            Array.Empty<(Rectangle,HtfSelection)>(),Array.Empty<(Rectangle,int)>(),
            Array.Empty<CandleHit>());
    }
    private HitMap _hitMap = HitMap.Empty;
    private bool _moveHovered;
    private long _lastDragRedrawTicks;

    private void CancelLayoutDrag()
    {
        _positionPressed=false;
        _positionDragged=false;
        _resizePressed=false;
        _groupResizePressed=false;
        _groupResizeGroup=-1;
        _hoverEditPressed=false;
        _hoverEditGroup=-1;
        _tfStripPressed=false;
    }

    // At most ~30 drag-driven chart invalidations per second. OnMouseUp always
    // redraws the final state, avoiding a flood of render requests.
    private void RequestDragRedraw()
    {
        long now=Stopwatch.GetTimestamp();
        long old=Interlocked.Read(ref _lastDragRedrawTicks);
        if(now-old < Stopwatch.Frequency/30) return;
        Interlocked.Exchange(ref _lastDragRedrawTicks,now);
        if(!_disposed) RedrawChart();
    }


    private readonly GroupConfig[] _configs =
    {
        new(true, HtfSelection.M30, 4),
        new(true, HtfSelection.H1, 4),
        new(true, HtfSelection.H4, 4),
        new(true, HtfSelection.D1, 4),
        new(false, HtfSelection.M15, 4),
        new(false, HtfSelection.W1, 4)
    };
    private readonly GroupFeed?[] _feeds = new GroupFeed?[6];
    private readonly RenderFont _tagFont = new("Arial", 16);
    private readonly RenderFont _regularFont = new("Arial", 11);
    private readonly RenderFont _smallFont = new("Arial", 10);
    private readonly RenderFont _tinyFont = new("Arial", 9);
    // Larger than the old badge font: these follow the supplied timer layouts.
    private readonly RenderFont _timerTfFont = new("Arial", 17);
    private readonly RenderFont _timerDigitsFont = new("Arial", 15);
    private readonly RenderFont _compactTimerFont = new("Arial", 12);
    private readonly RenderFont _smallTimerTfFont = new("Arial", 12);
    private readonly RenderFont _smallTimerDigitsFont = new("Arial", 11);
    private readonly RenderPen _framePen = new(Cyan, 2f);
    private readonly RenderPen _menuPen = new(DrawingColor.FromArgb(89, 194, 245), 1.5f);
    private readonly RenderPen _mutedPen = new(DrawingColor.FromArgb(100, 157, 195), 1f);
    private readonly RenderPen _barClockPen = new(Cyan, 1f);

    private bool _initialized;
    private volatile bool _disposed;
    private bool _includeDeveloping = true;
    private HtfScaleMode _scaling = HtfScaleMode.PriceAligned;
    private HtfTagStyle _tagStyle = HtfTagStyle.RoundedBadge;
    private HtfSeparationStyle _separationStyle = HtfSeparationStyle.VerticalLines;
    private HtfTagPlacement _tagPlacement = HtfTagPlacement.PriceLevel;
    private HtfBackgroundMode _backgroundMode = HtfBackgroundMode.AroundCandles;
    private int _candleWidth = 18, _candleGap = 14, _groupGap = 52;
    // Unlike the intra-group candle spacing, the minimum TF-group separation is
    // independent of Compact density. This new property also takes effect when
    // ATAS restores an older preset with GroupGap=20.
    private int _minTfGroupSeparation = 52;
    private int _rightPadding = 14, _shiftLeft = 0, _opacity = 40;
    private HtfLayoutDensity _layoutDensity = HtfLayoutDensity.Compact;
    private HtfHorizontalPlacement _horizontalPlacement = HtfHorizontalPlacement.FollowViewport;
    // A chart time is more durable than a pixel or mutable bar index across reloads.
    // This anchor is intentionally session-scoped; the next launch re-pins on first render.
    private DateTime _chartAnchorTime = DateTime.MinValue;
    private int _chartAnchorBar = -1;
    // Negative: shift all TF groups left. Positive: shift right.
    // Keep legacy ShiftLeft for previously saved ATAS indicator settings.
    private int _horizontalPosition = -91;
    private bool _showMoveHandle = true;
    private bool _showResizeHandle = false;
    private bool _showTfStrip = true;
    private int _layoutScalePercent = 100;
    private bool _resizePressed;
    private Point _resizePressPoint;
    private int _resizeScaleAtPress;
    private Rectangle _resizeHandleRect;
    private const int SettingsRowCount = 13;
    private const int MenuRowsTop = 39;
    private const int MenuRowHeight = 25;
    private static int MenuPositionY => MenuRowsTop + SettingsRowCount * MenuRowHeight + 12;
    private static int MenuSizeY => MenuPositionY + 26;
    private static int MenuFirstGroupY => MenuSizeY + 26 + 22;
    private bool _positionPressed, _positionDragged;
    private Point _positionPressPoint;
    private int _positionAtPress, _positionBaseX, _positionRegionLeft, _positionRegionRight, _positionTotalWidth;
    private Rectangle _moveHandleRect;
    // Mouse hit targets are immutable snapshots: the drawing thread must not
    // mutate a collection while the ATAS UI thread enumerates it.
    // Hit-zone collections are built locally and published via HitMap.
    // Hit zones for the lightweight, transient UI. These are rebuilt each frame.
    // TF hit zones are published via HitMap.
    // Only the TF chooser fades. Candle bodies, levels and bar timers never use this alpha.
    private Rectangle _tfStripBounds;
    private readonly object _chooserFadeSync = new();
    private bool _chooserHovered;
    private double _chooserFromOpacity = ChooserIdleOpacity;
    private double _chooserToOpacity = ChooserIdleOpacity;
    private long _chooserFadeStartedTicks = Stopwatch.GetTimestamp();
    private System.Threading.Timer? _chooserFadeTimer;
    // Group hover zones are published via HitMap.
    private Rectangle _hoverMinusRect, _hoverPlusRect, _hoverResizeRect;
    // A stable hover bridge includes the buttons plus a small safety margin;
    // hovering over a button does not hide the buttons or switch TF groups.
    private Rectangle _hoverControlsKeepAliveRect, _hoverResizeKeepAliveRect;
    private Rectangle _hoverPressedButtonRect;
    private int _hoverGroup = -1;
    private int _hoverEditGroup = -1;
    private int _hoverEditDelta;
    private bool _hoverEditPressed;
    private bool _tfStripPressed;
    private HtfSelection _tfStripPressedTf;
    private bool _groupResizePressed;
    private Point _groupResizePressPoint;
    private int _groupResizeGroup = -1, _groupScaleAtPress;
    private bool _hoverDragHint = true;

    private bool _autoFit = true, _showTimes, _showOhlc;
    private bool _showBarTimers = true;
    private HtfTimerVisualStyle _timerVisualStyle = HtfTimerVisualStyle.CombinedPill;
    // 65% makes ring/timer visually compact; 100% restores v3.4.7 geometry.
    // Separate (legacy) layout deliberately ignores this setting.
    private int _timerSizePercent = 65;
    private HtfTimerProgressMode _timerProgressMode = HtfTimerProgressMode.Drain;
    private bool _timerColorByEmaCross = true; // Per-group TF EMA relationship; applies to timer text and ring.
    // Independent of the original 100%-opacity numeric bar timer.
    private bool _showTagCountdown = true;
    private bool _showBackground = false;
    // Levels are explicitly opt-in; all four OHLC types are individually switchable.
    private bool _levelsMode = true;
    private bool _showLevelHigh = true, _showLevelOpen = true, _showLevelLow = true, _showLevelClose = true;
    private bool _showLevelPriceLabels = true;
    private int _levelLineWidth = 2;
    private int _levelLineLength = 420; // Pixel length toward the main chart, from the selected candle.
    private HtfLevelOriginMode _levelOriginMode = HtfLevelOriginMode.AfterCloseMidpoint;
    private HtfSelectedCandleStyle _selectedCandleStyle = HtfSelectedCandleStyle.ThinOutlineOnly;
    private bool _levelsSettingsPage;
    private bool _candlesSettingsPage;
    // Transient editing selection for the CANDLES tab, not part of chart persistence.
    // Target: 0 Up body, 1 Down body, 2 Shared border, 3 Shared wick.
    private int _candleColorTarget;
    private static readonly UiColor[] CandlePalette =
    {
        UiColor.FromRgb(43,238,218), UiColor.FromRgb(246,48,126),
        UiColor.FromRgb(74,180,135), UiColor.FromRgb(214,83,71),
        UiColor.FromRgb(124,193,238), UiColor.FromRgb(234,185,87),
        UiColor.FromRgb(175,140,219), UiColor.FromRgb(242,244,247),
        UiColor.FromRgb(164,174,185), UiColor.FromRgb(94,111,125),
        UiColor.FromRgb(33,42,52), UiColor.FromRgb(240,130,92)
    };
    private int _selectedGroupIndex = -1;
    private DateTime _selectedBarTime;
    private CandleSnapshot? _selectedSnapshot;
    private CandleHit[] _candleHits = Array.Empty<CandleHit>();
    private bool _candlePressed;
    private Point _candlePressPoint;
    private CandleHit _pressedHit;
    private static readonly DrawingColor LevelHighColor = DrawingColor.FromArgb(250, 204, 94);
    private static readonly DrawingColor LevelOpenColor = DrawingColor.FromArgb(90, 194, 246);
    private static readonly DrawingColor LevelLowColor = DrawingColor.FromArgb(182, 142, 252);
    private static readonly DrawingColor LevelCloseColor = DrawingColor.FromArgb(231, 240, 246);
    // EMA overlays are ON for new instances. Existing ATAS saved settings
    // may override this and can be changed in SET > EMA.
    private bool _showEmaOverlay = true;
    private bool _showEma8 = true, _showEma24 = true;
    // Show available HTF EMA values after their minimum periods; mark them '~'
    // until enough historical bars are available for convergence.
    private bool _emaUseDeveloping = true, _allowProvisionalEmas = true;
    private bool _showEmaPrice = true;
    private HtfEmaPlacement _emaPlacement = HtfEmaPlacement.PriceAligned;
    // The user's regular ATAS EMA indicators on the comparison chart use OHLC4.
    private HtfEmaPriceSource _emaPriceSource = HtfEmaPriceSource.OHLC4;
    private HtfEmaMarkerStyle _emaMarkerStyle = HtfEmaMarkerStyle.LineAndLabel;
    private bool _emaSettingsPage;
    // Controls reside inside the TF chooser. Historical floating icon fields
    // remain solely for loading previously saved chart presets.
    private bool _showChooserSettings = true;
    private bool _showFloatingIcon = true, _menuOpen;
    private int _iconLeft = 18, _iconTop = 16;
    private bool _iconPressed, _iconDragged;
    private Point _pressPoint;
    private Point _pressIconAt;
    private Rectangle _iconRect;
    private Rectangle _menuRect;
    private UiColor _bull = UiColor.FromRgb(43, 238, 218);
    private UiColor _bear = UiColor.FromRgb(246, 48, 126);
    private UiColor _bullBorder = UiColor.FromRgb(43, 238, 218);
    private UiColor _bearBorder = UiColor.FromRgb(246, 48, 126);
    private UiColor _bullWick = UiColor.FromRgb(236, 243, 255);
    private UiColor _bearWick = UiColor.FromRgb(236, 243, 255);
    // Standard ATAS-style candle presentation. Advanced per-direction colors
    // remain available, but do not override the shared controls unless enabled.
    private bool _drawCandleBorder = true;
    private bool _matchOutlineToBody = false;
    private bool _useSeparateOutlineColors = false;
    private UiColor _sharedBorderColor = UiColor.FromRgb(165, 165, 165);
    private UiColor _sharedWickColor = UiColor.FromRgb(236, 243, 255);
    private int _candleBorderWidth = 1;
    private int _candleWickWidth = 1;

    public HtfSideCandles() : base(true)
    {
        Panel = IndicatorDataProvider.CandlesPanel;
        DenyToChangePanel = true;
        EnableCustomDrawing = true;
        DrawAbovePrice = true;
        DataSeries[0].IsHidden = true;
        SubscribeToDrawingEvents(DrawingLayouts.Final);
    }

    private void SetEnabled(int i, bool val)
    {
        if (_configs[i].Enabled == val) return;
        _configs[i].Enabled = val;
        if (!val && _selectedGroupIndex == i) ClearLevelSelection();
        RefreshGroup(i);
    }
    private void SetTf(int i, HtfSelection tf)
    {
        if (_configs[i].Timeframe == tf) return;
        _configs[i].Timeframe = tf;
        if (_selectedGroupIndex == i) ClearLevelSelection();
        RefreshGroup(i);
    }
    private bool HasVisibleTf(HtfSelection tf)
    {
        foreach(var cfg in _configs)
            if(cfg.Enabled && cfg.Timeframe==tf) return true;
        return false;
    }
    private void ToggleTf(HtfSelection tf)
    {
        bool found = false;
        for(int i=0;i<_configs.Length;i++)
        {
            if(_configs[i].Enabled && _configs[i].Timeframe==tf)
            {
                SetEnabled(i,false);
                found = true;
            }
        }
        if(found) return;
        // Re-enable previous slot for this TF first; otherwise reuse any inactive slot.
        int slot = -1;
        for(int i=0;i<_configs.Length;i++)
            if(!_configs[i].Enabled && _configs[i].Timeframe==tf) { slot=i; break; }
        if(slot<0)
            for(int i=0;i<_configs.Length;i++)
                if(!_configs[i].Enabled) { slot=i; break; }
        if(slot<0) return; // Six concurrent subscriptions is the supported limit.
        SetTf(slot,tf);
        SetEnabled(slot,true);
    }

    private void SetCount(int i, int n)
    {
        _configs[i].Count = Math.Clamp(n, 1, 24);
        RedrawChart();
    }
    [Display(Name="Enable", GroupName="01. TF GROUP 1", Order=1)] public bool Group1Enabled { get=>_configs[0].Enabled; set=>SetEnabled(0,value); }
    [Display(Name="Timeframe", GroupName="01. TF GROUP 1", Order=2)] public HtfSelection Group1Timeframe { get=>_configs[0].Timeframe; set=>SetTf(0,value); }
    [Range(1,24)][Display(Name="Candles", GroupName="01. TF GROUP 1", Order=3)] public int Group1Candles { get=>_configs[0].Count; set=>SetCount(0,value); }
    [Range(50,200)][Display(Name="Visual size (%)",GroupName="01. TF GROUP 1",Order=4)]
    public int Group1VisualSize { get=>_configs[0].ScalePercent; set { _configs[0].ScalePercent=Math.Clamp(value,50,200); RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show EMA for this TF",GroupName="01. TF GROUP 1",Order=5)]
    public bool Group1Emas { get=>_configs[0].ShowEmas; set { _configs[0].ShowEmas=value; RedrawChart(); } }
    [Display(Name="Enable", GroupName="02. TF GROUP 2", Order=1)] public bool Group2Enabled { get=>_configs[1].Enabled; set=>SetEnabled(1,value); }
    [Display(Name="Timeframe", GroupName="02. TF GROUP 2", Order=2)] public HtfSelection Group2Timeframe { get=>_configs[1].Timeframe; set=>SetTf(1,value); }
    [Range(1,24)][Display(Name="Candles", GroupName="02. TF GROUP 2", Order=3)] public int Group2Candles { get=>_configs[1].Count; set=>SetCount(1,value); }
    [Range(50,200)][Display(Name="Visual size (%)",GroupName="02. TF GROUP 2",Order=4)]
    public int Group2VisualSize { get=>_configs[1].ScalePercent; set { _configs[1].ScalePercent=Math.Clamp(value,50,200); RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show EMA for this TF",GroupName="02. TF GROUP 2",Order=5)]
    public bool Group2Emas { get=>_configs[1].ShowEmas; set { _configs[1].ShowEmas=value; RedrawChart(); } }
    [Display(Name="Enable", GroupName="03. TF GROUP 3", Order=1)] public bool Group3Enabled { get=>_configs[2].Enabled; set=>SetEnabled(2,value); }
    [Display(Name="Timeframe", GroupName="03. TF GROUP 3", Order=2)] public HtfSelection Group3Timeframe { get=>_configs[2].Timeframe; set=>SetTf(2,value); }
    [Range(1,24)][Display(Name="Candles", GroupName="03. TF GROUP 3", Order=3)] public int Group3Candles { get=>_configs[2].Count; set=>SetCount(2,value); }
    [Range(50,200)][Display(Name="Visual size (%)",GroupName="03. TF GROUP 3",Order=4)]
    public int Group3VisualSize { get=>_configs[2].ScalePercent; set { _configs[2].ScalePercent=Math.Clamp(value,50,200); RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show EMA for this TF",GroupName="03. TF GROUP 3",Order=5)]
    public bool Group3Emas { get=>_configs[2].ShowEmas; set { _configs[2].ShowEmas=value; RedrawChart(); } }
    [Display(Name="Enable", GroupName="04. TF GROUP 4", Order=1)] public bool Group4Enabled { get=>_configs[3].Enabled; set=>SetEnabled(3,value); }
    [Display(Name="Timeframe", GroupName="04. TF GROUP 4", Order=2)] public HtfSelection Group4Timeframe { get=>_configs[3].Timeframe; set=>SetTf(3,value); }
    [Range(1,24)][Display(Name="Candles", GroupName="04. TF GROUP 4", Order=3)] public int Group4Candles { get=>_configs[3].Count; set=>SetCount(3,value); }
    [Range(50,200)][Display(Name="Visual size (%)",GroupName="04. TF GROUP 4",Order=4)]
    public int Group4VisualSize { get=>_configs[3].ScalePercent; set { _configs[3].ScalePercent=Math.Clamp(value,50,200); RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show EMA for this TF",GroupName="04. TF GROUP 4",Order=5)]
    public bool Group4Emas { get=>_configs[3].ShowEmas; set { _configs[3].ShowEmas=value; RedrawChart(); } }
    [Display(Name="Enable", GroupName="05. TF GROUP 5", Order=1)] public bool Group5Enabled { get=>_configs[4].Enabled; set=>SetEnabled(4,value); }
    [Display(Name="Timeframe", GroupName="05. TF GROUP 5", Order=2)] public HtfSelection Group5Timeframe { get=>_configs[4].Timeframe; set=>SetTf(4,value); }
    [Range(1,24)][Display(Name="Candles", GroupName="05. TF GROUP 5", Order=3)] public int Group5Candles { get=>_configs[4].Count; set=>SetCount(4,value); }
    [Range(50,200)][Display(Name="Visual size (%)",GroupName="05. TF GROUP 5",Order=4)]
    public int Group5VisualSize { get=>_configs[4].ScalePercent; set { _configs[4].ScalePercent=Math.Clamp(value,50,200); RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show EMA for this TF",GroupName="05. TF GROUP 5",Order=5)]
    public bool Group5Emas { get=>_configs[4].ShowEmas; set { _configs[4].ShowEmas=value; RedrawChart(); } }
    [Display(Name="Enable", GroupName="06. TF GROUP 6", Order=1)] public bool Group6Enabled { get=>_configs[5].Enabled; set=>SetEnabled(5,value); }
    [Display(Name="Timeframe", GroupName="06. TF GROUP 6", Order=2)] public HtfSelection Group6Timeframe { get=>_configs[5].Timeframe; set=>SetTf(5,value); }
    [Range(1,24)][Display(Name="Candles", GroupName="06. TF GROUP 6", Order=3)] public int Group6Candles { get=>_configs[5].Count; set=>SetCount(5,value); }
    [Range(50,200)][Display(Name="Visual size (%)",GroupName="06. TF GROUP 6",Order=4)]
    public int Group6VisualSize { get=>_configs[5].ScalePercent; set { _configs[5].ScalePercent=Math.Clamp(value,50,200); RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show EMA for this TF",GroupName="06. TF GROUP 6",Order=5)]
    public bool Group6Emas { get=>_configs[5].ShowEmas; set { _configs[5].ShowEmas=value; RedrawChart(); } }

    [DefaultValue(true)]
    [Display(Name="Include live forming candle",GroupName="07. DATA & SCALE",Order=1)] public bool IncludeDevelopingCandle { get=>_includeDeveloping; set { _includeDeveloping=value; RedrawChart(); } }
    [DefaultValue(HtfScaleMode.PriceAligned)]
    [Display(Name="Candles display mode (PriceAligned / AutoReadable / PerGroupFocus)",GroupName="07. DATA & SCALE",Order=2)] public HtfScaleMode Scaling { get=>_scaling; set { _scaling=value; RedrawChart(); } }
    [Range(4,70)][Display(Name="Candle width (px)",GroupName="08. LAYOUT",Order=1)] public int CandleWidth { get=>_candleWidth; set { _candleWidth=Math.Clamp(value,4,70); RedrawChart(); } }
    [Range(1,60)][Display(Name="Candle gap (px)",GroupName="08. LAYOUT",Order=2)] public int CandleSpacing { get=>_candleGap; set { _candleGap=Math.Clamp(value,1,60); RedrawChart(); } }
    [Range(4,160)][Display(Name="Preferred TF group gap (px)",GroupName="08. LAYOUT",Order=3)]
    public int GapBetweenGroups { get=>_groupGap; set { _groupGap=Math.Clamp(value,4,160); RedrawChart(); } }
    [DefaultValue(52)]
    [Range(0,160)]
    [Display(Name="Minimum TF separation (px, Compact/Standard)",GroupName="08. LAYOUT",Order=14)]
    public int MinimumTfGroupSeparation { get=>_minTfGroupSeparation; set { _minTfGroupSeparation=Math.Clamp(value,0,160); RedrawChart(); } }
    [DefaultValue(HtfLayoutDensity.Compact)]
    [Display(Name="Spacing preset (Standard / Compact / Tight)",GroupName="08. LAYOUT",Order=12)]
    public HtfLayoutDensity LayoutDensity { get=>_layoutDensity; set { _layoutDensity=value; RedrawChart(); } }
    [DefaultValue(HtfHorizontalPlacement.FollowViewport)]
    [Display(Name="Horizontal anchoring (screen / chart time)",GroupName="08. LAYOUT",Order=13)]
    public HtfHorizontalPlacement HorizontalPlacement
    {
        get=>_horizontalPlacement;
        set
        {
            if(_horizontalPlacement==value) return;
            _horizontalPlacement=value;
            // Switching on chart anchoring captures the current rightmost visible candle.
            _chartAnchorTime=DateTime.MinValue;
            _chartAnchorBar=-1;
            CancelLayoutDrag();
            RedrawChart();
        }
    }
    [Range(0,400)][Display(Name="Right padding (px)",GroupName="08. LAYOUT",Order=4)] public int RightPadding { get=>_rightPadding; set { _rightPadding=Math.Clamp(value,0,400); RedrawChart(); } }
    [Range(-2000,2000)]
    [Display(Name="Horizontal position (px, -left / +right)",GroupName="08. LAYOUT",Order=5)]
    public int HorizontalPosition { get=>_horizontalPosition; set { _horizontalPosition=Math.Clamp(value,-2000,2000); RedrawChart(); } }
    [Browsable(false)] // Backward compatibility for saved v3.1.2 presets.
    public int ShiftLeft { get=>_shiftLeft; set { _shiftLeft=Math.Clamp(value,0,1200); RedrawChart(); } }
    [Display(Name="Fit within chart",GroupName="08. LAYOUT",Order=6)] public bool AutoFitWidth { get=>_autoFit; set { _autoFit=value; RedrawChart(); } }
    [Range(50,200)]
    [Display(Name="Proportional layout size (%)",GroupName="08. LAYOUT",Order=8)]
    public int LayoutScalePercent { get=>_layoutScalePercent; set { _layoutScalePercent=Math.Clamp(value,50,200); RedrawChart(); } }
    [Display(Name="Show RESIZE handle",GroupName="08. LAYOUT",Order=9)]
    public bool ShowResizeHandle { get=>_showResizeHandle; set { _showResizeHandle=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show TF quick-select strip",GroupName="08. LAYOUT",Order=10)]
    public bool ShowTfStrip { get=>_showTfStrip; set { _showTfStrip=value; if(!value) { _menuOpen=false; SetChooserHover(false); } RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show hover interaction hints",GroupName="08. LAYOUT",Order=11)]
    public bool HoverInteractionHints { get=>_hoverDragHint; set { _hoverDragHint=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show subtle MOVE handle",GroupName="08. LAYOUT",Order=7)]
    public bool ShowMoveHandle { get=>_showMoveHandle; set { _showMoveHandle=value; if(!value) _moveHovered=false; RedrawChart(); } }
    // Accept older saved configurations without reintroducing a layout lock.
    [Browsable(false)]
    public bool LockLayout { get=>false; set { } }


    [DefaultValue(HtfTagStyle.RoundedBadge)]
    [Display(Name="TF tag design",GroupName="09. VISUAL",Order=1)] public HtfTagStyle Tags { get=>_tagStyle; set { _tagStyle=value; RedrawChart(); } }
    [DefaultValue(HtfSeparationStyle.VerticalLines)]
    [Display(Name="TF separators / frames",GroupName="09. VISUAL",Order=2)] public HtfSeparationStyle Separators { get=>_separationStyle; set { _separationStyle=value; RedrawChart(); } }
    [DefaultValue(HtfTagPlacement.PriceLevel)]
    [Display(Name="TF tag placement",GroupName="09. VISUAL",Order=3)] public HtfTagPlacement TagPlacement { get=>_tagPlacement; set { _tagPlacement=value; RedrawChart(); } }
    [Range(0,200)][Display(Name="Frame background opacity",GroupName="09. VISUAL",Order=4)] public int BackgroundOpacity { get=>_opacity; set { _opacity=Math.Clamp(value,0,200); RedrawChart(); } }
    [DefaultValue(false)]
    [Display(Name="Show TF background color",GroupName="09. VISUAL",Order=5)]
    public bool ShowGroupBackground { get=>_showBackground; set { _showBackground=value; RedrawChart(); } }
    [DefaultValue(HtfBackgroundMode.AroundCandles)]
    [Display(Name="Background area",GroupName="09. VISUAL",Order=6)] public HtfBackgroundMode BackgroundMode { get=>_backgroundMode; set { _backgroundMode=value; RedrawChart(); } }
    [Display(Name="Show candle start time",GroupName="09. VISUAL",Order=7)] public bool ShowCandleTimes { get=>_showTimes; set { _showTimes=value; RedrawChart(); } }
    [Display(Name="Show latest OHLC",GroupName="09. VISUAL",Order=8)] public bool ShowLatestOhlc { get=>_showOhlc; set { _showOhlc=value; RedrawChart(); } }

    [DefaultValue(true)]
    [Display(Name="Per-TF bar timers",GroupName="10. BAR TIMER",Order=1)] public bool ShowBarTimers { get=>_showBarTimers; set { _showBarTimers=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Countdown around TF label",GroupName="10. BAR TIMER",Order=2)]
    public bool ShowTagCountdown { get=>_showTagCountdown; set { _showTagCountdown=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Timer color follows 8/24 EMA cross",GroupName="10. BAR TIMER",Order=3)]
    public bool TimerColorByEmaCross { get=>_timerColorByEmaCross; set { _timerColorByEmaCross=value; RedrawChart(); } }
    [DefaultValue(HtfTimerVisualStyle.CombinedPill)]
    [Display(Name="Timer / TF label layout",GroupName="10. BAR TIMER",Order=4)]
    public HtfTimerVisualStyle TimerVisualStyle { get=>_timerVisualStyle; set { _timerVisualStyle=value; RedrawChart(); } }
    [DefaultValue(HtfTimerProgressMode.Drain)]
    [Display(Name="Timer progress: drain or fill",GroupName="10. BAR TIMER",Order=5)]
    public HtfTimerProgressMode TimerProgressMode { get=>_timerProgressMode; set { _timerProgressMode=value; RedrawChart(); } }
    [Range(60, 125)]
    [DefaultValue(65)]
    [Display(Name="Timer size (%)",GroupName="10. BAR TIMER",Order=6)]
    public int TimerSizePercent { get=>_timerSizePercent; set { _timerSizePercent=Math.Clamp(value,60,125); RedrawChart(); } }
    private int TimerPx(int original) => Math.Max(1,(int)Math.Round(original*(_timerSizePercent/100.0)));
    private RenderFont TimerTfFont => _timerSizePercent<=80 ? _smallTimerTfFont : _timerTfFont;
    private RenderFont TimerDigitsFont => _timerSizePercent<=80 ? _smallTimerDigitsFont : _timerDigitsFont;
    // Presented as familiar ATAS color swatches, checkboxes and a numeric width.
    [Display(Name="Up candle color",GroupName="11. CANDLES",Order=1)]
    public UiColor BullishColor { get=>_bull; set { _bull=value; RedrawChart(); } }
    [Display(Name="Down candle color",GroupName="11. CANDLES",Order=2)]
    public UiColor BearishColor { get=>_bear; set { _bear=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Draw candle border",GroupName="11. CANDLES",Order=3)]
    public bool DrawCandleBorder { get=>_drawCandleBorder; set { _drawCandleBorder=value; RedrawChart(); } }
    [DefaultValue(false)]
    [Display(Name="The same border/wick color as body",GroupName="11. CANDLES",Order=4)]
    public bool SameBorderAndWickAsBody { get=>_matchOutlineToBody; set { _matchOutlineToBody=value; RedrawChart(); } }
    [Display(Name="Candles border",GroupName="11. CANDLES",Order=5)]
    public UiColor CandlesBorderColor { get=>_sharedBorderColor; set { _sharedBorderColor=value; RedrawChart(); } }
    [Range(1,6)]
    [Display(Name="Candle border width",GroupName="11. CANDLES",Order=6)]
    public int CandleBorderWidth { get=>_candleBorderWidth; set { _candleBorderWidth=Math.Clamp(value,1,6); RedrawChart(); } }
    [Display(Name="Wicks color",GroupName="11. CANDLES",Order=7)]
    public UiColor WicksColor { get=>_sharedWickColor; set { _sharedWickColor=value; RedrawChart(); } }
    [Range(1,5)]
    [Display(Name="Wick width",GroupName="11. CANDLES",Order=8)]
    public int WickWidth { get=>_candleWickWidth; set { _candleWickWidth=Math.Clamp(value,1,5); RedrawChart(); } }
    [DefaultValue(false)]
    [Display(Name="Use separate up/down border and wick colors",GroupName="11. CANDLES",Order=9)]
    public bool SeparateOutlineColors { get=>_useSeparateOutlineColors; set { _useSeparateOutlineColors=value; RedrawChart(); } }

    // Preserved for backwards compatibility with previous indicator presets.
    [Display(Name="Up candle border",GroupName="11B. ADVANCED CANDLE COLORS",Order=1)]
    public UiColor BullishBorderColor { get=>_bullBorder; set { _bullBorder=value; RedrawChart(); } }
    [Display(Name="Down candle border",GroupName="11B. ADVANCED CANDLE COLORS",Order=2)]
    public UiColor BearishBorderColor { get=>_bearBorder; set { _bearBorder=value; RedrawChart(); } }
    [Display(Name="Up candle wick",GroupName="11B. ADVANCED CANDLE COLORS",Order=3)]
    public UiColor BullishWickColor { get=>_bullWick; set { _bullWick=value; RedrawChart(); } }
    [Display(Name="Down candle wick",GroupName="11B. ADVANCED CANDLE COLORS",Order=4)]
    public UiColor BearishWickColor { get=>_bearWick; set { _bearWick=value; RedrawChart(); } }

    [DefaultValue(true)]
    [Display(Name="Enable Levels selection mode",GroupName="13. LEVELS",Order=1)]
    public bool LevelsMode { get=>_levelsMode; set { _levelsMode=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show selected HIGH",GroupName="13. LEVELS",Order=2)]
    public bool ShowHighLevel { get=>_showLevelHigh; set { _showLevelHigh=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show selected OPEN",GroupName="13. LEVELS",Order=3)]
    public bool ShowOpenLevel { get=>_showLevelOpen; set { _showLevelOpen=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show selected LOW",GroupName="13. LEVELS",Order=4)]
    public bool ShowLowLevel { get=>_showLevelLow; set { _showLevelLow=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show selected CLOSE",GroupName="13. LEVELS",Order=5)]
    public bool ShowCloseLevel { get=>_showLevelClose; set { _showLevelClose=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show level name and price",GroupName="13. LEVELS",Order=6)]
    public bool ShowLevelPriceLabels { get=>_showLevelPriceLabels; set { _showLevelPriceLabels=value; RedrawChart(); } }
    [Range(1,4)]
    [Display(Name="Levels line width (px)",GroupName="13. LEVELS",Order=7)]
    public int LevelLineWidth { get=>_levelLineWidth; set { _levelLineWidth=Math.Clamp(value,1,4); RedrawChart(); } }
    [Range(40,2400)]
    [DefaultValue(420)]
    [Display(Name="Levels length from main-chart source (px)",GroupName="13. LEVELS",Order=8)]
    public int LevelLineLength { get=>_levelLineLength; set { _levelLineLength=Math.Clamp(value,40,2400); RedrawChart(); } }
    [DefaultValue(HtfLevelOriginMode.AfterCloseMidpoint)]
    [Display(Name="Level line origin (source candle / after close)",GroupName="13. LEVELS",Order=9)]
    public HtfLevelOriginMode LevelOriginMode { get=>_levelOriginMode; set { _levelOriginMode=value; RedrawChart(); } }
    [DefaultValue(HtfSelectedCandleStyle.ThinOutlineOnly)]
    [Display(Name="Selected candle highlight",GroupName="13. LEVELS",Order=10)]
    public HtfSelectedCandleStyle SelectedCandleStyle { get=>_selectedCandleStyle; set { _selectedCandleStyle=value; RedrawChart(); } }

    // Enable in ATAS settings or in SET > EMA. Both curves are calculated from
    // the selected price source of the group's own subscribed timeframe.
    [DefaultValue(true)]
    [Display(Name="Enable EMA overlay",GroupName="14. HTF EMA",Order=1)]
    public bool ShowEmaOverlay { get=>_showEmaOverlay; set { _showEmaOverlay=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show 8 EMA",GroupName="14. HTF EMA",Order=2)]
    public bool ShowEma8 { get=>_showEma8; set { _showEma8=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show 24 EMA",GroupName="14. HTF EMA",Order=3)]
    public bool ShowEma24 { get=>_showEma24; set { _showEma24=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Use developing candle close",GroupName="14. HTF EMA",Order=4)]
    public bool EmaUseDevelopingCandle { get=>_emaUseDeveloping; set { _emaUseDeveloping=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Allow provisional EMA (short history)",GroupName="14. HTF EMA",Order=5)]
    public bool AllowProvisionalEmas { get=>_allowProvisionalEmas; set { _allowProvisionalEmas=value; RedrawChart(); } }
    [DefaultValue(true)]
    [Display(Name="Show EMA price (whole number)",GroupName="14. HTF EMA",Order=6)]
    public bool ShowEmaPrice { get=>_showEmaPrice; set { _showEmaPrice=value; RedrawChart(); } }
    [DefaultValue(HtfEmaPriceSource.OHLC4)]
    [Display(Name="EMA input source (same as native TF chart)",GroupName="14. HTF EMA",Order=7)]
    public HtfEmaPriceSource EmaPriceSource
    {
        get => _emaPriceSource;
        set
        {
            if (_emaPriceSource == value) return;
            _emaPriceSource = value;
            // Rebuild all cached native-TF EMAs when switching the source.
            // Reusing the subscribed TF avoids calculations from the host chart.
            for (int i = 0; i < _feeds.Length; i++)
            {
                var feed = Volatile.Read(ref _feeds[i]);
                if (feed?.Subscription is { } subscription)
                    Capture(feed, subscription, true);
            }
            RedrawChart();
        }
    }
    // Kept only to read historical presets; the second legend is permanently disabled.
    [Browsable(false)]
    [DefaultValue(HtfEmaPlacement.PriceAligned)]
    public HtfEmaPlacement EmaPlacement { get=>_emaPlacement; set { _emaPlacement=value; RedrawChart(); } }
    [DefaultValue(HtfEmaMarkerStyle.LineAndLabel)]
    [Display(Name="EMA marker design",GroupName="14. HTF EMA",Order=9)]
    public HtfEmaMarkerStyle EmaMarkerStyle { get=>_emaMarkerStyle; set { _emaMarkerStyle=value; RedrawChart(); } }

    [DefaultValue(true)]
    [Display(Name="SET button beside TF chooser",GroupName="12. CHOOSER & SETTINGS",Order=1)]
    public bool ShowChooserSettings { get=>_showChooserSettings; set { _showChooserSettings=value; if(!value) _menuOpen=false; RedrawChart(); } }
    // Compatibility-only legacy properties; never draw a second floating icon.
    [Browsable(false)] public bool ShowFloatingIcon { get=>_showFloatingIcon; set { _showFloatingIcon=value; } }
    [Browsable(false)] public int IconLeft { get=>_iconLeft; set { _iconLeft=Math.Clamp(value,0,2000); } }
    [Browsable(false)] public int IconTop { get=>_iconTop; set { _iconTop=Math.Clamp(value,0,2000); } }

    protected override void OnInitialize()
    {
        _initialized=true;
        SubscribeToTimer(ClockPeriod, OnTimer);
        // A short-lived UI redraw timer drives the 200ms fade independently of market ticks.
        // It does not modify the existing one-second bar timer subscription.
        _chooserFadeTimer = new System.Threading.Timer(ChooserFadeTick, null,
            Timeout.Infinite, Timeout.Infinite);
        for(int i=0;i<_feeds.Length;i++) RefreshGroup(i);
    }

    protected override void OnCalculate(int bar,decimal value) { /* Uses native HTF candle providers. */ }

    protected override void OnDispose()
    {
        _disposed=true;
        _initialized=false;
        lock(_chooserFadeSync)
        {
            _chooserFadeTimer?.Dispose();
            _chooserFadeTimer=null;
        }
        CancelLayoutDrag();
        Volatile.Write(ref _hitMap, HitMap.Empty);
        for(int i=0;i<_feeds.Length;i++) ReleaseGroup(i);
        base.OnDispose();
    }

    private static CandleSeriesTimeFrame NativeTf(HtfSelection tf) => tf switch
    {
        HtfSelection.M1 => CandleSeriesTimeFrame.Minutes(1),
        HtfSelection.M3 => CandleSeriesTimeFrame.Minutes(3),
        HtfSelection.M5 => CandleSeriesTimeFrame.Minutes(5),
        HtfSelection.M10 => CandleSeriesTimeFrame.Minutes(10),
        HtfSelection.M15 => CandleSeriesTimeFrame.Minutes(15),
        HtfSelection.M30 => CandleSeriesTimeFrame.Minutes(30),
        HtfSelection.H1 => CandleSeriesTimeFrame.Hours(1),
        HtfSelection.H2 => CandleSeriesTimeFrame.Hours(2),
        HtfSelection.H4 => CandleSeriesTimeFrame.Hours(4),
        HtfSelection.H6 => CandleSeriesTimeFrame.Hours(6),
        HtfSelection.D1 => CandleSeriesTimeFrame.Daily(),
        HtfSelection.W1 => CandleSeriesTimeFrame.Weekly(),
        _ => CandleSeriesTimeFrame.Hours(1)
    };

    private static TimeSpan TfDuration(HtfSelection tf) => tf switch
    {
        HtfSelection.M1=>TimeSpan.FromMinutes(1), HtfSelection.M3=>TimeSpan.FromMinutes(3),
        HtfSelection.M5=>TimeSpan.FromMinutes(5), HtfSelection.M10=>TimeSpan.FromMinutes(10),
        HtfSelection.M15=>TimeSpan.FromMinutes(15), HtfSelection.M30=>TimeSpan.FromMinutes(30),
        HtfSelection.H1=>TimeSpan.FromHours(1), HtfSelection.H2=>TimeSpan.FromHours(2),
        HtfSelection.H4=>TimeSpan.FromHours(4), HtfSelection.H6=>TimeSpan.FromHours(6),
        HtfSelection.D1=>TimeSpan.FromDays(1), HtfSelection.W1=>TimeSpan.FromDays(7),
        _=>TimeSpan.FromHours(1)
    };

    private void RefreshGroup(int i)
    {
        ReleaseGroup(i);
        if (_disposed || !_initialized || !_configs[i].Enabled) { RedrawChart(); return; }
        var feed = new GroupFeed(i);
        Volatile.Write(ref _feeds[i],feed);
        if (CandlesDataProvider is not { IsAvailable:true } provider)
        {
            feed.Status="HTF provider unavailable";
            RedrawChart();
            return;
        }
        try
        {
            var subscription=provider.SubscribeCandles(new CandleSeriesRequest
            {
                TimeFrame=NativeTf(_configs[i].Timeframe), DaysToLoad=30
            });
            feed.Subscription=subscription;
            Action<ICandleSeriesSubscription> reloaded=s=>Capture(feed,s,true);
            Action<IndicatorCandle> changed=_=>Capture(feed,subscription,false);
            // New/removal events normally change the closed-candle count/time,
            // so the cache rebuilds automatically. Reloaded always forces it.
            feed.Reloaded=reloaded; feed.CandleChanged=changed;
            subscription.OnNewCandle+=changed;
            subscription.OnCandleChanged+=changed;
            subscription.OnRemoveCandle+=changed;
            subscription.Reloaded+=reloaded;
        }
        catch(Exception ex)
        {
            ReleaseGroup(i);
            Volatile.Write(ref _feeds[i],new GroupFeed(i){Status="Load failed: "+ex.Message});
        }
        RedrawChart();
    }

    private void ReleaseGroup(int i)
    {
        var old=Interlocked.Exchange(ref _feeds[i],null);
        if (old?.Subscription is not { } sub) return;
        if (old.Reloaded is not null) sub.Reloaded-=old.Reloaded;
        if (old.CandleChanged is not null)
        {
            sub.OnNewCandle-=old.CandleChanged;
            sub.OnCandleChanged-=old.CandleChanged;
            sub.OnRemoveCandle-=old.CandleChanged;
        }
        sub.Dispose();
    }

    private bool IsCurrent(GroupFeed feed) => !_disposed &&
        ReferenceEquals(Volatile.Read(ref _feeds[feed.Index]),feed);

    // EMA recursion on the subscribed timeframe, never the host chart.
    // Native ATAS EMA must be compared using identical Input (Close/OHLC4),
    // session data, history warmup and developing-candle settings.
    private static decimal EmaInput(IndicatorCandle candle,HtfEmaPriceSource source) =>
        source == HtfEmaPriceSource.OHLC4
            ? (candle.Open + candle.High + candle.Low + candle.Close) / 4m
            : candle.Close;

    private static decimal EmaNext(decimal input,decimal previous,int period)
    {
        decimal alpha=2.0m/(period+1);
        return input*alpha+previous*(1m-alpha);
    }

    private EmaState ComputeEmas(GroupFeed feed,ICandleSeriesSubscription source,bool forceRebuild)
    {
        var candles=source.Candles;
        int count=candles.Count;
        if(count==0)
        {
            feed.Ema8History=Array.Empty<decimal>();
            feed.Ema24History=Array.Empty<decimal>();
            return default;
        }
        var newest=candles[count-1];
        var now=MarketTime;
        bool developing=now>=newest.Time && now<newest.Time+TfDuration(_configs[feed.Index].Timeframe);
        int closedCount=count-(developing?1:0);
        HtfEmaPriceSource inputSource=_emaPriceSource;
        var ema8=feed.Ema8History;
        var ema24=feed.Ema24History;
        int oldLength=ema8.Length;
        bool rebuild=forceRebuild || oldLength==0 || oldLength>count ||
            ema24.Length!=oldLength || feed.FirstCalculatedTime!=candles[0].Time ||
            (oldLength==count && feed.LastCalculatedTime!=newest.Time) ||
            count>oldLength+2;
        if(rebuild)
        {
            ema8=new decimal[count];
            ema24=new decimal[count];
            ema8[0]=EmaInput(candles[0],inputSource);
            ema24[0]=ema8[0];
            for(int i=1;i<count;i++)
            {
                decimal input=EmaInput(candles[i],inputSource);
                ema8[i]=EmaNext(input,ema8[i-1],8);
                ema24[i]=EmaNext(input,ema24[i-1],24);
            }
        }
        else
        {
            if(oldLength<count)
            {
                Array.Resize(ref ema8,count);
                Array.Resize(ref ema24,count);
            }
            // Refresh the previous bar as well: its final close may change
            // between the last tick of the old bar and creation of a new bar.
            int start=Math.Max(1,Math.Min(oldLength-1,count-2));
            for(int i=start;i<count;i++)
            {
                decimal input=EmaInput(candles[i],inputSource);
                ema8[i]=EmaNext(input,ema8[i-1],8);
                ema24[i]=EmaNext(input,ema24[i-1],24);
            }
            if(count==1)
            {
                ema8[0]=EmaInput(candles[0],inputSource);
                ema24[0]=ema8[0];
            }
        }
        feed.Ema8History=ema8;
        feed.Ema24History=ema24;
        feed.FirstCalculatedTime=candles[0].Time;
        feed.LastCalculatedTime=newest.Time;
        int closedIndex=closedCount-1;
        decimal? closed8=closedCount>=8?ema8[closedIndex]:null;
        decimal? closed24=closedCount>=24?ema24[closedIndex]:null;
        decimal? live8=count>=8?ema8[count-1]:null;
        decimal? live24=count>=24?ema24[count-1]:null;
        return new EmaState(closedCount,developing,closed8,closed24,live8,live24);
    }

    private void Capture(GroupFeed feed,ICandleSeriesSubscription source,bool forceRebuild)
    {
        if (!IsCurrent(feed)) return;
        try
        {
            // The ATAS provider serializes subscriptions per feed; also guard
            // our cache against overlapping callback/reload invocations.
            lock(feed.EmaSync)
            {
                if(!IsCurrent(feed)) return;
                var candles=source.Candles;
                int first=Math.Max(0,candles.Count-48);
                var bars=new CandleSnapshot[candles.Count-first];
                for(int i=first;i<candles.Count;i++) bars[i-first]=new CandleSnapshot(candles[i]);
                var emas=ComputeEmas(feed,source,forceRebuild);
                if(!IsCurrent(feed)) return;
                Volatile.Write(ref feed.Bars,bars);
                Volatile.Write(ref feed.Frame,new GroupFrame(bars,emas));
                Volatile.Write(ref feed.Status,bars.Length>0 ? "" :
                    (source.Loaded.IsFaulted ? "Load failed: "+source.Loaded.Exception?.GetBaseException().Message : "No HTF candles"));
            }
        }
        catch(Exception ex)
        {
            Volatile.Write(ref feed.Status,"Data error: "+ex.Message);
        }
        DoActionInGuiThread(()=>{ if(IsCurrent(feed)) RedrawChart(); });
    }

    // The timer text refreshes with ATAS MarketTime, including replay and delayed data.
    private void OnTimer()
    {
        if (_disposed) return;
        // No ProcessMouseMove is necessarily delivered when the cursor leaves the
        // chart window. ATAS exposes this state through MouseLocationInfo.
        if (_chooserHovered && MouseLocationInfo?.IsMouseLeave == true)
            SetChooserHover(false);
        RedrawChart();
    }

    private static DrawingColor WithOpacity(DrawingColor color,double opacity)
    {
        int alpha=Math.Clamp((int)Math.Round(color.A*Math.Clamp(opacity,0.0,1.0)),0,255);
        return DrawingColor.FromArgb(alpha,color.R,color.G,color.B);
    }

    private double ChooserOpacityAt(long timestamp)
    {
        var elapsedMs=Stopwatch.GetElapsedTime(_chooserFadeStartedTicks,timestamp).TotalMilliseconds;
        var t=Math.Clamp(elapsedMs/ChooserFadeDurationMs,0.0,1.0);
        var smooth=t*t*(3.0-2.0*t);
        return _chooserFromOpacity+(_chooserToOpacity-_chooserFromOpacity)*smooth;
    }

    private double GetChooserOpacity()
    {
        lock(_chooserFadeSync)
            return ChooserOpacityAt(Stopwatch.GetTimestamp());
    }

    private void SetChooserHover(bool hovered)
    {
        if(_disposed) return;
        lock(_chooserFadeSync)
        {
            if(_chooserHovered==hovered) return;
            var ticks=Stopwatch.GetTimestamp();
            _chooserFromOpacity=ChooserOpacityAt(ticks);
            _chooserToOpacity=hovered?ChooserHoverOpacity:ChooserIdleOpacity;
            _chooserFadeStartedTicks=ticks;
            _chooserHovered=hovered;
            _chooserFadeTimer?.Change(0,ChooserFrameIntervalMs);
        }
        RedrawChart();
    }

    private void ChooserFadeTick(object? state)
    {
        if(_disposed) return;
        lock(_chooserFadeSync)
        {
            if(_disposed) return;
            if(Stopwatch.GetElapsedTime(_chooserFadeStartedTicks).TotalMilliseconds >= ChooserFadeDurationMs)
                _chooserFadeTimer?.Change(Timeout.Infinite,Timeout.Infinite);
        }
        // ATAS UI redraws must be dispatched to the chart's GUI thread.
        DoActionInGuiThread(() => { if(!_disposed) RedrawChart(); });
    }

    // Returns whether the last known HTF bar is still inside its nominal time window.
    private static bool Forming(CandleSnapshot[] bars,HtfSelection tf,DateTime now)
    {
        if(bars.Length==0) return false;
        var start=bars[^1].Time;
        var end=start+TfDuration(tf);
        return now>=start && now<end;
    }

    private static string TfName(HtfSelection tf) => tf switch
    {
        HtfSelection.M1=>"1m",HtfSelection.M3=>"3m",HtfSelection.M5=>"5m",
        HtfSelection.M10=>"10m",HtfSelection.M15=>"15m",HtfSelection.M30=>"30m",
        HtfSelection.H1=>"1H",HtfSelection.H2=>"2H",HtfSelection.H4=>"4H",
        HtfSelection.H6=>"6H",HtfSelection.D1=>"D",HtfSelection.W1=>"W",_=>"?"
    };
    private static DrawingColor DC(UiColor color) => DrawingColor.FromArgb(color.A,color.R,color.G,color.B);
    private static int GroupWidth(int count,int candleWidth,int gap) => count*(candleWidth+gap)-gap+12;
    private int DenseGroupWidth(int count,int candleWidth,int gap)
        => _layoutDensity==HtfLayoutDensity.Standard
            ? GroupWidth(count,candleWidth,gap)
            : Math.Max(54,GroupWidth(count,candleWidth,gap));

    private static string CompactTimerText(string full)
    {
        if(full.StartsWith("NEXT ",StringComparison.Ordinal)) full=full.Substring(5);
        else if(full.StartsWith("EST ",StringComparison.Ordinal)) full=full.Substring(4);
        else return full switch
        {
            "AWAIT NEXT BAR" => "WAIT", "SESSION END" => "END",
            "SESSION ?" => "?", "AWAIT DATA" => "--", "NEXT: --" => "--",
            _ => "--"
        };
        // Only shorten the label: all countdown calculations and timer updates are unchanged.
        int d=full.IndexOf('d');
        if(d>=0)
        {
            string days=full.Substring(0,d+1);
            string rest=full.Substring(d+1).Trim();
            var dayParts=rest.Split(':');
            if(dayParts.Length>0 && int.TryParse(dayParts[0],out int dayHours))
                return days+dayHours.ToString()+"h";
            return days;
        }
        var parts=full.Split(':');
        if(parts.Length==3 && int.TryParse(parts[0],out int hours)
           && int.TryParse(parts[1],out int minutes))
            return hours.ToString()+"h"+minutes.ToString("00")+"m";
        if(parts.Length==2) return full;
        return "--";
    }

    // Capture one visible chart bar, then resolve its timestamp after history reload.
    // GetXByBar changes with pan/zoom, which is what makes the overlay disappear
    // naturally as the user scrolls away from the anchor.
    private int ResolveChartAnchorBar()
    {
        if(ChartInfo?.PriceChartContainer is null || CurrentBar<=0) return -1;
        try
        {
            if(_chartAnchorTime==DateTime.MinValue)
            {
                int visibleLast=ChartInfo.PriceChartContainer.LastVisibleBarNumber;
                int bar=Math.Clamp(visibleLast,0,CurrentBar-1);
                _chartAnchorTime=GetCandle(bar).Time;
                _chartAnchorBar=bar;
                return bar;
            }
            if(_chartAnchorBar>=0 && _chartAnchorBar<CurrentBar &&
                GetCandle(_chartAnchorBar).Time==_chartAnchorTime)
                return _chartAnchorBar;
            int low=0, high=CurrentBar-1;
            while(low<=high)
            {
                int mid=low+(high-low)/2;
                int cmp=GetCandle(mid).Time.CompareTo(_chartAnchorTime);
                if(cmp==0) { _chartAnchorBar=mid; return mid; }
                if(cmp<0) low=mid+1; else high=mid-1;
            }
            // Historical anchor not in the currently loaded chart history.
            return -1;
        }
        catch(ArgumentOutOfRangeException) { return -1; }
        catch(IndexOutOfRangeException) { return -1; }
    }
    private static int LayoutWidth(List<LayoutGroup> groups,int candleWidth,int gap,int groupGap)
    {
        int total=Math.Max(0,groups.Count-1)*groupGap;
        foreach(var g in groups) total+=GroupWidth(g.VisibleCount,candleWidth,gap);
        return total;
    }

    private string BarTimerText(HtfSelection tf,GroupFrame? frame,DateTime now)
    {
        if(frame == null || frame.Bars.Length == 0) return "NEXT: --";
        var last=frame.Bars[^1];
        var duration=TfDuration(tf);
        if(now<last.Time) return "AWAIT DATA";
        DateTime expected=last.Time+duration;
        if(now>=expected) return "AWAIT NEXT BAR";
        if(tf is HtfSelection.D1 or HtfSelection.W1)
            return "EST "+FormatClock(expected-now); // Calendar-boundary estimate; holiday/session not guaranteed.
        // Do not manufacture new 4H boundaries by wall-clock modular arithmetic.
        // A shorter session or break may close before the nominal boundary.
        // GetSessionWorkingTime returns nullable SessionWorkingTime? (a value type).
        // Pattern matching unwraps it safely before accessing its DateTime To property.
        if (DataProvider?.OnlineDataProvider.GetSessionWorkingTime(now) is not { } session)
            return "SESSION ?";
        if (expected > session.To) return "SESSION END";
        return "NEXT "+FormatClock(expected-now);
    }

    // The same nominal bar boundaries and session checks used by BarTimerText.
    // No progress is drawn when the feed is stale, the session ended, or the
    // next candle's time cannot be established. Daily/weekly are estimates.
    private bool TryTagCountdownProgress(HtfSelection tf, GroupFrame? frame, DateTime now,
        out double elapsedFraction, out bool estimated)
    {
        elapsedFraction = 0;
        estimated = false;
        if(frame is null || frame.Bars.Length==0) return false;
        var last=frame.Bars[^1];
        var duration=TfDuration(tf);
        if(duration<=TimeSpan.Zero || now<last.Time) return false;
        var expected=last.Time+duration;
        if(now>=expected) return false;
        estimated=tf is HtfSelection.D1 or HtfSelection.W1;
        if(!estimated)
        {
            try
            {
                if(DataProvider?.OnlineDataProvider.GetSessionWorkingTime(now) is not { } session ||
                   expected>session.To)
                    return false;
            }
            catch(Exception)
            {
                // Rendering must never fail because a feed/session is unavailable.
                return false;
            }
        }
        elapsedFraction=Math.Clamp((now-last.Time).TotalMilliseconds/duration.TotalMilliseconds,0.0,1.0);
        return true;
    }

    // Position on a continuous clockwise rounded-rectangle perimeter,
    // starting at the top-center and moving toward the top-right corner.
    // Keeping the path geometry independent of ATAS shape APIs makes the
    // countdown compatible with the existing native RenderContext.
    private static Point TagPerimeterPoint(Rectangle rect,int radius,double fraction)
    {
        double left=rect.Left,top=rect.Top;
        double right=rect.Right-1,bottom=rect.Bottom-1;
        double r=Math.Max(1,Math.Min(radius,Math.Min((right-left)/2,(bottom-top)/2)));
        double horiz=Math.Max(0,right-left-2*r);
        double vert=Math.Max(0,bottom-top-2*r);
        double quarter=Math.PI*r/2;
        double halfTop=horiz/2;
        double perimeter=2*horiz+2*vert+4*quarter;
        double distance=Math.Clamp(fraction,0,1)*perimeter;
        double x,y;

        if(distance<=halfTop)
        {
            x=(left+right)/2+distance; y=top;
        }
        else if((distance-=halfTop)<=quarter)
        {
            var a=-Math.PI/2+distance/r;
            x=right-r+r*Math.Cos(a);y=top+r+r*Math.Sin(a);
        }
        else if((distance-=quarter)<=vert)
        {
            x=right;y=top+r+distance;
        }
        else if((distance-=vert)<=quarter)
        {
            var a=distance/r;
            x=right-r+r*Math.Cos(a);y=bottom-r+r*Math.Sin(a);
        }
        else if((distance-=quarter)<=horiz)
        {
            x=right-r-distance;y=bottom;
        }
        else if((distance-=horiz)<=quarter)
        {
            var a=Math.PI/2+distance/r;
            x=left+r+r*Math.Cos(a);y=bottom-r+r*Math.Sin(a);
        }
        else if((distance-=quarter)<=vert)
        {
            x=left;y=bottom-r-distance;
        }
        else if((distance-=vert)<=quarter)
        {
            var a=Math.PI+distance/r;
            x=left+r+r*Math.Cos(a);y=top+r+r*Math.Sin(a);
        }
        else
        {
            distance-=quarter;
            x=left+r+Math.Min(distance,halfTop);y=top;
        }
        return new Point((int)Math.Round(x),(int)Math.Round(y));
    }

    // Uses the independent candle subscription of this group's selected TF.
    // The timer color never depends on the chart's TF or EMA overlay visibility.
    // No-color is intentionally neutral if history is insufficient or EMAs are equal.
    private DrawingColor? TimerCrossTint(GroupFrame? frame)
    {
        if(!_timerColorByEmaCross || frame == null) return null;
        var values=frame.Emas;
        bool live=values.Developing && _emaUseDeveloping;
        decimal? fast=live ? values.Live8 : values.Closed8;
        decimal? slow=live ? values.Live24 : values.Closed24;
        if(!fast.HasValue || !slow.HasValue) return null;
        if(fast.Value > slow.Value) return DrawingColor.FromArgb(44,211,127);
        if(fast.Value < slow.Value) return DrawingColor.FromArgb(239,78,91);
        return null;
    }

    private void DrawTagCountdown(RenderContext context,Rectangle badge,double elapsed,bool estimated,DrawingColor? emaTint)
    {
        if(badge.Width<18 || badge.Height<12) return;
        double amount=Math.Clamp(_timerProgressMode==HtfTimerProgressMode.Fill?elapsed:1.0-elapsed,0.0,1.0);
        if(amount<=0) return;
        // A single subtle cyan stroke sits just outside the existing badge
        // outline, with no glow, shadow, or filled background.
        var path=new Rectangle(badge.Left-1,badge.Top-1,badge.Width+2,badge.Height+2);
        var strokeColor=emaTint.HasValue
            ? DrawingColor.FromArgb(estimated?104:172,emaTint.Value.R,emaTint.Value.G,emaTint.Value.B)
            : DrawingColor.FromArgb(estimated?104:172,0,218,255);
        var headColor=emaTint.HasValue
            ? DrawingColor.FromArgb(estimated?135:212,emaTint.Value.R,emaTint.Value.G,emaTint.Value.B)
            : DrawingColor.FromArgb(estimated?135:212,83,224,239);
        var stroke=new RenderPen(strokeColor,1.5f);
        var headPen=new RenderPen(headColor,1.6f);
        var start=_timerProgressMode==HtfTimerProgressMode.Fill?0.0:elapsed;
        int steps=Math.Clamp((int)Math.Ceiling(48*amount),1,48);
        int cornerRadius=_timerVisualStyle==HtfTimerVisualStyle.CompactDotPill?TimerPx(14):7;
        Point previous=TagPerimeterPoint(path,cornerRadius,start);
        for(int i=1;i<=steps;i++)
        {
            double f=start+amount*i/steps;
            var next=TagPerimeterPoint(path,cornerRadius,f);
            if(next!=previous)
                context.DrawLine(stroke,previous.X,previous.Y,next.X,next.Y);
            previous=next;
        }
        // Tiny moving tip gives a clear sense of motion even at a glance.
        var tip=TagPerimeterPoint(path,cornerRadius,Math.Min(1.0,start+amount));
        context.DrawLine(headPen,tip.X-1,tip.Y,tip.X+1,tip.Y);
    }


    // The three combined timer styles use the same timer text and the same
    // subscription as the original separate timer; only their rendering differs.
    private static string CompactIntegratedTimer(string timer)
    {
        // Keep seconds: the reference explicitly shows countdowns like 04:47.
        string text=timer.StartsWith("NEXT ",StringComparison.Ordinal)?timer[5..]
            :timer.StartsWith("EST ",StringComparison.Ordinal)?timer[4..]
            :CompactTimerText(timer);
        if(text.Length==8 && text.StartsWith("00:",StringComparison.Ordinal))
            return text[3..];
        return text.Length>11?text[..11]:text;
    }

    private void DrawProgressBar(RenderContext context,Rectangle area,double elapsed,
        DrawingColor tint,bool hasProgress)
    {
        if(area.Width<5 || area.Height<2) return;
        context.FillRectangle(DrawingColor.FromArgb(105,55,91,80),area,2);
        if(!hasProgress) return;
        double portion=Math.Clamp(_timerProgressMode==HtfTimerProgressMode.Fill?elapsed:1.0-elapsed,0.0,1.0);
        int w=(int)Math.Round(area.Width*portion);
        if(w>0) context.FillRectangle(tint,new Rectangle(area.X,area.Y,Math.Min(w,area.Width),area.Height),2);
    }

    private void DrawCircularProgress(RenderContext context,Rectangle circle,double elapsed,
        DrawingColor tint,bool hasProgress)
    {
        if(circle.Width<12 || circle.Height<12) return;
        double portion=hasProgress
            ?Math.Clamp(_timerProgressMode==HtfTimerProgressMode.Fill?elapsed:1.0-elapsed,0.0,1.0)
            :0.0;
        double start=_timerProgressMode==HtfTimerProgressMode.Fill?0.0:elapsed;
        double cx=circle.X+circle.Width/2.0, cy=circle.Y+circle.Height/2.0;
        double rx=(circle.Width-2)/2.0,ry=(circle.Height-2)/2.0;
        var track=new RenderPen(DrawingColor.FromArgb(68,122,155,150),2f);
        var active=new RenderPen(tint,2.5f);
        const int steps=48;
        double lastX=0,lastY=0;
        for(int i=0;i<=steps;i++)
        {
            double a=2*Math.PI*i/steps-Math.PI/2;
            double px=cx+Math.Cos(a)*rx,py=cy+Math.Sin(a)*ry;
            if(i>0) context.DrawLine(track,(int)Math.Round(lastX),(int)Math.Round(lastY),(int)Math.Round(px),(int)Math.Round(py));
            lastX=px;lastY=py;
        }
        int activeSteps=(int)Math.Ceiling(steps*portion);
        for(int i=1;i<=activeSteps;i++)
        {
            double a=start+(double)(i-1)/steps,b=Math.Min(start+portion,start+(double)i/steps);
            double ax=cx+Math.Cos(2*Math.PI*a-Math.PI/2)*rx;
            double ay=cy+Math.Sin(2*Math.PI*a-Math.PI/2)*ry;
            double bx=cx+Math.Cos(2*Math.PI*b-Math.PI/2)*rx;
            double by=cy+Math.Sin(2*Math.PI*b-Math.PI/2)*ry;
            context.DrawLine(active,(int)Math.Round(ax),(int)Math.Round(ay),(int)Math.Round(bx),(int)Math.Round(by));
        }
    }

    // Width / height proportions follow the supplied three reference examples.
    // Combined: a broad capsule with TF, divider, remaining time and inner bar.
    // Ring: a clean ring around TF; countdown below. Minimal: no background.
    private int TimerTagWidth() => _timerVisualStyle switch
    {
        HtfTimerVisualStyle.CombinedPill => TimerPx(188),
        HtfTimerVisualStyle.CompactDotPill => TimerPx(90),
        HtfTimerVisualStyle.CircularRing => TimerPx(100),
        HtfTimerVisualStyle.MinimalBar => TimerPx(116),
        _ => 74
    };

    private int TimerTagHeight() => _timerVisualStyle switch
    {
        HtfTimerVisualStyle.CombinedPill => TimerPx(57),
        HtfTimerVisualStyle.CompactDotPill => TimerPx(33),
        HtfTimerVisualStyle.CircularRing => TimerPx(112),
        HtfTimerVisualStyle.MinimalBar => TimerPx(82),
        _ => 24
    };

    private static string FormatClock(TimeSpan remaining)
    {
        if(remaining<TimeSpan.Zero) return "00:00";
        if(remaining.TotalDays>=1) return $"{(int)remaining.TotalDays}d {remaining.Hours:00}:{remaining.Minutes:00}";
        if(remaining.TotalHours>=1) return $"{(int)remaining.TotalHours:00}:{remaining.Minutes:00}:{remaining.Seconds:00}";
        return $"{remaining.Minutes:00}:{remaining.Seconds:00}";
    }

    private void ClearLevelSelection()
    {
        _selectedGroupIndex = -1;
        _selectedBarTime = default;
        _selectedSnapshot = null;
        _candlePressed = false;
    }

    private CandleSnapshot? CurrentLevelCandle()
    {
        if (_selectedGroupIndex < 0 || _selectedGroupIndex >= _feeds.Length)
            return null;
        var feed = Volatile.Read(ref _feeds[_selectedGroupIndex]);
        var frame = feed == null ? null : Volatile.Read(ref feed.Frame);
        if (frame is not null)
        {
            foreach (var bar in frame.Bars)
                if (bar.Time == _selectedBarTime)
                    return bar; // A forming candle updates without changing the selection.
        }
        return _selectedSnapshot; // Preserve the selected candle if it leaves the 48-bar cache.
    }

    // Find the actual source candle on the ACTIVE chart. A one-hour high on a
    // 15-minute chart starts at the 15-minute candle that printed that high.
    // Never invent a pixel origin when the chart history or granularity cannot prove it.
    private bool TryFindSourceBar(CandleSnapshot selected,HtfSelection tf,string level,out int index)
    {
        index = -1;
        if(CurrentBar<=0) return false;
        DateTime begin=selected.Time;
        DateTime end=begin+TfDuration(tf);
        int from=Math.Max(0,FirstVisibleBarNumber);
        int until=Math.Min(CurrentBar-1,LastVisibleBarNumber);
        if(until<from) return false;
        // Rendering is a hot path: scan only visible source candles, capped at 2,500.
        from=Math.Max(from,until-2499);
        // Reject a chart that has coarser time bars than the chosen HTF candle.
        // Otherwise a coincidental High/Low could be attributed to the wrong bar.
        TimeSpan smallestStep=TimeSpan.MaxValue;
        int sampleFrom=Math.Max(0,from-2);
        int sampleTo=Math.Min(CurrentBar-1,Math.Min(from+30,until+2));
        DateTime previousTime=default;
        for(int sample=sampleFrom;sample<=sampleTo;sample++)
        {
            var time=GetCandle(sample).Time;
            if(previousTime!=default && time>previousTime)
                smallestStep=TimeSpan.FromTicks(Math.Min(smallestStep.Ticks,(time-previousTime).Ticks));
            previousTime=time;
        }
        if(smallestStep!=TimeSpan.MaxValue && smallestStep>TfDuration(tf)) return false;
        int first=-1, last=-1, hi=-1, lo=-1;
        for(int i=from;i<=until;i++)
        {
            var c=GetCandle(i);
            if(c.Time<begin) continue;
            if(c.Time>=end) break;
            if(first<0) first=i;
            last=i;
            if(hi<0 && c.High==selected.High) hi=i;
            if(lo<0 && c.Low==selected.Low) lo=i;
        }
        if(first<0 || last<0) return false;
        switch(level)
        {
            case "H": index=hi; break;
            case "L": index=lo; break;
            case "O": if(GetCandle(first).Open==selected.Open) index=first; break;
            case "C": if(GetCandle(last).Close==selected.Close) index=last; break;
        }
        return index>=0;
    }

    // Position after the selected HTF candle closes, centered in CHART pixels
    // between the last lower-TF bar in that candle and the next chart bar.
    // We require both real primary-chart bars and do not invent coordinates.
    private bool TryGetAfterCloseMidpoint(CandleSnapshot selected,HtfSelection tf,out int midpointX)
    {
        midpointX = 0;
        if(ChartInfo is null || CurrentBar<2) return false;
        DateTime begin = selected.Time;
        DateTime end = begin + TfDuration(tf);
        // Actual next HTF opening is more reliable than a nominal 4H/day/week
        // boundary (market sessions and holidays may shift candle times).
        if(_selectedGroupIndex>=0 && _selectedGroupIndex<_feeds.Length)
        {
            var feed=Volatile.Read(ref _feeds[_selectedGroupIndex]);
            var frame=feed is null ? null : Volatile.Read(ref feed.Frame);
            if(frame is not null)
            {
                for(int i=0;i<frame.Bars.Length-1;i++)
                {
                    if(frame.Bars[i].Time==begin && frame.Bars[i+1].Time>begin)
                    {
                        end=frame.Bars[i+1].Time;
                        break;
                    }
                }
            }
        }
        int from=Math.Max(0,FirstVisibleBarNumber);
        int until=Math.Min(CurrentBar-1,LastVisibleBarNumber);
        if(until<from) return false;
        from=Math.Max(from,until-2499);
        int lastInside=-1, firstAfter=-1;
        for(int i=from;i<=until;i++)
        {
            var candle=GetCandle(i);
            if(candle.Time>=begin && candle.Time<end) lastInside=i;
            else if(candle.Time>=end)
            {
                firstAfter=i;
                break;
            }
        }
        if(lastInside<0 || firstAfter<0) return false;
        int leftCenter=ChartInfo.GetXByBar(lastInside,false);
        int rightCenter=ChartInfo.GetXByBar(firstAfter,false);
        if(rightCenter<=leftCenter) return false;
        midpointX=leftCenter+(rightCenter-leftCenter)/2;
        return true;
    }

    private void DrawSelectedLevels(RenderContext context, Rectangle region,
        List<LayoutGroup> groups)
    {
        if (!_levelsMode || _selectedGroupIndex < 0 || ChartInfo?.PriceChartContainer is null)
            return;
        LayoutGroup? selectedGroup=null;
        foreach(var group in groups)
            if(group.Index==_selectedGroupIndex) { selectedGroup=group; break; }
        if(selectedGroup==null || !selectedGroup.Config.Enabled) return;
        var source=CurrentLevelCandle();
        if(source==null) return;
        var tf=selectedGroup.Config.Timeframe;
        var tfName=TfName(tf);
        int sharedOriginX=0;
        if(_levelOriginMode==HtfLevelOriginMode.AfterCloseMidpoint &&
           !TryGetAfterCloseMidpoint(source,tf,out sharedOriginX)) return;
        void DrawLevel(bool show,string name,decimal value,DrawingColor color)
        {
            if(!show) return;
            int x;
            if(_levelOriginMode==HtfLevelOriginMode.AfterCloseMidpoint)
            {
                x=sharedOriginX;
            }
            else
            {
                if(!TryFindSourceBar(source,tf,name,out var originBar)) return;
                x=ChartInfo.GetXByBar(originBar,name=="O");
            }
            int y=ChartInfo.PriceChartContainer.GetYByPrice(value,false);
            if(x<region.Left+3 || x>=region.Right-5 || y<region.Top+2 || y>region.Bottom-3) return;
            int right=Math.Min(region.Right-3,x+_levelLineLength);
            if(right<=x+2) return;
            var pen=new RenderPen(color,(float)_levelLineWidth);
            context.DrawLine(pen,x,y,right,y);
            context.FillRectangle(color,new Rectangle(x-3,y-3,6,6),3);
            if(_showLevelPriceLabels)
                context.DrawString($"{tfName} {name} {value:0.##}",_tinyFont,color,
                    Math.Max(region.Left+4,right-108),Math.Clamp(y-17,region.Top+3,region.Bottom-18));
        }
        DrawLevel(_showLevelHigh,"H",source.High,LevelHighColor);
        DrawLevel(_showLevelOpen,"O",source.Open,LevelOpenColor);
        DrawLevel(_showLevelLow,"L",source.Low,LevelLowColor);
        DrawLevel(_showLevelClose,"C",source.Close,LevelCloseColor);
    }

    protected override void OnRender(RenderContext context,DrawingLayouts layer)
    {
        _moveHandleRect=Rectangle.Empty;
        _resizeHandleRect=Rectangle.Empty;
        var tagZonesBuffer = new List<Rectangle>(6);
        var tfHitsBuffer = new List<(Rectangle Rect,HtfSelection Tf)>(12);
        var groupAreasBuffer = new List<(Rectangle Rect,int Index)>(6);
        _tfStripBounds=Rectangle.Empty;
        _hoverMinusRect=Rectangle.Empty;
        _hoverPlusRect=Rectangle.Empty;
        _hoverResizeRect=Rectangle.Empty;
        _hoverControlsKeepAliveRect=Rectangle.Empty;
        _hoverResizeKeepAliveRect=Rectangle.Empty;
        _candleHits = Array.Empty<CandleHit>();
        if(ChartInfo?.PriceChartContainer is null)
        {
            Volatile.Write(ref _hitMap,HitMap.Empty);
            return;
        }
        var region=ChartInfo.PriceChartContainer.Region;
        if(region.Width<120 || region.Height<130)
        {
            Volatile.Write(ref _hitMap,HitMap.Empty);
            return;
        }
        var now=MarketTime;
        var groups=new List<LayoutGroup>(6);
        for(int i=0;i<_configs.Length;i++)
        {
            var cfg=_configs[i]; if(!cfg.Enabled) continue;
            var feed=Volatile.Read(ref _feeds[i]);
            var frame=feed==null?null:Volatile.Read(ref feed.Frame);
            groups.Add(new LayoutGroup(i,cfg,frame,feed==null?"Waiting for feed":Volatile.Read(ref feed.Status)));
        }
        // The strip toggles subscriptions; active groups always reflow in TF order.
        groups.Sort((a,b)=>a.Config.Timeframe.CompareTo(b.Config.Timeframe));
        double globalScale=_layoutScalePercent/100.0;
        double densityWidth=_layoutDensity switch
        {
            HtfLayoutDensity.Compact => 0.82,
            HtfLayoutDensity.Tight => 0.65,
            _ => 1.0
        };
        double densitySpacing=_layoutDensity switch
        {
            HtfLayoutDensity.Compact => 0.52,
            HtfLayoutDensity.Tight => 0.23,
            _ => 1.0
        };
        // Separate two distinct spacing concerns:
        //   CandleGap: visual space between bars within a timeframe group.
        //   groupGap: visual space between consecutive timeframe groups.
        // Compact only affects the former, so enabling another TF never collapses
        // its group next to the previous one. Tight is an explicit opt-in for
        // users who really want groups to hug one another.
        int groupGap=_layoutDensity == HtfLayoutDensity.Tight
            ? Math.Max(2,(int)Math.Round(_groupGap*globalScale*0.18))
            : Math.Max(4,(int)Math.Round(Math.Max(_groupGap,_minTfGroupSeparation)*globalScale));
        bool anyEmas=_showEmaOverlay && (_showEma8 || _showEma24) && groups.Exists(g=>g.Config.ShowEmas);
        // The EMA price labels get a dedicated gutter; never overlay the next
        // TF's candles. When EMA is OFF the old chart layout is unchanged.
        if(anyEmas) groupGap=Math.Max(groupGap,EmaLegendWidth);
        if(_showBarTimers && _timerVisualStyle!=HtfTimerVisualStyle.Separate)
        {
            // The badge is centered over its candle group. Reserve room for
            // adjacent badge widths when compact candle groups are enabled.
            int badgeWidth=TimerTagWidth();
            groupGap=Math.Max(groupGap,Math.Max(52,badgeWidth-54));
        }
        foreach(var g in groups)
        {
            double local=globalScale*g.Config.ScalePercent/100.0;
            g.CandleWidth=Math.Max(8,(int)Math.Round(_candleWidth*local*densityWidth));
            g.CandleGap=Math.Max(_layoutDensity==HtfLayoutDensity.Tight?2:3,
                (int)Math.Round(_candleGap*local*densitySpacing));
        }
        int TotalWidth()
        {
            int total=Math.Max(0,groups.Count-1)*groupGap;
            foreach(var g in groups) total+=DenseGroupWidth(g.VisibleCount,g.CandleWidth,g.CandleGap);
            return total+(anyEmas?EmaLegendWidth:0);
        }
        int available=Math.Max(30,region.Width-_rightPadding-_shiftLeft-12);
        if(_autoFit && groups.Count>0 && TotalWidth()>available)
        {
            // Reserve the requested TF-group separation *before* shrinking candles.
            // Old behaviour scaled groupGap and candle dimensions together, which
            // reduced a visible 52-pixel separation to just 4px after selecting TFs.
            int gapsTotal=Math.Max(0,groups.Count-1)*groupGap;
            int barsTotal=Math.Max(1,TotalWidth()-gapsTotal);
            double ratio=Math.Min(1.0,(double)Math.Max(1,available-gapsTotal)/barsTotal);
            foreach(var g in groups)
            {
                g.CandleWidth=Math.Max(8,(int)Math.Floor(g.CandleWidth*ratio));
                g.CandleGap=Math.Max(_layoutDensity==HtfLayoutDensity.Tight?2:3,
                    (int)Math.Floor(g.CandleGap*ratio));
            }
            // If necessary, render fewer candles temporarily instead of silently
            // reducing the user's TF separation preference. Saved counts are intact.
            while(TotalWidth()>available)
            {
                LayoutGroup? longest=null;
                foreach(var g in groups)
                    if(g.VisibleCount>1 && (longest==null || g.VisibleCount>longest.VisibleCount)) longest=g;
                if(longest==null) break;
                longest.VisibleCount--;
            }
            // Extremely narrow panes may be too small even for ONE candle per TF.
            // Only in that case sacrifice separator pixels, and never go negative.
            if(TotalWidth()>available && groups.Count>1)
            {
                int barsWidth=TotalWidth()-(groups.Count-1)*groupGap;
                int fittedGap=(available-barsWidth)/(groups.Count-1);
                groupGap=Math.Max(2,Math.Min(groupGap,fittedGap));
            }
        }
        int totalWidth=TotalWidth();
        int baseX;
        bool chartAnchorMissing=false;
        if(_horizontalPlacement==HtfHorizontalPlacement.ChartAnchored)
        {
            int anchorBar=ResolveChartAnchorBar();
            chartAnchorMissing=anchorBar<0;
            baseX=chartAnchorMissing ? region.Right+region.Width+totalWidth
                : ChartInfo.GetXByBar(anchorBar,false)-_rightPadding-_shiftLeft-totalWidth;
        }
        else baseX=region.Right-_rightPadding-_shiftLeft-totalWidth;
        int minX=region.Left+2;
        int maxX=Math.Max(minX,region.Right-totalWidth-2);
        // The anchored mode MUST NOT clamp to the viewport: offscreen is expected.
        int x=_horizontalPlacement==HtfHorizontalPlacement.ChartAnchored
            ? baseX+_horizontalPosition
            : Math.Clamp(baseX+_horizontalPosition,minX,maxX);
        _positionBaseX=baseX;
        _positionRegionLeft=region.Left;
        _positionRegionRight=region.Right;
        _positionTotalWidth=totalWidth;
        int groupsLeft=x;
        foreach(var g in groups)
        {
            g.Left=x;
            g.Width=DenseGroupWidth(g.VisibleCount,g.CandleWidth,g.CandleGap);
            if(g.Frame is { } frame)
            {
                int total=frame.Bars.Length-(!_includeDeveloping && Forming(frame.Bars,g.Config.Timeframe,now)?1:0);
                g.ActuallyVisible=Math.Min(g.VisibleCount,Math.Max(0,total));
                g.Start=Math.Max(0,total-g.ActuallyVisible);
                if(g.ActuallyVisible>0)
                {
                    g.MinPrice=frame.Bars[g.Start].Low;
                    g.MaxPrice=frame.Bars[g.Start].High;
                    for(int i=g.Start+1;i<g.Start+g.ActuallyVisible;i++)
                    {
                        g.MinPrice=Math.Min(g.MinPrice,frame.Bars[i].Low);
                        g.MaxPrice=Math.Max(g.MaxPrice,frame.Bars[i].High);
                    }
                }
            }
            x+=g.Width+groupGap;
        }
        decimal min=decimal.MaxValue,max=decimal.MinValue;
        foreach(var g in groups)
        {
            if(g.ActuallyVisible==0) continue;
            min=Math.Min(min,g.MinPrice);
            max=Math.Max(max,g.MaxPrice);
        }
        if(min==decimal.MaxValue){min=0;max=1;}
        if(max<=min)max=min+1;
        int stripHeight=_showTfStrip?53:0;
        int top=region.Top+stripHeight+(_tagPlacement==HtfTagPlacement.FixedTop && _tagStyle!=HtfTagStyle.Hidden
            ? (_showBarTimers && _timerVisualStyle!=HtfTimerVisualStyle.Separate ? TimerTagHeight()+16 : 40) : 9);
        int headerHeight=(_showBarTimers && _timerVisualStyle==HtfTimerVisualStyle.Separate?17:0)+(_showOhlc?18:0);
        int frameTop=top+headerHeight+4;
        int bottom=region.Bottom-(_showTimes?29:9);
        if(bottom-frameTop<45)
        {
            _tfStripBounds=Rectangle.Empty;
            _iconRect=Rectangle.Empty;
            if(_showTfStrip) DrawTfStrip(context,region,groupsLeft,tfHitsBuffer);
            DrawFloatingUi(context,region);
            PublishHitMap(tagZonesBuffer,tfHitsBuffer,groupAreasBuffer);
            return;
        }
        foreach(var g in groups)
        {
            if(g.ActuallyVisible<=0) continue;
            int pyHigh=ChartInfo.PriceChartContainer.GetYByPrice(g.MaxPrice,false);
            int pyLow=ChartInfo.PriceChartContainer.GetYByPrice(g.MinPrice,false);
            int naturalHeight=Math.Abs(pyLow-pyHigh);
            g.LocalFocus=_scaling==HtfScaleMode.PerGroupFocus ||
                _scaling==HtfScaleMode.FitAllGroups ||
                (_scaling==HtfScaleMode.AutoReadable &&
                 (naturalHeight<110 || pyHigh<frameTop+3 || pyLow>bottom-3));
        }
        int PriceY(LayoutGroup g,decimal p)
        {
            if(_scaling==HtfScaleMode.PriceAligned ||
               (_scaling==HtfScaleMode.AutoReadable && !g.LocalFocus))
                return ChartInfo.PriceChartContainer.GetYByPrice(p,false);
            decimal low=_scaling==HtfScaleMode.FitAllGroups?min:g.MinPrice;
            decimal high=_scaling==HtfScaleMode.FitAllGroups?max:g.MaxPrice;
            if(high<=low) high=low+1;
            if(_scaling==HtfScaleMode.FitAllGroups)
                return frameTop+8+(int)Math.Round((double)((high-p)/(high-low))*Math.Max(1,bottom-frameTop-16));
            // Local focus maps a candle's true OHLC proportionally to a compact
            // readable band. The separate LOCAL badge prevents false price alignment.
            int bandHeight=Math.Max(16,Math.Min(170,bottom-frameTop-16));
            int centerMin=frameTop+bandHeight/2+4;
            int centerMax=Math.Max(centerMin,bottom-bandHeight/2-4);
            int center=Math.Clamp((ChartInfo.PriceChartContainer.GetYByPrice(g.MinPrice,false)+
                        ChartInfo.PriceChartContainer.GetYByPrice(g.MaxPrice,false))/2,
                        centerMin,centerMax);
            return center-bandHeight/2+(int)Math.Round((double)((high-p)/(high-low))*bandHeight);
        }
        // In chart-anchored mode no overlay is painted until the historical anchor exists.
        // The time chooser and floating settings remain accessible to switch modes.
        if(chartAnchorMissing)
        {
            if(_showTfStrip) DrawTfStrip(context,region,groupsLeft,tfHitsBuffer);
            DrawFloatingUi(context,region);
            PublishHitMap(tagZonesBuffer,tfHitsBuffer,groupAreasBuffer);
            return;
        }
        DrawSelectedLevels(context,region,groups); // Source is the actual candle on the active chart.
        var candleHitBuffer = new List<CandleHit>(36);
        var selectedPen = new RenderPen(DrawingColor.FromArgb(125, 103, 184, 195), 1f);
        var selectedTint = DrawingColor.FromArgb(32, 69, 162, 174);
        var bullColor=DC(_bull);
        var bearColor=DC(_bear);
        // The shared mode follows the typical ATAS Candles settings. Optional
        // separate up/down colors are applied only when expressly enabled.
        DrawingColor ResolveOutline(bool isUp,bool isWick)
        {
            if(_matchOutlineToBody) return isUp?bullColor:bearColor;
            if(_useSeparateOutlineColors)
                return DC(isWick ? (isUp?_bullWick:_bearWick) : (isUp?_bullBorder:_bearBorder));
            return DC(isWick?_sharedWickColor:_sharedBorderColor);
        }
        var bullWickColor=ResolveOutline(true,true);
        var bearWickColor=ResolveOutline(false,true);
        var bullWickPen=new RenderPen(bullWickColor,(float)_candleWickWidth);
        var bearWickPen=new RenderPen(bearWickColor,(float)_candleWickWidth);
        var bullFill=DrawingColor.FromArgb(255,bullColor.R,bullColor.G,bullColor.B);
        var bearFill=DrawingColor.FromArgb(255,bearColor.R,bearColor.G,bearColor.B);
        var bullBorderColor=ResolveOutline(true,false);
        var bearBorderColor=ResolveOutline(false,false);
        var bullBorder=new RenderPen(bullBorderColor,(float)_candleBorderWidth);
        var bearBorder=new RenderPen(bearBorderColor,(float)_candleBorderWidth);
        for(int j=0;j<groups.Count;j++)
        {
            var g=groups[j];
            // Do not draw or expose hit areas for groups scrolled off-chart.
            if(g.Left>=region.Right-3 || (long)g.Left+g.Width<=region.Left+2) continue;
            int right=Math.Min(region.Right-2,g.Left+g.Width);
            if(right<=g.Left)continue;
            var frameRect=new Rectangle(g.Left,frameTop,right-g.Left,Math.Max(1,bottom-frameTop));
            DrawGroupFrame(context,g,frameRect,j,groupGap,region,frameTop,bottom,p=>PriceY(g,p),g.CandleWidth,g.CandleGap);
            var tagRect=DrawTag(context,g,right,frameTop,bottom,p=>PriceY(g,p),now);
            g.TagRect=tagRect;
            if(g.LocalFocus && _tagStyle!=HtfTagStyle.Hidden)
                context.DrawString("LOCAL",_tinyFont,LevelHighColor,
                    g.Left+Math.Max(2,g.Width/2-17),Math.Min(bottom-12,Math.Max(frameTop+3,tagRect.Bottom+2)));
            groupAreasBuffer.Add((new Rectangle(g.Left-2,frameTop-1,g.Width+4,Math.Max(24,bottom-frameTop+1)),g.Index));
            // Include the badge in hover detection even when FixedTop puts
            // it above the candle group's rectangular price area.
            // Tag dragging remains independently available.
            if(!tagRect.IsEmpty)
            {
                tagZonesBuffer.Add(tagRect);
                groupAreasBuffer.Add((tagRect,g.Index));
            }
            int line=top;
            if(_showBarTimers && _timerVisualStyle==HtfTimerVisualStyle.Separate)
            {
                var timer=BarTimerText(g.Config.Timeframe,g.Frame,now);
                bool tinyTimer=_layoutDensity!=HtfLayoutDensity.Standard;
                if(tinyTimer) timer=CompactTimerText(timer);
                // Each TF uses its own independent EMA values; never the host chart EMA.
                var crossTint=TimerCrossTint(g.Frame);
                var timerTextColor=crossTint ?? White;
                var timerClockPen=crossTint.HasValue ? new RenderPen(crossTint.Value,1f) : _barClockPen;
                // Only the presentation is shortened; the BarTimerText calculation
                // and the existing once-per-second update frequency are unchanged.
                int clockX=g.Left+2,clockY=line+3;
                if(tinyTimer)
                {
                    // A short countdown fits inside its own compact TF group.
                    // Hide the clock glyph on exceptionally narrow groups.
                    int textWidth=timer.Length*6;
                    bool drawClock=g.Width>=textWidth+15;
                    int labelX=g.Left+Math.Max(2,(g.Width-textWidth-(drawClock?12:0))/2)+(drawClock?12:0);
                    if(drawClock)
                    {
                        clockX=labelX-12;
                        context.DrawEllipse(timerClockPen,new Rectangle(clockX,clockY,8,8));
                        context.DrawLine(timerClockPen,clockX+4,clockY+1,clockX+4,clockY+4);
                        context.DrawLine(timerClockPen,clockX+4,clockY+4,clockX+6,clockY+5);
                    }
                    context.DrawString(timer,_tinyFont,timerTextColor,labelX,line+1);
                }
                else
                {
                    context.DrawEllipse(timerClockPen,new Rectangle(clockX,clockY,9,9));
                    context.DrawLine(timerClockPen,clockX+4,clockY+2,clockX+4,clockY+5);
                    context.DrawLine(timerClockPen,clockX+4,clockY+5,clockX+6,clockY+6);
                    context.DrawString(timer,_smallFont,timerTextColor,g.Left+17,line);
                }
                line+=17;
            }
            if(_showOhlc && g.Frame?.Bars.Length is >0)
            {
                var last=g.Frame.Bars[^1];
                context.DrawString($"O {last.Open:0.##}  C {last.Close:0.##}",_tinyFont,Muted,g.Left+3,line);
            }
            if(g.Frame is not { } frame || g.ActuallyVisible==0)
            {
                var msg=g.Status;
                if(!string.IsNullOrWhiteSpace(msg))
                    context.DrawString(msg,_tinyFont,Muted,g.Left+4,frameTop+16);
                continue;
            }
            int width=g.CandleWidth,gap=g.CandleGap;
            int innerWidth=g.VisibleCount*(width+gap)-gap;
            int firstX=g.Left+Math.Max(6,(g.Width-innerWidth)/2)
                +Math.Max(0,g.VisibleCount-g.ActuallyVisible)*(width+gap);
            for(int i=0;i<g.ActuallyVisible;i++)
            {
                int barIndex=g.Start+i;
                var bar=frame.Bars[barIndex];
                int cx=firstX+i*(width+gap)+width/2;
                if(cx-width/2>right || cx+width/2<region.Left)continue;
                int yHi=PriceY(g,bar.High), yLo=PriceY(g,bar.Low);
                if((yHi>bottom && yLo>bottom)||(yHi<frameTop && yLo<frameTop))continue;
                int yOpen=PriceY(g,bar.Open),yClose=PriceY(g,bar.Close);
                var isUp=bar.Close>=bar.Open;
                int bodyTop=Math.Clamp(Math.Min(yOpen,yClose),frameTop,bottom);
                int bodyBottom=Math.Clamp(Math.Max(yOpen,yClose),frameTop,bottom);
                int bodyHeight=Math.Max(3,Math.Min(bottom-bodyTop,Math.Max(3,bodyBottom-bodyTop)));
                int bodyWidth=Math.Max(4,width-6);
                var wickPen=isUp?bullWickPen:bearWickPen;
                int clippedHi=Math.Clamp(yHi,frameTop,bottom);
                int clippedLo=Math.Clamp(yLo,frameTop,bottom);
                if(clippedHi < bodyTop)
                    context.DrawLine(wickPen,cx,clippedHi,cx,bodyTop);
                if(clippedLo > bodyBottom)
                    context.DrawLine(wickPen,cx,bodyBottom,cx,clippedLo);
                if(bodyHeight>0)
                {
                    var rect=new Rectangle(cx-bodyWidth/2,bodyTop,bodyWidth,bodyHeight);
                    context.FillRectangle(isUp?bullFill:bearFill,rect);
                    if(_drawCandleBorder) context.DrawRectangle(isUp?bullBorder:bearBorder,rect);
                }
                if (_levelsMode)
                {
                    int hitTop = Math.Max(frameTop, Math.Min(yHi, yLo)-7);
                    int hitBottom = Math.Min(bottom, Math.Max(yHi, yLo)+7);
                    if (hitBottom >= hitTop)
                    {
                        int hitWidth = Math.Max(width+8, 18);
                        var hitRect = new Rectangle(cx-hitWidth/2, hitTop, hitWidth, Math.Max(8, hitBottom-hitTop+1));
                        candleHitBuffer.Add(new CandleHit(g.Index, bar.Time, bar, hitRect));
                    }
                    if (_selectedGroupIndex == g.Index && _selectedBarTime == bar.Time)
                    {
                        // Restrict selection to the body only, not the full High/Low
                        // wick span. A muted tint/1px border avoids the old white box.
                        int highlightTop=Math.Max(frameTop,bodyTop-3);
                        int highlightBottom=Math.Min(bottom,bodyTop+bodyHeight+3);
                        var outline=new Rectangle(cx-bodyWidth/2-3,highlightTop,
                            bodyWidth+6,Math.Max(4,highlightBottom-highlightTop));
                        if(_selectedCandleStyle!=HtfSelectedCandleStyle.ThinOutlineOnly)
                            context.FillRectangle(selectedTint,outline,3);
                        if(_selectedCandleStyle!=HtfSelectedCandleStyle.SoftTintOnly)
                            context.DrawRectangle(selectedPen,outline,3);
                    }
                }
                if(_showTimes && (width+gap>=41 || i==g.ActuallyVisible-1))
                {
                    var shown=bar.Time+(InstrumentInfo?.TimeZoneOffset??TimeSpan.Zero);
                    context.DrawString(shown.ToString(g.Config.Timeframe is HtfSelection.D1 or HtfSelection.W1?"dd/MM":"HH:mm"),
                        _tinyFont,Muted,cx-14,region.Bottom-21);
                }
            }
            if(anyEmas && g.Config.ShowEmas)
                DrawEmaOverlay(context,g,frameTop,bottom,p=>PriceY(g,p),region);
        }
        // Dedicated small drag grip also works when TF tags are hidden.
        if(_showMoveHandle && groups.Count>0 && groupsLeft<region.Right-60 &&
            (long)groupsLeft+totalWidth>region.Left+3)
        {
            // Stable, generous hit area. Only a tiny translucent ghost chip is drawn.
            // It remains anchored during hover and has no separate lock control.
            int hx=Math.Clamp(groupsLeft+6,region.Left+3,Math.Max(region.Left+3,region.Right-65));
            int hy=Math.Clamp(frameTop+6,region.Top+4,Math.Max(region.Top+4,region.Bottom-31));
            _moveHandleRect=new Rectangle(hx,hy,62,26);
            var active=_moveHovered || _positionPressed;
            var edge=new RenderPen(DrawingColor.FromArgb(active?110:33,140,171,191),1f);
            var fill=DrawingColor.FromArgb(active?42:8,15,26,35);
            var labelColor=DrawingColor.FromArgb(active?205:66,190,210,225);
            var ghostChip=new Rectangle(hx+6,hy+3,50,20);
            context.DrawFillRectangle(edge,fill,ghostChip,6);
            context.DrawString("MOVE",_tinyFont,labelColor,ghostChip.Left+8,ghostChip.Top+3);
        }
        if (_showResizeHandle && groups.Count>0 && groupsLeft<region.Right-3 &&
            (long)groupsLeft+totalWidth>region.Left+3)
        {
            int rx=Math.Clamp(groupsLeft+totalWidth-61,region.Left+2,Math.Max(region.Left+2,region.Right-62));
            int ry=Math.Clamp(region.Top+3,region.Top+2,region.Bottom-26);
            _resizeHandleRect=new Rectangle(rx,ry,60,22);
            context.DrawFillRectangle(_menuPen,PanelFill,_resizeHandleRect,6);
            context.DrawString("SIZE",_tinyFont,Cyan,rx+10,ry+5);
        }
        _candleHits = candleHitBuffer.ToArray();
        if(_hoverDragHint && _hoverGroup>=0)
        {
            foreach(var g in groups)
            {
                if(g.Index!=_hoverGroup) continue;
                DrawHoverControls(context,g,frameTop,bottom,region);
                break;
            }
        }
        if(_showTfStrip) DrawTfStrip(context,region,groupsLeft,tfHitsBuffer);
        DrawFloatingUi(context,region);
        PublishHitMap(tagZonesBuffer,tfHitsBuffer,groupAreasBuffer);
    }

    private void PublishHitMap(List<Rectangle> tags,
        List<(Rectangle Rect,HtfSelection Tf)> tfHits,
        List<(Rectangle Rect,int Index)> groupAreas)
    {
        var tagArray=tags.ToArray();
        var tfArray=tfHits.ToArray();
        var groupArray=groupAreas.ToArray();
        var candleHits=Volatile.Read(ref _candleHits);
        // Publish a complete, immutable hit map after the frame is finished.
        var map=new HitMap(_iconRect,_menuRect,_tfStripBounds,_moveHandleRect,
            _resizeHandleRect,_hoverMinusRect,_hoverPlusRect,_hoverResizeRect,
            _hoverControlsKeepAliveRect,_hoverResizeKeepAliveRect,
            tagArray,tfArray,groupArray,candleHits);
        Volatile.Write(ref _hitMap,map);
    }

    private void DrawTfStrip(RenderContext context,Rectangle region,int groupsLeft,
        List<(Rectangle Rect,HtfSelection Tf)> tfHitsBuffer)
    {
        // The SET control is a single end-cap beside the two-row timeframe chooser.
        // No detached/floating icon is rendered anywhere in the chart.
        const int chipW=42,chipH=19,gap=3,perRow=6,settingsGap=8,settingsW=39;
        var values=Enum.GetValues<HtfSelection>();
        int stripW=perRow*(chipW+gap)-gap;
        int fullW=stripW+(_showChooserSettings?settingsGap+settingsW:0);
        int sx=Math.Clamp(groupsLeft,region.Left+4,Math.Max(region.Left+4,region.Right-fullW-4));
        int sy=region.Top+4;
        // Include the connecting whitespace, so hover does not disappear while
        // moving from the last TF chip onto the adjacent settings button.
        _tfStripBounds=new Rectangle(sx-4,sy-4,fullW+8,50);
        double opacity=_menuOpen?1.0:GetChooserOpacity();
        bool drawChips=opacity>0.001;
        var activeBorder=new RenderPen(WithOpacity(DrawingColor.FromArgb(180,0,218,255),opacity),1f);
        var idleBorder=new RenderPen(WithOpacity(DrawingColor.FromArgb(120,128,155,173),opacity),1f);
        var activeFill=WithOpacity(DrawingColor.FromArgb(165,18,46,60),opacity);
        var idleFill=WithOpacity(DrawingColor.FromArgb(95,15,24,35),opacity);
        var activeText=WithOpacity(Cyan,opacity);
        var idleText=WithOpacity(White,opacity);
        for(int i=0;i<values.Length;i++)
        {
            var tf=values[i];
            var rect=new Rectangle(sx+(i%perRow)*(chipW+gap),sy+(i/perRow)*23,chipW,chipH);
            bool active=HasVisibleTf(tf);
            if(drawChips)
            {
                context.DrawFillRectangle(active?activeBorder:idleBorder,active?activeFill:idleFill,rect,6);
                string name=TfName(tf);
                context.DrawString(name,_tinyFont,active?activeText:idleText,
                    rect.Left+Math.Max(4,(chipW-name.Length*6)/2),rect.Top+4);
            }
            tfHitsBuffer.Add((rect,tf));
        }
        _iconRect=Rectangle.Empty;
        if(_showChooserSettings)
        {
            _iconRect=new Rectangle(sx+stripW+settingsGap,sy+5,settingsW,32);
            if(drawChips)
            {
                var edge=_menuOpen?activeBorder:idleBorder;
                var fill=_menuOpen?activeFill:idleFill;
                context.DrawFillRectangle(edge,fill,_iconRect,10);
                context.DrawString("SET",_smallFont,_menuOpen?activeText:idleText,
                    _iconRect.X+8,_iconRect.Y+8);
            }
        }
    }

    private void DrawHoverControls(RenderContext context,LayoutGroup group,int frameTop,int bottom,Rectangle region)
    {
        // Edit controls live directly below the TF badge, not in a fixed
        // position at the top of the full-height group. When the badge follows
        // the group's price high, its controls follow the badge as well.
        // Hit areas stay larger than the visible controls, including on the
        // rightmost TF and while moving between the badge and the buttons.
        const int barWidth=86;
        const int barHeight=22;
        var badge=group.TagRect;
        int centerX=badge.IsEmpty ? group.Left+group.Width/2 : badge.Left+badge.Width/2;
        int naturalY=badge.IsEmpty ? frameTop+4 : badge.Bottom+5;
        // Only use an above-badge fallback if below would be off-screen.
        int y=naturalY;
        if(y+barHeight+4>region.Bottom && !badge.IsEmpty)
            y=badge.Top-barHeight-5;
        y=Math.Clamp(y,region.Top+3,Math.Max(region.Top+3,region.Bottom-barHeight-4));
        int controlLeft=Math.Clamp(centerX-barWidth/2,region.Left+4,
            Math.Max(region.Left+4,region.Right-barWidth-4));
        var barRect=new Rectangle(controlLeft,y,barWidth,barHeight);
        _hoverMinusRect=new Rectangle(controlLeft-3,y-5,31,32);
        _hoverPlusRect=new Rectangle(controlLeft+58,y-5,31,32);
        // Include the gap between the badge and controls in the keep-alive
        // corridor so that hover doesn't vanish while approaching + or -.
        var safeCorridor=badge.IsEmpty ? barRect : Rectangle.Union(badge,barRect);
        safeCorridor.Inflate(12,10);
        _hoverControlsKeepAliveRect=safeCorridor;
        context.DrawFillRectangle(_mutedPen,DrawingColor.FromArgb(170,21,32,46),barRect,5);
        context.DrawString("-",_smallFont,White,controlLeft+10,y+2);
        context.DrawString(group.Config.Count.ToString(),_tinyFont,White,
            controlLeft+(group.Config.Count>=10?35:38),y+5);
        context.DrawString("+",_smallFont,Cyan,controlLeft+69,y+2);
        // Tiny resize grip; use a larger invisible interaction target.
        int gripX=Math.Clamp(group.Left+group.Width-14,region.Left+11,region.Right-12);
        int gripY=Math.Clamp(bottom-15,region.Top+11,region.Bottom-12);
        _hoverResizeRect=new Rectangle(gripX-11,gripY-11,24,24);
        _hoverResizeKeepAliveRect=new Rectangle(gripX-23,gripY-23,48,48);
        context.DrawLine(_mutedPen,gripX+2,gripY-4,gripX-4,gripY+2);
        context.DrawLine(_mutedPen,gripX+5,gripY-4,gripX-4,gripY+5);
    }

    private void DrawEmaOverlay(RenderContext context,LayoutGroup group,int frameTop,int bottom,
        Func<decimal,int> priceY,Rectangle region)
    {
        if(group.Frame is not { } frame) return;
        var ema=frame.Emas;
        bool live=ema.Developing && _emaUseDeveloping;
        decimal? v8=live?ema.Live8:ema.Closed8;
        decimal? v24=live?ema.Live24:ema.Closed24;
        bool can8=_showEma8 && v8.HasValue && (_allowProvisionalEmas||ema.ClosedBars>=Ema8WarmupBars);
        bool can24=_showEma24 && v24.HasValue && (_allowProvisionalEmas||ema.ClosedBars>=Ema24WarmupBars);
        if(!can8 && !can24)
        {
            int statusX=group.Left+group.Width+6;
            if(statusX<region.Right-38)
            {
                int needed=(_showEma8 && !ema.Closed8.HasValue)?8:
                    (_showEma24 && !ema.Closed24.HasValue)?24:0;
                context.DrawString(needed>0?$"EMA: {ema.ClosedBars}/{needed} HTF bars":"EMA: history limited",
                    _tinyFont,Muted,statusX,Math.Min(bottom-13,frameTop+19));
            }
            return;
        }
        int x=group.Left+group.Width+6;
        int right=Math.Min(region.Right-3,x+EmaLegendWidth-7);
        if(x>=right-12) return;
        int tickEnd=Math.Min(right,x+21);
        int labelX=tickEnd+5;

        // Critical price-integrity rule: a numeric EMA label must be attached
        // to its marker at the Y coordinate of the EMA PRICE. Previous releases
        // drew values next to the TF heading in NearTfTag mode; they appeared at
        // an unrelated level despite the true-price ticks being correct.
        // Use the same price transform as the HTF candles. With the default
        // PriceAligned scaling this is the native ATAS chart price axis.
        int y8=can8?priceY(v8!.Value):-99999;
        int y24=can24?priceY(v24!.Value):-99999;
        int labelY8=y8-7,labelY24=y24-7;
        // Collision handling moves only the TEXT, never the price tick. A thin
        // connector remains visible from each exact-price tick to its label.
        if(can8 && can24 && Math.Abs(labelY8-labelY24)<16)
        {
            if(y8<=y24)labelY24=labelY8+17;
            else labelY8=labelY24+17;
        }

        // v3.4.11: Never draw a second EMA legend beside the TF timer/title.
        // The only EMA labels and markers are drawn at their real price Y below.
        // EmaPlacement remains as a hidden legacy property for chart preset compatibility.
        int chartTop=region.Top+2;
        int chartBottom=region.Bottom-16;
        void DrawOne(decimal value,int valueY,int textY,string title,DrawingColor paint,bool reliable,int lineIndex)
        {
            var pen=new RenderPen(paint,2f);
            string label=(reliable?"":"~")+title;
            // Price formatting changes text only. Marker placement uses the
            // original unrounded decimal EMA from the subscribed timeframe.
            if(_showEmaPrice)label+=" "+value.ToString("#,0",CultureInfo.InvariantCulture);
            if(valueY<chartTop || valueY>chartBottom)
            {
                if(_emaMarkerStyle==HtfEmaMarkerStyle.LineOnly)return;
                int edgeY=valueY<chartTop?chartTop+lineIndex*14:chartBottom-14+lineIndex*14;
                context.DrawString(label+(valueY<chartTop?" ↑":" ↓"),_tinyFont,paint,labelX,
                    Math.Clamp(edgeY,chartTop,chartBottom));
                return;
            }
            // The line/dot is always at the exact Y returned by ATAS for this
            // price, independent of label spacing, font size and TF tag position.
            if(_emaMarkerStyle==HtfEmaMarkerStyle.DotAndLabel)
            {
                context.DrawEllipse(new RenderPen(paint,2f),new Rectangle(x+6,valueY-4,8,8));
            }
            else
            {
                context.DrawLine(pen,x,valueY,tickEnd,valueY);
                if(_emaMarkerStyle==HtfEmaMarkerStyle.LineAndLabel)
                    context.DrawEllipse(new RenderPen(paint,1f),new Rectangle(tickEnd-5,valueY-3,6,6));
            }
            if(_emaMarkerStyle==HtfEmaMarkerStyle.LineOnly)return;
            textY=Math.Clamp(textY,chartTop,chartBottom);
            if(Math.Abs(textY+7-valueY)>2)
                context.DrawLine(new RenderPen(DrawingColor.FromArgb(180,paint.R,paint.G,paint.B),1f),
                    tickEnd,valueY,labelX-2,textY+7);
            context.DrawString(label,_tinyFont,paint,labelX,textY);
        }
        if(can8)DrawOne(v8!.Value,y8,labelY8,"8EMA",Ema8Paint,ema.ClosedBars>=Ema8WarmupBars,0);
        if(can24)DrawOne(v24!.Value,y24,labelY24,"24EMA",Ema24Paint,ema.ClosedBars>=Ema24WarmupBars,1);
    }

    private void DrawGroupFrame(RenderContext context,LayoutGroup group,Rectangle rect,int index,int gap,Rectangle region,int frameTop,int bottom,Func<decimal,int> priceY,int candleWidth,int candleGap)
    {
        // Background fill is independent of separator/frame visibility.
        // OFF hides only the tint, leaving candle bodies, tags and frames unchanged.
        if (_showBackground && _opacity>0)
        {
            var bg = DrawingColor.FromArgb(_opacity,12,45,91);
            if(_backgroundMode == HtfBackgroundMode.FullGroup)
            {
                context.FillRectangle(bg,rect,11);
            }
            else if(group.Frame is { } frame && group.ActuallyVisible>0)
            {
                int innerWidth=group.VisibleCount*(candleWidth+candleGap)-candleGap;
                int firstX=group.Left+Math.Max(6,(group.Width-innerWidth)/2)
                    +Math.Max(0,group.VisibleCount-group.ActuallyVisible)*(candleWidth+candleGap);
                int left=Math.Max(rect.Left, firstX-6);
                int right=Math.Min(rect.Right, firstX + (group.ActuallyVisible-1)*(candleWidth+candleGap) + candleWidth + 6);
                decimal localMin=decimal.MaxValue, localMax=decimal.MinValue;
                for(int i=group.Start;i<group.Start+group.ActuallyVisible;i++)
                {
                    localMin=Math.Min(localMin,frame.Bars[i].Low);
                    localMax=Math.Max(localMax,frame.Bars[i].High);
                }
                if(localMin!=decimal.MaxValue && localMax!=decimal.MinValue)
                {
                    int top=Math.Clamp(priceY(localMax)-8, frameTop, bottom);
                    int btm=Math.Clamp(priceY(localMin)+8, frameTop, bottom);
                    if(btm < top) (top,btm)=(btm,top);
                    var compact=new Rectangle(left, top, Math.Max(1,right-left), Math.Max(1,btm-top));
                    context.FillRectangle(bg,compact,8);
                }
            }
        }
        if(_separationStyle is HtfSeparationStyle.DashedFrames or HtfSeparationStyle.SolidFrames)
        {
            if(_separationStyle==HtfSeparationStyle.SolidFrames)
                context.DrawRectangle(_framePen,rect,11);
            else DashedFrame(context,rect,_framePen);
        }
        else if(_separationStyle==HtfSeparationStyle.VerticalLines && index>0)
        {
            int sx=group.Left-gap/2;
            context.DrawLine(_mutedPen,sx,region.Top+30,sx,region.Bottom-9);
        }
        else if((_separationStyle.ToString()=="DottedLines" || _separationStyle.ToString()=="DashedLines") && index>0)
        {
            int sx=group.Left-gap/2;
            bool dotted = _separationStyle.ToString()=="DottedLines";
            int step = dotted ? 8 : 14;
            int seg = dotted ? 2 : 7;
            for(int y=region.Top+30;y<region.Bottom-9;y+=step)
                context.DrawLine(_mutedPen,sx,y,sx,Math.Min(region.Bottom-9,y+seg));
        }
    }

    private static void DashedFrame(RenderContext context,Rectangle rect,RenderPen pen)
    {
        int x1=rect.Left,x2=rect.Right,y1=rect.Top,y2=rect.Bottom;
        const int dash=9,step=15,inset=8;
        for(int x=x1+inset;x<x2-inset;x+=step)
        {
            context.DrawLine(pen,x,y1,Math.Min(x+dash,x2-inset),y1);
            context.DrawLine(pen,x,y2,Math.Min(x+dash,x2-inset),y2);
        }
        for(int y=y1+inset;y<y2-inset;y+=step)
        {
            context.DrawLine(pen,x1,y,x1,Math.Min(y+dash,y2-inset));
            context.DrawLine(pen,x2,y,x2,Math.Min(y+dash,y2-inset));
        }
        // Short corner strokes give a rounded impression while preserving dashed edges.
        context.DrawLine(pen,x1+4,y1+2,x1+inset,y1);
        context.DrawLine(pen,x2-inset,y1,x2-3,y1+3);
        context.DrawLine(pen,x1+3,y2-3,x1+inset,y2);
        context.DrawLine(pen,x2-inset,y2,x2-3,y2-3);
    }

    private Rectangle DrawTag(RenderContext context,LayoutGroup group,int right,int frameTop,int bottom,Func<decimal,int> priceY,DateTime now)
    {
        bool combined=_showBarTimers && _timerVisualStyle!=HtfTimerVisualStyle.Separate;
        if(_tagStyle==HtfTagStyle.Hidden && !combined) return Rectangle.Empty;
        string name=TfName(group.Config.Timeframe);
        int w=combined?TimerTagWidth():Math.Min(74,Math.Max(38,name.Length*11+12));
        int h=combined?TimerTagHeight():(_tagStyle==HtfTagStyle.TextOnly?20:24);
        int x=group.Left+(group.Width-w)/2;
        if(combined && ChartInfo?.PriceChartContainer is { } container)
        {
            var viewport=container.Region;
            x=Math.Clamp(x,viewport.Left+3,Math.Max(viewport.Left+3,viewport.Right-w-3));
        }
        if(!combined)
        {
            x=Math.Max(group.Left,x);
            if(x+w>right)w=Math.Max(16,right-x);
        }
        int y;
        if(_tagPlacement==HtfTagPlacement.FixedTop)
        {
            y=Math.Max(4,frameTop-h-16);
        }
        else
        {
            y=frameTop+4;
            if(group.Frame is { } frame && group.ActuallyVisible>0)
            {
                decimal anchor=decimal.MinValue;
                for(int i=group.Start;i<group.Start+group.ActuallyVisible;i++)
                    anchor=Math.Max(anchor,frame.Bars[i].High);
                if(anchor==decimal.MinValue)anchor=frame.Bars[^1].Close;
                y=Math.Clamp(priceY(anchor)-h-12,frameTop+2,Math.Max(frameTop+2,bottom-h-2));
            }
        }
        if(!combined)
        {
            if(_tagStyle==HtfTagStyle.TextOnly)
            {
                context.DrawString(name,_smallFont,White,x+Math.Max(0,(w-name.Length*7)/2),y+2);
                return new Rectangle(x,y,w,h);
            }
            var badgeFill=DrawingColor.FromArgb(228,50,54,60);
            var borderColor=_tagStyle==HtfTagStyle.RoundedBadge
                ?DrawingColor.FromArgb(165,152,163,176)
                :DrawingColor.FromArgb(120,140,150,165);
            var badgePen=new RenderPen(borderColor,1f);
            var badge=new Rectangle(x,y,w,h);
            context.DrawFillRectangle(badgePen,badgeFill,badge,_tagStyle==HtfTagStyle.RoundedBadge?6:4);
            if(_showTagCountdown && TryTagCountdownProgress(group.Config.Timeframe,group.Frame,now,
                out double elapsed, out bool estimated))
                DrawTagCountdown(context,badge,elapsed,estimated,TimerCrossTint(group.Frame));
            context.DrawString(name,_smallFont,White,x+Math.Max(1,(w-name.Length*7)/2),y+4);
            return new Rectangle(x,y,w,Math.Max(h,26));
        }
        var accent=TimerCrossTint(group.Frame)??DrawingColor.FromArgb(77,184,152);
        var neutralFill=DrawingColor.FromArgb(221,18,27,27);
        var neutralRim=new RenderPen(DrawingColor.FromArgb(120,58,102,88),1.1f);
        var lightText=DrawingColor.FromArgb(238,234,245,241);
        var secondaryText=DrawingColor.FromArgb(211,157,198,183);
        string timer=CompactIntegratedTimer(BarTimerText(group.Config.Timeframe,group.Frame,now));
        double progress=0;
        bool estimatedProgress=false;
        bool valid=_showTagCountdown && TryTagCountdownProgress(group.Config.Timeframe,group.Frame,now,
            out progress, out estimatedProgress);
        // Hide inaccurate color fills for stale feeds. The quiet track remains.
        if(estimatedProgress)
            accent=DrawingColor.FromArgb(164,accent.R,accent.G,accent.B);
        // Geometry is scaled at render time, not the price axis or candle bodies.
        // Defaults to a 50-px ring (rather than the previous 77-px circle).
        if(_timerVisualStyle==HtfTimerVisualStyle.CompactDotPill)
        {
            var chip=new Rectangle(x,y,w,h);
            context.DrawFillRectangle(neutralRim,neutralFill,chip,Math.Max(6,h/2));
            int dotSize=Math.Max(4,TimerPx(7));
            context.FillRectangle(accent,new Rectangle(x+TimerPx(12),y+(h-dotSize)/2,dotSize,dotSize),dotSize/2);
            context.DrawString(name,TimerTfFont,lightText,x+TimerPx(30),y+TimerPx(7));
            if(valid) DrawTagCountdown(context,chip,progress,estimatedProgress,TimerCrossTint(group.Frame));
        }
        else if(_timerVisualStyle==HtfTimerVisualStyle.CombinedPill)
        {
            var chip=new Rectangle(x,y,w,h);
            context.DrawFillRectangle(neutralRim,neutralFill,chip,Math.Max(8,h/2));
            int dotSize=Math.Max(5,TimerPx(9));
            context.FillRectangle(accent,new Rectangle(x+TimerPx(19),y+TimerPx(23),dotSize,dotSize),dotSize/2);
            context.DrawString(name,TimerTfFont,lightText,x+TimerPx(38),y+TimerPx(13));
            int separator=x+TimerPx(94);
            context.DrawLine(new RenderPen(DrawingColor.FromArgb(120,94,120,109),1.2f),
                separator,y+TimerPx(13),separator,y+TimerPx(39));
            context.DrawString(timer,TimerDigitsFont,secondaryText,x+TimerPx(109),y+TimerPx(15));
            DrawProgressBar(context,new Rectangle(x+TimerPx(24),y+h-TimerPx(9),
                w-TimerPx(48),Math.Max(2,TimerPx(4))),progress,accent,valid);
        }
        else if(_timerVisualStyle==HtfTimerVisualStyle.CircularRing)
        {
            int diameter=Math.Min(w-6,TimerPx(77));
            var circle=new Rectangle(x+(w-diameter)/2,y+1,diameter,diameter);
            DrawCircularProgress(context,circle,progress,accent,valid);
            int tfCharWidth=_timerSizePercent<=80?8:13;
            int digitsCharWidth=_timerSizePercent<=80?6:9;
            context.DrawString(name,TimerTfFont,lightText,
                x+Math.Max(1,(w-name.Length*tfCharWidth)/2),y+(diameter-_timerSizePercent/5)/2);
            context.DrawString(timer,TimerDigitsFont,secondaryText,
                x+Math.Max(1,(w-timer.Length*digitsCharWidth)/2),y+diameter+TimerPx(11));
        }
        else // MinimalBar: compact type with no frame, plus slim progress.
        {
            int tfCharWidth=_timerSizePercent<=80?8:13;
            int digitsCharWidth=_timerSizePercent<=80?6:9;
            context.DrawString(name,TimerTfFont,lightText,
                x+Math.Max(1,(w-name.Length*tfCharWidth)/2),y+TimerPx(2));
            context.DrawString(timer,TimerDigitsFont,secondaryText,
                x+Math.Max(1,(w-timer.Length*digitsCharWidth)/2),y+TimerPx(35));
            DrawProgressBar(context,new Rectangle(x+TimerPx(20),y+h-TimerPx(6),
                w-TimerPx(40),Math.Max(2,TimerPx(4))),progress,accent,valid);
        }
        return new Rectangle(x,y,w,h);
    }

    // The popup is anchored to SET at the end of the TF chooser.
    private void DrawFloatingUi(RenderContext context,Rectangle chart)
    {
        if(!_menuOpen || _iconRect.IsEmpty || !_showChooserSettings || !_showTfStrip)
        {
            _menuRect=Rectangle.Empty;
            return;
        }
        int menuW=330,menuH=_levelsSettingsPage?390:(_candlesSettingsPage?545:(_emaSettingsPage?559:690));
        int px=Math.Min(_iconRect.Left,chart.Right-menuW-5);
        int py=_iconRect.Bottom+6;
        if(py+menuH>chart.Bottom)py=_iconRect.Top-menuH-6;
        px=Math.Max(chart.Left+5,px);
        py=Math.Clamp(py,chart.Top+3,Math.Max(chart.Top+3,chart.Bottom-menuH-3));
        menuH=Math.Min(menuH,chart.Bottom-py-3);
        _menuRect=new Rectangle(px,py,menuW,menuH);
        context.DrawFillRectangle(_menuPen,PanelFill,_menuRect,12);
        context.DrawString("HTF SIDE",_smallFont,White,px+10,py+11);
        context.DrawString("DISPLAY",_tinyFont,(!_levelsSettingsPage && !_candlesSettingsPage && !_emaSettingsPage)?Cyan:Muted,px+89,py+13);
        context.DrawString("LEVELS",_tinyFont,_levelsSettingsPage?Cyan:Muted,px+154,py+13);
        context.DrawString("EMA",_tinyFont,_emaSettingsPage?Cyan:Muted,px+211,py+13);
        context.DrawString("CANDLES",_tinyFont,_candlesSettingsPage?Cyan:Muted,px+246,py+13);
        // The X closes this panel. The SET chip remains beside the chooser.
        context.DrawString("X",_regularFont,Muted,px+menuW-22,py+9);
        if (_levelsSettingsPage)
        {
            DrawLevelsSettings(context, px, py);
            return;
        }
        if (_candlesSettingsPage)
        {
            DrawCandlesSettings(context,px,py);
            return;
        }
        if (_emaSettingsPage)
        {
            DrawEmaSettings(context,px,py);
            return;
        }
        int cursor=py+39;
        string[] labels={ "Tags", "Tag placement", "Timer / TF style", "Timer progress", "Timer size", "Separators", "Background fill", "Bar timer", "Forming candle", "Scale", "Move button", "Spacing", "Anchor" };
        string[] values={
            _tagStyle.ToString(), _tagPlacement.ToString(), _timerVisualStyle.ToString(), _timerProgressMode.ToString(),
            $"{_timerSizePercent}%", _separationStyle.ToString(), OnOff(_showBackground), OnOff(_showBarTimers), OnOff(_includeDeveloping),
            _scaling.ToString(), OnOff(_showMoveHandle), _layoutDensity.ToString(),
            _horizontalPlacement==HtfHorizontalPlacement.ChartAnchored?"Chart time":"Screen"
        };
        for(int i=0;i<labels.Length;i++)
        {
            int y=cursor+i*25;
            context.DrawString(labels[i],_smallFont,White,px+12,y);
            context.DrawString(values[i],_tinyFont,Cyan,px+155,y+1);
            context.DrawLine(_mutedPen,px+11,y+21,px+menuW-12,y+21);
        }
        cursor+=MenuRowHeight*labels.Length+12;
        context.DrawString("Position",_smallFont,White,px+12,cursor);
        context.DrawString($"{_horizontalPosition:+#;-#;0} px",_tinyFont,Cyan,px+104,cursor+1);
        context.DrawString("<",_regularFont,White,px+186,cursor);
        context.DrawString(">",_regularFont,White,px+216,cursor);
        context.DrawString("RESET",_tinyFont,Muted,px+243,cursor+2);
        cursor+=26;
        context.DrawString("Size",_smallFont,White,px+12,cursor);
        context.DrawString($"{_layoutScalePercent}%",_tinyFont,Cyan,px+103,cursor+1);
        context.DrawString("-",_regularFont,White,px+186,cursor);
        context.DrawString("+",_regularFont,White,px+216,cursor);
        context.DrawString("RESET",_tinyFont,Muted,px+243,cursor+2);
        cursor+=26;
        context.DrawString("GROUPS  |  ON / TF / - / # / +",_tinyFont,Muted,px+12,cursor);
        cursor+=22;
        for(int i=0;i<_configs.Length;i++)
        {
            if(cursor+i*26+21>_menuRect.Bottom-35) break;
            var cfg=_configs[i];
            int y=cursor+i*26;
            context.DrawString($"{i+1}",_smallFont,Muted,px+12,y);
            context.DrawString(cfg.Enabled?"ON":"OFF",_tinyFont,cfg.Enabled?Positive:Muted,px+40,y+1);
            context.DrawString(TfName(cfg.Timeframe),_smallFont,Cyan,px+101,y);
            context.DrawString("-",_regularFont,White,px+166,y);
            context.DrawString(cfg.Count.ToString(),_smallFont,White,px+203,y);
            context.DrawString("+",_regularFont,White,px+248,y);
        }
        if(_menuRect.Height>=38)
            context.DrawString("CLOSE PANEL  (SET remains in the chooser)",_tinyFont,Muted,px+12,_menuRect.Bottom-23);
    }
    private void DrawEmaSettings(RenderContext context,int px,int py)
    {
        string[] labels={"EMA overlay", "8 EMA  (white)", "24 EMA  (orange)", "Show whole-number price",
            "EMA input (match chart)", "Marker style", "Use live candle", "Allow provisional", "Timer follows EMA cross"};
        string[] values={OnOff(_showEmaOverlay),OnOff(_showEma8),OnOff(_showEma24),OnOff(_showEmaPrice),
            _emaPriceSource.ToString(),_emaMarkerStyle.ToString(),OnOff(_emaUseDeveloping),
            OnOff(_allowProvisionalEmas),OnOff(_timerColorByEmaCross)};
        for(int i=0;i<labels.Length;i++)
        {
            int yy=py+44+i*26;
            context.DrawString(labels[i],_smallFont,White,px+14,yy);
            context.DrawString(values[i],_tinyFont,Cyan,px+224,yy+1);
            context.DrawLine(_mutedPen,px+11,yy+21,px+316,yy+21);
        }
        context.DrawString("TF EMA VISIBILITY",_smallFont,Muted,px+14,py+294);
        for(int i=0;i<_configs.Length;i++)
        {
            var cfg=_configs[i];
            int yy=py+322+i*27;
            context.DrawString($"{i+1}. {TfName(cfg.Timeframe)}",_smallFont,cfg.Enabled?White:Muted,px+15,yy);
            context.DrawString(OnOff(cfg.ShowEmas),_smallFont,cfg.ShowEmas?Cyan:Muted,px+255,yy);
            context.DrawLine(_mutedPen,px+11,yy+21,px+316,yy+21);
        }
        context.DrawString("~ = estimate from limited HTF history",_tinyFont,Muted,px+13,py+503);
        context.DrawString("Input and session must match the native TF",_tinyFont,Muted,px+13,py+519);
    }

    private void DrawLevelsSettings(RenderContext context, int px, int py)
    {
        string[] names={ "Levels selection", "HIGH", "OPEN", "LOW", "CLOSE", "Price labels" };
        bool[] values={ _levelsMode, _showLevelHigh, _showLevelOpen, _showLevelLow, _showLevelClose, _showLevelPriceLabels };
        for (int i=0; i<names.Length; i++)
        {
            int y = py+48+i*30;
            context.DrawString(names[i], _smallFont, White, px+12, y);
            context.DrawString(OnOff(values[i]), _smallFont, values[i]?Positive:Muted, px+210, y);
            context.DrawLine(_mutedPen, px+10, y+21, px+280, y+21);
        }
        context.DrawString("Line origin",_smallFont,White,px+12,py+237);
        context.DrawString(_levelOriginMode==HtfLevelOriginMode.SourceCandle?"From candle":"After close",_tinyFont,Cyan,px+176,py+238);
        context.DrawLine(_mutedPen,px+10,py+258,px+280,py+258);
        context.DrawString("Selection",_smallFont,White,px+12,py+265);
        string highlightName=_selectedCandleStyle switch
        {
            HtfSelectedCandleStyle.SoftTintOnly=>"Tint",
            HtfSelectedCandleStyle.ThinOutlineOnly=>"Outline",
            _=>"Tint + edge"
        };
        context.DrawString(highlightName,_tinyFont,Cyan,px+176,py+266);
        context.DrawLine(_mutedPen,px+10,py+285,px+280,py+285);
        int infoY=py+299;
        if (_selectedGroupIndex<0)
            context.DrawString("Selected: none",_smallFont,Muted,px+12,infoY);
        else
        {
            string tf=TfName(_configs[_selectedGroupIndex].Timeframe);
            context.DrawString($"Selected: {tf} {_selectedBarTime:dd/MM HH:mm}",_smallFont,Cyan,px+12,infoY);
        }
        context.DrawString("CLEAR SELECTION",_smallFont,Negative,px+12,py+328);
        context.DrawString("Enable, then click any HTF candle.",_tinyFont,Muted,px+12,py+357);
    }

    private UiColor CurrentCandleUiColor => _candleColorTarget switch
    {
        0=>_bull,
        1=>_bear,
        2=>_sharedBorderColor,
        _=>_sharedWickColor
    };

    private void UpdateCandleUiColor(UiColor color)
    {
        // Use the existing ATAS indicator properties so in-chart edits and the
        // standard property grid always reflect the exact same value.
        switch(_candleColorTarget)
        {
            case 0: BullishColor=color; RaisePropertyChanged(nameof(BullishColor)); break;
            case 1: BearishColor=color; RaisePropertyChanged(nameof(BearishColor)); break;
            case 2: CandlesBorderColor=color; RaisePropertyChanged(nameof(CandlesBorderColor)); break;
            case 3: WicksColor=color; RaisePropertyChanged(nameof(WicksColor)); break;
        }
    }

    private void NudgeColorChannel(int channel,int sign)
    {
        var color=CurrentCandleUiColor;
        byte r=color.R,g=color.G,b=color.B;
        // Fine adjustment in one-step increments; full numeric RGB values
        // and transparency are still editable in native ATAS properties.
        if(channel==0) r=(byte)Math.Clamp((int)r+sign,0,255);
        else if(channel==1) g=(byte)Math.Clamp((int)g+sign,0,255);
        else b=(byte)Math.Clamp((int)b+sign,0,255);
        UpdateCandleUiColor(UiColor.FromArgb(color.A,r,g,b));
    }

    private static Rectangle CandlePaletteChip(int px,int py,int index)
        => new(px+16+(index%6)*44,py+178+(index/6)*32,34,25);

    private void DrawCandlesSettings(RenderContext context,int px,int py)
    {
        // Stable, modest-sized hit regions: the renderer and ProcessMenuClick
        // derive the geometry from the same literal offsets.
        string[] colorNames={"Up candle", "Down candle", "Border color", "Wick color"};
        for(int i=0;i<colorNames.Length;i++)
        {
            int y=py+45+i*27;
            if(_candleColorTarget==i)
                context.FillRectangle(DrawingColor.FromArgb(175,0,218,255),new Rectangle(px+10,y-2,2,21),1);
            context.DrawString(colorNames[i],_smallFont,White,px+17,y);
            UiColor shown=i switch {0=>_bull,1=>_bear,2=>_sharedBorderColor,_=>_sharedWickColor};
            var swatch=new Rectangle(px+241,y-2,27,19);
            context.FillRectangle(DC(shown),swatch,4);
            context.DrawRectangle(_mutedPen,swatch,4);
            context.DrawLine(_mutedPen,px+12,y+22,px+278,y+22);
        }
        context.DrawString("COLOR PALETTE",_tinyFont,Muted,px+13,py+161);
        for(int i=0;i<CandlePalette.Length;i++)
        {
            var swatch=CandlePaletteChip(px,py,i);
            var color=CandlePalette[i];
            context.FillRectangle(DC(color),swatch,5);
            if(color.R==CurrentCandleUiColor.R && color.G==CurrentCandleUiColor.G && color.B==CurrentCandleUiColor.B)
                context.DrawRectangle(_menuPen,swatch,5);
        }
        var toggles=new[]
        {
            ("Draw borders",_drawCandleBorder),
            ("Match border/wick to body",_matchOutlineToBody),
            ("Separate up/down outlines",_useSeparateOutlineColors)
        };
        for(int i=0;i<toggles.Length;i++)
        {
            int y=py+256+i*26;
            context.DrawString(toggles[i].Item1,_smallFont,White,px+13,y);
            context.DrawString(OnOff(toggles[i].Item2),_smallFont,toggles[i].Item2?Positive:Muted,px+245,y);
            context.DrawLine(_mutedPen,px+11,y+21,px+279,y+21);
        }
        string[] widths={"Border width", "Wick width"};
        int[] widthValues={_candleBorderWidth,_candleWickWidth};
        for(int i=0;i<2;i++)
        {
            int y=py+341+i*27;
            context.DrawString(widths[i],_smallFont,White,px+13,y);
            context.DrawString("-",_regularFont,White,px+188,y);
            context.DrawString(widthValues[i].ToString(),_smallFont,Cyan,px+217,y);
            context.DrawString("+",_regularFont,White,px+250,y);
            context.DrawLine(_mutedPen,px+11,y+21,px+279,y+21);
        }
        context.DrawString("FINE RGB  |  selected color",_tinyFont,Muted,px+13,py+401);
        var selected=CurrentCandleUiColor;
        string[] values={"RED", "GREEN", "BLUE"};
        int[] channels={selected.R,selected.G,selected.B};
        for(int i=0;i<3;i++)
        {
            int y=py+423+i*26;
            context.DrawString(values[i],_smallFont,White,px+13,y);
            context.DrawString(channels[i].ToString("000"),_tinyFont,Cyan,px+128,y+1);
            context.DrawString("-",_regularFont,White,px+188,y);
            context.DrawString("+",_regularFont,White,px+250,y);
            context.DrawLine(_mutedPen,px+11,y+21,px+279,y+21);
        }
        context.DrawString("Custom alpha / outlines: ATAS properties",_tinyFont,Muted,px+13,py+510);
        context.DrawString("X hides SET  |  Restore in ATAS settings",_tinyFont,Muted,px+13,py+526);
    }

    private void ProcessCandlesMenuClick(int x,int y,int px,int py)
    {
        if(y>=42 && y<150)
        {
            _candleColorTarget=Math.Clamp((y-42)/27,0,3);
            return;
        }
        for(int i=0;i<CandlePalette.Length;i++)
        {
            if(!CandlePaletteChip(px,py,i).Contains(new Point(px+x,py+y))) continue;
            UpdateCandleUiColor(CandlePalette[i]);
            return;
        }
        if(y>=251 && y<329)
        {
            int row=(y-251)/26;
            switch(row)
            {
                case 0: DrawCandleBorder=!_drawCandleBorder;RaisePropertyChanged(nameof(DrawCandleBorder));break;
                case 1: SameBorderAndWickAsBody=!_matchOutlineToBody;RaisePropertyChanged(nameof(SameBorderAndWickAsBody));break;
                case 2: SeparateOutlineColors=!_useSeparateOutlineColors;RaisePropertyChanged(nameof(SeparateOutlineColors));break;
            }
            return;
        }
        if(y>=335 && y<388)
        {
            int row=(y-335)/27;
            if(x>=175 && x<210)
            {
                if(row==0){CandleBorderWidth=_candleBorderWidth-1;RaisePropertyChanged(nameof(CandleBorderWidth));}
                else {WickWidth=_candleWickWidth-1;RaisePropertyChanged(nameof(WickWidth));}
            }
            else if(x>=235 && x<280)
            {
                if(row==0){CandleBorderWidth=_candleBorderWidth+1;RaisePropertyChanged(nameof(CandleBorderWidth));}
                else {WickWidth=_candleWickWidth+1;RaisePropertyChanged(nameof(WickWidth));}
            }
            return;
        }
        if(y>=416 && y<494)
        {
            int channel=(y-416)/26;
            if(x>=175 && x<210) NudgeColorChannel(channel,-1);
            else if(x>=235 && x<280) NudgeColorChannel(channel,+1);
        }
    }

    private static string OnOff(bool b)=>b?"ON":"OFF";

    public override bool ProcessMouseDown(RenderControlMouseEventArgs e)
    {
        if(e.Button!=RenderControlMouseButtons.Left || _disposed) return false;
        var hits=Volatile.Read(ref _hitMap);
        if(_showChooserSettings && _showTfStrip && hits.Icon.Contains(e.Location))
        {
            _iconPressed=true;
            return true;
        }
        if(_menuOpen && hits.Menu.Contains(e.Location)) return true;
        if(_showTfStrip)
        {
            foreach(var chip in hits.TfHits)
            {
                if(!chip.Rect.Contains(e.Location)) continue;
                _tfStripPressed=true;
                _tfStripPressedTf=chip.Tf;
                return true;
            }
        }
        if(_hoverDragHint && _hoverGroup>=0 && _hoverGroup<_configs.Length)
        {
            if(hits.HoverMinus.Contains(e.Location) || hits.HoverPlus.Contains(e.Location))
            {
                _hoverEditPressed=true;
                _hoverEditGroup=_hoverGroup;
                _hoverEditDelta=hits.HoverPlus.Contains(e.Location)?1:-1;
                _hoverPressedButtonRect=_hoverEditDelta>0?hits.HoverPlus:hits.HoverMinus;
                return true;
            }
            if(hits.HoverResize.Contains(e.Location))
            {
                _groupResizePressed=true;
                _groupResizeGroup=_hoverGroup;
                _groupResizePressPoint=e.Location;
                _groupScaleAtPress=_configs[_hoverGroup].ScalePercent;
                return true;
            }
        }
        if(_showMoveHandle && hits.MoveHandle.Contains(e.Location))
        {
            _positionPressed=true;
            _positionDragged=false;
            _positionPressPoint=e.Location;
            _positionAtPress=_horizontalPosition;
            return true;
        }
        if(_showResizeHandle && hits.ResizeHandle.Contains(e.Location))
        {
            _resizePressed=true;
            _resizePressPoint=e.Location;
            _resizeScaleAtPress=_layoutScalePercent;
            return true;
        }
        // When levels are enabled, clicking a candle takes priority over dragging.
        if(_levelsMode)
        {
            var candleHits=hits.CandleHits;
            for(int i=candleHits.Length-1;i>=0;i--)
            {
                if(!candleHits[i].Rect.Contains(e.Location)) continue;
                _pressedHit=candleHits[i];
                _candlePressed=true;
                _candlePressPoint=e.Location;
                return true;
            }
        }
        bool drag=false;
        foreach(var zone in hits.TagZones)
            if(zone.Contains(e.Location)) {drag=true;break;}
        if(_showMoveHandle && hits.MoveHandle.Contains(e.Location)) drag=true;
        // Safe direct movement: TF badges and a thin header grip, not the entire
        // chart-height box. This avoids grabbing normal ATAS chart interactions.
        if(!drag)
            foreach(var zone in hits.GroupAreas)
            {
                var topGrip=new Rectangle(zone.Rect.Left+6,zone.Rect.Top+22,
                    Math.Max(8,zone.Rect.Width-12),12);
                if(topGrip.Contains(e.Location)) {drag=true;break;}
            }
        if(drag)
        {
            _positionPressed=true;
            _positionDragged=false;
            _positionPressPoint=e.Location;
            _positionAtPress=_horizontalPosition;
            return true;
        }
        return false;
    }

    public override bool ProcessMouseMove(RenderControlMouseEventArgs e)
    {
        if(_disposed) return false;
        var hits=Volatile.Read(ref _hitMap);
        // The entire chooser, including gaps between chips, acts as a hover surface.
        // Mouse movement still passes to ATAS unless a button/drag is active.
        SetChooserHover(_showTfStrip &&
            (hits.StripBounds.Contains(e.Location) || (_menuOpen && hits.Menu.Contains(e.Location))));
        // Keep the MOVE hit area stable; fade its visual only on hover.
        bool hoverMove=_showMoveHandle && hits.MoveHandle.Contains(e.Location);
        if(_moveHovered!=hoverMove)
        {
            _moveHovered=hoverMove;
            RedrawChart();
        }
        if(_tfStripPressed || _hoverEditPressed || _candlePressed) return true;
        if(_groupResizePressed)
        {
            if(_groupResizeGroup<0 || _groupResizeGroup>=_configs.Length)
            { _groupResizePressed=false; return false; }
            int resizePixels=e.Location.X-_groupResizePressPoint.X;
            int next=Math.Clamp(_groupScaleAtPress+resizePixels/3,50,200);
            if(next!=_configs[_groupResizeGroup].ScalePercent)
            { _configs[_groupResizeGroup].ScalePercent=next; RequestDragRedraw(); }
            return true;
        }
        if(_resizePressed)
        {
            int resizeDeltaX=e.Location.X-_resizePressPoint.X;
            int next=Math.Clamp(_resizeScaleAtPress+resizeDeltaX/3,50,200);
            if(next!=_layoutScalePercent)
            { _layoutScalePercent=next; RequestDragRedraw(); }
            return true;
        }
        if(_positionPressed)
        {
            int positionDeltaX=e.Location.X-_positionPressPoint.X;
            if(Math.Abs(positionDeltaX)>=3) _positionDragged=true;
            if(_positionDragged)
            {
                int minX=_positionRegionLeft+2;
                int maxX=Math.Max(minX,_positionRegionRight-_positionTotalWidth-2);
                int next;
                if(_horizontalPlacement==HtfHorizontalPlacement.ChartAnchored)
                    next=Math.Clamp(_positionAtPress+positionDeltaX,-2000,2000);
                else
                {
                    int target=Math.Clamp(_positionBaseX+_positionAtPress+positionDeltaX,minX,maxX);
                    next=Math.Clamp(target-_positionBaseX,-2000,2000);
                }
                if(next!=_horizontalPosition)
                { _horizontalPosition=next; RequestDragRedraw(); }
            }
            return true;
        }
        if(_iconPressed) return true; // Embedded SET is clickable, never draggable.
        int hovered=-1;
        // Once a TF group is revealed, moving into the floating controls must
        // not dismiss them. A padded corridor protects the plus/minus buttons.
        if(_hoverGroup>=0 && (hits.HoverControls.Contains(e.Location) ||
                              hits.HoverResizeKeepAlive.Contains(e.Location)))
            hovered=_hoverGroup;
        if(hovered<0)
            foreach(var zone in hits.GroupAreas)
            {
                var paddedZone=new Rectangle(zone.Rect.Left-5,zone.Rect.Top-18,
                    zone.Rect.Width+10,zone.Rect.Height+34);
                if(paddedZone.Contains(e.Location)) { hovered=zone.Index; break; }
            }
        if(_hoverGroup!=hovered)
        {
            _hoverGroup=hovered;
            RedrawChart();
        }
        return false; // Let ATAS process normal mouse movement and crosshair.
    }

    public override bool ProcessMouseUp(RenderControlMouseEventArgs e)
    {
        if(e.Button!=RenderControlMouseButtons.Left || _disposed) return false;
        var hits=Volatile.Read(ref _hitMap);
        if(_tfStripPressed)
        {
            _tfStripPressed=false;
            foreach(var chip in hits.TfHits)
                if(chip.Tf==_tfStripPressedTf && chip.Rect.Contains(e.Location))
                { ToggleTf(chip.Tf); break; }
            RedrawChart();
            return true;
        }
        if(_hoverEditPressed)
        {
            _hoverEditPressed=false;
            if(_hoverEditGroup>=0 && _hoverEditGroup<_configs.Length &&
               _hoverPressedButtonRect.Contains(e.Location))
            {
                SetCount(_hoverEditGroup,_configs[_hoverEditGroup].Count+_hoverEditDelta);
                RaisePropertyChanged($"Group{_hoverEditGroup+1}Candles");
            }
            RedrawChart();
            return true;
        }
        if(_groupResizePressed)
        {
            _groupResizePressed=false;
            if(_groupResizeGroup>=0 && _groupResizeGroup<_configs.Length)
                RaisePropertyChanged($"Group{_groupResizeGroup+1}VisualSize");
            RedrawChart();
            return true;
        }
        if(_candlePressed)
        {
            _candlePressed=false;
            if(_levelsMode && Math.Abs(e.Location.X-_candlePressPoint.X)<=5 &&
                Math.Abs(e.Location.Y-_candlePressPoint.Y)<=5 && _pressedHit.Rect.Contains(e.Location))
            {
                if(_selectedGroupIndex==_pressedHit.GroupIndex && _selectedBarTime==_pressedHit.Time)
                    ClearLevelSelection();
                else
                {
                    _selectedGroupIndex=_pressedHit.GroupIndex;
                    _selectedBarTime=_pressedHit.Time;
                    _selectedSnapshot=_pressedHit.Snapshot;
                }
            }
            RedrawChart();
            return true;
        }
        if(_resizePressed)
        {
            _resizePressed=false;
            RaisePropertyChanged(nameof(LayoutScalePercent));
            RedrawChart();
            return true;
        }
        if(_positionPressed)
        {
            _positionPressed=false;
            if(_positionDragged) RaisePropertyChanged(nameof(HorizontalPosition));
            RedrawChart();
            return true;
        }
        if(_iconPressed)
        {
            _iconPressed=false;
            if(hits.Icon.Contains(e.Location)) _menuOpen=!_menuOpen;
            RedrawChart();
            return true;
        }
        if(_menuOpen && hits.Menu.Contains(e.Location))
        {
            ProcessMenuClick(e.Location,hits.Menu);
            RedrawChart();
            return true;
        }
        return false;
    }

    private void ProcessMenuClick(Point point, Rectangle menuRect)
    {
        int x=point.X-menuRect.Left,y=point.Y-menuRect.Top;
        if(y<37)
        {
            if(x>=menuRect.Width-35)
            {
                // The X only closes this panel, never removes the chooser SET chip.
                _menuOpen=false;
            }
            else if(x>=242 && x<menuRect.Width-35)
            {
                _candlesSettingsPage=true;
                _levelsSettingsPage=false;
                _emaSettingsPage=false;
            }
            else if(x>=204 && x<242)
            {
                _emaSettingsPage=true;
                _candlesSettingsPage=false;
                _levelsSettingsPage=false;
            }
            else if(x>=146 && x<204)
            {
                _levelsSettingsPage=true;
                _candlesSettingsPage=false;
                _emaSettingsPage=false;
            }
            else if(x>=84 && x<146)
            {
                _levelsSettingsPage=false;
                _candlesSettingsPage=false;
                _emaSettingsPage=false;
            }
            return;
        }
        if(_candlesSettingsPage)
        {
            ProcessCandlesMenuClick(x,y,menuRect.Left,menuRect.Top);
            return;
        }
        if (_emaSettingsPage)
        {
            if(y>=43 && y<43+9*26)
            {
                int emaRow=(y-43)/26;
                switch(emaRow)
                {
                    case 0:ShowEmaOverlay=!ShowEmaOverlay;break;
                    case 1:ShowEma8=!ShowEma8;break;
                    case 2:ShowEma24=!ShowEma24;break;
                    case 3:ShowEmaPrice=!ShowEmaPrice;break;
                    case 4:EmaPriceSource=(HtfEmaPriceSource)(((int)_emaPriceSource+1)%Enum.GetValues<HtfEmaPriceSource>().Length);break;
                    case 5:EmaMarkerStyle=(HtfEmaMarkerStyle)(((int)_emaMarkerStyle+1)%Enum.GetValues<HtfEmaMarkerStyle>().Length);break;
                    case 6:EmaUseDevelopingCandle=!EmaUseDevelopingCandle;break;
                    case 7:AllowProvisionalEmas=!AllowProvisionalEmas;break;
                    case 8:TimerColorByEmaCross=!TimerColorByEmaCross;break;
                }
            }
            else if(y>=318 && y<318+6*27)
            {
                int i=(y-318)/27;
                if(i>=0 && i<_configs.Length)
                {
                    _configs[i].ShowEmas=!_configs[i].ShowEmas;
                    RaisePropertyChanged($"Group{i+1}Emas");
                }
            }
            return;
        }
        if (_levelsSettingsPage)
        {
            int levelRow=(y-43)/30;
            if (y>=43 && levelRow>=0 && levelRow<6)
            {
                switch(levelRow)
                {
                    case 0: LevelsMode=!_levelsMode;break;
                    case 1: ShowHighLevel=!_showLevelHigh;break;
                    case 2: ShowOpenLevel=!_showLevelOpen;break;
                    case 3: ShowLowLevel=!_showLevelLow;break;
                    case 4: ShowCloseLevel=!_showLevelClose;break;
                    case 5: ShowLevelPriceLabels=!_showLevelPriceLabels;break;
                }
            }
            else if(y>=226 && y<259)
            {
                LevelOriginMode=_levelOriginMode==HtfLevelOriginMode.SourceCandle
                    ?HtfLevelOriginMode.AfterCloseMidpoint:HtfLevelOriginMode.SourceCandle;
                RaisePropertyChanged(nameof(LevelOriginMode));
            }
            else if(y>=259 && y<288)
            {
                SelectedCandleStyle=(HtfSelectedCandleStyle)(((int)_selectedCandleStyle+1)%Enum.GetValues<HtfSelectedCandleStyle>().Length);
                RaisePropertyChanged(nameof(SelectedCandleStyle));
            }
            else if(y>=314 && y<348)
                ClearLevelSelection();
            return;
        }
        int row=(y-MenuRowsTop)/MenuRowHeight;
        if(y>=MenuRowsTop && y<MenuPositionY-12 && row>=0 && row<SettingsRowCount)
        {
            switch(row)
            {
                case 0:_tagStyle=(HtfTagStyle)(((int)_tagStyle+1)%Enum.GetValues<HtfTagStyle>().Length);break;
                case 1:_tagPlacement=_tagPlacement==HtfTagPlacement.FixedTop?HtfTagPlacement.PriceLevel:HtfTagPlacement.FixedTop;RaisePropertyChanged(nameof(TagPlacement));break;
                case 2:TimerVisualStyle=(HtfTimerVisualStyle)(((int)_timerVisualStyle+1)%Enum.GetValues<HtfTimerVisualStyle>().Length);break;
                case 3:TimerProgressMode=_timerProgressMode==HtfTimerProgressMode.Drain?HtfTimerProgressMode.Fill:HtfTimerProgressMode.Drain;break;
                case 4:TimerSizePercent=_timerSizePercent switch { <=65=>80,<=80=>100,_=>65 };
                    RaisePropertyChanged(nameof(TimerSizePercent));break;
                case 5:_separationStyle=(HtfSeparationStyle)(((int)_separationStyle+1)%Enum.GetValues<HtfSeparationStyle>().Length);break;
                case 6:_showBackground=!_showBackground;RaisePropertyChanged(nameof(ShowGroupBackground));break;
                case 7:_showBarTimers=!_showBarTimers;break;
                case 8:_includeDeveloping=!_includeDeveloping;break;
                case 9:_scaling=(HtfScaleMode)(((int)_scaling+1)%Enum.GetValues<HtfScaleMode>().Length);
                    RaisePropertyChanged(nameof(Scaling));break;
                case 10:ShowMoveHandle=!ShowMoveHandle;RaisePropertyChanged(nameof(ShowMoveHandle));break;
                case 11:LayoutDensity=(HtfLayoutDensity)(((int)_layoutDensity+1)%Enum.GetValues<HtfLayoutDensity>().Length);
                    RaisePropertyChanged(nameof(LayoutDensity));break;
                case 12:HorizontalPlacement=_horizontalPlacement==HtfHorizontalPlacement.FollowViewport
                    ?HtfHorizontalPlacement.ChartAnchored:HtfHorizontalPlacement.FollowViewport;
                    RaisePropertyChanged(nameof(HorizontalPlacement));break;
            }
            return;
        }
        int positionY=MenuPositionY;
        if(y>=positionY && y<positionY+26)
        {
            if(x>=177 && x<210) HorizontalPosition=_horizontalPosition-25;
            else if(x>=210 && x<242) HorizontalPosition=_horizontalPosition+25;
            else if(x>=242) HorizontalPosition=0;
            RaisePropertyChanged(nameof(HorizontalPosition));
            return;
        }
        if(y>=MenuSizeY && y<MenuSizeY+26)
        {
            if(x>=177 && x<210) LayoutScalePercent=_layoutScalePercent-10;
            else if(x>=210 && x<242) LayoutScalePercent=_layoutScalePercent+10;
            else if(x>=242) LayoutScalePercent=100;
            RaisePropertyChanged(nameof(LayoutScalePercent));
            return;
        }
        int firstGroupY=MenuFirstGroupY;
        if(y>=firstGroupY && y<firstGroupY+6*26 && y<menuRect.Height-35)
        {
            int i=(y-firstGroupY)/26;
            if (i<0 || i>=_configs.Length) return;
            if(x>=23 && x<92) SetEnabled(i,!_configs[i].Enabled);
            else if(x>=93 && x<154)
            {
                var list=Enum.GetValues<HtfSelection>();
                SetTf(i,list[((int)_configs[i].Timeframe+1)%list.Length]);
            }
            else if(x>=155 && x<194) SetCount(i,_configs[i].Count-1);
            else if(x>=228 && x<280) SetCount(i,_configs[i].Count+1);
            return;
        }
        if(y>=menuRect.Height-33)
        {
            _menuOpen=false;
        }
    }
}
