using System.Runtime.InteropServices;
using Cv.Desktop.Hosting;

namespace Cv.Desktop.Ui;

/// <summary>
/// Development and test runs: when the environment variable <c>CV_DEV_MONITOR</c> is set, the program's windows and dialogs open on the
/// monitor it names, centred, and never take the focus or come to the front - so a test run does not disturb whatever is in use on the
/// main screen. The value is either the monitor's hardware id (e.g. <c>MONITOR\XYZ1234\...</c>, stable even when Windows renumbers its
/// displays; matched as a case-insensitive substring) or the screen's device name (<c>\\.\DISPLAY2</c>; an exact name wins before a substring
/// match, so DISPLAY1 never picks DISPLAY10). The value <c>auto</c> (recommended: device names and numbers change when monitors are plugged in or
/// Windows renumbers them), a name that matches no screen and a name that is the PRIMARY screen all mean: the largest landscape screen that is
/// not the primary one (the largest non-primary one when none is in landscape), with one log line saying so. Only when the PC has no second
/// screen at all the primary one is used (still without taking the focus) - except in a test run of the real program (<see cref="TestWindowInactive"/>),
/// which refuses to show a window then (<see cref="TestWindowHasPlace"/>). Not set: normal behaviour (remembered position, normal activation).
/// </summary>
internal static class DevMonitor
{
    public const string Variable = "CV_DEV_MONITOR";

    /// <summary>The value that names no monitor: the fallback decides (largest landscape screen that is not the primary one).</summary>
    public const string Automatic = "auto";

    /// <summary>One screen as the matching sees it.</summary>
    internal sealed record ScreenInfo(string DeviceName, IReadOnlyList<string> HardwareIds, bool Primary, Rectangle WorkingArea);

    public static string? Pattern => Environment.GetEnvironmentVariable(Variable) is { } value && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    public static bool Active => Pattern is not null;

    /// <summary>The variable of the end-to-end suite that drives the real program: value <c>inactive</c>, honoured only together with <see cref="Variable"/>.</summary>
    public const string TestWindowVariable = "CV_TEST_WINDOW";

    /// <summary>Window style: the window is never activated, not even by a click.</summary>
    internal const int NoActivateStyle = 0x08000000;

    /// <summary>Window style: a tool window has no taskbar button and is not in the task switcher.</summary>
    internal const int ToolWindowStyle = 0x00000080;

    /// <summary>Window style: forces a taskbar button.</summary>
    internal const int AppWindowStyle = 0x00040000;

    /// <summary>
    /// Test run of the real program (<c>CV_TEST_WINDOW=inactive</c> together with <c>CV_DEV_MONITOR</c>): the window and every dialog stay visible on
    /// the chosen monitor, but can never be activated (not even by a stray click) and have no taskbar button, so they cannot take the focus from
    /// whatever is in use. Without <c>CV_DEV_MONITOR</c> the value does nothing.
    /// </summary>
    public static bool TestWindowInactive =>
        IsTestWindowInactive(Environment.GetEnvironmentVariable(Variable), Environment.GetEnvironmentVariable(TestWindowVariable));

    internal static bool IsTestWindowInactive(string? monitor, string? testWindow) =>
        !string.IsNullOrWhiteSpace(monitor) && string.Equals(testWindow?.Trim(), "inactive", StringComparison.OrdinalIgnoreCase);

    /// <summary>The extended window style of a window of the test run: never activated, no taskbar button; unchanged when the mode is off.</summary>
    internal static int InactiveExStyle(int exStyle, bool inactive) =>
        inactive ? (exStyle | NoActivateStyle | ToolWindowStyle) & ~AppWindowStyle : exStyle;

    /// <summary>The screen to use (index into the list, -1 when there is none) and, when the named monitor could not be used, why (a German log line).</summary>
    internal sealed record Choice(int Index, string? Note);

    /// <summary>The index of the screen to use, see <see cref="Choose"/>.</summary>
    internal static int Pick(IReadOnlyList<ScreenInfo> screens, string? pattern) => Choose(screens, pattern).Index;

    /// <summary>
    /// The screen to use: hardware id match, then the exact device name, then a device name that contains the value (of several screens that match
    /// - two identical monitors share one hardware id - one that is not the primary screen is taken first). A named screen that is the PRIMARY
    /// one is never used while another screen exists, and neither is a name that matches nothing: <see cref="Fallback"/> decides (also for
    /// <see cref="Automatic"/> and an empty value), and the note says so. Only on a PC with no second screen the primary one comes back, with a note.
    /// </summary>
    internal static Choice Choose(IReadOnlyList<ScreenInfo> screens, string? pattern)
    {
        if (screens.Count == 0) return new Choice(-1, null);
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Trim().Equals(Automatic, StringComparison.OrdinalIgnoreCase))
        {
            return new Choice(Fallback(screens), OnlyPrimaryNote(screens));
        }
        pattern = pattern.Trim();
        var matches = Enumerable.Range(0, screens.Count).Where(i => screens[i].HardwareIds.Any(id => id.Contains(pattern, StringComparison.OrdinalIgnoreCase))).ToList();
        if (matches.Count == 0) matches = [.. Enumerable.Range(0, screens.Count).Where(i => screens[i].DeviceName.Equals(pattern, StringComparison.OrdinalIgnoreCase))];
        if (matches.Count == 0) matches = [.. Enumerable.Range(0, screens.Count).Where(i => screens[i].DeviceName.Contains(pattern, StringComparison.OrdinalIgnoreCase))];

