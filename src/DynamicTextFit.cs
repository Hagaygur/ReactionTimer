using System;
using System.Collections.Generic;

namespace VoK.ReactionTimer;

internal readonly record struct FittedText(
    string DisplayText,
    float FontPx,
    float Scale,
    float MeasuredWidth,
    float MeasuredHeight,
    bool Truncated);

/// <summary>
/// Pure, zero-unsafe, anti-jitter dynamic text fitter shared across DH5 (ImGui) and DH4 (WinForms/GDI+).
/// Uses canonical digit templates ('0'..'9' -> '8'), 2.5% downward quantization, immediate shrink,
/// and a 5% upward hysteresis deadband to prevent scale shimmering while guaranteeing zero bounding-box overflow.
/// </summary>
internal sealed class DynamicTextFitter
{
    public const float DefaultMinScale = 0.58f;
    public const float QuantizeStep = 0.025f;
    public const float QuantizeInvStep = 40f;
    public const float GrowDeadband = 0.05f;
    public const int MaxCacheEntries = 128;

    private readonly Dictionary<string, float> _scaleCache = new(StringComparer.Ordinal);

    public int CachedSlotCount => _scaleCache.Count;

    public void Clear() => _scaleCache.Clear();

    public static string CanonicalizeDigits(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return "";

        bool hasDigitToReplace = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c is >= '0' and <= '9' && c != '8')
            {
                hasDigitToReplace = true;
                break;
            }
        }
        if (!hasDigitToReplace)
            return text;

        return string.Create(text.Length, text, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                char c = src[i];
                span[i] = c is >= '0' and <= '9' ? '8' : c;
            }
        });
    }

    public static float QuantizeScale(float rawScale, float minScale = DefaultMinScale)
    {
        float clampedMin = Math.Clamp(minScale, 0.20f, 1.0f);
        if (!float.IsFinite(rawScale) || rawScale <= 0f)
            return clampedMin;
        if (rawScale >= 1.0f)
            return 1.0f;
        float stepped = MathF.Floor(rawScale * QuantizeInvStep + 1e-5f) / QuantizeInvStep;
        return Math.Clamp(stepped, clampedMin, 1.0f);
    }

    public float ComputeScale(
        string slotKey,
        float canonicalWidth,
        float canonicalHeight,
        float availWidth,
        float availHeight,
        float minScale = DefaultMinScale)
    {
        float clampedMin = Math.Clamp(minScale, 0.20f, 1.0f);
        if (!float.IsFinite(availWidth) || !float.IsFinite(availHeight) || availWidth <= 0f || availHeight <= 0f)
            return clampedMin;

        float safeW = float.IsFinite(canonicalWidth) ? MathF.Max(1f, canonicalWidth) : 1f;
        float safeH = float.IsFinite(canonicalHeight) ? MathF.Max(1f, canonicalHeight) : 1f;
        float rawScale = MathF.Min(1.0f, MathF.Min(availWidth / safeW, availHeight / safeH));
        float quantized = QuantizeScale(rawScale, clampedMin);

        if (string.IsNullOrEmpty(slotKey))
            return quantized;

        if (_scaleCache.TryGetValue(slotKey, out float cached))
        {
            // Shrink immediately (zero-frame overflow), grow back only beyond +5% deadband.
            if (quantized < cached - 1e-5f)
            {
                _scaleCache[slotKey] = quantized;
                return quantized;
            }
            if (quantized >= cached + GrowDeadband - 1e-5f)
            {
                _scaleCache[slotKey] = quantized;
                return quantized;
            }
            return cached;
        }

        if (_scaleCache.Count >= MaxCacheEntries)
            _scaleCache.Clear();
        _scaleCache[slotKey] = quantized;
        return quantized;
    }

    public FittedText Fit(
        string slotKey,
        string? text,
        float baseFontPx,
        float availWidth,
        float availHeight,
        Func<float, string, (float Width, float Height)> measureAtPx,
        float minScale = DefaultMinScale)
    {
        string value = text ?? "";
        float safeBasePx = float.IsFinite(baseFontPx) && baseFontPx > 0f ? baseFontPx : 12f;
        if (value.Length == 0)
            return new FittedText("", safeBasePx, 1.0f, 0f, 0f, false);

        float clampedMin = Math.Clamp(minScale, 0.20f, 1.0f);
        string canonical = CanonicalizeDigits(value);
        (float canonW, float canonH) = measureAtPx(safeBasePx, canonical);
        float scale = ComputeScale(slotKey, canonW, canonH, availWidth, availHeight, clampedMin);
        float fittedPx = MathF.Max(1f, safeBasePx * scale);
        (float w, float h) = measureAtPx(fittedPx, value);

        // Guard against non-linear font hinting at smaller sizes: step down if still wider than availWidth.
        if (float.IsFinite(availWidth) && availWidth > 0f && w > availWidth + 0.25f && scale > clampedMin + 1e-4f)
        {
            while (scale > clampedMin + 1e-4f && w > availWidth + 0.25f)
            {
                scale = MathF.Max(clampedMin, MathF.Round((scale - QuantizeStep) * QuantizeInvStep) / QuantizeInvStep);
                fittedPx = MathF.Max(1f, safeBasePx * scale);
                (w, h) = measureAtPx(fittedPx, value);
            }
            if (!string.IsNullOrEmpty(slotKey))
            {
                if (_scaleCache.Count >= MaxCacheEntries && !_scaleCache.ContainsKey(slotKey))
                    _scaleCache.Clear();
                _scaleCache[slotKey] = scale;
            }
        }

        if (float.IsFinite(availWidth) && availWidth > 0f && w > availWidth + 0.25f)
        {
            string truncated = TruncateWithEllipsis(value, availWidth, s => measureAtPx(fittedPx, s).Width);
            (float tw, float th) = truncated.Length > 0 ? measureAtPx(fittedPx, truncated) : (0f, h);
            return new FittedText(truncated, fittedPx, scale, tw, th, true);
        }

        return new FittedText(value, fittedPx, scale, w, h, false);
    }

    public static string TruncateWithEllipsis(string text, float maxWidth, Func<string, float> measureWidth)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        if (!float.IsFinite(maxWidth) || maxWidth <= 0f)
            return "";
        if (measureWidth(text) <= maxWidth + 0.25f)
            return text;

        const string ellipsis = "…";
        float ellipsisW = measureWidth(ellipsis);
        if (ellipsisW > maxWidth + 0.25f)
            return "";

        int lo = 0;
        int hi = text.Length;
        while (lo < hi)
        {
            int mid = lo + ((hi - lo + 1) / 2);
            int cut = mid;
            if (cut > 0 && cut < text.Length && char.IsHighSurrogate(text[cut - 1]))
                cut--;
            string candidate = text[..cut].TrimEnd() + ellipsis;
            if (measureWidth(candidate) <= maxWidth + 0.25f)
                lo = mid;
            else
                hi = mid - 1;
        }

        int finalCut = lo;
        if (finalCut > 0 && finalCut < text.Length && char.IsHighSurrogate(text[finalCut - 1]))
            finalCut--;
        return finalCut == 0 ? ellipsis : text[..finalCut].TrimEnd() + ellipsis;
    }
}

