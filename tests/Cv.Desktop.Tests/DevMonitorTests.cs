using Cv.Desktop.Ui;

namespace Cv.Desktop.Tests;

public sealed class DevMonitorTests
{
    private static DevMonitor.ScreenInfo Screen(string name, bool primary, params string[] ids) =>
        new(name, ids, primary, new Rectangle(primary ? 0 : -2160, 0, 1920, 1040));

    private static readonly List<DevMonitor.ScreenInfo> Screens =
    [
        Screen("DISPLAY1", primary: true, "MONITOR/AAA0001/{4d36e96e}/0001"),
        Screen("DISPLAY2", primary: false, "MONITOR/ABC1234/{4d36e96e}/0002"),
        Screen("DISPLAY3", primary: false, "MONITOR/DEL4000/{4d36e96e}/0003"),
    ];

    [Theory]
    [InlineData("ABC1234", 1)]
    [InlineData("abc1234", 1)] // case-insensitive
    [InlineData("DEL4000", 2)]
    [InlineData("AAA0001", 1)] // the primary one is never used while another screen exists: the automatic pick (first of the equally large)
    [InlineData("DISPLAY3", 2)] // device name as the second choice
    public void A_named_monitor_is_found_by_hardware_id_or_device_name(string pattern, int expected) =>
        Assert.Equal(expected, DevMonitor.Pick(Screens, pattern));

    [Fact]
    public void Hardware_id_beats_device_name()
    {
        // The pattern is part of one screen's device name and another screen's hardware id: the hardware id decides
        var screens = new List<DevMonitor.ScreenInfo>
        {
            Screen("DISPLAY2", primary: true, "MONITOR/AAA0001/1"),
            Screen("DISPLAY3", primary: false, "MONITOR/ZZZ0002/2", "MONITOR/DISPLAY2X/3"),
        };

        Assert.Equal(1, DevMonitor.Pick(screens, "DISPLAY2"));
    }

    [Fact]
    public void No_match_falls_back_to_the_first_of_equally_large_non_primary_screens() =>
        Assert.Equal(1, DevMonitor.Pick(Screens, "NOPE9999"));

    [Fact]
    public void No_match_and_only_the_primary_screen_uses_the_primary_one() =>
        Assert.Equal(0, DevMonitor.Pick([Screen("DISPLAY1", primary: true, "MONITOR/AAA0001/1")], "NOPE9999"));

    // The device name as Windows reports it, and as dev.local.json holds it
    private static readonly List<DevMonitor.ScreenInfo> RealNames =
    [
        Screen("\\\\.\\DISPLAY1", primary: true, "MONITOR/AAA0001/{4d36e96e}/0001"),
        Screen("\\\\.\\DISPLAY2", primary: false, "MONITOR/ABC1234/{4d36e96e}/0002"),
        Screen("\\\\.\\DISPLAY10", primary: false, "MONITOR/DEL4000/{4d36e96e}/0003"),
    ];

    [Theory]
    [InlineData("\\\\.\\DISPLAY2", 1)]
    [InlineData("\\\\.\\display10", 2)]
    public void A_device_name_as_windows_reports_it_picks_exactly_that_screen(string pattern, int expected) =>
        Assert.Equal(expected, DevMonitor.Pick(RealNames, pattern));