        if (matches.Count > 0)
        {
            var named = matches.FirstOrDefault(i => !screens[i].Primary, matches[0]);
            if (!screens[named].Primary) return new Choice(named, null);
        }
        var other = Fallback(screens);
        var why = matches.Count == 0 ? $"Der Bildschirm \"{pattern}\" wurde nicht gefunden" : $"Der Bildschirm \"{pattern}\" ist der Hauptbildschirm und wird nie verwendet";
        return new Choice(other, OnlyPrimaryNote(screens) ?? $"{why}; stattdessen {screens[other].DeviceName} (der groesste Querformat-Bildschirm, der nicht der Hauptbildschirm ist).");
    }

    /// <summary>True when at least one screen is not the primary one: a window of a test run has a place that is not the owner's main screen.</summary>
    internal static bool HasNonPrimary(IReadOnlyList<ScreenInfo> screens) => screens.Any(s => !s.Primary);

    private static string? OnlyPrimaryNote(IReadOnlyList<ScreenInfo> screens) =>
        HasNonPrimary(screens) ? null : "Es gibt keinen Bildschirm ausser dem Hauptbildschirm.";

    internal static List<ScreenInfo> CurrentScreens() =>
        [.. Screen.AllScreens.Select(s => new ScreenInfo(s.DeviceName, HardwareIds(s.DeviceName), s.Primary, s.WorkingArea))];

    /// <summary>
    /// A test run of the real program (<c>CV_TEST_WINDOW=inactive</c>) needs a screen that is not the primary one. Returns false (with the reason) when
    /// there is none: the program must then show no window at all instead of opening it on the owner's main screen.
    /// </summary>
    public static bool TestWindowHasPlace(out string reason)
    {
        reason = string.Empty;
        if (!TestWindowInactive || HasNonPrimary(CurrentScreens())) return true;
        reason = "Testlauf mit unaktivem Fenster, aber es gibt nur den Hauptbildschirm: das Fenster wird nicht gezeigt, das Programm endet.";
        return false;
    }

    private static bool _noteLogged;

    /// <summary>
    /// No monitor named (or none found): the largest landscape screen that is not the primary one; when none of the others is in landscape the
    /// largest of them; with no second screen the primary one. Never the primary one while another screen exists.
    /// </summary>
    internal static int Fallback(IReadOnlyList<ScreenInfo> screens)
    {
        if (screens.Count == 0) return -1;
        var others = Enumerable.Range(0, screens.Count).Where(i => !screens[i].Primary).ToList();
        if (others.Count == 0) return Math.Max(0, screens.ToList().FindIndex(s => s.Primary));
        var landscape = others.Where(i => screens[i].WorkingArea.Width > screens[i].WorkingArea.Height).ToList();
        var candidates = landscape.Count > 0 ? landscape : others;
        // OrderByDescending is stable: of equally large screens the first one in Windows' order wins
        return candidates.OrderByDescending(i => (long)screens[i].WorkingArea.Width * screens[i].WorkingArea.Height).First();
    }

    /// <summary>The working area of the chosen monitor, or null when the mode is off.</summary>
    public static Rectangle? WorkingArea()
    {
        if (Pattern is not { } pattern) return null;
        var screens = CurrentScreens();
        var choice = Choose(screens, pattern);
        if (choice.Note is not null && !_noteLogged)
        {
            // One line per run, however often the windows ask
            _noteLogged = true;
            DesktopLog.Warn(choice.Note);
        }
        return choice.Index < 0 ? null : screens[choice.Index].WorkingArea;
    }

    /// <summary>Centres the form on the chosen monitor (shrinking it to fit if needed). Does nothing when the mode is off. Never activates the form.</summary>
    public static void Center(Form form)
    {
        if (WorkingArea() is not { } area) return;
        var width = Math.Min(form.Width, area.Width);
        var height = Math.Min(form.Height, area.Height);
        form.Bounds = new Rectangle(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
    }

    private static List<string> HardwareIds(string deviceName)
    {
        var ids = new List<string>();
        for (uint i = 0; i < 8; i++)
        {
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(deviceName, i, ref device, 0)) break;
            if (!string.IsNullOrEmpty(device.DeviceId)) ids.Add(device.DeviceId);
        }
        return ids;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice displayDevice, uint flags);
}
