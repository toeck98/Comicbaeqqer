using System.Globalization;
using ComicBaeqqer.Web.Services.Layout;

namespace ComicBaeqqer.Web.Components.Editor;

/// <summary>Sizes of the page preview (plan 08 8.3): fixed height, +/- steps and the image width to request for it.</summary>
public static class PreviewSizing
{
    /// <summary>Width factor of a typical single page (height 1 -> width about 0.65..0.77).</summary>
    public const double CoverWidthPerHeight = 0.75;

    /// <summary>Width factor that also serves double pages (landscape spreads).</summary>
    public const double PageWidthPerHeight = 1.4;

    /// <summary>Largest width ever requested (matches the endpoint limit).</summary>
    public const int MaxRequestWidth = 4096;

    /// <summary>Clamps a height into the allowed range.</summary>
    public static int Clamp(int height) => LayoutLimits.Clamp(height, LayoutLimits.PreviewMin, LayoutLimits.PreviewMax);

    /// <summary>Height after pressing + (<paramref name="direction"/> 1) or - (-1).</summary>
    public static int Step(int height, int direction) => Clamp(height + (Math.Sign(direction) * LayoutLimits.PreviewStep));

    /// <summary>Width to request for a page image so that a page scaled to <paramref name="height"/> is still sharp.</summary>
    public static int PageWidth(int height) => Math.Min(MaxRequestWidth, (int)Math.Ceiling(Clamp(height) * PageWidthPerHeight));

    /// <summary>Width the thumbnail endpoint derives from a requested height (<c>&amp;h=</c>).</summary>
    public static int ThumbWidth(int height) => Math.Min(MaxRequestWidth, (int)Math.Ceiling(Math.Max(1, height) * CoverWidthPerHeight));

    /// <summary>Appends the <c>h</c> parameter (cover thumbnail with a fitting height) to a thumbnail URL.</summary>
    public static string WithHeight(string thumbUrl, int height) =>
        thumbUrl + (thumbUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "h=" + Math.Clamp(height, 1, MaxRequestWidth).ToString(CultureInfo.InvariantCulture);

    /// <summary>Parses a number typed into the height field; null when it is not a whole number.</summary>
    public static int? ParseHeight(string? text) =>
        int.TryParse(text?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Clamp(value) : null;
}
