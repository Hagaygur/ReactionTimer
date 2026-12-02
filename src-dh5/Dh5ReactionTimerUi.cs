using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using ImGuiNET;

namespace VoK.ReactionTimer;

internal sealed class Dh5ReactionTimerUi
{
    private const string ControlWindowTitle = "Alch Reaction Timer###" + Dh5Plugin.PluginGuid;
    private static readonly Vector2 DefaultControlWindowSize = new(590f, 520f);
    private static readonly string[] DigitStrings = { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };
    private static readonly Dictionary<(uint FontId, float Density, int QuarterPx), TabularMetrics> s_tabularCache = new();

    private static readonly (ImGuiKey Key, string Name)[] CapturableHotkeyKeys = BuildCapturableHotkeyKeys();

    internal readonly record struct RadialInnerFit(
        float InnerHoleRadius,
        float NumPx,
        float NumWidth,
        float NumHeight,
        string DisplayCenterText,
        float TagPx,
        float TagWidth,
        float TagHeight,
        string DisplayTag,
        float GlyphRadius,
        float GlyphCenterOffsetY,
        float NumOffsetY,
        float TagOffsetY);

    internal sealed class TabularMetrics
    {
        public float DigitCellW { get; }
        public float[] DigitWidths { get; }
        public float DotW { get; }
        public float TildeW { get; }
        public float LineH { get; }
        private readonly Dictionary<string, float> _prefixWidths = new(StringComparer.Ordinal);

        public TabularMetrics(float digitCellW, float[] digitWidths, float dotW, float tildeW, float lineH)
        {
            DigitCellW = digitCellW;
            DigitWidths = digitWidths;
            DotW = dotW;
            TildeW = tildeW;
            LineH = lineH;
        }

        public float MeasureCountdownWidth(double remaining, bool estimated)
        {
            if (!TrySplitCountdown(remaining, out string intPart, out string fracPart))
                return 0f;
            int intCols = Math.Max(2, intPart.Length);
            return (estimated ? TildeW : 0f) + intCols * DigitCellW + DotW + fracPart.Length * DigitCellW;
        }

        public float GetPrefixWidth(string prefix, Func<string, Vector2> measure)
        {
            if (_prefixWidths.TryGetValue(prefix, out float cached))
                return cached;
            float w = measure(prefix).X;
            _prefixWidths[prefix] = w;
            return w;
        }
    }

    // Semantic CVD-safe reaction & alert accents (constant across all 3 DDO x M3 themes so alerts always pop)
    private static readonly Vector4 AstralBlue = Hex(0x4D, 0xA6, 0xFF, 1.00f);
    private static readonly Vector4 PyriteCol = Hex(0xFF, 0xB5, 0x43, 1.00f);
    private static readonly Vector4 OrchidiumCol = Hex(0xBD, 0x91, 0xFF, 1.00f);
    private static readonly Vector4 VerdaniteCol = Hex(0x67, 0xDE, 0x9F, 1.00f);
    private static readonly Vector4 GenericCol = Hex(0xB4, 0xD0, 0xE6, 1.00f);
    private static readonly Vector4 CrimsonCol = Hex(0xFF, 0x4D, 0x5A, 1.00f);
    private static readonly Vector4 FlashGoldCol = Hex(0xFF, 0xD6, 0x44, 1.00f);
    private static readonly Vector4 GildleafCol = Hex(0xF6, 0xD3, 0x5E, 1.00f);
    private static readonly Vector4 CeruleiteCol = Hex(0x57, 0xB8, 0xFF, 1.00f);

    private static readonly string[] HudModeLabels = { "Compact Pill + Depletion Bar", "Single-Arc Radial Donut" };
    private static readonly string[] ThemeLabels = Enum.GetValues<UiTheme>().Select(UiThemePalettes.DisplayName).ToArray();
    private static readonly string[] ReactionNames = Enum.GetNames<Reaction>();

    private readonly Dh5TimerEngine _engine;
    private readonly HudAlertState _liveAlert = new();
    private HudAlertState _previewAlert = new();
    private readonly DynamicTextFitter _textFitter = new();
    private readonly BoxWidthRatchet _boxWidthRatchet = new();

    private double _previewStart = double.NegativeInfinity;
    private double _previewDuration = 15;
    private double _editUntil = double.NegativeInfinity;
    private bool _resetWindowPending;
    private int _observedRevision = -1;
    private string _observedCharacterKey = "";

    // Transient live preview fields during interactive HUD drag/resize/wheel (persisted only once on mouse release / wheel settle).
    private bool _hasTransientEdit;
    private bool _draggingHud;
    private bool _resizingHud;
    private bool _wheelDirty;
    private double _lastWheelEdit = double.NegativeInfinity;
    private double _previewHudX;
    private double _previewHudY;
    private double _previewHudOpacity;
    private int _previewFontSizePixels;
    private float _resizeStartMouseY;
    private int _resizeStartFont;

    private bool _capturingHotkey;
    private int _selectedEffectDid;
    private int _selectedReactionIndex = (int)Reaction.Pyrite;
    private string _statusMessage = "";

    public Dh5ReactionTimerUi(Dh5TimerEngine engine)
    {
        _engine = engine;
        _observedRevision = engine.SettingsRevision;
        _observedCharacterKey = engine.ActiveCharacterKey;
    }

    internal void ResetLayout()
    {
        _editUntil = double.NegativeInfinity;
        _previewStart = double.NegativeInfinity;
        ClearTransientEdit();
        _textFitter.Clear();
        _boxWidthRatchet.Clear();
        _resetWindowPending = true;
        _statusMessage = "HUD position, size, and opacity reset.";
    }

    internal void StartPreview()
    {
        double now = Dh5TimerEngine.Now;
        _previewStart = now;
        _previewAlert = new();
        _previewDuration = 12 + Math.Max(3, _engine.ReadSettingsSnapshot().RespikeAlertSeconds);
    }

    internal void StartEditMode()
    {
        _editUntil = Dh5TimerEngine.Now + 20.0;
    }

    private void ClearTransientEdit()
    {
        _hasTransientEdit = false;
        _draggingHud = false;
        _resizingHud = false;
        _wheelDirty = false;
    }

    private void BeginTransientEditFrom(Settings s)
    {
        if (_hasTransientEdit) return;
        _previewHudX = s.HudX;
        _previewHudY = s.HudY;
        _previewHudOpacity = s.HudOpacity;
        _previewFontSizePixels = s.FontSizePixels;
        _hasTransientEdit = true;
    }

    private void CommitTransientInteractiveEdit()
    {
        if (!_hasTransientEdit) return;
        Settings copy = _engine.GetSettings();
        copy.HudX = _previewHudX;
        copy.HudY = _previewHudY;
        copy.FontSizePixels = _previewFontSizePixels;
        copy.HudOpacity = _previewHudOpacity;
        ClearTransientEdit();
        CommitSettings(copy);
    }

    public void Render(Dh5Plugin plugin)
    {
        double now = Dh5TimerEngine.Now;
        Settings settings = _engine.ReadSettingsSnapshot();
        SyncTransientEdits(now);
        settings = _engine.ReadSettingsSnapshot();

        var snap = _engine.Snapshot();
        var palette = UiThemePalettes.Get(settings.Theme);
        RenderOverlayHud(snap, settings, palette, now);
        if (plugin.WindowVisible)
        {
            RenderControlWindow(plugin, snap, settings, palette, now);
        }
        else if (_capturingHotkey)
        {
            _capturingHotkey = false;
            _engine.HotkeyCaptureActive = false;
        }
    }

    private void SyncTransientEdits(double now)
    {
        string activeKey = _engine.ActiveCharacterKey;
        if (!string.Equals(activeKey, _observedCharacterKey, StringComparison.Ordinal))
        {
            _observedCharacterKey = activeKey;
            ClearTransientEdit();
            _textFitter.Clear();
            _boxWidthRatchet.Clear();
            _selectedEffectDid = 0;
            if (_capturingHotkey)
            {
                _capturingHotkey = false;
                _engine.HotkeyCaptureActive = false;
            }
        }

        int rev = _engine.SettingsRevision;
        if (rev != _observedRevision)
        {
            // External updates (/alch commands, ResetUi, character swap) always win over transient preview.
            _observedRevision = rev;
            ClearTransientEdit();
        }

        bool editing = now < _editUntil;
        bool leftDown = ImGui.IsMouseDown(ImGuiMouseButton.Left);

        // Mouse-release-only persistence for drag & resize.
        if ((_draggingHud || _resizingHud) && (!leftDown || !editing))
        {
            CommitTransientInteractiveEdit();
            return;
        }

        // Scroll-wheel adjustments settle once wheel stops or edit mode ends (never while mouse is dragging).
        if (_wheelDirty && !leftDown && (now - _lastWheelEdit > 0.35 || !editing))
        {
            CommitTransientInteractiveEdit();
        }
    }

    private void RenderOverlayHud(Dh5HudSnapshot snap, Settings s, UiThemePalette palette, double now)
    {
        bool demo = now - _previewStart < _previewDuration;
        bool editing = now < _editUntil;

        // Smooth 60-240 FPS depletion interpolation using monotonic end timestamp.
        var live = HudPresentation.LiveViewForRender(snap.View, now);

        // Always advance live alert state so old expiries never replay after hiding/previewing.
        var liveAlert = _liveAlert.Update(live, now, s.RespikeAlertSeconds);

        bool autoHidden = HudPresentation.ShouldAutoHideHud(
            s.HudEnabled, s.AutoHideWhenNotAlchemist, snap.AlchemistLevel, live.Mode, demo, editing);

        bool display = !autoHidden &&
            (s.HudEnabled || demo || editing) &&
            (demo || editing || live.Mode != TimerMode.Disconnected);
        if (!display) return;

        var view = demo
            ? new TimerView(now - _previewStart < 12 ? TimerMode.Active : TimerMode.Expired,
                Reaction.Pyrite, Math.Max(0, 12 - (now - _previewStart)), 12, false, 0, "Preview")
            { BaseStance = Reaction.Pyrite }
            : live;

        var alert = demo ? _previewAlert.Update(view, now, s.RespikeAlertSeconds) : liveAlert;

        var vp = ImGui.GetMainViewport();
        Vector2 vpPos = vp.Pos;
        Vector2 vpSize = vp.Size;
        if (vpSize.X < 64 || vpSize.Y < 64) return;

        bool townPaused = !demo && view.InTown && view.Mode == TimerMode.Paused;
        bool warning = !townPaused && view.Mode == TimerMode.Active && view.Remaining <= s.WarningSeconds;
        bool expired = !townPaused && view.Mode == TimerMode.Expired;

        // Calm-to-urgent <= 2 Hz lifecycle (WCAG 2.3.1 compliant)
        float pulse = alert.Enlarged
            ? 0.5f + 0.5f * (float)Math.Sin(now * Math.PI * 3.6)   // 1.8 Hz bounded Re-Spike pulse
            : warning
                ? 0.5f + 0.5f * (float)Math.Sin(now * Math.PI * 2.4) // 1.2 Hz gentle pre-expiry breath
                : 0f;

        Vector4 accent = townPaused
            ? ToVec4(palette.OnSurfaceVariant)
            : (expired || warning)
                ? CrimsonCol
                : ReactionColor(view.Reaction);

        double effHudX = _hasTransientEdit ? _previewHudX : s.HudX;
        double effHudY = _hasTransientEdit ? _previewHudY : s.HudY;
        double effOpacity = _hasTransientEdit ? _previewHudOpacity : s.HudOpacity;
        int effFontSize = _hasTransientEdit ? _previewFontSizePixels : s.FontSizePixels;

        float alpha = (float)Math.Clamp(effOpacity, 0.25, 1.0);
        int fontPx = alert.FontSize(effFontSize);
        string text = HudPresentation.Text(view, demo);
        string? primerHint = HudPresentation.NextPrimerHint(view);
        bool showSp = s.ShowSpellPointsBar && snap.SpellPointsMax is > 0 && snap.SpellPointsCurrent.HasValue;
        float spFraction = showSp
            ? Math.Clamp((float)snap.SpellPointsCurrent!.Value / Math.Max(1, snap.SpellPointsMax!.Value), 0f, 1f)
            : 0f;

        Vector2 hudSize = s.HudMode == HudDisplayMode.RadialDonut
            ? MeasureRadialDonutForViewport(fontPx, primerHint, showSp, editing, vpSize)
            : MeasureCompactPill(fontPx, text, view, demo, s, townPaused, primerHint, showSp, editing, vpSize);

        float maxBoxW = MathF.Max(104f, vpSize.X - 16f);
        string widthSlot = s.HudMode == HudDisplayMode.RadialDonut
            ? $"donut:{fontPx}:{(editing ? 1 : 0)}"
            : $"pill:{fontPx}:{(editing ? 1 : 0)}";
        hudSize = new Vector2(
            _boxWidthRatchet.Stabilize(widthSlot, hudSize.X, maxBoxW, now),
            MathF.Min(hudSize.Y, MathF.Max(48f, vpSize.Y - 16f)));

        float posX = vpPos.X + (float)Math.Clamp(effHudX, 0, 1) * Math.Max(0, vpSize.X - hudSize.X);
        float posY = vpPos.Y + (float)Math.Clamp(effHudY, 0, 1) * Math.Max(0, vpSize.Y - hudSize.Y);
        Vector2 hudMin = new(MathF.Round(posX), MathF.Round(posY));

        var dl = ImGui.GetForegroundDrawList();
        if (s.HudMode == HudDisplayMode.RadialDonut)
            DrawRadialDonut(dl, hudMin, hudSize, fontPx, view, s, palette, alert, accent, alpha, pulse, townPaused, primerHint, showSp, spFraction, editing);
        else
            DrawCompactPill(dl, hudMin, hudSize, fontPx, text, view, demo, s, palette, alert, accent, alpha, pulse, townPaused, primerHint, showSp, spFraction, editing);

        if (editing)
        {
            HandleInteractiveHud(s, hudMin, hudSize, vpPos, vpSize, palette, now);
        }
        else if (expired && !demo)
        {
            var resolved = QuickRespikeResolver.Resolve(s, view.BaseStance);
            if (QuickRespikeResolver.HasTarget(resolved))
            {
                RenderQuickRespikePill(hudMin, hudSize, vpPos, vpSize, palette, resolved.Primer);
            }
        }
    }

