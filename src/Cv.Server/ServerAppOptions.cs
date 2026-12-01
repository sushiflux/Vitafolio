namespace Cv.Server;

/// <summary>How the server is hosted.</summary>
public enum HostMode
{
    /// <summary>Docker / development: accounts, sign-in, sessions.</summary>
    Server,

    /// <summary>Windows program: accounts and sign-in like the server, loopback only, every API request also needs the host's per-run cookie.</summary>
    Desktop,
}

/// <summary>
/// What a host passes to <see cref="ServerApp.Build"/>. Every value left null is taken from configuration (environment variables
/// <c>DATA_DIR</c>, <c>BACKUP_DIR</c>, <c>APP_CHANNEL</c>, <c>TRUSTED_PROXIES</c>, <c>WEB_ROOT</c>) or from the defaults.
/// </summary>
public sealed class ServerAppOptions
{
    public HostMode Mode { get; init; } = HostMode.Server;

    /// <summary>Addresses to listen on. Desktop: exactly one, <c>http://127.0.0.1:&lt;port&gt;</c>. Empty: ASP.NET Core's own configuration (ASPNETCORE_URLS).</summary>
    public string[] Urls { get; init; } = [];

    public string? DataDirectory { get; init; }

    public string? BackupDirectory { get; init; }

    /// <summary>Folder of the built frontend (index.html + assets). Null: API only (development with the Vite dev server).</summary>
    public string? WebRootPath { get; init; }

    /// <summary>Desktop mode: the per-run secret the host sets as cookie <c>cv_desktop</c> in its WebView.</summary>
    public string? DesktopToken { get; init; }

    public string? VersionFilePath { get; init; }

    /// <summary><c>dev</c> | <c>beta</c> | <c>nightly</c> | <c>release</c>.</summary>
    public string? Channel { get; init; }

    /// <summary>The bundled customer changelog; default: the file of the build's channel (<c>CHANGELOG.md</c>, <c>CHANGELOG.beta.md</c> or <c>CHANGELOG.nightly.md</c>) next to the program, in a source checkout the repository's, chosen by <c>ServerSettings.ResolveChangelog</c>.</summary>
    public string? ChangelogPath { get; init; }

    /// <summary>The folder holding <c>de/</c> and <c>en/</c> with the manual (HTML for reading in the app, PDF for download); default: <c>docs/handbuch</c> next to the program or in the repository.</summary>
    public string? HandbookDirectory { get; init; }

    /// <summary>Only the Windows program installs updates itself; everything else leaves this empty and the install endpoint answers accordingly.</summary>
    public Updates.IUpdateInstaller? UpdateInstaller { get; init; }
}
