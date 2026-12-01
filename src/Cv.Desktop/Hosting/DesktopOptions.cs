namespace Cv.Desktop.Hosting;

/// <summary>
/// The command line of the program. <c>--dev</c>: development run (fixed server port, the window shows the Vite dev server, dev tools on,
/// data in the repository's <c>.data</c> folder). <c>--smoke</c>: start the server in desktop mode with a temporary data folder, check it,
/// print the result and exit - no window (for CI). Unknown arguments are ignored (the installer's hooks pass their own and are handled
/// by Velopack before this code runs).
/// </summary>
/// <param name="DevRefused">
/// <c>--dev</c> was given but the program does not run from a source checkout, so it was ignored (the caller logs one line).
/// </param>
internal sealed record DesktopOptions(bool Dev, bool Smoke, bool DevRefused = false)
{
    /// <summary>Fixed ports of the desktop development setup: the server, and the Vite dev server that proxies /api to it.</summary>
    public const int DevServerPort = 5243;

    public const int DevVitePort = 5244;

    /// <summary>The log line written when an installed program ignores <c>--dev</c>.</summary>
    public const string DevRefusedLog =
        "Der Schalter --dev wurde ignoriert: Er gilt nur, wenn das Programm aus dem Quelltext-Ordner läuft (Entwicklung), nicht in der installierten Fassung.";

    /// <summary>
    /// <paramref name="fromSourceTree"/>: the program runs from a source checkout (<see cref="DesktopPaths.FindRepositoryRoot"/>).
    /// Only then does <c>--dev</c> count. An installed program must never accept it: it would turn on the dev tools and load the UI from
    /// a fixed local port where any other program could be listening, while the runtime cookie of the desktop host guard is sent to
    /// 127.0.0.1 on every port.
    /// </summary>
    public static DesktopOptions Parse(IReadOnlyList<string> args, bool fromSourceTree)
    {
        var dev = false;
        var smoke = false;
        foreach (var arg in args)
        {
            if (string.Equals(arg, "--dev", StringComparison.OrdinalIgnoreCase)) dev = true;
            else if (string.Equals(arg, "--smoke", StringComparison.OrdinalIgnoreCase)) smoke = true;
        }
        return new DesktopOptions(dev && fromSourceTree, smoke, DevRefused: dev && !fromSourceTree);
    }
}