    // ImGui 1.92: PushFont(font, px) multiplies by FontScaleMain * FontScaleDpi, whereas
    // dl.AddText(font, px, ...) renders at raw px. CalcTextSizeA(px, ...) matches dl.AddText 1.000:1 at every DPI.
    private static Vector2 CalcTextSizeAt(ImFontPtr font, float pixelSize, string text)
    {
        if (string.IsNullOrEmpty(text)) return Vector2.Zero;
        return font.CalcTextSizeA(pixelSize, float.MaxValue, 0f, text);
    }

    internal static bool IsTabularCountdown(TimerView view, bool townPaused) =>
        !townPaused && view.Mode == TimerMode.Active && view.Remaining.HasValue &&
        double.IsFinite(view.Remaining.Value) && view.Remaining.Value >= 0;

    internal static string CountdownPrefix(TimerView view, bool demo) =>
        (demo ? "PREVIEW" : view.Reaction == Reaction.Any ? "SPIKE" : view.Reaction.ToString().ToUpperInvariant()) + "  ";

    internal static bool TrySplitCountdown(double remaining, out string intPart, out string fracPart)
    {
        if (!double.IsFinite(remaining) || remaining < 0)
        {
            intPart = "";
            fracPart = "";
            return false;
        }
        string formatted = remaining.ToString("0.0", CultureInfo.InvariantCulture);
        int dotIdx = formatted.IndexOf('.');
        intPart = dotIdx >= 0 ? formatted[..dotIdx] : formatted;
        fracPart = dotIdx >= 0 ? formatted[(dotIdx + 1)..] : "0";
        return true;
    }

    internal static TabularMetrics MeasureTabularMetrics(Func<string, Vector2> measure)
    {
        var digitWidths = new float[10];
        float maxDigitW = 0f;
        float maxLineH = 0f;
        for (int d = 0; d < 10; d++)
        {
            Vector2 sz = measure(DigitStrings[d]);
            digitWidths[d] = sz.X;
            if (sz.X > maxDigitW) maxDigitW = sz.X;
            if (sz.Y > maxLineH) maxLineH = sz.Y;
        }
        Vector2 dotSz = measure(".");
        Vector2 tildeSz = measure("~");
        Vector2 labelSz = measure("PYRITE");
        if (dotSz.Y > maxLineH) maxLineH = dotSz.Y;
        if (tildeSz.Y > maxLineH) maxLineH = tildeSz.Y;
        if (labelSz.Y > maxLineH) maxLineH = labelSz.Y;
        return new TabularMetrics(maxDigitW, digitWidths, dotSz.X, tildeSz.X, MathF.Ceiling(maxLineH));
    }

    private static TabularMetrics GetTabularMetrics(ImFontPtr font, float fontPx)
    {
        int qpx = Math.Max(4, (int)MathF.Round(fontPx * 4f));
        float px = qpx * 0.25f;
        var key = (font.FontId, font.CurrentRasterizerDensity, qpx);
        if (s_tabularCache.TryGetValue(key, out var cached))
            return cached;

        var created = MeasureTabularMetrics(t => CalcTextSizeAt(font, px, t));
        if (s_tabularCache.Count >= 64) s_tabularCache.Clear();
        s_tabularCache[key] = created;
        return created;
    }

    internal static float ComputeCountdownDotOffsetX(double remaining, bool estimated, TabularMetrics metrics)
    {
        if (!TrySplitCountdown(remaining, out string intPart, out _))
            return 0f;
        int intCols = Math.Max(2, intPart.Length);
        return (estimated ? metrics.TildeW : 0f) + intCols * metrics.DigitCellW;
    }

    // Fixed column width for the status badge in RenderHeaderStrip so "• Detail" and "• SP" never twitch during countdown.
    internal static float ComputeHeaderBadgeColumnWidth(TabularMetrics metrics, Func<string, Vector2> measure)
    {
        float countdownW = metrics.GetPrefixWidth("◆ ORCHIDIUM  ", measure) + metrics.MeasureCountdownWidth(120.0, estimated: true);
        float expiredW = metrics.GetPrefixWidth("◆ ORCHIDIUM  RE-SPIKE", measure);
        float townW = metrics.GetPrefixWidth("◆ TOWN  RESTING", measure);
        return MathF.Ceiling(MathF.Max(countdownW, MathF.Max(expiredW, townW)));
    }

    private static void DrawTabularCountdown(
        ImDrawListPtr dl, ImFontPtr font, float fontPx, Vector2 origin,
        uint col, uint? shadowCol, double remaining, bool estimated, TabularMetrics metrics)
    {
        if (!TrySplitCountdown(remaining, out string intPart, out string fracPart))
            return;

        int intCols = Math.Max(2, intPart.Length);
        float x = origin.X;
        float y = origin.Y;

        if (estimated)
        {
            DrawCellGlyph(dl, font, fontPx, x, y, metrics.TildeW, metrics.TildeW, "~", col, shadowCol);
            x += metrics.TildeW;
        }

        x += (intCols - intPart.Length) * metrics.DigitCellW;
        for (int i = 0; i < intPart.Length; i++)
        {
            char ch = intPart[i];
            if (ch is >= '0' and <= '9')
            {
                int d = ch - '0';
                DrawCellGlyph(dl, font, fontPx, x, y, metrics.DigitCellW, metrics.DigitWidths[d], DigitStrings[d], col, shadowCol);
            }
            x += metrics.DigitCellW;
        }

        DrawCellGlyph(dl, font, fontPx, x, y, metrics.DotW, metrics.DotW, ".", col, shadowCol);
        x += metrics.DotW;

        for (int i = 0; i < fracPart.Length; i++)
        {
            char ch = fracPart[i];
            if (ch is >= '0' and <= '9')
            {
                int d = ch - '0';
                DrawCellGlyph(dl, font, fontPx, x, y, metrics.DigitCellW, metrics.DigitWidths[d], DigitStrings[d], col, shadowCol);
            }
            x += metrics.DigitCellW;
        }
    }

    private static void DrawCellGlyph(
        ImDrawListPtr dl, ImFontPtr font, float fontPx, float cellX, float y,
        float cellW, float glyphW, string glyph, uint col, uint? shadowCol)
    {
        float gx = cellX + (cellW - glyphW) * 0.5f;
        if (shadowCol.HasValue)
            dl.AddText(font, fontPx, new Vector2(gx + 1.5f, y + 1.5f), shadowCol.Value, glyph);
        dl.AddText(font, fontPx, new Vector2(gx, y), col, glyph);
    }

    internal static Vector2 MeasureCompactPillLayout(
        int fontPx, string text, TimerView view, bool demo, Settings s, bool townPaused,
        string? primerHint, bool showSp, bool editing, TabularMetrics metrics,
        Func<string, Vector2> measureText, Func<float, string, Vector2> measureHintText) =>
        MeasureCompactPillLayoutBounded(
            fontPx, text, view, demo, s, townPaused, primerHint, showSp, editing, metrics,
            measureText, measureHintText, new Vector2(float.MaxValue, float.MaxValue));

    internal static Vector2 MeasureCompactPillLayoutBounded(
        int fontPx, string text, TimerView view, bool demo, Settings s, bool townPaused,
        string? primerHint, bool showSp, bool editing, TabularMetrics metrics,
        Func<string, Vector2> measureText, Func<float, string, Vector2> measureHintText, Vector2 vpSize)
    {
        bool isTabular = IsTabularCountdown(view, townPaused);
        float textW;
        if (isTabular)
        {
            string prefix = CountdownPrefix(view, demo);
            float prefixW = metrics.GetPrefixWidth(prefix, measureText);
            textW = prefixW + metrics.MeasureCountdownWidth(view.Remaining!.Value, view.Estimated);
        }
        else
        {
            textW = measureText(DynamicTextFitter.CanonicalizeDigits(text)).X;
        }
        float textH = metrics.LineH;

        float padX = Math.Max(12f, fontPx * 0.42f);
        float padY = Math.Max(8f, fontPx * 0.28f);
        float glyphW = !townPaused && view.Reaction != Reaction.Any
            ? Math.Max(12f, fontPx * 0.56f) + Math.Max(6f, fontPx * 0.22f)
            : 0f;

        bool showBar = s.ShowDepletionBar && !townPaused &&
            view.Mode is TimerMode.Active or TimerMode.Paused && view.Remaining.HasValue && view.Duration > 0;
        float hintH = 0f;
        float hintW = 0f;
        if (primerHint is not null)
        {
            float hintPx = Math.Max(12f, fontPx * 0.44f);
            var hs = measureHintText(hintPx, DynamicTextFitter.CanonicalizeDigits(primerHint));
            hintW = hs.X;
            hintH = MathF.Ceiling(hs.Y) + 4f;
        }

        float maxW = float.IsFinite(vpSize.X) && vpSize.X > 64f ? vpSize.X - 16f : float.MaxValue;
        float maxH = float.IsFinite(vpSize.Y) && vpSize.Y > 64f ? vpSize.Y - 16f : float.MaxValue;
        float w = Math.Max(editing ? 290f : 120f, Math.Max(glyphW + textW, hintW) + padX * 2f);
        float h = padY * 2f + textH + (showBar ? 11f : 0f) + (showSp ? 8f : 0f) + hintH + (editing ? 22f : 0f);
        return new Vector2(MathF.Min(MathF.Ceiling(w), maxW), MathF.Min(MathF.Ceiling(h), maxH));
    }

