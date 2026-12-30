using System.Text;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using TgAttribute = Terminal.Gui.Drawing.Attribute;

namespace LiveClaude.TgCli.Tui;

/// <summary>
/// High-contrast Terminal.Gui v2 themes matching LiveClaude presets, with readable mouse-hover
/// (Highlight), Focus, and Editable states, plus Windows-console-safe bracket glyphs.
/// </summary>
internal static class TgTheme
{
    public static readonly string[] Presets = ["Default Dark", "Default Light", "Nord"];

    public static void ConfigureSafeGlyphs()
    {
        // Reserved for future ConfigurationManager glyph overrides.
    }

    public static Scheme BuildScheme(string? presetName)
    {
        if (string.Equals(presetName, "Default Light", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(presetName, "Light", StringComparison.OrdinalIgnoreCase))
        {
            var bg = new Color(244, 246, 250);
            var fg = new Color(26, 29, 36);
            var accent = new Color(200, 90, 56);
            var accentFg = new Color(255, 255, 255);
            var editBg = new Color(255, 255, 255);
            var hoverBg = new Color(210, 220, 236);
            var activeBg = new Color(224, 230, 240);
            var muted = new Color(110, 120, 138);

            return new Scheme
            {
                Normal = new TgAttribute(fg, bg),
                HotNormal = new TgAttribute(accent, bg),
                Focus = new TgAttribute(accentFg, accent),
                HotFocus = new TgAttribute(accentFg, accent),
                Active = new TgAttribute(fg, activeBg),
                HotActive = new TgAttribute(accent, activeBg),
                Highlight = new TgAttribute(fg, hoverBg),
                Editable = new TgAttribute(fg, editBg),
                ReadOnly = new TgAttribute(muted, bg),
                Disabled = new TgAttribute(muted, bg),
            };
        }

        if (string.Equals(presetName, "Nord", StringComparison.OrdinalIgnoreCase))
        {
            var bg = new Color(46, 52, 64);
            var fg = new Color(236, 239, 244);
            var accent = new Color(136, 192, 208);
            var accentFg = new Color(36, 41, 51);
            var editBg = new Color(59, 66, 82);
            var hoverBg = new Color(76, 86, 106);
            var activeBg = new Color(67, 76, 94);
            var muted = new Color(143, 156, 178);

            return new Scheme
            {
                Normal = new TgAttribute(fg, bg),
                HotNormal = new TgAttribute(accent, bg),
                Focus = new TgAttribute(accentFg, accent),
                HotFocus = new TgAttribute(accentFg, accent),
                Active = new TgAttribute(fg, activeBg),
                HotActive = new TgAttribute(accent, activeBg),
                Highlight = new TgAttribute(fg, hoverBg),
                Editable = new TgAttribute(fg, editBg),
                ReadOnly = new TgAttribute(muted, bg),
                Disabled = new TgAttribute(muted, bg),
            };
        }

        // Default Dark
        {
            var bg = new Color(18, 21, 28);
            var fg = new Color(230, 235, 245);
            var accent = new Color(217, 119, 87);
            var accentFg = new Color(20, 14, 10);
            var editBg = new Color(34, 41, 56);
            var hoverBg = new Color(56, 68, 92);
            var activeBg = new Color(40, 48, 66);
            var muted = new Color(138, 149, 170);

            return new Scheme
            {
                Normal = new TgAttribute(fg, bg),
                HotNormal = new TgAttribute(accent, bg),
                Focus = new TgAttribute(accentFg, accent),
                HotFocus = new TgAttribute(accentFg, accent),
                Active = new TgAttribute(fg, activeBg),
                HotActive = new TgAttribute(accent, activeBg),
                Highlight = new TgAttribute(new Color(255, 255, 255), hoverBg),
                Editable = new TgAttribute(new Color(255, 255, 255), editBg),
                ReadOnly = new TgAttribute(muted, bg),
                Disabled = new TgAttribute(muted, bg),
            };
        }
    }

    public static void Apply(View root, string? presetName)
    {
        var scheme = BuildScheme(presetName);
        ApplyRecursive(root, scheme);
        root.SetNeedsDraw();
    }

    private static void ApplyRecursive(View view, Scheme scheme)
    {
        view.SetScheme(scheme);
        foreach (var child in view.SubViews)
            ApplyRecursive(child, scheme);
    }
}
