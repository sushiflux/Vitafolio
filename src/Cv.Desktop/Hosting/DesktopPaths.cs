using Cv.Server.Configuration;

namespace Cv.Desktop.Hosting;

/// <summary>
/// Where the program keeps its files: the data folder (database, keys, backups - the server's own layout inside it), the WebView2 profile
/// and the window state next to them. Normal use: <c>%LOCALAPPDATA%\&lt;Company&gt;\&lt;Product&gt;</c> (both from branding.json; the
/// environment variable <c>DATA_DIR</c> overrides it). Never <c>%LOCALAPPDATA%\&lt;Product&gt;</c>: the installer (Velopack, package id =
/// product) installs the program there, and an uninstall or reinstall deletes that folder with everything in it.
/// Development run: <c>.data/desktop</c> in the repository, so a test run never touches the data of an installed program.
/// </summary>
internal sealed class DesktopPaths(string dataDirectory, string? legacyDirectory = null, IReadOnlyList<string>? previousDirectories = null)
{
    /// <summary>The files and folders of the data folder (everything else in the old location belongs to the installer).</summary>
    internal static readonly string[] DataEntries =
        ["app.db", "app.db-wal", "app.db-shm", "keys", "backups", "webview", "logs", "window.json"];

    public string DataDirectory { get; } = dataDirectory;

    /// <summary>The data location of earlier builds (inside the installer's folder); null when not relevant (DATA_DIR, development).</summary>
    public string? LegacyDirectory { get; } = legacyDirectory;

    /// <summary>The data folders of earlier company names (the folder hangs on the company name); empty when not relevant (DATA_DIR, development).</summary>
    public IReadOnlyList<string> PreviousDirectories { get; } = previousDirectories ?? [];

    /// <summary>The WebView2 user data folder (cookies, cache) - the program's own profile, never the browser's.</summary>
    public string WebViewDirectory => Path.Combine(DataDirectory, "webview");

    public string WindowStateFile => Path.Combine(DataDirectory, "window.json");

    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>The full path of the data folder the environment variable <c>DATA_DIR</c> names, or null when it is not set.</summary>
    public static string? DataDirectoryOverride() =>
        Environment.GetEnvironmentVariable("DATA_DIR") is { } value && !string.IsNullOrWhiteSpace(value) ? Path.GetFullPath(value.Trim()) : null;

    public static DesktopPaths Resolve(DesktopOptions options)
    {
        if (DataDirectoryOverride() is { } fromEnvironment) return new DesktopPaths(fromEnvironment);

        if (options.Dev && FindRepositoryRoot() is { } root) return new DesktopPaths(Path.Combine(root, ".data", "desktop"));

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new DesktopPaths(Branding.DesktopDataDirectory(local), Branding.LegacyDesktopDataDirectory(local), Branding.PreviousDesktopDataDirectories(local));
    }

