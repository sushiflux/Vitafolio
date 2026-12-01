using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Principal;
using Cv.Desktop.Hosting;

namespace Cv.Desktop.Tests;

/// <summary>
/// The address of the program stays the same from start to start (per data folder), because the browser storage of the window (the local copy of
/// unsaved input, the seen marks, the sidebar state) belongs to the origin <c>http://127.0.0.1:&lt;port&gt;</c>.
/// </summary>
public sealed class DesktopPortTests
{
    private static string TempFolder() => Path.Combine(Path.GetTempPath(), "cv-port-tests", Guid.NewGuid().ToString("N"));

    private static void Delete(string folder)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        for (var i = 0; i < 10 && Directory.Exists(folder); i++)
        {
            try { Directory.Delete(folder, true); }
            catch (IOException) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) { Thread.Sleep(200); }
        }
    }

    [Fact]
    public void Without_a_file_a_new_free_port_is_chosen()
    {
        var folder = TempFolder();

        var choice = DesktopPort.Choose(folder, isFree: _ => true, freePort: () => 50111);

        Assert.Equal(50111, choice.Port);
        Assert.Null(choice.Stored);
    }

    [Fact]
    public void A_stored_port_that_is_free_is_reused()
    {
        var folder = TempFolder();
        try
        {
            Assert.NotNull(DesktopPort.Remember(folder, 50222, stored: null));

            var choice = DesktopPort.Choose(folder, isFree: _ => true, freePort: () => throw new InvalidOperationException("no new port expected"));

            Assert.Equal(50222, choice.Port);
            Assert.Equal(50222, choice.Stored);
            Assert.Null(DesktopPort.Remember(folder, choice.Port, choice.Stored));
        }
        finally
        {
            Delete(folder);
        }
    }

    [Fact]
    public void A_stored_port_that_is_taken_gives_a_new_one_which_is_stored_with_a_warning()
    {
        var folder = TempFolder();
        try
        {
            DesktopPort.Remember(folder, 50333, stored: null);

            var choice = DesktopPort.Choose(folder, isFree: p => p != 50333, freePort: () => 50444);
            var logged = DesktopPort.Remember(folder, choice.Port, choice.Stored);

            Assert.Equal(50444, choice.Port);
            Assert.Equal(50333, choice.Stored);
            Assert.Equal(50444, DesktopPort.Read(folder));
            Assert.NotNull(logged);
            Assert.True(logged.Value.Warning);
            Assert.Contains("50333", logged.Value.Line);
            Assert.Contains("50444", logged.Value.Line);
            Assert.Contains("Browser-Speicher", logged.Value.Line);
        }
        finally
        {
            Delete(folder);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"port\":80}")]
    [InlineData("{\"port\":70000}")]
    [InlineData("{\"port\":\"abc\"}")]
    [InlineData("{}")]
    public void A_damaged_or_senseless_file_counts_as_no_port(string content)
    {
        var folder = TempFolder();
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(DesktopPort.FilePath(folder), content);

            var choice = DesktopPort.Choose(folder, isFree: _ => true, freePort: () => 50555);

            Assert.Equal(50555, choice.Port);
            Assert.Null(choice.Stored);
        }
        finally
        {
            Delete(folder);
        }
    }

    [Fact]
    public void Data_folders_have_ports_of_their_own()
    {
        var a = TempFolder();
        var b = TempFolder();
        try
        {
            DesktopPort.Remember(a, 50601, stored: null);
            DesktopPort.Remember(b, 50602, stored: null);

            Assert.Equal(50601, DesktopPort.Read(a));
            Assert.Equal(50602, DesktopPort.Read(b));
            Assert.Null(DesktopPort.Read(TempFolder()));
        }
        finally
        {
            Delete(a);
            Delete(b);
        }
    }

    [Fact]
    public void The_file_is_readable_by_the_own_user_only_and_no_temporary_file_stays()
    {
        var folder = TempFolder();
        try
        {
            DesktopPort.Remember(folder, 50701, stored: null);
            DesktopPort.Remember(folder, 50702, stored: 50701);

            var file = DesktopPort.FilePath(folder);
            Assert.False(File.Exists(file + ".tmp"));
            Assert.Equal(50702, DesktopPort.Read(folder));
            if (OperatingSystem.IsWindows())
            {
                var rules = new FileInfo(file).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
                var me = WindowsIdentity.GetCurrent().User;
                Assert.True(new FileInfo(file).GetAccessControl().AreAccessRulesProtected, "the file must not inherit the permissions of the folder");
                Assert.All(rules, rule => Assert.Equal(me, rule.IdentityReference));
                Assert.NotEmpty(rules);
            }
            else
            {
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
            }
        }
        finally
        {
            Delete(folder);
        }
    }

    [Fact]
    public void IsFree_tells_a_bound_port_from_a_free_one()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Assert.False(DesktopPort.IsFree(port));
            listener.Stop();
            Assert.True(DesktopPort.IsFree(port));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task A_restart_on_the_same_data_folder_listens_on_the_same_port_and_a_taken_port_moves_it()
    {
        var folder = TempFolder();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var first = await DesktopServer.StartAsync(new DesktopServerOptions(folder, "dev", Development: false, StablePort: true), ct);
            var port = first.Port;
            await first.StopAsync();
            Assert.Equal(port, DesktopPort.Read(folder));

            var second = await DesktopServer.StartAsync(new DesktopServerOptions(folder, "dev", Development: false, StablePort: true), ct);
            Assert.Equal(port, second.Port);
            await second.StopAsync();

            // The stored port is occupied by someone else: the server picks another one and remembers it (also covers a lost race at the bind)
            var blocker = new TcpListener(IPAddress.Loopback, port);
            blocker.Start();
            try
            {
                var third = await DesktopServer.StartAsync(new DesktopServerOptions(folder, "dev", Development: false, StablePort: true), ct);
                Assert.NotEqual(port, third.Port);
                Assert.Equal(third.Port, DesktopPort.Read(folder));
                await third.StopAsync();
            }
            finally
            {
                blocker.Stop();
            }
        }
        finally
        {
            Delete(folder);
        }
    }

    [Fact]
    public async Task Without_the_flag_nothing_is_stored()
    {
        var folder = TempFolder();
        try
        {
            var server = await DesktopServer.StartAsync(new DesktopServerOptions(folder, "dev", Development: false), TestContext.Current.CancellationToken);
            await server.StopAsync();

            Assert.False(File.Exists(DesktopPort.FilePath(folder)));
        }
        finally
        {
            Delete(folder);
        }
    }
}
