namespace LiveClaude.Cli.Tui;

public readonly record struct Rgb(byte R, byte G, byte B);

public sealed class TuiTheme
{
    public string Name { get; init; } = "Default Dark";
    public Rgb Background { get; init; } = new(18, 21, 28);
    public Rgb Surface { get; init; } = new(26, 30, 40);
    public Rgb SurfaceAlt { get; init; } = new(34, 40, 54);
    public Rgb Border { get; init; } = new(62, 72, 92);
    public Rgb BorderFocused { get; init; } = new(104, 157, 255);
    public Rgb Text { get; init; } = new(230, 235, 245);
    public Rgb Muted { get; init; } = new(138, 149, 170);
    public Rgb Accent { get; init; } = new(104, 157, 255);
    public Rgb AccentText { get; init; } = new(15, 20, 30);
    public Rgb Success { get; init; } = new(74, 222, 128);
    public Rgb Warning { get; init; } = new(251, 191, 36);
    public Rgb Danger { get; init; } = new(248, 113, 113);
    public Rgb SelectionBg { get; init; } = new(46, 62, 94);

    public static TuiTheme FromPreset(string? presetName) => presetName?.ToLowerInvariant() switch
    {
        "light" or "default light" => new TuiTheme
        {
            Name = "Default Light",
            Background = new(245, 247, 250),
            Surface = new(255, 255, 255),
            SurfaceAlt = new(234, 238, 245),
            Border = new(198, 206, 220),
            BorderFocused = new(37, 99, 235),
            Text = new(24, 30, 42),
            Muted = new(100, 112, 132),
            Accent = new(37, 99, 235),
            AccentText = new(255, 255, 255),
            Success = new(22, 163, 74),
            Warning = new(217, 119, 6),
            Danger = new(220, 38, 38),
            SelectionBg = new(219, 234, 254)
        },
        "nord" => new TuiTheme
        {
            Name = "Nord",
            Background = new(46, 52, 64),
            Surface = new(59, 66, 82),
            SurfaceAlt = new(67, 76, 94),
            Border = new(76, 86, 106),
            BorderFocused = new(136, 192, 208),
            Text = new(236, 239, 244),
            Muted = new(165, 175, 192),
            Accent = new(136, 192, 208),
            AccentText = new(46, 52, 64),
            Success = new(163, 190, 140),
            Warning = new(235, 203, 139),
            Danger = new(191, 97, 106),
            SelectionBg = new(76, 86, 106)
        },
        _ => new TuiTheme()
    };
}
