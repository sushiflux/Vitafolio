using Cv.Desktop.Hosting;

namespace Cv.Desktop.Tests;

/// <summary><c>--dev</c> (dev tools, fixed ports, UI from the Vite port) only counts when the program runs from a source checkout.</summary>
public sealed class DesktopOptionsTests
{
    [Theory]
    [InlineData("--dev")]
    [InlineData("--DEV")]
    public void An_installed_program_ignores_dev_and_says_so(string flag)
    {
        var options = DesktopOptions.Parse([flag], fromSourceTree: false);
        Assert.False(options.Dev);
        Assert.True(options.DevRefused);
        Assert.False(options.Smoke);
    }

    [Fact]
    public void A_program_from_the_source_tree_accepts_dev()
    {
        var options = DesktopOptions.Parse(["--dev"], fromSourceTree: true);
        Assert.True(options.Dev);
        Assert.False(options.DevRefused);
    }

    [Fact]
    public void Without_dev_nothing_is_refused_and_smoke_is_unaffected()
    {
        Assert.Equal(new DesktopOptions(false, false), DesktopOptions.Parse([], fromSourceTree: false));
        Assert.Equal(new DesktopOptions(false, true), DesktopOptions.Parse(["--smoke", "--squirrel-whatever"], fromSourceTree: false));
        Assert.Equal(new DesktopOptions(false, true, DevRefused: true), DesktopOptions.Parse(["--smoke", "--dev"], fromSourceTree: false));
    }

    [Fact]
    public void The_program_decides_by_the_source_tree_and_a_run_from_the_checkout_finds_it()
    {
        // These tests run from the checkout (like `start.ps1 -Desktop`, which uses `dotnet run`), so the source tree is found here
        var root = DesktopPaths.FindRepositoryRoot();
        Assert.NotNull(root);
        var program = File.ReadAllText(Path.Combine(root, "src", "Cv.Desktop", "Program.cs"));
        Assert.Contains("DesktopOptions.Parse(args, fromSourceTree: DesktopPaths.FindRepositoryRoot() is not null)", program, StringComparison.Ordinal);
        Assert.Contains("if (options.DevRefused) DesktopLog.Warn(DesktopOptions.DevRefusedLog);", program, StringComparison.Ordinal);
    }
}
