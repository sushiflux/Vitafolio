using Cv.Desktop.Ui;

namespace Cv.Desktop.Tests;

/// <summary>
/// The test-only switch of the end-to-end suite that drives the real program: <c>CV_TEST_WINDOW=inactive</c> makes the windows unactivatable
/// and removes their taskbar button, but only together with <c>CV_DEV_MONITOR</c>. Normal use must never be affected.
/// </summary>
public sealed class TestWindowTests
{
    [Theory]
    [InlineData("auto", "inactive", true)]
    [InlineData("\\\\.\\DISPLAY2", "inactive", true)]
    [InlineData("auto", "INACTIVE", true)]
    [InlineData("auto", " inactive ", true)]
    [InlineData(null, "inactive", false)] // without a chosen monitor the switch does nothing
    [InlineData("", "inactive", false)]
    [InlineData("  ", "inactive", false)]
    [InlineData("auto", null, false)]
    [InlineData("auto", "", false)]
    [InlineData("auto", "active", false)]
    [InlineData("auto", "1", false)]
    [InlineData("auto", "true", false)]
    public void The_switch_is_honoured_only_with_a_chosen_monitor_and_the_exact_word(string? monitor, string? testWindow, bool expected) =>
        Assert.Equal(expected, DevMonitor.IsTestWindowInactive(monitor, testWindow));

    [Fact]
    public void An_inactive_window_has_the_no_activate_and_tool_window_styles_and_no_forced_taskbar_button()
    {
        const int normalStyle = 0x00040100; // WS_EX_APPWINDOW | WS_EX_WINDOWEDGE: what a normal top-level form carries

        var style = DevMonitor.InactiveExStyle(normalStyle, inactive: true);

        Assert.NotEqual(0, style & DevMonitor.NoActivateStyle);
        Assert.NotEqual(0, style & DevMonitor.ToolWindowStyle);
        Assert.Equal(0, style & DevMonitor.AppWindowStyle);
        Assert.Equal(0x100, style & 0x100); // other styles stay
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x00040100)]
    [InlineData(0x08000000)]
    public void Without_the_switch_the_style_is_left_exactly_as_it_is(int style) =>
        Assert.Equal(style, DevMonitor.InactiveExStyle(style, inactive: false));

    [Fact]
    public void The_style_constants_are_the_windows_values()
    {
        Assert.Equal(0x08000000, DevMonitor.NoActivateStyle); // WS_EX_NOACTIVATE
        Assert.Equal(0x00000080, DevMonitor.ToolWindowStyle); // WS_EX_TOOLWINDOW
        Assert.Equal(0x00040000, DevMonitor.AppWindowStyle); // WS_EX_APPWINDOW
    }
}