    [Fact]
    public void An_exact_device_name_wins_before_a_longer_one_that_contains_it()
    {
        // DISPLAY1 is not DISPLAY10 (neither of them is the primary screen here)
        var screens = new List<DevMonitor.ScreenInfo>
        {
            Screen("\\\\.\\DISPLAY10", primary: false, "MONITOR/DEL4000/1"),
            Screen("\\\\.\\DISPLAY1", primary: false, "MONITOR/ABC1234/2"),
            Screen("\\\\.\\DISPLAY2", primary: true, "MONITOR/AAA0001/3"),
        };

        Assert.Equal(1, DevMonitor.Pick(screens, "\\\\.\\DISPLAY1"));
        Assert.Equal(0, DevMonitor.Pick(screens, "\\\\.\\DISPLAY10"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("auto")]
    [InlineData("AUTO")]
    public void Without_a_name_the_largest_landscape_screen_that_is_not_the_primary_is_used(string? pattern)
    {
        var screens = new List<DevMonitor.ScreenInfo>
        {
            new("\\\\.\\DISPLAY1", ["MONITOR/AAA0001/1"], true, new Rectangle(0, 0, 3840, 2120)),   // the biggest, but the primary one
            new("\\\\.\\DISPLAY2", ["MONITOR/BBB0002/2"], false, new Rectangle(3840, 0, 1080, 1860)), // portrait
            new("\\\\.\\DISPLAY3", ["MONITOR/CCC0003/3"], false, new Rectangle(4920, 0, 1280, 984)),  // landscape, smaller
            new("\\\\.\\DISPLAY4", ["MONITOR/DDD0004/4"], false, new Rectangle(6200, 0, 2560, 1400)), // landscape, largest
        };

        Assert.Equal(3, DevMonitor.Pick(screens, pattern));
    }

    [Fact]
    public void Without_a_landscape_screen_the_largest_other_screen_is_used()
    {
        var screens = new List<DevMonitor.ScreenInfo>
        {
            new("DISPLAY1", ["MONITOR/AAA0001/1"], true, new Rectangle(0, 0, 1920, 1040)),
            new("DISPLAY2", ["MONITOR/BBB0002/2"], false, new Rectangle(1920, 0, 1080, 1860)),
            new("DISPLAY3", ["MONITOR/CCC0003/3"], false, new Rectangle(3000, 0, 1080, 1900)),
        };

        Assert.Equal(2, DevMonitor.Pick(screens, "auto"));
    }

    [Fact]
    public void A_screen_that_does_not_exist_any_more_uses_the_same_fallback_as_no_name()
    {
        var screens = new List<DevMonitor.ScreenInfo>
        {
            new("DISPLAY1", ["MONITOR/AAA0001/1"], true, new Rectangle(0, 0, 1920, 1040)),
            new("DISPLAY2", ["MONITOR/BBB0002/2"], false, new Rectangle(1920, 0, 2560, 1400)),
        };

        Assert.Equal(1, DevMonitor.Pick(screens, "GONE0000"));
    }

    // The PC of the owner: DISPLAY2 is the primary one, DISPLAY3 an identical second one (same hardware id), DISPLAY1 a portrait screen
    private static List<DevMonitor.ScreenInfo> TwoIdenticalMonitorsAndAPortraitOne() =>
    [
        new("\\\\.\\DISPLAY2", ["MONITOR\\ACM2701\\{4d36e96e}\\0001"], true, new Rectangle(0, 0, 2560, 1400)),
        new("\\\\.\\DISPLAY3", ["MONITOR\\ACM2701\\{4d36e96e}\\0002"], false, new Rectangle(2560, 0, 2560, 1400)),
        new("\\\\.\\DISPLAY1", ["MONITOR\\LGD0001\\{4d36e96e}\\0003"], false, new Rectangle(-1080, 0, 1080, 1860)),
    ];

    [Theory]
    [InlineData("\\\\.\\DISPLAY2")] // the name of the primary screen
    [InlineData("ACM2701")] // the hardware id of two identical screens, the first match is the primary one
    [InlineData("auto")]
    [InlineData("")]
    [InlineData("\\\\.\\DISPLAY9")] // does not exist
    public void A_named_primary_screen_or_a_missing_one_never_opens_a_window_on_the_primary_screen(string pattern)
    {
        var screens = TwoIdenticalMonitorsAndAPortraitOne();

        var choice = DevMonitor.Choose(screens, pattern);

        Assert.False(screens[choice.Index].Primary);
        Assert.Equal("\\\\.\\DISPLAY3", screens[choice.Index].DeviceName); // the largest landscape screen that is not the primary one
    }

    [Theory]
    [InlineData("\\\\.\\DISPLAY2", "Hauptbildschirm")]
    [InlineData("\\\\.\\DISPLAY9", "nicht gefunden")]
    public void The_fallback_says_why_in_one_line(string pattern, string expected)
    {
        var note = DevMonitor.Choose(TwoIdenticalMonitorsAndAPortraitOne(), pattern).Note;

        Assert.NotNull(note);
        Assert.Contains(expected, note);
        Assert.Contains("DISPLAY3", note);
        Assert.DoesNotContain('\n', note);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("\\\\.\\DISPLAY3")]
    [InlineData("\\\\.\\DISPLAY1")]
    public void A_usable_name_or_auto_gives_no_note(string pattern) =>
        Assert.Null(DevMonitor.Choose(TwoIdenticalMonitorsAndAPortraitOne(), pattern).Note);

    [Fact]
    public void Of_identical_screens_that_share_a_hardware_id_the_one_that_is_not_primary_is_taken()
    {
        var screens = new List<DevMonitor.ScreenInfo>
        {
            new("\\\\.\\DISPLAY1", ["MONITOR\\ACM2701\\1"], true, new Rectangle(0, 0, 2560, 1400)),
            new("\\\\.\\DISPLAY2", ["MONITOR\\ACM2701\\2"], false, new Rectangle(2560, 0, 1280, 720)),
        };

        var choice = DevMonitor.Choose(screens, "ACM2701");

        Assert.Equal(1, choice.Index);
        Assert.Null(choice.Note);
    }

    [Fact]
    public void With_only_the_primary_screen_the_choice_says_so_and_a_test_run_has_no_place()
    {
        var screens = new List<DevMonitor.ScreenInfo> { Screen("DISPLAY1", primary: true, "MONITOR/AAA0001/1") };

        Assert.False(DevMonitor.HasNonPrimary(screens));
        foreach (var pattern in new[] { "auto", "DISPLAY1", "NOPE" })
        {
            var choice = DevMonitor.Choose(screens, pattern);
            Assert.Equal(0, choice.Index);
            Assert.Contains("Hauptbildschirm", choice.Note);
        }
        Assert.True(DevMonitor.HasNonPrimary(TwoIdenticalMonitorsAndAPortraitOne()));
    }

    [Fact]
    public void The_fallback_never_takes_the_primary_screen_while_another_one_exists() =>
        Assert.NotEqual(0, DevMonitor.Fallback(RealNames));
}