/// <summary>
/// Bounded box-width stabilizer: expands immediately to fit wider content, clamps immediately to viewport,
/// and shrinks back down only after content remains narrower for at least <see cref="DefaultSettleSeconds"/>.
/// </summary>
internal sealed class BoxWidthRatchet
{
    public const double DefaultSettleSeconds = 1.2;
    public const int MaxEntries = 64;

    private sealed class Entry
    {
        public float CurrentWidth;
        public double ShrinkSince;
    }

    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public int CachedSlotCount => _entries.Count;

    public void Clear() => _entries.Clear();

    public float Stabilize(
        string slotKey,
        float desiredWidth,
        float maxWidth,
        double now,
        double settleSeconds = DefaultSettleSeconds)
    {
        float safeMax = float.IsFinite(maxWidth) && maxWidth > 0f ? maxWidth : float.MaxValue;
        float safeDesired = float.IsFinite(desiredWidth) && desiredWidth > 0f ? MathF.Ceiling(desiredWidth) : 1f;
        float clampedDesired = MathF.Min(safeDesired, safeMax);

        if (string.IsNullOrEmpty(slotKey) || !double.IsFinite(now) || settleSeconds <= 0.0)
            return clampedDesired;

        if (!_entries.TryGetValue(slotKey, out Entry? entry))
        {
            if (_entries.Count >= MaxEntries)
                _entries.Clear();
            _entries[slotKey] = new Entry { CurrentWidth = clampedDesired, ShrinkSince = double.NaN };
            return clampedDesired;
        }

        // Always respect tighter viewport ceiling immediately.
        if (entry.CurrentWidth > safeMax)
            entry.CurrentWidth = safeMax;

        // Expand immediately (zero-frame overflow).
        if (clampedDesired >= entry.CurrentWidth - 0.5f)
        {
            entry.CurrentWidth = MathF.Max(entry.CurrentWidth, clampedDesired);
            entry.ShrinkSince = double.NaN;
            return entry.CurrentWidth;
        }

        // Narrower content: hold current width until settle window elapses.
        if (double.IsNaN(entry.ShrinkSince))
        {
            entry.ShrinkSince = now;
            return entry.CurrentWidth;
        }

        if (now - entry.ShrinkSince >= settleSeconds)
        {
            entry.CurrentWidth = clampedDesired;
            entry.ShrinkSince = double.NaN;
            return entry.CurrentWidth;
        }

        return entry.CurrentWidth;
    }
}
