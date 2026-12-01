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
    private static readonly Dictionary<(uint FontId, float Density, int FontPx), TabularMetrics> s_tabularCache = new();

    private static readonly (ImGuiKey Key, string Name)[] CapturableHotkeyKeys = BuildCapturableHotkeyKeys();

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
            ? MeasureRadialDonut(fontPx, primerHint, showSp, editing)
            : MeasureCompactPill(fontPx, text, view, demo, s, townPaused, primerHint, showSp, editing);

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

    private static Vector2 CalcTextSizeAt(ImFontPtr font, float pixelSize, string text)
    {
        ImGui.PushFont(font, pixelSize);
        try { return ImGui.CalcTextSize(text); }
        finally { ImGui.PopFont(); }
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

    private static TabularMetrics GetTabularMetrics(ImFontPtr font, int fontPx)
    {
        var key = (font.FontId, font.CurrentRasterizerDensity, fontPx);
        if (s_tabularCache.TryGetValue(key, out var cached))
            return cached;

        ImGui.PushFont(font, fontPx);
        try
        {
            var created = MeasureTabularMetrics(static t => ImGui.CalcTextSize(t));
            if (s_tabularCache.Count >= 64) s_tabularCache.Clear();
            s_tabularCache[key] = created;
            return created;
        }
        finally
        {
            ImGui.PopFont();
        }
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
        Func<string, Vector2> measureText, Func<float, string, Vector2> measureHintText)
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
            textW = measureText(text).X;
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
            var hs = measureHintText(hintPx, primerHint);
            hintW = hs.X;
            hintH = hs.Y + 4f;
        }

        float w = Math.Max(editing ? 290f : 120f, Math.Max(glyphW + textW, hintW) + padX * 2f);
        float h = padY * 2f + textH + (showBar ? 11f : 0f) + (showSp ? 8f : 0f) + hintH + (editing ? 22f : 0f);
        return new Vector2(MathF.Ceiling(w), MathF.Ceiling(h));
    }

    private static Vector2 MeasureCompactPill(int fontPx, string text, TimerView view, bool demo, Settings s, bool townPaused, string? primerHint, bool showSp, bool editing)
    {
        var font = ImGui.GetFont();
        var metrics = GetTabularMetrics(font, fontPx);
        return MeasureCompactPillLayout(
            fontPx, text, view, demo, s, townPaused, primerHint, showSp, editing, metrics,
            t => CalcTextSizeAt(font, fontPx, t),
            (px, t) => CalcTextSizeAt(font, px, t));
    }

    private static void DrawCompactPill(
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

        float padX = Math.Max(12f, fontPx * 0.42f);
        float padY = Math.Max(8f, fontPx * 0.28f);
        var font = ImGui.GetFont();
        var metrics = GetTabularMetrics(font, fontPx);
        float textH = metrics.LineH;

        float cursorX = pMin.X + padX;
        float cursorY = pMin.Y + padY;

        if (!townPaused && view.Reaction != Reaction.Any)
        {
            float glyphR = Math.Max(5f, fontPx * 0.26f);
            DrawVectorCvdGlyph(dl, view.Reaction, new Vector2(cursorX + glyphR, cursorY + textH * 0.5f), glyphR, U32(accent));
            cursorX += glyphR * 2f + Math.Max(6f, fontPx * 0.22f);
        }

        uint shadowU32 = U32(new Vector4(0, 0, 0, 0.85f));
        uint accentU32 = U32(accent);
        if (IsTabularCountdown(view, townPaused))
        {
            string prefix = CountdownPrefix(view, demo);
            dl.AddText(font, fontPx, new Vector2(cursorX + 1.5f, cursorY + 1.5f), shadowU32, prefix);
            dl.AddText(font, fontPx, new Vector2(cursorX, cursorY), accentU32, prefix);
            float prefixW = metrics.GetPrefixWidth(prefix, t => CalcTextSizeAt(font, fontPx, t));
            DrawTabularCountdown(dl, font, fontPx, new Vector2(cursorX + prefixW, cursorY), accentU32, shadowU32, view.Remaining!.Value, view.Estimated, metrics);
        }
        else
        {
            dl.AddText(font, fontPx, new Vector2(cursorX + 1.5f, cursorY + 1.5f), shadowU32, text);
            dl.AddText(font, fontPx, new Vector2(cursorX, cursorY), accentU32, text);
        }

        float rowY = cursorY + textH + 5f;
        float innerW = Math.Max(20f, size.X - padX * 2f);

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
            float hintPx = Math.Max(12f, fontPx * 0.44f);
            dl.AddText(font, hintPx, new Vector2(pMin.X + padX, rowY), U32(primary), primerHint);
        }

        if (editing) DrawEditFooter(dl, pMin, size, primary);
    }

    internal static Vector2 MeasureRadialDonut(int fontPx, string? primerHint, bool showSp, bool editing)
    {
        float diameter = Math.Clamp(fontPx * 3.1f, 84f, 240f);
        float w = Math.Max(editing ? 290f : 104f, diameter + 24f);
        float extraH = (showSp ? 10f : 0f) + (primerHint is not null ? Math.Max(16f, fontPx * 0.5f) : 0f) + (editing ? 24f : 0f);
        return new Vector2(MathF.Ceiling(w), MathF.Ceiling(diameter + 20f + extraH));
    }

    internal static Vector2 ComputeRadialCountdownOrigin(Vector2 center, double remaining, bool estimated, TabularMetrics numMetrics)
    {
        float totalW = numMetrics.MeasureCountdownWidth(remaining, estimated);
        return new Vector2(center.X - totalW * 0.5f, center.Y - numMetrics.LineH * 0.35f);
    }

    private static void DrawRadialDonut(
        ImDrawListPtr dl, Vector2 pMin, Vector2 size, int fontPx, TimerView view, Settings s,
        UiThemePalette palette, HudAlertFrame alert, Vector4 accent, float alpha, float pulse, bool townPaused,
        string? primerHint, bool showSp, float spFraction, bool editing)
    {
        Vector2 pMax = pMin + size;
        float diameter = Math.Clamp(fontPx * 3.1f, 84f, 240f);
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
        int numPx = (int)MathF.Round(Math.Clamp(fontPx * 0.95f, 12f, 96f));
        var numMetrics = GetTabularMetrics(font, numPx);
        float numH = numMetrics.LineH;

        if (!townPaused && view.Reaction != Reaction.Any)
        {
            float glyphR = Math.Clamp(radius * 0.16f, 4f, 12f);
            DrawVectorCvdGlyph(dl, view.Reaction, new Vector2(center.X, center.Y - numH * 0.55f - glyphR * 0.6f), glyphR, U32(accent));
        }

        if (IsTabularCountdown(view, townPaused))
        {
            Vector2 numOrigin = ComputeRadialCountdownOrigin(center, view.Remaining!.Value, view.Estimated, numMetrics);
            DrawTabularCountdown(dl, font, numPx, numOrigin, U32(accent), null, view.Remaining.Value, view.Estimated, numMetrics);
        }
        else
        {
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
            Vector2 numSize = CalcTextSizeAt(font, numPx, centerText);
            dl.AddText(font, numPx, new Vector2(center.X - numSize.X * 0.5f, center.Y - numH * 0.35f), U32(accent), centerText);
        }

        string tag = townPaused ? "PAUSED" : HudPresentation.ShortTag(view.Reaction);
        float tagPx = Math.Max(11f, numPx * 0.42f);
        Vector2 tagSize = CalcTextSizeAt(font, tagPx, tag);
        dl.AddText(font, tagPx, new Vector2(center.X - tagSize.X * 0.5f, center.Y + numH * 0.48f), U32(muted), tag);

        float rowY = pMin.Y + 12f + diameter;
        if (showSp)
        {
            DrawSpMicroBar(dl, new Vector2(pMin.X + 12f, rowY), size.X - 24f, spFraction, surf);
            rowY += 9f;
        }
        if (primerHint is not null)
        {
            float hintPx = Math.Max(11f, fontPx * 0.42f);
            Vector2 hs = CalcTextSizeAt(font, hintPx, primerHint);
            dl.AddText(font, hintPx, new Vector2(pMin.X + (size.X - hs.X) * 0.5f, rowY), U32(primary), primerHint);
        }
        if (editing) DrawEditFooter(dl, pMin, size, primary);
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

    private static void DrawEditFooter(ImDrawListPtr dl, Vector2 pMin, Vector2 size, Vector4 primary)
    {
        var font = ImGui.GetFont();
        dl.AddText(font, 11f, new Vector2(pMin.X + 8f, pMin.Y + size.Y - 17f), U32(primary), "DRAG • WHEEL FONT • CTRL+WHEEL ALPHA");
        Vector2 br = pMin + size;
        dl.AddTriangleFilled(new Vector2(br.X - 12f, br.Y - 2f), new Vector2(br.X - 2f, br.Y - 12f), new Vector2(br.X - 2f, br.Y - 2f), U32(primary));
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
                    string lockText = $"{Math.Ceiling(Math.Max(0, _editUntil - now)):0}s";
                    dl.AddText(ImGui.GetFont(), 11f, new Vector2(hudMin.X + hudSize.X - 24f, hudMin.Y + 4f), U32(ToVec4(palette.Primary)), lockText);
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
        float pillW = primer != PrimerColor.None ? 176f : 148f;
        const float pillH = 28f; // WCAG 2.5.8 >= 24px minimum target size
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

    private void RenderControlWindow(Dh5Plugin plugin, Dh5HudSnapshot snap, Settings settings, UiThemePalette palette, double now)
    {
        bool quickCastOpen = false;
        PushTheme(palette);
        try
        {
            if (_resetWindowPending)
            {
                _resetWindowPending = false;
                var vp = ImGui.GetMainViewport();
                Vector2 centered = vp.Pos + new Vector2(
                    Math.Max(0f, (vp.Size.X - DefaultControlWindowSize.X) * 0.5f),
                    Math.Max(0f, (vp.Size.Y - DefaultControlWindowSize.Y) * 0.5f));
                ImGui.SetNextWindowPos(centered, ImGuiCond.Always);
                ImGui.SetNextWindowSize(DefaultControlWindowSize, ImGuiCond.Always);
            }
            else
            {
                ImGui.SetNextWindowSize(DefaultControlWindowSize, ImGuiCond.FirstUseEver);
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
                        ImGui.TextColored(ToVec4(palette.Primary), _statusMessage);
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

    private static void RenderHeaderStrip(Dh5HudSnapshot snap, UiThemePalette palette, double now)
    {
        var view = HudPresentation.LiveViewForRender(snap.View, now);
        bool townPaused = view.InTown && view.Mode == TimerMode.Paused;
        Vector4 muted = ToVec4(palette.OnSurfaceVariant);
        Vector4 col = townPaused
            ? muted
            : view.Mode == TimerMode.Expired ? CrimsonCol : ReactionColor(view.Reaction);

        var font = ImGui.GetFont();
        float fontPx = ImGui.GetFontSize();
        int fontPxInt = Math.Max(10, (int)MathF.Round(fontPx));
        var metrics = GetTabularMetrics(font, fontPxInt);
        float badgeColW = ComputeHeaderBadgeColumnWidth(metrics, t => CalcTextSizeAt(font, fontPx, t));

        float startLocalX = ImGui.GetCursorPosX();
        Vector2 screenPos = ImGui.GetCursorScreenPos();
        var dl = ImGui.GetWindowDrawList();
        uint colU32 = U32(col);

        if (IsTabularCountdown(view, townPaused))
        {
            string prefix = $"{HudPresentation.CvdSymbol(view.Reaction)} {CountdownPrefix(view, false)}";
            dl.AddText(font, fontPx, screenPos, colU32, prefix);
            float prefixW = metrics.GetPrefixWidth(prefix, t => CalcTextSizeAt(font, fontPx, t));
            DrawTabularCountdown(dl, font, fontPx, new Vector2(screenPos.X + prefixW, screenPos.Y),
                colU32, null, view.Remaining!.Value, view.Estimated, metrics);
        }
        else
        {
            string badge = $"{HudPresentation.CvdSymbol(view.Reaction)} {HudPresentation.Text(view, false)}";
            dl.AddText(font, fontPx, screenPos, colU32, badge);
        }

        // Fixed X column prevents proportional-digit twitch on "• Detail" and "• SP".
        ImGui.Dummy(new Vector2(badgeColW, metrics.LineH));
        ImGui.SameLine(startLocalX + badgeColW + 8f);
        ImGui.TextColored(muted, $"•  {view.Detail}");
        if (snap.SpellPointsMax is > 0 && snap.SpellPointsCurrent.HasValue)
        {
            ImGui.SameLine();
            ImGui.TextColored(AstralBlue, $"  •  SP {snap.SpellPointsCurrent}/{snap.SpellPointsMax}");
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

        if (ImGui.Button("Preview (12s + Alert)", new Vector2(165, 30))) StartPreview();
        ImGui.SameLine();
        bool editing = now < _editUntil;
        if (ImGui.Button(editing ? "Lock HUD Now" : "Move / Resize (20s)", new Vector2(165, 30)))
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
        ImGui.SameLine();
        if (ImGui.Button("Reset Layout", new Vector2(120, 30)))
        {
            _engine.ResetHudLayout();
            ResetLayout();
        }
        ImGui.TextColored(ToVec4(palette.OnSurfaceVariant), "While Move/Resize is active: drag HUD, scroll wheel for font px, Ctrl+wheel for opacity.");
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
        ImGui.TextColored(ToVec4(palette.Primary), "Alchemist Reaction Primer Reference (CVD-Safe)");
        ImGui.TextColored(PyriteCol, "  ▲ PYR  Pyrite    (Crimsonite + Gildleaf)  → Cast Ceruleite to break");
        ImGui.TextColored(OrchidiumCol, "  ◆ ORC  Orchidium (Crimsonite + Ceruleite) → Cast Gildleaf to break");
        ImGui.TextColored(VerdaniteCol, "  ✚ VRD  Verdanite (Gildleaf + Ceruleite)   → Cast Crimsonite to break");
        if (snap.View.BaseStance != Reaction.Any)
        {
            string? next = ReactionMatcher.NextPrimerFor(snap.View.BaseStance);
            string predictedSuffix = snap.PredictedNextSpike.HasValue ? $"  →  Next Spike: {snap.PredictedNextSpike.Value}" : "";
            ImGui.Spacing();
            ImGui.TextColored(ToVec4(palette.Primary), $"Active Stance: {snap.View.BaseStance}  →  Cast {next}{predictedSuffix}");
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
        ImGui.TextColored(ToVec4(palette.OnSurfaceVariant), $"Quick Re-Spike Hotkey: {currentHotkey}");
        ImGui.SameLine();
        string recLabel = _capturingHotkey ? "Press key... (Esc cancels)" : "Record Hotkey";
        if (ImGui.Button(recLabel, new Vector2(185, 26)))
        {
            _capturingHotkey = !_capturingHotkey;
            _engine.HotkeyCaptureActive = _capturingHotkey;
        }
        ImGui.SameLine();
        if (ImGui.Button("Clear##Hotkey", new Vector2(65, 26)))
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
        if (ImGui.Button("Scan Hotbars & Spellbook for Primers", new Vector2(250, 28)))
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
        ImGui.SameLine();
        if (ImGui.Button("Test Quick Re-Spike Now", new Vector2(180, 28)))
            _engine.TryInvokeQuickRespike(out _statusMessage);

        ImGui.Spacing();
        ImGui.TextColored(ToVec4(palette.Primary), "Stance-Aware Primer Slots (Bar 1–20 / Slot 1–10, or Spell DID)");

        if (ImGui.BeginTable("##PrimerTargetsTable", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
        {
            try
            {
                ImGui.TableSetupColumn("Primer (Breaks Stance)", ImGuiTableColumnFlags.WidthStretch, 1.5f);
                ImGui.TableSetupColumn("Bar (0–20)", ImGuiTableColumnFlags.WidthFixed, 92);
                ImGui.TableSetupColumn("Slot (0–10)", ImGuiTableColumnFlags.WidthFixed, 92);
                ImGui.TableSetupColumn("Spell DID", ImGuiTableColumnFlags.WidthFixed, 108);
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
        ImGui.TextColored(ToVec4(palette.OnSurfaceVariant),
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
            ImGui.SetNextItemWidth(160);
            if (ImGui.InputInt("Generic Spell DID (0 = unset)", ref spellDid, 0, 0))
                Edit().QuickRespikeSpellDid = Math.Max(0, spellDid);
        }

        if (edited is not null) CommitSettings(edited);

        ImGui.Spacing();
        ImGui.Separator();
        Vector4 muted = ToVec4(palette.OnSurfaceVariant);
        ImGui.TextColored(ToVec4(palette.Primary), "Chat Commands (/alch)");
        ImGui.TextColored(muted, "  /alch status                     — Show current spike, Alch lv, stance, next spike, SP");
        ImGui.TextColored(muted, "  /alch warn <0-10>                — Set pre-expiry warning seconds");
        ImGui.TextColored(muted, "  /alch hud [on|off|pill|donut]    — Toggle HUD or switch gauge mode");
        ImGui.TextColored(muted, "  /alch autohide [on|off]          — Toggle auto-hide idle HUD on non-Alchemists");
        ImGui.TextColored(muted, "  /alch town [on|off]              — Toggle town/shrine alert suppression");
        ImGui.TextColored(muted, "  /alch theme <eberron|cannith|feywild> — Switch DDO Material Dark theme");
        ImGui.TextColored(muted, "  /alch respike                    — Trigger stance-aware Quick Re-Spike");
        ImGui.TextColored(muted, "  /alch reset                      — Reset HUD position, size, and opacity");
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

        ImGui.TextColored(ToVec4(palette.OnSurfaceVariant),
            $"Character: {charLabel} | Town: {(snap.InTown ? "Yes" : "No")} | /alch: {(_engine.ChatCommandRegistered ? "Active" : "Unavailable")}");
        ImGui.TextColored(ToVec4(palette.OnSurfaceVariant),
            $"Alch Lv: {alchLv} | Engine Stance: {snap.EngineStance} | Last Primer: {snap.MostRecentPrimer} | Next Spike: {nextSpike}");
        ImGui.TextColored(ToVec4(palette.OnSurfaceVariant), $"Profile: {profile}");
        ImGui.Spacing();

        if (ImGui.BeginTable("##EffectsTable", 5, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY, new Vector2(0, 185)))
        {
            try
            {
                ImGui.TableSetupColumn("DID", ImGuiTableColumnFlags.WidthFixed, 75);
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableSetupColumn("Dur", ImGuiTableColumnFlags.WidthFixed, 48);
                ImGui.TableSetupColumn("Seen", ImGuiTableColumnFlags.WidthFixed, 58);
                ImGui.TableSetupColumn("Override", ImGuiTableColumnFlags.WidthFixed, 82);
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
        ImGui.SetNextItemWidth(130);
        ImGui.Combo("##OverrideReaction", ref _selectedReactionIndex, ReactionNames, ReactionNames.Length);
        ImGui.SameLine();
        if (ImGui.Button("Track Selected", new Vector2(118, 28)))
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
        ImGui.SameLine();
        if (ImGui.Button("Clear Override", new Vector2(118, 28)))
        {
            if (_selectedEffectDid != 0 && readOnlySettings.EffectMappings.ContainsKey(_selectedEffectDid))
            {
                Settings copy = readOnlySettings.Copy();
                copy.EffectMappings.Remove(_selectedEffectDid);
                CommitSettings(copy);
                _statusMessage = $"Cleared override for DID {_selectedEffectDid}.";
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Export JSON", new Vector2(105, 28)))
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
