using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace VoK.ReactionTimer;

internal sealed class HudWindow : Form
{
    private static readonly string[] DigitStrings = { "0", "1", "2", "3", "4", "5", "6", "7", "8", "9" };

    private sealed class TabularMetrics
    {
        public int FontPixels { get; }
        public float Ascent { get; }
        public float Descent { get; }
        public int LineHeight { get; }
        public float DigitCellWidth { get; }
        public float[] DigitInkWidths { get; }
        public float[] DigitLeftOffsets { get; }
        public float DotCellWidth { get; }
        public float DotLeftOffset { get; }
        public float TildeCellWidth { get; }
        public float TildeLeftOffset { get; }
        private readonly Dictionary<string, float> _prefixWidths = new(StringComparer.Ordinal);

        public TabularMetrics(FontFamily family, int fontPixels)
        {
            FontPixels = fontPixels;
            float emHeight = family.GetEmHeight(FontStyle.Bold);
            Ascent = fontPixels * (family.GetCellAscent(FontStyle.Bold) / emHeight);
            Descent = fontPixels * (family.GetCellDescent(FontStyle.Bold) / emHeight);
            LineHeight = Math.Max(1, (int)Math.Ceiling(Ascent + Descent));

            DigitInkWidths = new float[10];
            var digitLefts = new float[10];
            float maxDigitWidth = 0f;
            for (int d = 0; d < 10; d++)
            {
                var b = MeasureGlyphBounds(family, fontPixels, DigitStrings[d]);
                DigitInkWidths[d] = b.Width;
                digitLefts[d] = b.X;
                if (b.Width > maxDigitWidth) maxDigitWidth = b.Width;
            }

            float bearingPad = Math.Max(2f, fontPixels * 0.10f);
            DigitCellWidth = maxDigitWidth + bearingPad;
            DigitLeftOffsets = new float[10];
            for (int d = 0; d < 10; d++)
                DigitLeftOffsets[d] = -digitLefts[d] + (DigitCellWidth - DigitInkWidths[d]) * 0.5f;

            var dotBounds = MeasureGlyphBounds(family, fontPixels, ".");
            DotCellWidth = dotBounds.Width + Math.Max(2f, fontPixels * 0.12f);
            DotLeftOffset = -dotBounds.X + (DotCellWidth - dotBounds.Width) * 0.5f;

            var tildeBounds = MeasureGlyphBounds(family, fontPixels, "~");
            TildeCellWidth = tildeBounds.Width + bearingPad;
            TildeLeftOffset = -tildeBounds.X + (TildeCellWidth - tildeBounds.Width) * 0.5f;
        }

        public float GetPrefixWidth(string prefix, FontFamily family, Graphics measureGraphics, StringFormat measureFormat)
        {
            if (_prefixWidths.TryGetValue(prefix, out float cached))
                return cached;

            using var font = new Font(family, FontPixels, FontStyle.Bold, GraphicsUnit.Pixel);
            float measured = measureGraphics.MeasureString(prefix, font, PointF.Empty, measureFormat).Width;
            using var path = new GraphicsPath();
            path.AddString(prefix, family, (int)FontStyle.Bold, FontPixels, PointF.Empty, StringFormat.GenericTypographic);
            float inkRight = path.PointCount > 0 ? path.GetBounds().Right : 0f;
            float width = Math.Max(measured, inkRight + Math.Max(4f, FontPixels * 0.35f));
            _prefixWidths[prefix] = width;
            return width;
        }

        private static RectangleF MeasureGlyphBounds(FontFamily family, int fontPixels, string glyph)
        {
            using var gp = new GraphicsPath();
            gp.AddString(glyph, family, (int)FontStyle.Bold, fontPixels, PointF.Empty, StringFormat.GenericTypographic);
            return gp.PointCount > 0 ? gp.GetBounds() : RectangleF.Empty;
        }
    }