    private static Vector2 MeasureCompactPill(
        int fontPx, string text, TimerView view, bool demo, Settings s, bool townPaused,
        string? primerHint, bool showSp, bool editing, Vector2 vpSize)
    {
        var font = ImGui.GetFont();
        var metrics = GetTabularMetrics(font, fontPx);
        return MeasureCompactPillLayoutBounded(
            fontPx, text, view, demo, s, townPaused, primerHint, showSp, editing, metrics,
            t => CalcTextSizeAt(font, fontPx, t),
            (px, t) => CalcTextSizeAt(font, px, t),
            vpSize);
    }

    private void DrawCompactPill(
        ImDrawListPtr dl, Vector2 pMin, Vector2 size, int fontPx, string text, TimerView view, bool demo, Settings s,
        UiThemePalette palette, HudAlertFrame alert, Vector4 accent, float alpha, float pulse, bool townPaused,
        string? primerHint, bool showSp, float spFraction, bool editing)
    {
        Vector2 pMax = pMin + size;
        float rounding = 10f;
        Vector4 surfLowest = ToVec4(palette.SurfaceLowest, alpha);
        Vector4 surf = ToVec4(palette.Surface);
        Vector4 outline = ToVec4(palette.Outline);
        Vector4 primary = ToVec4(palette.Primary);

        Vector4 bgCol = alert.BlackBackground
            ? new Vector4(0.03f, 0.04f, 0.06f, Math.Min(1f, alpha + 0.08f))
            : surfLowest;
        Vector4 borderCol = alert.Enlarged
            ? Vector4.Lerp(CrimsonCol, FlashGoldCol, pulse)
            : pulse > 0f
                ? Vector4.Lerp(outline, accent, 0.45f + 0.55f * pulse)
                : new Vector4(accent.X, accent.Y, accent.Z, townPaused ? 0.45f : 0.78f);
        float borderThick = alert.Enlarged ? 2.5f : (pulse > 0f ? 2.0f : 1.5f);

        dl.AddRectFilled(pMin, pMax, U32(bgCol), rounding, ImDrawFlags.RoundCornersAll);
        dl.AddRect(pMin, pMax, U32(borderCol), rounding, borderThick, ImDrawFlags.RoundCornersAll);

        dl.PushClipRect(pMin + new Vector2(2f, 2f), pMax - new Vector2(2f, 2f), true);
        try
        {
            float padX = Math.Max(12f, fontPx * 0.42f);
            float padY = Math.Max(8f, fontPx * 0.28f);
            var font = ImGui.GetFont();
            var metrics = GetTabularMetrics(font, fontPx);
            float textH = metrics.LineH;

            float cursorX = pMin.X + padX;
            float cursorY = pMin.Y + padY;
            float innerW = Math.Max(20f, size.X - padX * 2f);
            float glyphAdvance = 0f;

            if (!townPaused && view.Reaction != Reaction.Any)
            {
                float glyphR = Math.Max(5f, fontPx * 0.26f);
                DrawVectorCvdGlyph(dl, view.Reaction, new Vector2(cursorX + glyphR, cursorY + textH * 0.5f), glyphR, U32(accent));
                glyphAdvance = glyphR * 2f + Math.Max(6f, fontPx * 0.22f);
                cursorX += glyphAdvance;
            }

            float mainAvailW = MathF.Max(16f, innerW - glyphAdvance);
            float mainAvailH = MathF.Max(14f, size.Y - padY * 2f);
            uint shadowU32 = U32(new Vector4(0, 0, 0, 0.85f));
            uint accentU32 = U32(accent);

            if (IsTabularCountdown(view, townPaused))
            {
                string prefix = CountdownPrefix(view, demo);
                float basePrefixW = metrics.GetPrefixWidth(prefix, t => CalcTextSizeAt(font, fontPx, t));
                float canonicalMainW = basePrefixW + metrics.MeasureCountdownWidth(view.Remaining!.Value, view.Estimated);
                float mainScale = _textFitter.ComputeScale("pill:main", canonicalMainW, textH, mainAvailW, mainAvailH);
                float drawPx = MathF.Max(8f, fontPx * mainScale);
                TabularMetrics drawMetrics = mainScale >= 0.999f ? metrics : GetTabularMetrics(font, drawPx);
                float yOffset = MathF.Max(0f, (textH - drawMetrics.LineH) * 0.5f);
                float drawY = cursorY + yOffset;
                dl.AddText(font, drawPx, new Vector2(cursorX + 1.5f, drawY + 1.5f), shadowU32, prefix);
                dl.AddText(font, drawPx, new Vector2(cursorX, drawY), accentU32, prefix);
                float prefixW = drawMetrics.GetPrefixWidth(prefix, t => CalcTextSizeAt(font, drawPx, t));
                DrawTabularCountdown(dl, font, drawPx, new Vector2(cursorX + prefixW, drawY), accentU32, shadowU32, view.Remaining!.Value, view.Estimated, drawMetrics);
            }
            else
            {
                FittedText fitted = _textFitter.Fit(
                    "pill:main", text, fontPx, mainAvailW, mainAvailH,
                    (px, str) => { var sz = CalcTextSizeAt(font, px, str); return (sz.X, sz.Y); });
                float yOffset = MathF.Max(0f, (textH - fitted.MeasuredHeight) * 0.5f);
                float drawY = cursorY + yOffset;
                dl.AddText(font, fitted.FontPx, new Vector2(cursorX + 1.5f, drawY + 1.5f), shadowU32, fitted.DisplayText);
                dl.AddText(font, fitted.FontPx, new Vector2(cursorX, drawY), accentU32, fitted.DisplayText);
            }

            float rowY = cursorY + textH + 5f;

            bool showBar = s.ShowDepletionBar && !townPaused &&
                view.Mode is TimerMode.Active or TimerMode.Paused && view.Remaining.HasValue && view.Duration > 0;
            if (showBar)
            {
                const float barH = 6f;
                Vector2 bMin = new(pMin.X + padX, rowY);
                Vector2 bMax = new(bMin.X + innerW, rowY + barH);
                dl.AddRectFilled(bMin, bMax, U32(surf), 3f, ImDrawFlags.RoundCornersAll);
                float frac = (float)HudPresentation.DepletionFraction(view);
                if (frac > 0.005f)
                    dl.AddRectFilled(bMin, new Vector2(bMin.X + innerW * frac, bMax.Y), U32(accent), 3f, ImDrawFlags.RoundCornersAll);
                float warnFrac = (float)HudPresentation.WarningFraction(view, s.WarningSeconds);
                if (warnFrac > 0f && warnFrac < 1f)
                {
                    float nx = bMin.X + innerW * warnFrac;
                    dl.AddLine(new Vector2(nx, bMin.Y - 1f), new Vector2(nx, bMax.Y + 1f), U32(primary), 1.5f);
                }
                dl.AddRect(bMin, bMax, U32(outline), 3f, 1f, ImDrawFlags.RoundCornersAll);
                rowY += barH + 5f;
            }

            if (showSp)
            {
                DrawSpMicroBar(dl, new Vector2(pMin.X + padX, rowY), innerW, spFraction, surf);
                rowY += 8f;
            }

            if (primerHint is not null)
            {
                float baseHintPx = Math.Max(12f, fontPx * 0.44f);
                float hintAvailH = MathF.Max(12f, (pMax.Y - (editing ? 20f : 4f)) - rowY);
                FittedText fittedHint = _textFitter.Fit(
                    "pill:hint", primerHint, baseHintPx, innerW, hintAvailH,
                    (px, str) => { var sz = CalcTextSizeAt(font, px, str); return (sz.X, sz.Y); });
                dl.AddText(font, fittedHint.FontPx, new Vector2(pMin.X + padX, rowY), U32(primary), fittedHint.DisplayText);
            }

            if (editing) DrawEditFooter(dl, pMin, size, primary);
        }
        finally
        {
            dl.PopClipRect();
        }
    }

    internal static Vector2 MeasureRadialDonutLayout(
        int fontPx, string? primerHint, bool showSp, bool editing, Vector2 vpSize,
        Func<float, string, Vector2> measureHintText)
    {
        float maxW = float.IsFinite(vpSize.X) && vpSize.X > 64f ? vpSize.X - 16f : float.MaxValue;
        float maxH = float.IsFinite(vpSize.Y) && vpSize.Y > 64f ? vpSize.Y - 16f : float.MaxValue;
        float diameter = Math.Clamp(fontPx * 3.1f, 84f, MathF.Min(240f, MathF.Max(84f, maxW - 24f)));

        float hintW = 0f;
        float hintH = 0f;
        if (primerHint is not null)
        {
            float hintPx = Math.Max(11f, fontPx * 0.42f);
            Vector2 hs = measureHintText(hintPx, DynamicTextFitter.CanonicalizeDigits(primerHint));
            hintW = hs.X;
            hintH = Math.Max(16f, MathF.Ceiling(hs.Y) + 4f);
        }

        float rawW = Math.Max(editing ? 290f : 104f, Math.Max(diameter + 24f, hintW + 20f));
        float extraH = (showSp ? 10f : 0f) + hintH + (editing ? 24f : 0f);
        return new Vector2(
            MathF.Min(MathF.Ceiling(rawW), maxW),
            MathF.Min(MathF.Ceiling(diameter + 20f + extraH), maxH));
    }

    internal static Vector2 MeasureRadialDonut(int fontPx, string? primerHint, bool showSp, bool editing) =>
        MeasureRadialDonutLayout(
            fontPx, primerHint, showSp, editing, new Vector2(float.MaxValue, float.MaxValue),
            static (px, s) => new Vector2(s.Length * px * 0.62f, px * 1.15f));

    private static Vector2 MeasureRadialDonutForViewport(int fontPx, string? primerHint, bool showSp, bool editing, Vector2 vpSize)
    {
        var font = ImGui.GetFont();
        return MeasureRadialDonutLayout(
            fontPx, primerHint, showSp, editing, vpSize,
            (px, t) => CalcTextSizeAt(font, px, t));
    }

    internal static Vector2 ComputeRadialCountdownOrigin(Vector2 center, double remaining, bool estimated, TabularMetrics numMetrics)
    {
        float totalW = numMetrics.MeasureCountdownWidth(remaining, estimated);
        return new Vector2(center.X - totalW * 0.5f, center.Y - numMetrics.LineH * 0.35f);
    }

    internal static float SafeCircleChordWidth(float radius, float verticalOffset)
    {
        float absY = MathF.Abs(verticalOffset);
        if (absY >= radius) return 0f;
        return 2f * MathF.Sqrt(MathF.Max(0f, radius * radius - absY * absY));
    }

