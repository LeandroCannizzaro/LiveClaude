using LiveClaude.Cli.Cli;
using LiveClaude.Cli.Tui;
using LiveClaude.TgCli.Tui;
using Xunit;

namespace LiveClaude.Tests;

public sealed class CliAndTuiTests
{
    [Fact]
    public void CliArgsParsesPositionalsFlagsAndOptions()
    {
        var parsed = CliArgs.Parse([
            "session", "add", "--dir", "/tmp/my app", "--name=Demo", "--capacity", "8",
            "--sandbox", "--json", "--in-process"
        ]);

        Assert.Equal("session", parsed.Positional(0));
        Assert.Equal("add", parsed.Positional(1));
        Assert.Equal("/tmp/my app", parsed.Option("dir"));
        Assert.Equal("Demo", parsed.Option("name"));
        Assert.Equal(8, parsed.IntOption("capacity"));
        Assert.True(parsed.BoolOption("sandbox"));
        Assert.True(parsed.Json);
        Assert.True(parsed.InProcess);
    }

    [Fact]
    public void CliArgsSupportsBooleanValues()
    {
        var parsed = CliArgs.Parse(["session", "edit", "demo", "--enabled=false", "--autostart", "true"]);
        Assert.False(parsed.BoolOption("enabled"));
        Assert.True(parsed.BoolOption("autostart"));
    }

    [Fact]
    public void FormatCommandQuotesArgumentsWithSpaces()
    {
        var cmd = CliOutput.FormatCommand(@"C:\Program Files\claude.exe", ["remote-control", "--name", "My App"]);
        Assert.Equal("\"C:\\Program Files\\claude.exe\" remote-control --name \"My App\"", cmd);
    }

    [Fact]
    public void AnsiBufferEmitsEmptyDiffWhenFrameIsUnchanged()
    {
        var theme = new TuiTheme();
        var buf = new AnsiBuffer(20, 6);
        buf.Clear(theme.Text, theme.Background);
        buf.DrawBox(0, 0, 20, 6, "Test", theme.Border, theme.Accent, theme.Surface);

        var first = buf.RenderDiff();
        Assert.NotEmpty(first);

        // Redraw identical frame
        buf.Clear(theme.Text, theme.Background);
        buf.DrawBox(0, 0, 20, 6, "Test", theme.Border, theme.Accent, theme.Surface);
        var second = buf.RenderDiff();
        Assert.Equal(string.Empty, second);

        // Change one character -> minimal diff
        buf.SetCell(2, 2, 'X', theme.Success, theme.Surface);
        var third = buf.RenderDiff();
        Assert.Contains("X", third);
        Assert.Contains("\x1b[3;3H", third);
    }

    [Fact]
    public void ThemePresetsResolveDistinctPalettes()
    {
        var dark = TuiTheme.FromPreset("Default Dark");
        var light = TuiTheme.FromPreset("Default Light");
        var nord = TuiTheme.FromPreset("Nord");

        Assert.NotEqual(dark.Background, light.Background);
        Assert.NotEqual(dark.Background, nord.Background);
    }

    [Fact]
    public void ModalWrapSplitsLongLines()
    {
        var lines = ConfirmModal.Wrap("alpha beta gamma delta epsilon", 12);
        Assert.True(lines.Count >= 3);
        Assert.All(lines, l => Assert.True(l.Length <= 12));
    }

    [Theory]
    [InlineData("\"/home/user/my project\"", "/home/user/my project")]
    [InlineData("'/home/user/my project'", "/home/user/my project")]
    [InlineData("\"C:\\Users\\cl\\My Repo\"\r\n", "C:\\Users\\cl\\My Repo")]
    [InlineData("  /var/log/app  \n", "/var/log/app")]
    [InlineData("copy\n/home/user/work", "/home/user/work")]
    [InlineData("cut\r\n/home/user/work", "/home/user/work")]
    [InlineData("", "")]
    [InlineData("   \r\n  ", "")]
    public void NormalizePastedPathHandlesQuotesNewlinesAndFileManagerFormats(string raw, string expected)
    {
        Assert.Equal(expected, TgClipboard.NormalizePastedPath(raw));
    }

    [Fact]
    public void NormalizePastedPathDecodesFileUri()
    {
        var normalized = TgClipboard.NormalizePastedPath("copy\nfile:///home/user/My%20Project\n");
        Assert.EndsWith("My Project", normalized);
        Assert.DoesNotContain("file://", normalized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("%20", normalized, StringComparison.Ordinal);
    }
}