    private readonly TimerEngine _engine;
    private readonly ConcurrentQueue<HudCommand> _commands;
    private readonly Action<string> _status;
    private readonly System.Windows.Forms.Timer _tick = new() { Interval = 100 };
    private readonly HudSurface _surface = new();
    private readonly HudAlertState _liveAlert = new();
    private HudAlertState _previewAlert = new();
    private double _previewDuration = 15;
    private readonly FontFamily _family = new("Segoe UI");
    private readonly Font _editFont = new("Segoe UI", 11, FontStyle.Regular, GraphicsUnit.Pixel);
    private readonly Bitmap _measureBitmap = new(1, 1);
    private readonly Graphics _measureGraphics;
    private readonly StringFormat _measureFormat;
    private readonly Dictionary<int, TabularMetrics> _metricsCache = new();
    private readonly DynamicTextFitter _textFitter = new();
    private readonly BoxWidthRatchet _boxWidthRatchet = new();
    private Settings _settings = new();
    private int _revision = -1;
    private double _previewStart = double.NegativeInfinity, _editUntil, _nextRaise, _nextScreenCheck, _lastMove, _lastErrorLog = -100;
    private bool _editing, _movingProgrammatically, _positionDirty, _needsPosition = true;
    private string _captureStatus = "Capture exclusion not checked", _lastRenderKey = "";
    private Rectangle _screen;
    private IntPtr _foreground;
    private bool _foregroundAllowed;
    private long _lastAlarm = -1;
    private uint _gamePid;