    internal static RadialInnerFit ComputeRadialInnerFit(
        float diameter,
        int fontPx,
        bool hasGlyph,
        bool isTabular,
        double? remaining,
        bool estimated,
        string centerText,
        string tag,
        DynamicTextFitter fitter,
        Func<float, string, Vector2> measureAtPx,
        Func<float, TabularMetrics> getMetrics)
    {
        float radius = diameter * 0.5f - 6f;
        float thickness = Math.Clamp(radius * 0.17f, 5f, 14f);
        float innerHoleRadius = MathF.Max(14f, radius - thickness * 0.5f - 4f);

        float glyphR = hasGlyph ? Math.Clamp(innerHoleRadius * 0.16f, 3.5f, 9f) : 0f;
        float baseNumPx = Math.Clamp(fontPx * 0.95f, 12f, 96f);

        // Inscribed chord width at ±36% of inner hole radius keeps text corners well inside the ring stroke.
        float numAvailW = MathF.Max(14f, SafeCircleChordWidth(innerHoleRadius, innerHoleRadius * 0.36f) - 2f);
        float numAvailH = MathF.Max(12f, innerHoleRadius * (hasGlyph ? 0.78f : 0.92f));

        float numPx;
        float numW;
        float numH;
        string displayCenter;

        if (isTabular && remaining.HasValue)
        {
            TabularMetrics baseMetrics = getMetrics(baseNumPx);
            float canonW = baseMetrics.MeasureCountdownWidth(remaining.Value, estimated);
            float numScale = fitter.ComputeScale("donut:num", canonW, baseMetrics.LineH, numAvailW, numAvailH, minScale: 0.35f);
            numPx = MathF.Max(8f, baseNumPx * numScale);
            TabularMetrics fittedMetrics = numScale >= 0.999f ? baseMetrics : getMetrics(numPx);
            numW = fittedMetrics.MeasureCountdownWidth(remaining.Value, estimated);
            numH = fittedMetrics.LineH;

            // Verify actual top/bottom corner chord containment; step down cleanly if needed.
            float cornerChord = MathF.Max(12f, SafeCircleChordWidth(innerHoleRadius, numH * 0.52f) - 2f);
            while (numScale > 0.35f + 1e-4f && numW > cornerChord + 0.25f)
            {
                numScale = MathF.Max(0.35f, MathF.Round((numScale - DynamicTextFitter.QuantizeStep) * DynamicTextFitter.QuantizeInvStep) / DynamicTextFitter.QuantizeInvStep);
                numPx = MathF.Max(8f, baseNumPx * numScale);
                fittedMetrics = getMetrics(numPx);
                numW = fittedMetrics.MeasureCountdownWidth(remaining.Value, estimated);
                numH = fittedMetrics.LineH;
                cornerChord = MathF.Max(12f, SafeCircleChordWidth(innerHoleRadius, numH * 0.52f) - 2f);
            }
            displayCenter = "";
        }
        else
        {
            FittedText fittedNum = fitter.Fit(
                "donut:num", centerText, baseNumPx, numAvailW, numAvailH,
                (px, s) => { var v = measureAtPx(px, s); return (v.X, v.Y); },
                minScale: 0.35f);
            numPx = fittedNum.FontPx;
            numW = fittedNum.MeasuredWidth;
            numH = fittedNum.MeasuredHeight;
            displayCenter = fittedNum.DisplayText;
        }

        float numOffsetY = -numH * 0.42f;
        float tagOffsetY = numOffsetY + numH + 2f;
        float maxTagBottom = innerHoleRadius * 0.88f;
        float tagAvailH = MathF.Max(8f, maxTagBottom - tagOffsetY);
        float baseTagPx = Math.Clamp(numPx * 0.42f, 9f, 22f);
        float tagBottomY = MathF.Min(innerHoleRadius * 0.90f, tagOffsetY + MathF.Min(tagAvailH, baseTagPx * 1.15f));
        float tagAvailW = MathF.Max(12f, SafeCircleChordWidth(innerHoleRadius, tagBottomY) - 2f);

        FittedText fittedTag = fitter.Fit(
            "donut:tag", tag, baseTagPx, tagAvailW, tagAvailH,
            (px, s) => { var v = measureAtPx(px, s); return (v.X, v.Y); },
            minScale: 0.45f);

        float glyphCenterOffsetY = hasGlyph
            ? MathF.Max(-innerHoleRadius + glyphR + 2f, numOffsetY - glyphR - 3f)
            : 0f;

        return new RadialInnerFit(
            innerHoleRadius,
            numPx, numW, numH, displayCenter,
            fittedTag.FontPx, fittedTag.MeasuredWidth, fittedTag.MeasuredHeight, fittedTag.DisplayText,
            glyphR, glyphCenterOffsetY, numOffsetY, tagOffsetY);
    }

    private void DrawRadialDonut(
        ImDrawListPtr dl, Vector2 pMin, Vector2 size, int fontPx, TimerView view, Settings s,
        UiThemePalette palette, HudAlertFrame alert, Vector4 accent, float alpha, float pulse, bool townPaused,
        string? primerHint, bool showSp, float spFraction, bool editing)
    {
        Vector2 pMax = pMin + size;
        float diameter = Math.Clamp(fontPx * 3.1f, 84f, MathF.Min(240f, MathF.Max(84f, size.X - 24f)));
        float radius = diameter * 0.5f - 6f;
        float thickness = Math.Clamp(radius * 0.17f, 5f, 14f);
        Vector2 center = new(pMin.X + size.X * 0.5f, pMin.Y + 10f + diameter * 0.5f);

        Vector4 surfLowest = ToVec4(palette.SurfaceLowest, alpha);
        Vector4 surf = ToVec4(palette.Surface);
        Vector4 outline = ToVec4(palette.Outline);
        Vector4 primary = ToVec4(palette.Primary);
        Vector4 muted = ToVec4(palette.OnSurfaceVariant);

        Vector4 bgCol = alert.BlackBackground
            ? new Vector4(0.03f, 0.04f, 0.06f, Math.Min(1f, alpha + 0.08f))
            : surfLowest;
        Vector4 ringBorder = alert.Enlarged
            ? Vector4.Lerp(CrimsonCol, FlashGoldCol, pulse)
            : pulse > 0f
                ? Vector4.Lerp(outline, accent, 0.5f + 0.5f * pulse)
                : outline;

        dl.AddRectFilled(pMin, pMax, U32(bgCol), 12f, ImDrawFlags.RoundCornersAll);
        dl.AddRect(pMin, pMax, U32(ringBorder), 12f, alert.Enlarged ? 2.5f : 1.25f, ImDrawFlags.RoundCornersAll);

        dl.PushClipRect(pMin + new Vector2(2f, 2f), pMax - new Vector2(2f, 2f), true);
        try
        {
            // Single-arc background track (never multi-ring per Blascheck et al. 2019!)
            dl.AddCircle(center, radius, U32(surf), 48, thickness);

            float frac = (float)HudPresentation.DepletionFraction(view);
            float startAngle = -MathF.PI * 0.5f;
            if (frac > 0.005f && !townPaused)
            {
                float endAngle = startAngle + MathF.PI * 2f * frac;
                dl.PathClear();
                dl.PathArcTo(center, radius, startAngle, endAngle, 48);
                dl.PathStroke(U32(accent), thickness, ImDrawFlags.None);
            }
            else if (view.Mode == TimerMode.Expired && !townPaused)
            {
                dl.AddCircle(center, radius, U32(Vector4.Lerp(CrimsonCol, FlashGoldCol, pulse)), 48, thickness);
            }

            float warnFrac = (float)HudPresentation.WarningFraction(view, s.WarningSeconds);
            if (warnFrac > 0f && warnFrac < 1f && !townPaused && view.Mode == TimerMode.Active)
            {
                float wa = startAngle + MathF.PI * 2f * warnFrac;
                Vector2 dir = new(MathF.Cos(wa), MathF.Sin(wa));
                dl.AddLine(center + dir * (radius - thickness * 0.65f), center + dir * (radius + thickness * 0.65f), U32(primary), 2f);
            }

            var font = ImGui.GetFont();
            bool hasGlyph = !townPaused && view.Reaction != Reaction.Any;
            bool isTabular = IsTabularCountdown(view, townPaused);
            string centerText = townPaused
                ? "TOWN"
                : view.Mode switch
                {
                    TimerMode.Active => "ACT",
                    TimerMode.Paused => "PAUSE",
                    TimerMode.Expired => "SPIKE!",
                    TimerMode.Error => "ERR",
                    _ => "READY"
                };
            string tag = townPaused ? "PAUSED" : HudPresentation.ShortTag(view.Reaction);

            RadialInnerFit inner = ComputeRadialInnerFit(
                diameter, fontPx, hasGlyph, isTabular, view.Remaining, view.Estimated,
                centerText, tag, _textFitter,
                (px, str) => CalcTextSizeAt(font, px, str),
                px => GetTabularMetrics(font, px));

            if (hasGlyph && inner.GlyphRadius > 0f)
            {
                DrawVectorCvdGlyph(dl, view.Reaction, new Vector2(center.X, center.Y + inner.GlyphCenterOffsetY), inner.GlyphRadius, U32(accent));
            }

            if (isTabular)
            {
                var numMetrics = GetTabularMetrics(font, inner.NumPx);
                Vector2 numOrigin = new(center.X - inner.NumWidth * 0.5f, center.Y + inner.NumOffsetY);
                DrawTabularCountdown(dl, font, inner.NumPx, numOrigin, U32(accent), null, view.Remaining!.Value, view.Estimated, numMetrics);
            }
            else
            {
                dl.AddText(font, inner.NumPx, new Vector2(center.X - inner.NumWidth * 0.5f, center.Y + inner.NumOffsetY), U32(accent), inner.DisplayCenterText);
            }

            if (inner.DisplayTag.Length > 0)
            {
                dl.AddText(font, inner.TagPx, new Vector2(center.X - inner.TagWidth * 0.5f, center.Y + inner.TagOffsetY), U32(muted), inner.DisplayTag);
            }

            float rowY = pMin.Y + 12f + diameter;
            if (showSp)
            {
                DrawSpMicroBar(dl, new Vector2(pMin.X + 12f, rowY), MathF.Max(16f, size.X - 24f), spFraction, surf);
                rowY += 9f;
            }
            if (primerHint is not null)
            {
                float hintAvailW = MathF.Max(16f, size.X - 16f);
                float hintAvailH = MathF.Max(12f, (pMax.Y - (editing ? 20f : 4f)) - rowY);
                float baseHintPx = Math.Max(11f, fontPx * 0.42f);
                FittedText fittedHint = _textFitter.Fit(
                    "donut:hint", primerHint, baseHintPx, hintAvailW, hintAvailH,
                    (px, str) => { var sz = CalcTextSizeAt(font, px, str); return (sz.X, sz.Y); });
                float hx = pMin.X + MathF.Max(8f, (size.X - fittedHint.MeasuredWidth) * 0.5f);
                dl.AddText(font, fittedHint.FontPx, new Vector2(hx, rowY), U32(primary), fittedHint.DisplayText);
            }
            if (editing) DrawEditFooter(dl, pMin, size, primary);
        }
        finally
        {
            dl.PopClipRect();
        }
    }

    private static void DrawSpMicroBar(ImDrawListPtr dl, Vector2 pos, float width, float fraction, Vector4 trackCol)
    {
        const float h = 4f;
        Vector2 pMax = new(pos.X + width, pos.Y + h);
        dl.AddRectFilled(pos, pMax, U32(trackCol), 2f, ImDrawFlags.RoundCornersAll);
        Vector4 spCol = fraction < 0.10f ? CrimsonCol : fraction < 0.25f ? PyriteCol : AstralBlue;
        if (fraction > 0.005f)
            dl.AddRectFilled(pos, new Vector2(pos.X + width * fraction, pMax.Y), U32(spCol), 2f, ImDrawFlags.RoundCornersAll);
    }

    private void DrawEditFooter(ImDrawListPtr dl, Vector2 pMin, Vector2 size, Vector4 primary)
    {
        const string footerText = "DRAG • WHEEL FONT • CTRL+WHEEL ALPHA";
        var font = ImGui.GetFont();
        Vector2 br = pMin + size;
        float availW = MathF.Max(16f, size.X - 24f);
        FittedText fitted = _textFitter.Fit(
            "hud:edit-footer", footerText, 11f, availW, 15f,
            (px, str) => { var sz = CalcTextSizeAt(font, px, str); return (sz.X, sz.Y); });

        dl.PushClipRect(pMin + new Vector2(2f, 2f), br - new Vector2(2f, 2f), true);
        try
        {
            if (fitted.DisplayText.Length > 0)
            {
                float fy = pMin.Y + size.Y - MathF.Max(15f, fitted.MeasuredHeight + 3f);
                dl.AddText(font, fitted.FontPx, new Vector2(pMin.X + 8f, fy), U32(primary), fitted.DisplayText);
            }
            dl.AddTriangleFilled(new Vector2(br.X - 12f, br.Y - 2f), new Vector2(br.X - 2f, br.Y - 12f), new Vector2(br.X - 2f, br.Y - 2f), U32(primary));
        }
        finally
        {
            dl.PopClipRect();
        }
    }