    /// <summary>
    /// Moves the data of an earlier build out of the installer's folder - once, only when the new data folder does not exist yet and the
    /// old place really holds data (a database or keys). Only the data entries are moved; the installer's own files stay. Returns a German
    /// line for the log, or null when there was nothing to do.
    /// </summary>
    public static string? MigrateLegacy(string? legacy, string target)
    {
        if (legacy is null || Directory.Exists(target) || !Directory.Exists(legacy)) return null;
        if (string.Equals(Path.GetFullPath(legacy), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return null;
        if (!File.Exists(Path.Combine(legacy, "app.db")) && !Directory.Exists(Path.Combine(legacy, "keys"))) return null;

        Directory.CreateDirectory(target);
        var moved = new List<string>();
        foreach (var name in DataEntries)
        {
            var from = Path.Combine(legacy, name);
            var to = Path.Combine(target, name);
            if (Directory.Exists(from))
            {
                Directory.Move(from, to);
                moved.Add(name);
            }
            else if (File.Exists(from))
            {
                File.Move(from, to);
                moved.Add(name);
            }
        }
        return $"Daten aus dem alten Ort {legacy} nach {target} verschoben ({string.Join(", ", moved)}); der alte Ort war der Programmordner des Installers, den eine Neuinstallation löscht.";
    }

    /// <summary>What <see cref="PrepareDataFolder"/> did: the paths to use, a German line for the log, and - only when a move failed - the problem to tell the user.</summary>
    internal sealed record DataFolderResult(DesktopPaths Paths, string? LogMessage, DataMoveProblem? Problem);

    /// <summary>A move of the data folder that did not work: nothing was lost, the program runs on the old folder for now.</summary>
    internal sealed record DataMoveProblem(string From, string To, string Reason);

    /// <summary>
    /// How long the rename of the data folder keeps trying while something still holds a file in it. Windows refuses to rename a folder while any
    /// handle below it is open - whatever its sharing mode, even a folder watcher on a sub-folder - and answers "access denied". Shortly after the
    /// previous program ended such a handle is often a leftover: the WebView2 browser processes (their profile is the <c>webview</c> folder inside
    /// the data folder) outlive their host by a few hundred milliseconds; a virus scanner looking at the files the final backup just wrote can take
    /// a few seconds. <see cref="Default"/>: up to 6 s, a new attempt every 250 ms - many times the usual WebView2 teardown and
    /// above the 4 s Velopack itself retries its own folder renames with, yet short enough that a start without a window for a moment does not look
    /// like a hang. Only happens once (the move is one-time); the normal case renames at the first attempt without any wait.
    /// </summary>
    internal sealed record MoveRetry(TimeSpan Budget, TimeSpan Delay)
    {
        public static MoveRetry Default { get; } = new(TimeSpan.FromSeconds(6), TimeSpan.FromMilliseconds(250));
    }

    /// <summary>The rename of the data folder still failed when <see cref="MoveRetry.Budget"/> ran out; nothing was moved.</summary>
    internal sealed class DataMoveException(int attempts, TimeSpan elapsed, Exception inner) : IOException(inner.Message, inner)
    {
        public int Attempts { get; } = attempts;

        public TimeSpan Elapsed { get; } = elapsed;
    }

    /// <summary>
    /// Brings the data to its place before anything opens it: first the folder of an earlier company name, then the old place inside the installer's
    /// folder. Called at the start, after the single-instance check, so no other copy of the program is running. If a move fails the program runs
    /// on the old folder for this start (<see cref="DataFolderResult.Paths"/>) and the problem is reported; the next start tries again (nothing in
    /// this start creates the new folder: everything uses <see cref="DataFolderResult.Paths"/>, so the next start still finds it missing).
    /// </summary>
    public DataFolderResult PrepareDataFolder(MoveRetry? retry = null)
    {
        var messages = new List<string>();
        try
        {
            if (MovePreviousCompany(PreviousDirectories, DataDirectory, retry) is { } moved) messages.Add(moved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var from = PickPreviousHolder(PreviousDirectories, DataDirectory) ?? PreviousDirectories.FirstOrDefault() ?? string.Empty;
            var tries = ex is DataMoveException failed ? $" ({Attempts(failed.Attempts)} in {Seconds(failed.Elapsed)})" : string.Empty;
            return new DataFolderResult(new DesktopPaths(from, LegacyDirectory, PreviousDirectories),
                $"Der Datenordner des früheren Firmennamens {from} ließ sich nicht nach {DataDirectory} verschieben{tries}: {ex.Message} Das Programm benutzt vorerst den alten Ordner; beim nächsten Start wird das Verschieben erneut versucht.",
                new DataMoveProblem(from, DataDirectory, ex.Message));
        }
        try
        {
            if (MigrateLegacy(LegacyDirectory, DataDirectory) is { } legacy) messages.Add(legacy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The old behaviour: a log line, the new (possibly partly filled) folder is used
            messages.Add($"Daten am alten Ort {LegacyDirectory} konnten nicht nach {DataDirectory} verschoben werden: {ex.Message}");
        }
        return new DataFolderResult(this, messages.Count == 0 ? null : string.Join(" ", messages), null);
    }

    /// <summary>A data folder holds data when it has a database or the keys.</summary>
    internal static bool HoldsData(string folder) => File.Exists(Path.Combine(folder, "app.db")) || Directory.Exists(Path.Combine(folder, "keys"));

    /// <summary>
    /// The earlier company folder to take: of those that hold data, the one whose database was written last. Several can exist (the company
    /// was renamed more than once and an older build was started again in between); the list order of branding.json says nothing about
    /// which holds the current data. Null when no earlier folder holds data.
    /// </summary>
    internal static string? PickPreviousHolder(IReadOnlyList<string> previous, string target) =>
        previous.Where(folder => !SamePath(folder, target) && Directory.Exists(folder) && HoldsData(folder))
            .OrderByDescending(LastDataWrite).ThenBy(folder => folder, StringComparer.OrdinalIgnoreCase).FirstOrDefault();

    private static DateTime LastDataWrite(string folder) =>
        new[] { "app.db", "app.db-wal" }.Select(name => Path.Combine(folder, name)).Where(File.Exists).Select(File.GetLastWriteTimeUtc)
            .DefaultIfEmpty(Directory.GetLastWriteTimeUtc(folder)).Max();

    /// <summary>
    /// Moves the data folder of an earlier company name to <paramref name="target"/> - once and all or nothing: only when the target does not exist yet
    /// and an earlier folder really holds data, as ONE rename of the whole folder (same drive), so a failure leaves everything where it was. If the
    /// target exists as well it is never merged or overwritten; the old folder stays untouched and the message says so. If several earlier folders
    /// hold data only the newest one (<see cref="PickPreviousHolder"/>) moves, the others stay untouched and are named in the message. Returns a
    /// German line for the log, null when there was nothing to do. While something still holds a file in the old folder the rename is tried again
    /// within <paramref name="retry"/> (default <see cref="MoveRetry.Default"/>); when that runs out it throws <see cref="DataMoveException"/>, any
    /// other failure throws <see cref="IOException"/> / <see cref="UnauthorizedAccessException"/> at once.
    /// </summary>
    public static string? MovePreviousCompany(IReadOnlyList<string> previous, string target, MoveRetry? retry = null)
    {
        var holders = previous.Where(folder => !SamePath(folder, target) && Directory.Exists(folder) && HoldsData(folder)).ToList();
        if (holders.Count == 0) return null;

        if (Directory.Exists(target))
        {
            return $"Es gibt Daten unter dem früheren Firmennamen ({string.Join(", ", holders)}) und einen neuen Datenordner ({target}). Verwendet wird der neue Ordner; der alte wurde nicht verändert. " +
                   "Wenn Ihre alten Daten gebraucht werden: Programm schließen, den neuen Ordner wegsichern und den alten Ordner an dessen Stelle verschieben.";
        }

        var source = PickPreviousHolder(previous, target)!;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        var (attempts, elapsed) = RenameWithRetry(source, target, retry ?? MoveRetry.Default);

        // The company folder is empty now (the product folder was its only content): tidy up, best effort
        try
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(source));
            if (parent is not null && !Directory.EnumerateFileSystemEntries(parent).Any()) Directory.Delete(parent);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An empty folder left behind does no harm
        }
        var tries = attempts == 1
            ? "1 Versuch"
            : $"{Attempts(attempts)} in {Seconds(elapsed)}, der alte Ordner war kurz noch von einem anderen Prozess belegt";
        var message = $"Daten vom Ordner des früheren Firmennamens {source} nach {target} verschoben (einmalig, der ganze Ordner auf einmal; {tries}).";
        var left = holders.Where(folder => !SamePath(folder, source)).ToList();
        return left.Count == 0
            ? message
            : message + $" Der Ordner {string.Join(", ", left)} enthält ebenfalls Daten (älter) und blieb unverändert; es wird nichts zusammengeführt.";
    }

    /// <summary>
    /// One rename of the whole folder - all or nothing at every attempt - tried again while the failure says "something holds a file in there".
    /// Returns the number of attempts and the time taken; throws <see cref="DataMoveException"/> when <see cref="MoveRetry.Budget"/> runs out.
    /// </summary>
    private static (int Attempts, TimeSpan Elapsed) RenameWithRetry(string source, string target, MoveRetry retry)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(source, target);
                return (attempt, clock.Elapsed);
            }
            catch (Exception ex) when (IsHeldByAnotherProcess(ex))
            {
                // Out of time (or the next wait would overrun it): give up, nothing has moved
                if (clock.Elapsed + retry.Delay > retry.Budget) throw new DataMoveException(attempt, clock.Elapsed, ex);
                Thread.Sleep(retry.Delay);
            }
        }
    }

    /// <summary>
    /// The failures that go away once another process lets go of a file in the folder. A directory rename with an open handle below it fails with
    /// ERROR_ACCESS_DENIED, which .NET reports as an <see cref="IOException"/> with that code (or an <see cref="UnauthorizedAccessException"/>);
    /// sharing and lock violations are the same situation. Everything else (target exists, path gone, another drive) is final and not retried.
    /// </summary>
    internal static bool IsHeldByAnotherProcess(Exception ex) => ex switch
    {
        UnauthorizedAccessException => true,
        IOException io => (io.HResult & 0xFFFF) is ErrorAccessDenied or ErrorSharingViolation or ErrorLockViolation,
        _ => false,
    };

    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;

    private static string Attempts(int count) => count == 1 ? "1 Versuch" : $"{count} Versuche";

    private static string Seconds(TimeSpan elapsed) => $"{elapsed.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("de-DE"))} Sekunden";


    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder with Cv.slnx above the program, when it runs from a source checkout; null otherwise.</summary>
    public static string? FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Cv.slnx"))) return dir.FullName;
        }
        return null;
    }
}