    public HudWindow(TimerEngine engine, ConcurrentQueue<HudCommand> commands, Action<string> status)
    {
        _engine = engine; _commands = commands; _status = status;
        _measureGraphics = Graphics.FromImage(_measureBitmap);
        _measureFormat = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormat.GenericTypographic.FormatFlags | StringFormatFlags.MeasureTrailingSpaces
        };
        Text = "Alchemist Reaction Timer HUD"; FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint, true);
        try
        {
            NativeHud.GetWindowThreadProcessId(_engine.GameWindow, out _gamePid);
            _screen = Screen.FromHandle(_engine.GameWindow).Bounds;
            _ = Handle; // Real top-level HWND, independent of Dungeon Helper's hosted panel.
            _tick.Tick += (_, _) => TickHud(); _tick.Start();
        }
        catch { Dispose(); throw; }
    }
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get { var p = base.CreateParams; p.ExStyle |= NativeHud.Layered | NativeHud.NoActivate | NativeHud.ToolWindow | NativeHud.Transparent; return p; }
    }
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (NativeHud.IsWineRuntime)
        {
            _captureStatus = "Capture exclusion: skipped (Wine/Proton)";
            _status(_captureStatus); _engine.Report(_captureStatus);
            return;
        }
        bool set = NativeHud.SetWindowDisplayAffinity(Handle, 0x11);
        int error = Marshal.GetLastWin32Error();
        bool verified = set && NativeHud.GetWindowDisplayAffinity(Handle, out var affinity) && affinity == 0x11;
        _captureStatus = verified ? "Capture exclusion: ON" : $"Capture exclusion FAILED (Windows error {error})";
        _status(_captureStatus); _engine.Report(_captureStatus);
    }
    protected override void OnPaint(PaintEventArgs e) { }
    protected override void OnPaintBackground(PaintEventArgs e) { }
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x84) { m.Result = _editing ? new IntPtr(2) : new IntPtr(-1); return; } // caption / transparent hit-test
        if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; } // MA_NOACTIVATE
        base.WndProc(ref m);
    }
    protected override void OnLocationChanged(EventArgs e)
    {
        base.OnLocationChanged(e);
        if (_editing && !_movingProgrammatically) { _positionDirty = true; _lastMove = TimerEngine.Now; }
    }
    private void TickHud()
    {
        try
        {
            double now = TimerEngine.Now;
            while (_commands.TryDequeue(out var command))
            {
                if (command == HudCommand.Stop) { _tick.Stop(); Hide(); Application.ExitThread(); return; }
                if (command == HudCommand.Preview)
                {
                    _previewStart = now; _previewAlert = new();
                    _previewDuration = 12 + Math.Max(3, _engine.GetSettings().RespikeAlertSeconds);
                }
                if (command == HudCommand.Move) _editUntil = now + 20;
            }
            if (_positionDirty && now - _lastMove > .5)
            {
                _engine.SavePosition((Left - _screen.Left) / (double)Math.Max(1, _screen.Width - Width),
                    (Top - _screen.Top) / (double)Math.Max(1, _screen.Height - Height));
                _positionDirty = false;
            }
            int revision = _engine.SettingsRevision;
            if (revision != _revision)
            {
                _settings = _engine.GetSettings(); _revision = revision;
                _textFitter.Clear(); _boxWidthRatchet.Clear();
                _lastRenderKey = ""; _needsPosition = true;
            }
            bool editing = now < _editUntil;
            if (editing != _editing)
            {
                _editing = editing; _lastRenderKey = "";
                long style = NativeHud.GetWindowLongPtr(Handle, -20).ToInt64();
                style = editing ? style & ~NativeHud.Transparent : style | NativeHud.Transparent;
                NativeHud.SetWindowLongPtr(Handle, -20, new IntPtr(style));
            }
            if (now >= _nextScreenCheck)
            {
                var screen = Screen.FromHandle(_engine.GameWindow).Bounds;
                if (screen != _screen) { _screen = screen; _needsPosition = true; }
                _nextScreenCheck = now + 1;
            }
            bool demo = now - _previewStart < _previewDuration;
            var live = _engine.View();
            // Advance even while hidden or previewing so old expiries never replay.
            var liveAlert = _liveAlert.Update(live, now, _settings.RespikeAlertSeconds);
            var view = demo ? new TimerView(now - _previewStart < 12 ? TimerMode.Active : TimerMode.Expired,
                Reaction.Pyrite, Math.Max(0, 12 - (now - _previewStart)), 12, false, 0, "Preview") : live;
            bool foreground = ForegroundAllowed();
            bool display = (_settings.HudEnabled || demo || editing) &&
                (demo || editing || (foreground && live.Mode != TimerMode.Disconnected));
            bool townQuiet = live.InTown && _settings.SuppressAlertsInTown;
            if (display && !demo && !townQuiet && _lastAlarm >= 0 && live.Alarm > _lastAlarm &&
                _settings.SoundOnExpiry && live.Mode == TimerMode.Expired) SystemSounds.Exclamation.Play();
            _lastAlarm = live.Alarm;
            _status(_captureStatus + (editing ? " • drag timer now" : display ? " • HUD visible" : " • HUD hidden"));
            if (!display) { if (Visible) Hide(); return; }
            var alert = demo ? _previewAlert.Update(view, now, _settings.RespikeAlertSeconds) : liveAlert;
            Render(view, demo, now, alert);
            if (!Visible) { Show(); _nextRaise = 0; }
            // LS may raise its own window after scaling begins. Reassert Z-order
            // only while the game, LS or DH is active, without ever taking focus.
            if (now >= _nextRaise)
            {
                NativeHud.SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x13);
                _nextRaise = now + .5;
            }
        }
        catch (Exception e)
        {
            _status("HUD error: " + e.Message);
            if (TimerEngine.Now - _lastErrorLog > 15) { _engine.Report("HUD rendering error: " + e); _lastErrorLog = TimerEngine.Now; }
        }
    }
    private bool ForegroundAllowed()
    {
        var current = NativeHud.GetForegroundWindow();
        if (NativeHud.IsWineRuntime && current == IntPtr.Zero) return true;
        if (current == _foreground) return _foregroundAllowed;
        _foreground = current;
        NativeHud.GetWindowThreadProcessId(current, out uint pid);
        _foregroundAllowed = pid != 0 && (pid == _gamePid || pid == Environment.ProcessId);
        if (!_foregroundAllowed && pid != 0)
            try
            {
                using var process = Process.GetProcessById(checked((int)pid));
                _foregroundAllowed = process.ProcessName.Replace(" ", "").Equals("LosslessScaling", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { }
            catch (System.ComponentModel.Win32Exception) { }
        return _foregroundAllowed;
    }
    private void Render(TimerView view, bool demo, double now, HudAlertFrame alert)
    {
        string text = HudPresentation.Text(view, demo);
        bool townPaused = !demo && view.InTown && view.Mode == TimerMode.Paused;
        bool urgent = !townPaused && (view.Mode == TimerMode.Expired || (view.Mode == TimerMode.Active && view.Remaining <= _settings.WarningSeconds));
        Color color = townPaused
            ? Color.FromArgb(169, 177, 195)
            : urgent
                ? Color.FromArgb(255, 99, 108)
                : view.Reaction switch
                {
                    Reaction.Pyrite => Color.FromArgb(255, 181, 67),
                    Reaction.Orchidium => Color.FromArgb(189, 145, 255),
                    Reaction.Verdanite => Color.FromArgb(103, 222, 159),
                    _ => Color.FromArgb(180, 208, 230)
                };
        int fontPixels = alert.FontSize(_settings.FontSizePixels);
        bool showBar = _settings.ShowDepletionBar && !townPaused &&
            view.Mode is TimerMode.Active or TimerMode.Paused &&
            view.Remaining.HasValue && view.Duration > 0;
        double depletion = showBar ? HudPresentation.DepletionFraction(view) : 0;
        int barBucket = showBar ? (int)Math.Round(depletion * 100) : -1;
        string? primerHint = !demo ? HudPresentation.NextPrimerHint(view) : null;
        var palette = UiThemePalettes.Get(_settings.Theme);
        string key = $"{text}/{color.ToArgb()}/{fontPixels}/{alert.BlackBackground}/{barBucket}/{primerHint}/{_settings.Theme}/{(_editing ? Math.Ceiling(_editUntil - now) : 0)}";
        if (key == _lastRenderKey && !_needsPosition) return;

        bool drawGlyph = !townPaused && view.Reaction != Reaction.Any;
        int maxHudW = Math.Max(120, _screen.Width > 32 ? _screen.Width - 16 : 1920);
        int maxHudH = Math.Max(48, _screen.Height > 32 ? _screen.Height - 16 : 1080);

        bool isTabular = !townPaused && view.Mode == TimerMode.Active &&
            view.Remaining.HasValue && double.IsFinite(view.Remaining.Value) && view.Remaining.Value >= 0;

        float baseGlyphSize = drawGlyph ? Math.Max(8f, fontPixels * 0.52f) : 0f;
        float baseGlyphAdvance = drawGlyph ? baseGlyphSize + Math.Max(5f, fontPixels * 0.22f) : 0f;
        var baseMetrics = GetTabularMetrics(fontPixels);

        float canonicalMainW;
        if (isTabular)
        {
            string prefix = (demo ? "PREVIEW" : view.Reaction == Reaction.Any ? "SPIKE" : view.Reaction.ToString().ToUpperInvariant()) + "  ";
            string formatted = view.Remaining!.Value.ToString("0.0", CultureInfo.InvariantCulture);
            int dotIdx = formatted.IndexOf('.');
            string intPart = dotIdx >= 0 ? formatted[..dotIdx] : formatted;
            string fracPart = dotIdx >= 0 ? formatted[(dotIdx + 1)..] : "0";
            int intCols = Math.Max(2, intPart.Length);
            canonicalMainW = baseMetrics.GetPrefixWidth(prefix, _family, _measureGraphics, _measureFormat)
                + (view.Estimated ? baseMetrics.TildeCellWidth : 0f)
                + intCols * baseMetrics.DigitCellWidth
                + baseMetrics.DotCellWidth
                + fracPart.Length * baseMetrics.DigitCellWidth;
        }
        else
        {
            canonicalMainW = MeasurePathSize(fontPixels, DynamicTextFitter.CanonicalizeDigits(text)).Width;
        }

        float mainAvailW = MathF.Max(60f, maxHudW - 10f - baseGlyphAdvance);
        float mainAvailH = MathF.Max(24f, maxHudH - 36f);
        float mainScale = _textFitter.ComputeScale("dh4:main", canonicalMainW, baseMetrics.LineHeight, mainAvailW, mainAvailH);
        int effectiveFontPixels = Math.Max(10, (int)MathF.Floor(fontPixels * mainScale));

        float glyphSize = drawGlyph ? Math.Max(8f, effectiveFontPixels * 0.52f) : 0f;
        float glyphAdvance = drawGlyph ? glyphSize + Math.Max(5f, effectiveFontPixels * 0.22f) : 0f;
        var metrics = GetTabularMetrics(effectiveFontPixels);
        int lineHeight = metrics.LineHeight;
        const float topY = 5f;

        using var path = new GraphicsPath();
        float textWidth;
        if (isTabular)
        {
            string prefix = (demo ? "PREVIEW" : view.Reaction == Reaction.Any ? "SPIKE" : view.Reaction.ToString().ToUpperInvariant()) + "  ";
            string formatted = view.Remaining!.Value.ToString("0.0", CultureInfo.InvariantCulture);
            int dotIdx = formatted.IndexOf('.');
            string intPart = dotIdx >= 0 ? formatted[..dotIdx] : formatted;
            string fracPart = dotIdx >= 0 ? formatted[(dotIdx + 1)..] : "0";
            int intCols = Math.Max(2, intPart.Length);

            float textOriginX = 5f + glyphAdvance;
            float prefixWidth = metrics.GetPrefixWidth(prefix, _family, _measureGraphics, _measureFormat);
            path.AddString(prefix, _family, (int)FontStyle.Bold, effectiveFontPixels, new PointF(textOriginX, topY), StringFormat.GenericTypographic);

            float x = textOriginX + prefixWidth;
            if (view.Estimated)
            {
                path.AddString("~", _family, (int)FontStyle.Bold, effectiveFontPixels, new PointF(x + metrics.TildeLeftOffset, topY), StringFormat.GenericTypographic);
                x += metrics.TildeCellWidth;
            }

            x += (intCols - intPart.Length) * metrics.DigitCellWidth;
            for (int i = 0; i < intPart.Length; i++)
            {
                char ch = intPart[i];
                if (ch is >= '0' and <= '9')
                {
                    int d = ch - '0';
                    path.AddString(DigitStrings[d], _family, (int)FontStyle.Bold, effectiveFontPixels, new PointF(x + metrics.DigitLeftOffsets[d], topY), StringFormat.GenericTypographic);
                }
                x += metrics.DigitCellWidth;
            }

            path.AddString(".", _family, (int)FontStyle.Bold, effectiveFontPixels, new PointF(x + metrics.DotLeftOffset, topY), StringFormat.GenericTypographic);
            x += metrics.DotCellWidth;

            for (int i = 0; i < fracPart.Length; i++)
            {
                char ch = fracPart[i];
                if (ch is >= '0' and <= '9')
                {
                    int d = ch - '0';
                    path.AddString(DigitStrings[d], _family, (int)FontStyle.Bold, effectiveFontPixels, new PointF(x + metrics.DigitLeftOffsets[d], topY), StringFormat.GenericTypographic);
                }
                x += metrics.DigitCellWidth;
            }

            textWidth = x - textOriginX;
        }
        else
        {
            float fitAvailW = MathF.Max(40f, maxHudW - 10f - glyphAdvance);
            FittedText fittedMain = _textFitter.Fit(
                "dh4:main-text", text, effectiveFontPixels, fitAvailW, MathF.Max(20f, maxHudH - 24f),
                MeasurePathSize);
            path.AddString(fittedMain.DisplayText, _family, (int)FontStyle.Bold, fittedMain.FontPx, new PointF(0f, topY), StringFormat.GenericTypographic);
            var bounds = path.PointCount > 0 ? path.GetBounds() : RectangleF.Empty;
            textWidth = bounds.Width;
            if (!bounds.IsEmpty)
            {
                using var shift = new Matrix();
                shift.Translate(5f + glyphAdvance - bounds.X, 0f);
                path.Transform(shift);
            }
        }

        const int barHeight = 6;
        int barExtra = showBar ? barHeight + 5 : 0;

        using GraphicsPath? hintPath = primerHint is not null ? new GraphicsPath() : null;
        float hintHeight = 0;
        float hintWidth = 0;
        if (hintPath is not null && primerHint is not null)
        {
            float baseHintPx = Math.Max(11f, effectiveFontPixels * 0.42f);
            float hintAvailW = MathF.Max(60f, maxHudW - 10f);
            float hintAvailH = MathF.Max(14f, maxHudH * 0.25f);
            FittedText fittedHint = _textFitter.Fit("dh4:hint", primerHint, baseHintPx, hintAvailW, hintAvailH, MeasurePathSize);
            float emHeight = _family.GetEmHeight(FontStyle.Bold);
            int hintLineHeight = Math.Max(1, (int)Math.Ceiling(fittedHint.FontPx * ((_family.GetCellAscent(FontStyle.Bold) + _family.GetCellDescent(FontStyle.Bold)) / emHeight)));
            float hintTopY = topY + lineHeight + 4f + barExtra;
            hintPath.AddString(fittedHint.DisplayText, _family, (int)FontStyle.Bold, fittedHint.FontPx, new PointF(0f, hintTopY), StringFormat.GenericTypographic);
            var hb = hintPath.PointCount > 0 ? hintPath.GetBounds() : RectangleF.Empty;
            hintWidth = hb.Width;
            hintHeight = hintLineHeight + 4f;
            if (!hb.IsEmpty)
            {
                using var hShift = new Matrix();
                hShift.Translate(5f - hb.X, 0f);
                hintPath.Transform(hShift);
            }
        }

        int hintExtra = hintPath is not null ? (int)Math.Ceiling(hintHeight) : 0;
        int editMinW = 1;
        if (_editing)
        {
            float editCanonW = _measureGraphics.MeasureString("DRAG TO MOVE • locks in 88s", _editFont, PointF.Empty, _measureFormat).Width;
            editMinW = Math.Min(maxHudW, Math.Max(230, (int)MathF.Ceiling(editCanonW) + 12));
        }
        int contentWidth = (int)Math.Ceiling(Math.Max(textWidth + glyphAdvance, hintWidth));
        float rawWidth = Math.Max(editMinW, contentWidth + 10);
        int width = Math.Clamp(
            (int)MathF.Ceiling(_boxWidthRatchet.Stabilize($"dh4:{effectiveFontPixels}:{(_editing ? 1 : 0)}:{(showBar ? 1 : 0)}", rawWidth, maxHudW, now)),
            1, maxHudW);
        int height = Math.Clamp(lineHeight + 10 + barExtra + hintExtra + (_editing ? 20 : 0), 1, maxHudH);

        bool sizeChanged = _surface.Size.Width != width || _surface.Size.Height != height;
        _surface.Resize(width, height);
        Point targetLocation = (_needsPosition || (sizeChanged && !_editing))
            ? HudPresentation.Position(_screen, _surface.Size, _settings.HudX, _settings.HudY)
            : Location;

        var g = _surface.Graphics!;
        g.ResetClip();
        g.CompositingMode = CompositingMode.SourceCopy; g.Clear(Color.Transparent);
        g.CompositingMode = CompositingMode.SourceOver; g.SmoothingMode = SmoothingMode.AntiAlias;
        if (alert.BlackBackground)
        {
            using var background = new SolidBrush(Color.Black);
            g.FillRectangle(background, 0, 0, width, height);
        }
        if (_editing)
        {
            using var plate = new SolidBrush(Color.FromArgb(160, 20, 24, 30)); g.FillRectangle(plate, 0, 0, width, height);
        }

        g.SetClip(new RectangleF(1f, 1f, Math.Max(1f, width - 2f), Math.Max(1f, height - 2f)));

        if (_editing)
        {
            string editText = $"DRAG TO MOVE • locks in {Math.Ceiling(_editUntil - now):0}s";
            FittedText fittedEdit = _textFitter.Fit(
                "dh4:edit", editText, 11f, MathF.Max(24f, width - 10f), 18f,
                MeasureRegularSize);
            using var editFont = MathF.Abs(fittedEdit.FontPx - 11f) < 0.05f
                ? null
                : new Font(_family, fittedEdit.FontPx, FontStyle.Regular, GraphicsUnit.Pixel);
            using var hint = new SolidBrush(Color.White);
            g.DrawString(fittedEdit.DisplayText, editFont ?? _editFont, hint, 5f, MathF.Max(2f, height - 18f));
        }

        using var outline = new Pen(Color.FromArgb(210, 0, 0, 0), 2.5f) { LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(color);

        if (drawGlyph)
        {
            float cy = topY + lineHeight * 0.5f;
            DrawCvdGlyph(g, view.Reaction, 5 + glyphSize * 0.5f, cy, glyphSize * 0.48f, outline, fill);
        }

        g.DrawPath(outline, path); g.FillPath(fill, path);

        if (showBar)
        {
            float barX = 5f;
            float barY = topY + lineHeight + 4f;
            float barW = Math.Max(20f, width - 10f);
            using var trackBrush = new SolidBrush(Color.FromArgb(215, palette.SurfaceLowest.R, palette.SurfaceLowest.G, palette.SurfaceLowest.B));
            using var borderPen = new Pen(Color.FromArgb(205, palette.Outline.R, palette.Outline.G, palette.Outline.B), 1f);
            g.FillRectangle(trackBrush, barX, barY, barW, barHeight);
            float fillW = (float)(barW * depletion);
            if (fillW > 0.5f) g.FillRectangle(fill, barX, barY, fillW, barHeight);
            double warnFrac = HudPresentation.WarningFraction(view, _settings.WarningSeconds);
            if (warnFrac > 0 && warnFrac < 1)
            {
                float notchX = barX + (float)(barW * warnFrac);
                using var notchPen = new Pen(Color.FromArgb(245, palette.Primary.R, palette.Primary.G, palette.Primary.B), 1.5f);
                g.DrawLine(notchPen, notchX, barY - 1f, notchX, barY + barHeight + 1f);
            }
            g.DrawRectangle(borderPen, barX, barY, barW, barHeight);
        }

        if (hintPath is not null)
        {
            using var accentFill = new SolidBrush(Color.FromArgb(palette.Primary.R, palette.Primary.G, palette.Primary.B));
            g.DrawPath(outline, hintPath);
            g.FillPath(accentFill, hintPath);
        }

        g.ResetClip();
        g.Flush();
        _surface.Present(Handle, targetLocation);
        if (ClientSize != _surface.Size || Location != targetLocation)
        {
            _movingProgrammatically = true;
            try
            {
                if (ClientSize != _surface.Size) ClientSize = _surface.Size;
                if (Location != targetLocation) Location = targetLocation;
            }
            finally { _movingProgrammatically = false; }
        }
        _needsPosition = false;
        _lastRenderKey = key;
    }

    private (float Width, float Height) MeasurePathSize(float fontPx, string text)
    {
        if (string.IsNullOrEmpty(text)) return (0f, 0f);
        using var gp = new GraphicsPath();
        gp.AddString(text, _family, (int)FontStyle.Bold, fontPx, PointF.Empty, StringFormat.GenericTypographic);
        float emHeight = _family.GetEmHeight(FontStyle.Bold);
        float lineH = fontPx * ((_family.GetCellAscent(FontStyle.Bold) + _family.GetCellDescent(FontStyle.Bold)) / emHeight);
        if (gp.PointCount == 0) return (0f, lineH);
        RectangleF b = gp.GetBounds();
        return (MathF.Ceiling(b.Width), MathF.Ceiling(MathF.Max(lineH, b.Height)));
    }

    private (float Width, float Height) MeasureRegularSize(float fontPx, string text)
    {
        if (string.IsNullOrEmpty(text)) return (0f, 0f);
        if (MathF.Abs(fontPx - 11f) < 0.05f)
        {
            SizeF sz = _measureGraphics.MeasureString(text, _editFont, PointF.Empty, _measureFormat);
            return (sz.Width, sz.Height);
        }
        using var font = new Font(_family, fontPx, FontStyle.Regular, GraphicsUnit.Pixel);
        SizeF measured = _measureGraphics.MeasureString(text, font, PointF.Empty, _measureFormat);
        return (measured.Width, measured.Height);
    }

    private TabularMetrics GetTabularMetrics(int fontPixels)
    {
        if (_metricsCache.TryGetValue(fontPixels, out var cached))
            return cached;
        if (_metricsCache.Count >= 64) _metricsCache.Clear();
        var created = new TabularMetrics(_family, fontPixels);
        _metricsCache[fontPixels] = created;
        return created;
    }

    private static void DrawCvdGlyph(Graphics g, Reaction reaction, float cx, float cy, float r, Pen outline, Brush fill)
    {
        using var gp = new GraphicsPath();
        switch (reaction)
        {
            case Reaction.Pyrite:
                gp.AddPolygon(new[] { new PointF(cx, cy - r), new PointF(cx + r, cy + r), new PointF(cx - r, cy + r) });
                break;
            case Reaction.Orchidium:
                gp.AddPolygon(new[] { new PointF(cx, cy - r), new PointF(cx + r, cy), new PointF(cx, cy + r), new PointF(cx - r, cy) });
                break;
            case Reaction.Verdanite:
                float arm = Math.Max(2f, r * 0.36f);
                gp.AddPolygon(new[]
                {
                    new PointF(cx - arm, cy - r), new PointF(cx + arm, cy - r),
                    new PointF(cx + arm, cy - arm), new PointF(cx + r, cy - arm),
                    new PointF(cx + r, cy + arm), new PointF(cx + arm, cy + arm),
                    new PointF(cx + arm, cy + r), new PointF(cx - arm, cy + r),
                    new PointF(cx - arm, cy + arm), new PointF(cx - r, cy + arm),
                    new PointF(cx - r, cy - arm), new PointF(cx - arm, cy - arm)
                });
                break;
            default:
                gp.AddEllipse(cx - r, cy - r, r * 2, r * 2);
                break;
        }
        g.DrawPath(outline, gp);
        g.FillPath(fill, gp);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tick.Stop(); _tick.Dispose();
            _surface.Dispose();
            _family.Dispose();
            _editFont.Dispose();
            _measureGraphics.Dispose();
            _measureBitmap.Dispose();
            _measureFormat.Dispose();
        }
        base.Dispose(disposing);
    }
}