    private void HandleInteractiveHud(Settings s, Vector2 hudMin, Vector2 hudSize, Vector2 vpPos, Vector2 vpSize, UiThemePalette palette, double now)
    {
        ImGui.SetNextWindowPos(hudMin, ImGuiCond.Always);
        ImGui.SetNextWindowSize(hudSize, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Vector4.Zero);

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing;
        try
        {
            try
            {
                if (ImGui.Begin("##AlchHudEditOverlay", flags))
                {
                    ImGui.InvisibleButton("##AlchHudDragZone", hudSize);
                    bool hovered = ImGui.IsItemHovered();
                    bool active = ImGui.IsItemActive();
                    var io = ImGui.GetIO();
                    Vector2 mouse = ImGui.GetMousePos();
                    Vector2 br = hudMin + hudSize;
                    bool inResizeGrip = mouse.X >= br.X - 18f && mouse.Y >= br.Y - 18f;

                    if (active && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                    {
                        BeginTransientEditFrom(s);
                        _resizingHud = inResizeGrip;
                        _draggingHud = !inResizeGrip;
                        _resizeStartMouseY = mouse.Y;
                        _resizeStartFont = _previewFontSizePixels;
                    }

                    if (active && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0.5f))
                    {
                        BeginTransientEditFrom(s);
                        if (_resizingHud)
                        {
                            int deltaPx = (int)MathF.Round((mouse.Y - _resizeStartMouseY) * 0.45f);
                            _previewFontSizePixels = Math.Clamp(_resizeStartFont + deltaPx, 10, 160);
                        }
                        else
                        {
                            _draggingHud = true;
                            Vector2 delta = ImGui.GetMouseDragDelta(ImGuiMouseButton.Left, 0.5f);
                            ImGui.ResetMouseDragDelta(ImGuiMouseButton.Left);
                            float maxW = Math.Max(1f, vpSize.X - hudSize.X);
                            float maxH = Math.Max(1f, vpSize.Y - hudSize.Y);
                            _previewHudX = Math.Clamp((hudMin.X + delta.X - vpPos.X) / maxW, 0, 1);
                            _previewHudY = Math.Clamp((hudMin.Y + delta.Y - vpPos.Y) / maxH, 0, 1);
                        }
                    }

                    // Persist interactive drag/resize ONLY ONCE on mouse release.
                    if ((_draggingHud || _resizingHud) && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
                    {
                        CommitTransientInteractiveEdit();
                    }

                    if (hovered && Math.Abs(io.MouseWheel) > 0.01f)
                    {
                        BeginTransientEditFrom(s);
                        int dir = io.MouseWheel > 0 ? 1 : -1;
                        if (io.KeyCtrl)
                            _previewHudOpacity = Math.Clamp(Math.Round(_previewHudOpacity + dir * 0.05, 2), 0.25, 1.0);
                        else
                            _previewFontSizePixels = Math.Clamp(_previewFontSizePixels + dir * 2, 10, 160);
                        _wheelDirty = true;
                        _lastWheelEdit = now;
                    }

                    var dl = ImGui.GetForegroundDrawList();
                    var font = ImGui.GetFont();
                    string lockText = $"{Math.Ceiling(Math.Max(0, _editUntil - now)):0}s";
                    Vector2 lockSize = CalcTextSizeAt(font, 11f, DynamicTextFitter.CanonicalizeDigits(lockText));
                    dl.PushClipRect(hudMin + new Vector2(2f, 2f), hudMin + hudSize - new Vector2(2f, 2f), true);
                    try
                    {
                        float lx = hudMin.X + MathF.Max(4f, hudSize.X - lockSize.X - 6f);
                        dl.AddText(font, 11f, new Vector2(lx, hudMin.Y + 4f), U32(ToVec4(palette.Primary)), lockText);
                    }
                    finally
                    {
                        dl.PopClipRect();
                    }
                }
            }
            finally
            {
                ImGui.End();
            }
        }
        finally
        {
            ImGui.PopStyleColor(1);
            ImGui.PopStyleVar(2);
        }
    }

    private void RenderQuickRespikePill(Vector2 hudMin, Vector2 hudSize, Vector2 vpPos, Vector2 vpSize, UiThemePalette palette, PrimerColor primer)
    {
        string label = primer != PrimerColor.None ? $"Re-Spike ({primer})" : "Quick Re-Spike";
        var style = ImGui.GetStyle();
        Vector2 labelSize = ImGui.CalcTextSize(label, true);
        float maxPillW = MathF.Max(148f, vpSize.X - 16f);
        float pillW = Math.Clamp(MathF.Ceiling(labelSize.X + MathF.Max(28f, style.FramePadding.X * 2f + 16f)), 148f, maxPillW);
        float pillH = MathF.Max(28f, MathF.Ceiling(labelSize.Y + MathF.Max(12f, style.FramePadding.Y * 2f + 4f))); // WCAG 2.5.8 >= 24px minimum target size
        float posX = Math.Clamp(hudMin.X + (hudSize.X - pillW) * 0.5f, vpPos.X, Math.Max(vpPos.X, vpPos.X + vpSize.X - pillW));
        float belowY = hudMin.Y + hudSize.Y + 6f;
        float posY = belowY + pillH <= vpPos.Y + vpSize.Y
            ? belowY
            : Math.Max(vpPos.Y, hudMin.Y - pillH - 6f);
        Vector2 pos = new(MathF.Round(posX), MathF.Round(posY));

        ImGui.SetNextWindowPos(pos, ImGuiCond.Always);
        ImGui.SetNextWindowSize(new Vector2(pillW, pillH), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 12f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.Button, ToVec4(palette.SurfaceHigh));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Lighten(ToVec4(palette.SurfaceHigh), 0.08f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, ToVec4(palette.Primary));
        ImGui.PushStyleColor(ImGuiCol.Border, ToVec4(palette.Primary));
        ImGui.PushStyleColor(ImGuiCol.Text, ToVec4(palette.OnSurface));

        var flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
                    ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing;
        try
        {
            try
            {
                if (ImGui.Begin("##AlchQuickRespikePill", flags))
                {
                    if (ImGui.Button(label, new Vector2(pillW, pillH)))
                        _engine.TryInvokeQuickRespike(out _statusMessage);
                }
            }
            finally
            {
                ImGui.End();
            }
        }
        finally
        {
            ImGui.PopStyleColor(6);
            ImGui.PopStyleVar(4);
        }
    }

    private static Vector2 FitButtonSize(string label, float minWidth = 0f, float minHeight = 0f)
    {
        var style = ImGui.GetStyle();
        Vector2 textSz = ImGui.CalcTextSize(label, true);
        float w = MathF.Max(minWidth, MathF.Ceiling(textSz.X + style.FramePadding.X * 2f + 10f));
        float h = MathF.Max(minHeight, MathF.Ceiling(textSz.Y + style.FramePadding.Y * 2f + 4f));
        return new Vector2(w, h);
    }

    private static Vector2 FitMaxButtonSize(string labelA, string labelB, float minWidth = 0f, float minHeight = 0f)
    {
        Vector2 a = FitButtonSize(labelA, minWidth, minHeight);
        Vector2 b = FitButtonSize(labelB, minWidth, minHeight);
        return new Vector2(MathF.Max(a.X, b.X), MathF.Max(a.Y, b.Y));
    }

    private static void SameLineIfFits(float nextItemWidth)
    {
        var style = ImGui.GetStyle();
        float lastRight = ImGui.GetItemRectMax().X;
        float contentRight = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (lastRight + style.ItemSpacing.X + nextItemWidth <= contentRight)
            ImGui.SameLine();
    }

    private static void TextColoredWrapped(Vector4 color, string text)
    {
        ImGui.PushTextWrapPos(0f);
        try { ImGui.TextColored(color, text); }
        finally { ImGui.PopTextWrapPos(); }
    }

    private static float MeasureColumnWidth(string header, string sampleContent, float minWidth)
    {
        var style = ImGui.GetStyle();
        float pad = style.CellPadding.X * 2f + 14f;
        float wHeader = ImGui.CalcTextSize(header, true).X + pad;
        float wSample = ImGui.CalcTextSize(sampleContent, true).X + pad;
        return MathF.Ceiling(MathF.Max(minWidth, MathF.Max(wHeader, wSample)));
    }

    // ImGui.InputInt with step=1 renders [-] and [+] buttons (GetFrameHeight() * 2); ensure 2-digit values (Bar 10..20, Slot 10) never clip.
    internal static float ComputeTwoDigitStepperColumnWidth(
        float twoDigitWidth,
        float frameHeight,
        float itemInnerSpacingX,
        float framePaddingX,
        float headerWidthWithPadding)
    {
        float stepperMinW = MathF.Ceiling(
            twoDigitWidth +
            (frameHeight * 2f) +
            (itemInnerSpacingX * 2f) +
            (framePaddingX * 2f) +
            12f);
        return MathF.Max(MathF.Max(108f, headerWidthWithPadding), stepperMinW);
    }

    private void RenderControlWindow(Dh5Plugin plugin, Dh5HudSnapshot snap, Settings settings, UiThemePalette palette, double now)
    {
        bool quickCastOpen = false;
        PushTheme(palette);
        try
        {
            var vp = ImGui.GetMainViewport();
            float dpiScale = Math.Clamp(ImGui.GetFontSize() / 13f, 1.0f, 2.2f);
            Vector2 scaledDefaultSize = new(
                MathF.Min(MathF.Ceiling(DefaultControlWindowSize.X * dpiScale), MathF.Max(360f, vp.Size.X - 32f)),
                MathF.Min(MathF.Ceiling(DefaultControlWindowSize.Y * dpiScale), MathF.Max(300f, vp.Size.Y - 32f)));

            if (_resetWindowPending)
            {
                _resetWindowPending = false;
                Vector2 centered = vp.Pos + new Vector2(
                    Math.Max(0f, (vp.Size.X - scaledDefaultSize.X) * 0.5f),
                    Math.Max(0f, (vp.Size.Y - scaledDefaultSize.Y) * 0.5f));
                ImGui.SetNextWindowPos(centered, ImGuiCond.Always);
                ImGui.SetNextWindowSize(scaledDefaultSize, ImGuiCond.Always);
            }
            else
            {
                ImGui.SetNextWindowSize(scaledDefaultSize, ImGuiCond.FirstUseEver);
            }

            bool visible = plugin.WindowVisible;
            try
            {
                if (ImGui.Begin(ControlWindowTitle, ref visible, ImGuiWindowFlags.NoCollapse))
                {
                    plugin.WindowVisible = visible;
                    RenderHeaderStrip(snap, palette, now);

                    if (ImGui.BeginTabBar("##AlchTabs", ImGuiTabBarFlags.FittingPolicyScroll))
                    {
                        try
                        {
                            if (BeginAccentTab("HUD", palette))
                            {
                                try { RenderHudTab(settings, palette, now); }
                                finally { ImGui.EndTabItem(); }
                            }
                            if (BeginAccentTab("Spikes", palette))
                            {
                                try { RenderSpikesTab(snap, settings, palette); }
                                finally { ImGui.EndTabItem(); }
                            }
                            if (BeginAccentTab("Quick-Cast", palette))
                            {
                                quickCastOpen = true;
                                try { RenderQuickCastTab(snap, settings, palette); }
                                finally { ImGui.EndTabItem(); }
                            }
                            if (BeginAccentTab("Diagnostics", palette))
                            {
                                try { RenderDiagnosticsTab(snap, settings, palette); }
                                finally { ImGui.EndTabItem(); }
                            }
                        }
                        finally
                        {
                            ImGui.EndTabBar();
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(_statusMessage))
                    {
                        ImGui.Separator();
                        TextColoredWrapped(ToVec4(palette.Primary), _statusMessage);
                    }
                }
                else
                {
                    plugin.WindowVisible = visible;
                }
            }
            finally
            {
                ImGui.End();
            }
        }
        finally
        {
            PopTheme();
        }

        if (!quickCastOpen && _capturingHotkey)
        {
            _capturingHotkey = false;
            _engine.HotkeyCaptureActive = false;
        }
    }

    private void RenderHeaderStrip(Dh5HudSnapshot snap, UiThemePalette palette, double now)
    {
        var view = HudPresentation.LiveViewForRender(snap.View, now);
        bool townPaused = view.InTown && view.Mode == TimerMode.Paused;
        Vector4 muted = ToVec4(palette.OnSurfaceVariant);
        Vector4 col = townPaused
            ? muted
            : view.Mode == TimerMode.Expired ? CrimsonCol : ReactionColor(view.Reaction);

        var font = ImGui.GetFont();
        float fontPx = ImGui.GetFontSize();
        var metrics = GetTabularMetrics(font, fontPx);
        float availW = MathF.Max(80f, ImGui.GetContentRegionAvail().X);
        float badgeColW = MathF.Min(availW, ComputeHeaderBadgeColumnWidth(metrics, t => CalcTextSizeAt(font, fontPx, t)));

        float startLocalX = ImGui.GetCursorPosX();
        Vector2 screenPos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        uint colU32 = U32(col);

        dl.PushClipRect(screenPos, new Vector2(screenPos.X + badgeColW, screenPos.Y + metrics.LineH + 2f), true);
        try
        {
            if (IsTabularCountdown(view, townPaused))
            {
                string prefix = $"{HudPresentation.CvdSymbol(view.Reaction)} {CountdownPrefix(view, false)}";
                float canonW = metrics.GetPrefixWidth(prefix, t => CalcTextSizeAt(font, fontPx, t)) +
                               metrics.MeasureCountdownWidth(view.Remaining!.Value, view.Estimated);
                float scale = _textFitter.ComputeScale("ctrl:header-badge", canonW, metrics.LineH, badgeColW, metrics.LineH + 2f);
                float drawPx = MathF.Max(8f, fontPx * scale);
                var drawMetrics = scale >= 0.999f ? metrics : GetTabularMetrics(font, drawPx);
                dl.AddText(font, drawPx, screenPos, colU32, prefix);
                float prefixW = drawMetrics.GetPrefixWidth(prefix, t => CalcTextSizeAt(font, drawPx, t));
                DrawTabularCountdown(dl, font, drawPx, new Vector2(screenPos.X + prefixW, screenPos.Y),
                    colU32, null, view.Remaining!.Value, view.Estimated, drawMetrics);
            }
            else
            {
                string badge = $"{HudPresentation.CvdSymbol(view.Reaction)} {HudPresentation.Text(view, false)}";
                FittedText fitted = _textFitter.Fit(
                    "ctrl:header-badge", badge, fontPx, badgeColW, metrics.LineH + 2f,
                    (px, str) => { var sz = CalcTextSizeAt(font, px, str); return (sz.X, sz.Y); });
                dl.AddText(font, fitted.FontPx, screenPos, colU32, fitted.DisplayText);
            }
        }
        finally
        {
            dl.PopClipRect();
        }

        // Fixed X column prevents proportional-digit twitch on "• Detail" and "• SP".
        ImGui.Dummy(new Vector2(badgeColW, metrics.LineH));
        string detailStr = $"•  {view.Detail}";
        float detailW = ImGui.CalcTextSize(detailStr, true).X;
        if (badgeColW + 8f + detailW <= availW)
        {
            ImGui.SameLine(startLocalX + badgeColW + 8f);
            ImGui.TextColored(muted, detailStr);
        }
        else
        {
            TextColoredWrapped(muted, detailStr);
        }

        if (snap.SpellPointsMax is > 0 && snap.SpellPointsCurrent.HasValue)
        {
            string spStr = $"  •  SP {snap.SpellPointsCurrent}/{snap.SpellPointsMax}";
            SameLineIfFits(ImGui.CalcTextSize(spStr, true).X);
            ImGui.TextColored(AstralBlue, spStr);
        }
        ImGui.Spacing();
    }

    private void RenderHudTab(Settings readOnlySettings, UiThemePalette palette, double now)
    {
        Settings? edited = null;
        Settings Edit() => edited ??= readOnlySettings.Copy();

        bool enabled = readOnlySettings.HudEnabled;
        if (ImGui.Checkbox("Show In-Frame HUD", ref enabled)) Edit().HudEnabled = enabled;

        bool autoHide = readOnlySettings.AutoHideWhenNotAlchemist;
        if (ImGui.Checkbox("Auto-hide idle HUD on non-Alchemist characters", ref autoHide))
            Edit().AutoHideWhenNotAlchemist = autoHide;

        int themeIndex = (int)readOnlySettings.Theme;
        if (ImGui.Combo("UI Theme", ref themeIndex, ThemeLabels, ThemeLabels.Length))
            Edit().Theme = (UiTheme)themeIndex;

        int modeIndex = (int)readOnlySettings.HudMode;
        if (ImGui.Combo("HUD Style", ref modeIndex, HudModeLabels, HudModeLabels.Length))
            Edit().HudMode = (HudDisplayMode)modeIndex;

        int fontPx = _hasTransientEdit ? _previewFontSizePixels : readOnlySettings.FontSizePixels;
        if (ImGui.SliderInt("Font Size (px)", ref fontPx, 10, 160))
        {
            ClearTransientEdit();
            Edit().FontSizePixels = fontPx;
        }

        float opacity = (float)(_hasTransientEdit ? _previewHudOpacity : readOnlySettings.HudOpacity);
        if (ImGui.SliderFloat("HUD Opacity", ref opacity, 0.25f, 1.0f, "%.2f"))
        {
            ClearTransientEdit();
            Edit().HudOpacity = Math.Round(opacity, 2);
        }

        bool showBar = readOnlySettings.ShowDepletionBar;
        if (ImGui.Checkbox("Show Smooth Depletion Bar & Warning Notch", ref showBar))
            Edit().ShowDepletionBar = showBar;

        bool showSp = readOnlySettings.ShowSpellPointsBar;
        if (ImGui.Checkbox("Show Astral Blue Spell Points Micro-Bar", ref showSp))
            Edit().ShowSpellPointsBar = showSp;

        if (edited is not null) CommitSettings(edited);

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        Vector2 previewBtnSz = FitButtonSize("Preview (12s + Alert)", 0f, 30f);
        Vector2 editBtnSz = FitMaxButtonSize("Lock HUD Now", "Move / Resize (20s)", 0f, 30f);
        Vector2 resetBtnSz = FitButtonSize("Reset Layout", 0f, 30f);

        if (ImGui.Button("Preview (12s + Alert)", previewBtnSz)) StartPreview();
        SameLineIfFits(editBtnSz.X);
        bool editing = now < _editUntil;
        if (ImGui.Button(editing ? "Lock HUD Now" : "Move / Resize (20s)", editBtnSz))
        {
            if (editing)
            {
                _editUntil = now;
                if (_hasTransientEdit) CommitTransientInteractiveEdit();
            }
            else
            {
                StartEditMode();
            }
        }
        SameLineIfFits(resetBtnSz.X);
        if (ImGui.Button("Reset Layout", resetBtnSz))
        {
            _engine.ResetHudLayout();
            ResetLayout();
        }
        TextColoredWrapped(ToVec4(palette.OnSurfaceVariant), "While Move/Resize is active: drag HUD, scroll wheel for font px, Ctrl+wheel for opacity.");
    }

    private void RenderSpikesTab(Dh5HudSnapshot snap, Settings readOnlySettings, UiThemePalette palette)
    {
        Settings? edited = null;
        Settings Edit() => edited ??= readOnlySettings.Copy();

        float warn = (float)readOnlySettings.WarningSeconds;
        if (ImGui.SliderFloat("Pre-Expiry Warning (sec)", ref warn, 0f, 10f, "%.1f s"))
            Edit().WarningSeconds = Math.Round(warn, 1);

        int alertSec = readOnlySettings.RespikeAlertSeconds;
        if (ImGui.SliderInt("Re-Spike Alert Pulse (sec, 0 = off)", ref alertSec, 0, 60))
            Edit().RespikeAlertSeconds = alertSec;

        bool sound = readOnlySettings.SoundOnExpiry;
        if (ImGui.Checkbox("Play Sound on Expiry (MessageBeep)", ref sound))
            Edit().SoundOnExpiry = sound;

        bool town = readOnlySettings.SuppressAlertsInTown;
        if (ImGui.Checkbox("Suppress Re-Spike Alerts in Town / Shrines", ref town))
            Edit().SuppressAlertsInTown = town;

        if (edited is not null) CommitSettings(edited);

        ImGui.Spacing();
        ImGui.Separator();
        TextColoredWrapped(ToVec4(palette.Primary), "Alchemist Reaction Primer Reference (CVD-Safe)");
        TextColoredWrapped(PyriteCol, "  ▲ PYR  Pyrite    (Crimsonite + Gildleaf)  → Cast Ceruleite to break");
        TextColoredWrapped(OrchidiumCol, "  ◆ ORC  Orchidium (Crimsonite + Ceruleite) → Cast Gildleaf to break");
        TextColoredWrapped(VerdaniteCol, "  ✚ VRD  Verdanite (Gildleaf + Ceruleite)   → Cast Crimsonite to break");
        if (snap.View.BaseStance != Reaction.Any)
        {
            string? next = ReactionMatcher.NextPrimerFor(snap.View.BaseStance);
            string predictedSuffix = snap.PredictedNextSpike.HasValue ? $"  →  Next Spike: {snap.PredictedNextSpike.Value}" : "";
            ImGui.Spacing();
            TextColoredWrapped(ToVec4(palette.Primary), $"Active Stance: {snap.View.BaseStance}  →  Cast {next}{predictedSuffix}");
        }
    }

    private void RenderQuickCastTab(Dh5HudSnapshot snap, Settings readOnlySettings, UiThemePalette palette)
    {
        Settings? edited = null;
        Settings Edit() => edited ??= readOnlySettings.Copy();

        ImGui.TextWrapped("Configure stance-aware primer spells (Crimsonite, Gildleaf, Ceruleite) or a fallback slot for one-click, hotkey, or /alch respike casting without dropping mouselook or target selection (1 player action = 1 InvokeHotbar or InvokeAction).");
        ImGui.Spacing();

        bool enabled = readOnlySettings.QuickRespikeEnabled;
        if (ImGui.Checkbox("Enable Quick Re-Spike (InvokeHotbar / InvokeAction)", ref enabled))
            Edit().QuickRespikeEnabled = enabled;

        // Global Hotkey Recorder
        string currentHotkey = string.IsNullOrEmpty(readOnlySettings.QuickRespikeHotkey)
            ? "(Unassigned)"
            : readOnlySettings.QuickRespikeHotkey;
        string recLabel = _capturingHotkey ? "Press key... (Esc cancels)" : "Record Hotkey";
        Vector2 recBtnSz = FitMaxButtonSize("Press key... (Esc cancels)", "Record Hotkey", 0f, 26f);
        Vector2 clearBtnSz = FitButtonSize("Clear##Hotkey", 0f, 26f);

        ImGui.TextColored(ToVec4(palette.OnSurfaceVariant), $"Quick Re-Spike Hotkey: {currentHotkey}");
        SameLineIfFits(recBtnSz.X);
        if (ImGui.Button(recLabel, recBtnSz))
        {
            _capturingHotkey = !_capturingHotkey;
            _engine.HotkeyCaptureActive = _capturingHotkey;
        }
        SameLineIfFits(clearBtnSz.X);
        if (ImGui.Button("Clear##Hotkey", clearBtnSz))
        {
            _capturingHotkey = false;
            _engine.HotkeyCaptureActive = false;
            if (!string.IsNullOrEmpty(readOnlySettings.QuickRespikeHotkey))
                Edit().QuickRespikeHotkey = "";
            _statusMessage = "Quick Re-Spike hotkey cleared.";
        }

        if (_capturingHotkey)
        {
            _engine.HotkeyCaptureActive = true;
            if (TryCaptureHotkeyFromImGui(out bool cancelled, out string capturedChord))
            {
                _capturingHotkey = false;
                _engine.HotkeyCaptureActive = false;
                if (cancelled)
                {
                    _statusMessage = "Hotkey capture cancelled.";
                }
                else
                {
                    Edit().QuickRespikeHotkey = capturedChord;
                    _statusMessage = $"Quick Re-Spike hotkey set to {capturedChord}.";
                }
            }
        }

        ImGui.Spacing();
        Vector2 scanBtnSz = FitButtonSize("Scan Hotbars & Spellbook for Primers", 0f, 28f);
        Vector2 testBtnSz = FitButtonSize("Test Quick Re-Spike Now", 0f, 28f);
        if (ImGui.Button("Scan Hotbars & Spellbook for Primers", scanBtnSz))
        {
            PrimerScanResult scan = _engine.ScanForPrimerSpells();
            if (scan.FoundCount > 0)
            {
                Settings target = Edit();
                var parts = new List<string>(3);
                if (scan.Crimsonite is { } red)
                {
                    target.CrimsoniteBar = red.Bar;
                    target.CrimsoniteSlot = red.Slot;
                    target.CrimsoniteSpellDid = red.SpellDid;
                    parts.Add($"Crimsonite: {DescribeDetectedSlot(red)}");
                }
                if (scan.Gildleaf is { } yel)
                {
                    target.GildleafBar = yel.Bar;
                    target.GildleafSlot = yel.Slot;
                    target.GildleafSpellDid = yel.SpellDid;
                    parts.Add($"Gildleaf: {DescribeDetectedSlot(yel)}");
                }
                if (scan.Ceruleite is { } blu)
                {
                    target.CeruleiteBar = blu.Bar;
                    target.CeruleiteSlot = blu.Slot;
                    target.CeruleiteSpellDid = blu.SpellDid;
                    parts.Add($"Ceruleite: {DescribeDetectedSlot(blu)}");
                }
                _statusMessage = $"Detected {scan.FoundCount}/3 primers ({string.Join(" | ", parts)}).";
            }
            else
            {
                _statusMessage = $"No primer spells found (scanned {scan.HotbarSlotsScanned} hotbar slots, {scan.SpellbookSpellsScanned} spellbook entries).";
            }
        }
        SameLineIfFits(testBtnSz.X);
        if (ImGui.Button("Test Quick Re-Spike Now", testBtnSz))
            _engine.TryInvokeQuickRespike(out _statusMessage);

        ImGui.Spacing();
        TextColoredWrapped(ToVec4(palette.Primary), "Stance-Aware Primer Slots (Bar 1–20 / Slot 1–10, or Spell DID)");

        if (ImGui.BeginTable("##PrimerTargetsTable", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            try
            {
                var tblStyle = ImGui.GetStyle();
                float twoDigitW = ImGui.CalcTextSize("88").X;
                float barColW = ComputeTwoDigitStepperColumnWidth(
                    twoDigitW, ImGui.GetFrameHeight(), tblStyle.ItemInnerSpacing.X, tblStyle.FramePadding.X,
                    MeasureColumnWidth("Bar (0–20)", "88", 108f));
                float slotColW = ComputeTwoDigitStepperColumnWidth(
                    twoDigitW, ImGui.GetFrameHeight(), tblStyle.ItemInnerSpacing.X, tblStyle.FramePadding.X,
                    MeasureColumnWidth("Slot (0–10)", "88", 108f));
                float didColW = MeasureColumnWidth("Spell DID", "1888888888", 108f);

                ImGui.TableSetupColumn("Primer (Breaks Stance)", ImGuiTableColumnFlags.WidthStretch, 1.5f);
                ImGui.TableSetupColumn("Bar (0–20)", ImGuiTableColumnFlags.WidthFixed, barColW);
                ImGui.TableSetupColumn("Slot (0–10)", ImGuiTableColumnFlags.WidthFixed, slotColW);
                ImGui.TableSetupColumn("Spell DID", ImGuiTableColumnFlags.WidthFixed, didColW);
                ImGui.TableHeadersRow();

                RenderPrimerRow("Crimsonite (Verdanite)", CrimsonCol, "red",
                    readOnlySettings.CrimsoniteBar, readOnlySettings.CrimsoniteSlot, readOnlySettings.CrimsoniteSpellDid,
                    b => Edit().CrimsoniteBar = b, sl => Edit().CrimsoniteSlot = sl, d => Edit().CrimsoniteSpellDid = d);

                RenderPrimerRow("Gildleaf (Orchidium)", GildleafCol, "yel",
                    readOnlySettings.GildleafBar, readOnlySettings.GildleafSlot, readOnlySettings.GildleafSpellDid,
                    b => Edit().GildleafBar = b, sl => Edit().GildleafSlot = sl, d => Edit().GildleafSpellDid = d);

                RenderPrimerRow("Ceruleite (Pyrite)", CeruleiteCol, "blu",
                    readOnlySettings.CeruleiteBar, readOnlySettings.CeruleiteSlot, readOnlySettings.CeruleiteSpellDid,
                    b => Edit().CeruleiteBar = b, sl => Edit().CeruleiteSlot = sl, d => Edit().CeruleiteSpellDid = d);
            }
            finally
            {
                ImGui.EndTable();
            }
        }

        // Show live resolution preview for current stance
        var previewResolved = QuickRespikeResolver.Resolve(edited ?? readOnlySettings, snap.View.BaseStance);
        string resolvedDesc = QuickRespikeResolver.HasValidHotbar(previewResolved.Bar, previewResolved.Slot)
            ? $"Bar {previewResolved.Bar}, Slot {previewResolved.Slot}"
            : previewResolved.SpellDid > 0
                ? $"Spell DID {previewResolved.SpellDid}"
                : previewResolved.Source;
        TextColoredWrapped(ToVec4(palette.OnSurfaceVariant),
            $"Current Stance: {snap.View.BaseStance}  →  Active Target: {(previewResolved.Primer != PrimerColor.None ? previewResolved.Primer + " " : "")}({resolvedDesc})");

        ImGui.Spacing();
        if (ImGui.CollapsingHeader("Fallback / Generic Re-Spike Slot"))
        {
            int bar = readOnlySettings.QuickRespikeBar;
            if (ImGui.SliderInt("Generic Bar (0 = unset, 1–20)", ref bar, 0, 20))
                Edit().QuickRespikeBar = bar;

            int slot = readOnlySettings.QuickRespikeSlot;
            if (ImGui.SliderInt("Generic Slot (0 = unset, 1–10)", ref slot, 0, 10))
                Edit().QuickRespikeSlot = slot;

            int spellDid = readOnlySettings.QuickRespikeSpellDid;
            float didInputW = MathF.Max(160f, ImGui.CalcTextSize("1888888888").X + ImGui.GetStyle().FramePadding.X * 2f + 16f);
            ImGui.SetNextItemWidth(didInputW);
            if (ImGui.InputInt("Generic Spell DID (0 = unset)", ref spellDid, 0, 0))
                Edit().QuickRespikeSpellDid = Math.Max(0, spellDid);
        }

        if (edited is not null) CommitSettings(edited);

        ImGui.Spacing();
        ImGui.Separator();
        Vector4 muted = ToVec4(palette.OnSurfaceVariant);
        TextColoredWrapped(ToVec4(palette.Primary), "Chat Commands (/alch)");
        TextColoredWrapped(muted, "  /alch status                     — Show current spike, Alch lv, stance, next spike, SP");
        TextColoredWrapped(muted, "  /alch warn <0-10>                — Set pre-expiry warning seconds");
        TextColoredWrapped(muted, "  /alch hud [on|off|pill|donut]    — Toggle HUD or switch gauge mode");
        TextColoredWrapped(muted, "  /alch autohide [on|off]          — Toggle auto-hide idle HUD on non-Alchemists");
        TextColoredWrapped(muted, "  /alch town [on|off]              — Toggle town/shrine alert suppression");
        TextColoredWrapped(muted, "  /alch theme <eberron|cannith|feywild> — Switch DDO Material Dark theme");
        TextColoredWrapped(muted, "  /alch respike                    — Trigger stance-aware Quick Re-Spike");
        TextColoredWrapped(muted, "  /alch reset                      — Reset HUD position, size, and opacity");
    }

    private static void RenderPrimerRow(
        string label, Vector4 color, string idSuffix,
        int barVal, int slotVal, int didVal,
        Action<int> setBar, Action<int> setSlot, Action<int> setDid)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextColored(color, label);

        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1);
        int bar = barVal;
        if (ImGui.InputInt($"##bar_{idSuffix}", ref bar, 1, 5))
            setBar(Math.Clamp(bar, 0, 20));

        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1);
        int slot = slotVal;
        if (ImGui.InputInt($"##slot_{idSuffix}", ref slot, 1, 2))
            setSlot(Math.Clamp(slot, 0, 10));

        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1);
        int did = didVal;
        if (ImGui.InputInt($"##did_{idSuffix}", ref did, 0, 0))
            setDid(Math.Max(0, did));
    }

    private static string DescribeDetectedSlot(DetectedPrimerSlot slot)
    {
        string loc = QuickRespikeResolver.HasValidHotbar(slot.Bar, slot.Slot)
            ? $"B{slot.Bar}S{slot.Slot}"
            : $"DID {slot.SpellDid}";
        return string.IsNullOrWhiteSpace(slot.SpellName) ? loc : $"{slot.SpellName} ({loc})";
    }

    private static bool TryCaptureHotkeyFromImGui(out bool cancelled, out string normalizedChord)
    {
        cancelled = false;
        normalizedChord = "";
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false))
        {
            cancelled = true;
            return true;
        }

        var io = ImGui.GetIO();
        foreach (var (key, name) in CapturableHotkeyKeys)
        {
            if (!ImGui.IsKeyPressed(key, false)) continue;
            var chord = new HotkeyChord(io.KeyCtrl, io.KeyAlt, io.KeyShift, name);
            string normalized = HotkeyChord.Normalize(chord.ToString());
            if (!string.IsNullOrEmpty(normalized))
            {
                normalizedChord = normalized;
                return true;
            }
        }
        return false;
    }

    private static (ImGuiKey Key, string Name)[] BuildCapturableHotkeyKeys()
    {
        var list = new List<(ImGuiKey, string)>(72);
        for (int i = 0; i < 26; i++)
            list.Add((ImGuiKey.A + i, ((char)('A' + i)).ToString()));
        for (int i = 0; i < 10; i++)
            list.Add((ImGuiKey._0 + i, ((char)('0' + i)).ToString()));
        for (int i = 0; i < 24; i++)
            list.Add((ImGuiKey.F1 + i, "F" + (i + 1).ToString(CultureInfo.InvariantCulture)));
        for (int i = 0; i < 10; i++)
            list.Add((ImGuiKey.Keypad0 + i, "Num" + i.ToString(CultureInfo.InvariantCulture)));

        list.Add((ImGuiKey.Space, "Space"));
        list.Add((ImGuiKey.Tab, "Tab"));
        list.Add((ImGuiKey.Enter, "Enter"));
        list.Add((ImGuiKey.Backspace, "Backspace"));
        list.Add((ImGuiKey.Insert, "Insert"));
        list.Add((ImGuiKey.Delete, "Delete"));
        list.Add((ImGuiKey.Home, "Home"));
        list.Add((ImGuiKey.End, "End"));
        list.Add((ImGuiKey.PageUp, "PageUp"));
        list.Add((ImGuiKey.PageDown, "PageDown"));
        list.Add((ImGuiKey.UpArrow, "Up"));
        list.Add((ImGuiKey.DownArrow, "Down"));
        list.Add((ImGuiKey.LeftArrow, "Left"));
        list.Add((ImGuiKey.RightArrow, "Right"));
        list.Add((ImGuiKey.GraveAccent, "Tilde"));
        list.Add((ImGuiKey.Minus, "Minus"));
        list.Add((ImGuiKey.Equal, "Equals"));
        return list.ToArray();
    }

    private void RenderDiagnosticsTab(Dh5HudSnapshot snap, Settings readOnlySettings, UiThemePalette palette)
    {
        string charLabel = snap.CharacterId.HasValue
            ? (string.IsNullOrWhiteSpace(snap.CharacterName)
                ? snap.CharacterId.Value.ToString("X", CultureInfo.InvariantCulture)
                : $"{snap.CharacterName} ({snap.CharacterId.Value:X})")
            : "Offline";
        string alchLv = snap.AlchemistLevel.HasValue ? snap.AlchemistLevel.Value.ToString(CultureInfo.InvariantCulture) : "—";
        string nextSpike = snap.PredictedNextSpike.HasValue ? snap.PredictedNextSpike.Value.ToString() : "—";
        string profile = string.IsNullOrEmpty(_engine.ActiveCharacterKey) ? "(default)" : _engine.ActiveCharacterKey;

        TextColoredWrapped(ToVec4(palette.OnSurfaceVariant),
            $"Character: {charLabel} | Town: {(snap.InTown ? "Yes" : "No")} | /alch: {(_engine.ChatCommandRegistered ? "Active" : "Unavailable")}");
        TextColoredWrapped(ToVec4(palette.OnSurfaceVariant),
            $"Alch Lv: {alchLv} | Engine Stance: {snap.EngineStance} | Last Primer: {snap.MostRecentPrimer} | Next Spike: {nextSpike}");
        TextColoredWrapped(ToVec4(palette.OnSurfaceVariant), $"Profile: {profile}");
        ImGui.Spacing();

        float tableH = MathF.Max(185f, MathF.Ceiling(ImGui.GetTextLineHeightWithSpacing() * 9.5f));
        if (ImGui.BeginTable("##EffectsTable", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, new Vector2(0, tableH)))
        {
            try
            {
                float didW = MeasureColumnWidth("DID", "1888888888", 75f);
                float durW = MeasureColumnWidth("Dur", "888.8", 48f);
                float seenW = MeasureColumnWidth("Seen", "Saved", 58f);
                float ovrW = MeasureColumnWidth("Override", "Orchidium", 82f);

                ImGui.TableSetupColumn("DID", ImGuiTableColumnFlags.WidthFixed, didW);
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Dur", ImGuiTableColumnFlags.WidthFixed, durW);
                ImGui.TableSetupColumn("Seen", ImGuiTableColumnFlags.WidthFixed, seenW);
                ImGui.TableSetupColumn("Override", ImGuiTableColumnFlags.WidthFixed, ovrW);
                ImGui.TableHeadersRow();

                var effects = _engine.GetEffects().ToDictionary(x => x.Did);
                foreach (int id in readOnlySettings.EffectMappings.Keys)
                    if (!effects.ContainsKey(id)) effects[id] = new EffectInfo(id, "(saved mapping)", null, 0);

                foreach (var effect in effects.Values.OrderByDescending(e => ReactionMatcher.Match(e.Name, e.Duration).HasValue).ThenBy(e => e.Name))
                {
                    ImGui.PushID(effect.Did);
                    try
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        bool isSel = _selectedEffectDid == effect.Did;
                        if (ImGui.Selectable(effect.Did.ToString(CultureInfo.InvariantCulture), isSel, ImGuiSelectableFlags.SpanAllColumns))
                            _selectedEffectDid = effect.Did;
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(string.IsNullOrWhiteSpace(effect.Name) ? "(name unavailable)" : effect.Name);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(effect.Duration?.ToString("0.#", CultureInfo.InvariantCulture) ?? "?");
                        ImGui.TableNextColumn();
                        double age = Dh5TimerEngine.Now - effect.LastSeen;
                        ImGui.TextUnformatted(effect.LastSeen == 0 ? "Saved" : age < 2 ? "Now" : $"{age:0}s");
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(readOnlySettings.EffectMappings.TryGetValue(effect.Did, out var m) ? m.ToString() : "Auto");
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
            }
            finally
            {
                ImGui.EndTable();
            }
        }

        ImGui.Spacing();
        var style = ImGui.GetStyle();
        float comboW = MathF.Max(130f, MathF.Ceiling(ImGui.CalcTextSize("Orchidium").X + style.FramePadding.X * 2f + ImGui.GetFrameHeight() + 14f));
        Vector2 trackBtnSz = FitButtonSize("Track Selected", 0f, 28f);
        Vector2 clearOvrBtnSz = FitButtonSize("Clear Override", 0f, 28f);
        Vector2 scanEffBtnSz = FitButtonSize("Rescan Effects", 0f, 28f);
        Vector2 exportBtnSz = FitButtonSize("Export JSON", 0f, 28f);

        ImGui.SetNextItemWidth(comboW);
        ImGui.Combo("##OverrideReaction", ref _selectedReactionIndex, ReactionNames, ReactionNames.Length);
        SameLineIfFits(trackBtnSz.X);
        if (ImGui.Button("Track Selected", trackBtnSz))
        {
            if (_selectedEffectDid == 0) _statusMessage = "Select an effect row first.";
            else
            {
                Settings copy = readOnlySettings.Copy();
                copy.EffectMappings[_selectedEffectDid] = (Reaction)_selectedReactionIndex;
                CommitSettings(copy);
                _statusMessage = $"Mapped DID {_selectedEffectDid} -> {(Reaction)_selectedReactionIndex}.";
            }
        }
        SameLineIfFits(clearOvrBtnSz.X);
        if (ImGui.Button("Clear Override", clearOvrBtnSz))
        {
            if (_selectedEffectDid != 0 && readOnlySettings.EffectMappings.ContainsKey(_selectedEffectDid))
            {
                Settings copy = readOnlySettings.Copy();
                copy.EffectMappings.Remove(_selectedEffectDid);
                CommitSettings(copy);
                _statusMessage = $"Cleared override for DID {_selectedEffectDid}.";
            }
        }
        SameLineIfFits(scanEffBtnSz.X);
        if (ImGui.Button("Rescan Effects", scanEffBtnSz))
        {
            _engine.RequestEffectRescan();
            _statusMessage = "Requested one-shot active effects scan.";
        }
        SameLineIfFits(exportBtnSz.X);
        if (ImGui.Button("Export JSON", exportBtnSz))
        {
            try { _statusMessage = "Exported: " + _engine.ExportDiagnostics(); }
            catch (Exception e) { _statusMessage = "Export failed: " + e.Message; }
        }
    }

    private void CommitSettings(Settings s)
    {
        try
        {
            _engine.SaveSettings(s);
            _observedRevision = _engine.SettingsRevision;
        }
        catch (Exception e)
        {
            _statusMessage = "Save failed: " + e.Message;
        }
    }

    private static bool BeginAccentTab(string label, UiThemePalette palette)
    {
        bool open = ImGui.BeginTabItem(label);
        if (open)
        {
            Vector2 rMin = ImGui.GetItemRectMin();
            Vector2 rMax = ImGui.GetItemRectMax();
            ImGui.GetWindowDrawList().AddRectFilled(
                new Vector2(rMin.X + 2f, rMax.Y - 2.5f),
                new Vector2(rMax.X - 2f, rMax.Y),
                U32(ToVec4(palette.Primary)));
        }
        return open;
    }

    private static void DrawVectorCvdGlyph(ImDrawListPtr dl, Reaction reaction, Vector2 c, float r, uint col)
    {
        switch (reaction)
        {
            case Reaction.Pyrite:
                dl.AddTriangleFilled(new Vector2(c.X, c.Y - r), new Vector2(c.X + r, c.Y + r), new Vector2(c.X - r, c.Y + r), col);
                break;
            case Reaction.Orchidium:
                dl.AddTriangleFilled(new Vector2(c.X, c.Y - r), new Vector2(c.X + r, c.Y), new Vector2(c.X - r, c.Y), col);
                dl.AddTriangleFilled(new Vector2(c.X - r, c.Y), new Vector2(c.X + r, c.Y), new Vector2(c.X, c.Y + r), col);
                break;
            case Reaction.Verdanite:
                float arm = Math.Max(2f, r * 0.36f);
                dl.AddRectFilled(new Vector2(c.X - arm, c.Y - r), new Vector2(c.X + arm, c.Y + r), col);
                dl.AddRectFilled(new Vector2(c.X - r, c.Y - arm), new Vector2(c.X + r, c.Y + arm), col);
                break;
            default:
                dl.AddCircleFilled(c, r, col, 16);
                break;
        }
    }

    private static Vector4 ReactionColor(Reaction r) => r switch
    {
        Reaction.Pyrite => PyriteCol,
        Reaction.Orchidium => OrchidiumCol,
        Reaction.Verdanite => VerdaniteCol,
        _ => GenericCol
    };

    private static void PushTheme(UiThemePalette palette)
    {
        Vector4 sLowest = ToVec4(palette.SurfaceLowest);
        Vector4 sLow = ToVec4(palette.SurfaceLow);
        Vector4 surf = ToVec4(palette.Surface);
        Vector4 sHigh = ToVec4(palette.SurfaceHigh);
        Vector4 outline = ToVec4(palette.Outline);
        Vector4 primary = ToVec4(palette.Primary);
        Vector4 primaryActive = Lighten(primary, 0.09f);
        Vector4 onSurface = ToVec4(palette.OnSurface);
        Vector4 onVariant = ToVec4(palette.OnSurfaceVariant);

        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 8f);
        ImGui.PushStyleVar(ImGuiStyleVar.GrabRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 6f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14f, 12f));
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f, 5f));

        ImGui.PushStyleColor(ImGuiCol.WindowBg, sLowest);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, sLow);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, sHigh);
        ImGui.PushStyleColor(ImGuiCol.Border, outline);
        ImGui.PushStyleColor(ImGuiCol.Text, onSurface);
        ImGui.PushStyleColor(ImGuiCol.TextDisabled, onVariant);
        ImGui.PushStyleColor(ImGuiCol.TitleBg, sLow);
        ImGui.PushStyleColor(ImGuiCol.TitleBgActive, surf);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, surf);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, sHigh);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, sHigh);
        ImGui.PushStyleColor(ImGuiCol.Button, surf);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, sHigh);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, primary);
        ImGui.PushStyleColor(ImGuiCol.CheckMark, primary);
        ImGui.PushStyleColor(ImGuiCol.SliderGrab, primary);
        ImGui.PushStyleColor(ImGuiCol.SliderGrabActive, primaryActive);
        ImGui.PushStyleColor(ImGuiCol.Tab, sLow);
        ImGui.PushStyleColor(ImGuiCol.TabHovered, sHigh);
        ImGui.PushStyleColor(ImGuiCol.TabSelected, surf);
        ImGui.PushStyleColor(ImGuiCol.Header, sHigh);
        ImGui.PushStyleColor(ImGuiCol.HeaderHovered, Lighten(sHigh, 0.06f));
        ImGui.PushStyleColor(ImGuiCol.HeaderActive, primary);
        ImGui.PushStyleColor(ImGuiCol.TableHeaderBg, surf);
        ImGui.PushStyleColor(ImGuiCol.TableRowBg, sLow);
        ImGui.PushStyleColor(ImGuiCol.TableRowBgAlt, sLowest);
        ImGui.PushStyleColor(ImGuiCol.Separator, outline);
    }

    private static void PopTheme()
    {
        ImGui.PopStyleColor(27);
        ImGui.PopStyleVar(8);
    }

    private static Vector4 ToVec4(ThemeRgb c, float a = 1f) => new(c.R / 255f, c.G / 255f, c.B / 255f, a);
    private static Vector4 Hex(byte r, byte g, byte b, float a) => new(r / 255f, g / 255f, b / 255f, a);
    private static Vector4 Lighten(Vector4 c, float d) => new(Math.Min(1f, c.X + d), Math.Min(1f, c.Y + d), Math.Min(1f, c.Z + d), c.W);
    private static uint U32(Vector4 c) => ImGui.ColorConvertFloat4ToU32(c);
}
