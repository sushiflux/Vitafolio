using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Cv.Server.Data;
using Cv.Server.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cv.Server.Tests;

[CollectionDefinition(nameof(DesktopCollection), DisableParallelization = true)]
public sealed class DesktopCollection;

/// <summary>
/// The server as the Windows program runs it: ServerApp.Build in desktop mode on a real loopback port (the Host check needs the real
/// "127.0.0.1:&lt;port&gt;"), with a new per-run token on every start. Not parallel to the WebApplicationFactory tests, which watch host
/// creation process-wide. Each test starts its own instance (the setup state matters); <see cref="StartAsync"/> over the same folder is a
/// restart of the program.
/// </summary>
public sealed class DesktopInstance : IAsyncDisposable
{
    private readonly bool _ownsDataDir;

    private DesktopInstance(string dataDir, bool ownsDataDir)
    {
        DataDir = dataDir;
        _ownsDataDir = ownsDataDir;
    }

    public string DataDir { get; }

    public string Token { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    public int Port { get; private set; }

    public WebApplication App { get; private set; } = null!;

    /// <summary>Starts the program over <paramref name="dataDir"/> (kept afterwards) or a new temporary folder (deleted afterwards).</summary>
    public static async Task<DesktopInstance> StartAsync(string? dataDir = null)
    {
        var instance = new DesktopInstance(dataDir ?? Path.Combine(Path.GetTempPath(), "cv-server-tests", Guid.NewGuid().ToString("N")), dataDir is null);
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            instance.Port = ((IPEndPoint)probe.LocalEndpoint).Port;
        }
        instance.App = ServerApp.Build(new ServerAppOptions
        {
            Mode = HostMode.Desktop,
            Urls = [$"http://127.0.0.1:{instance.Port}"],
            DataDirectory = instance.DataDir,
            DesktopToken = instance.Token,
            // A real channel would ask GitHub for releases; tests must not leave this machine
            Channel = "dev",
        }, ["--Backups:Automatic=false", "--RateLimits:Setup=100", "--RateLimits:Register=100", "--RateLimits:Login=100", "--RateLimits:StepUp=100"]);
        await instance.App.StartAsync();
        return instance;
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (_ownsDataDir) TestFiles.DeleteDirectory(DataDir);
    }

    /// <summary>A client of this run; <paramref name="cookie"/> false = another program on the PC (no per-run cookie).</summary>
    public TestClient Client(bool cookie = true, string? host = null, string? token = null)
    {
        var client = new TestClient(new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{Port}") });
        if (cookie) client.Cookies["cv_desktop"] = token ?? Token;
        if (host is not null) client.Http.DefaultRequestHeaders.Host = host;
        return client;
    }

    /// <summary>The same browser session against this run: its sign-in cookies, the program's new per-run cookie.</summary>
    public TestClient Continue(TestClient earlier)
    {
        var client = Client();
        foreach (var (name, value) in earlier.Cookies.Where(c => c.Key != "cv_desktop")) client.Cookies[name] = value;
        return client;
    }

    public async Task<JsonElement> BootstrapAsync() => await (await Client().GetAsync("/api/bootstrap")).JsonAsync();
}

[Collection(nameof(DesktopCollection))]
public sealed class DesktopAuthTests
{
    private const string AdminPassword = "admin-password-123";
    private const string PersonPassword = "person-password-123";

    private static object Setup(string username = "anna", string displayName = "Anna Muster") =>
        new { adminPassword = AdminPassword, username, displayName, password = PersonPassword };

    [Fact]
    public async Task Setup_takes_own_passwords_of_eight_characters_and_flags_no_account()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        var tooShort = await desktop.Client().PostAsync("/api/setup/desktop",
            new { adminPassword = "sieben7", username = "kurz", displayName = "Kurz", password = "sieben7" });
        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        var errors = (await tooShort.JsonAsync()).GetProperty("errors");
        foreach (var field in new[] { "adminPassword", "password" })
        {
            Assert.Equal("validation.min_length", errors.GetProperty(field)[0].GetProperty("code").GetString());
            Assert.Equal(8, errors.GetProperty(field)[0].GetProperty("params").GetProperty("min").GetInt32());
            Assert.Equal(7, errors.GetProperty(field)[0].GetProperty("params").GetProperty("actual").GetInt32());
        }

        var client = desktop.Client();
        var setup = await client.PostAsync("/api/setup/desktop", new { adminPassword = "acht-ad8", username = "kurz", displayName = "Kurz", password = "acht-pe8" });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        Assert.False((await setup.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/profile")).StatusCode);
        var admin = desktop.Client();
        var login = await admin.PostAsync("/api/auth/login", new { username = "Administrator", password = "acht-ad8" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.False((await login.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/admin/users")).StatusCode);
    }

    [Fact]
    public async Task Every_api_request_needs_the_program_cookie_and_the_exact_host()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        var paths = new[] { "/api/bootstrap", "/api/version", "/api/auth/me" };
        var anonymousPosts = new[] { "/api/setup/desktop", "/api/auth/login", "/api/auth/register", "/api/auth/refresh", "/api/auth/emergency-reset/request" };
        foreach (var client in new[] { desktop.Client(cookie: false), desktop.Client(token: new string('a', 64)) })
        {
            foreach (var path in paths)
            {
                var response = await client.GetAsync(path);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal("desktop.access_denied", await response.CodeAsync());
            }
            foreach (var path in anonymousPosts)
            {
                Assert.Equal("desktop.access_denied", await (await client.PostAsync(path, Setup())).CodeAsync());
            }
        }
        // Liveness only (the program polls it before its window exists): no data, no cookie needed
        Assert.Equal(HttpStatusCode.OK, (await desktop.Client(cookie: false).GetAsync("/api/health")).StatusCode);

        // DNS rebinding: the right cookie under another host name is refused - the API with 403, the UI with 400
        foreach (var host in new[] { $"localhost:{desktop.Port}", "evil.example", $"127.0.0.1:{desktop.Port + 1}" })
        {
            foreach (var path in new[] { "/api/auth/me", "/api/bootstrap", "/api/version", "/api/health" })
            {
                var response = await desktop.Client(host: host).GetAsync(path);
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal("desktop.access_denied", await response.CodeAsync());
            }
            var ui = await desktop.Client(host: host).GetAsync("/");
            Assert.Equal(HttpStatusCode.BadRequest, ui.StatusCode);
            Assert.Equal("host.not_allowed", await ui.CodeAsync());
        }
        // Kestrel does not announce itself
        Assert.False((await desktop.Client().GetAsync("/api/version")).Headers.Contains("Server"));

        // The cookie only opens the door; the sign-in decides who someone is
        var me = await desktop.Client().GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        Assert.Equal("auth.required", await me.CodeAsync());
    }

    [Fact]
    public async Task Setup_creates_the_administrator_and_the_first_person_and_then_both_sign_in()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        var before = await desktop.BootstrapAsync();
        Assert.Equal("desktop", before.GetProperty("mode").GetString());
        Assert.True(before.GetProperty("setupRequired").GetBoolean());
        Assert.False(before.GetProperty("setupTokenRequired").GetBoolean());
        Assert.False(before.GetProperty("hasAccounts").GetBoolean());
        Assert.True(before.GetProperty("setupCreatesPersonAccount").GetBoolean());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("legacyOwnerName").ValueKind);
        Assert.False(before.GetProperty("registrationOpen").GetBoolean());
        // No automatic owner any more, and the server setup with a code does not exist here
        Assert.Equal(HttpStatusCode.NotFound, (await desktop.Client().PostAsync("/api/setup", new { })).StatusCode);
        Assert.Equal("setup.required", await (await desktop.Client().PostAsync("/api/auth/register",
            new { username = "frueh", displayName = "Frueh", password = PersonPassword })).CodeAsync());

        // Field errors named like the request
        var invalid = await desktop.Client().PostAsync("/api/setup/desktop", new { });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var errors = (await invalid.JsonAsync()).GetProperty("errors");
        foreach (var field in new[] { "adminPassword", "username", "displayName", "password" }) Assert.True(errors.TryGetProperty(field, out _), field);
        var taken = await desktop.Client().PostAsync("/api/setup/desktop", Setup(username: "ADMINISTRATOR"));
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal("user.username_taken", await taken.CodeAsync());
        Assert.True((await taken.JsonAsync()).GetProperty("errors").TryGetProperty("username", out _));

        var client = desktop.Client();
        var setup = await client.PostAsync("/api/setup/desktop", Setup());
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        var user = (await setup.JsonAsync()).GetProperty("user");
        Assert.Equal("anna", user.GetProperty("username").GetString());
        Assert.Equal("user", user.GetProperty("role").GetString());
        // The person chose the password at the setup: no forced change
        Assert.False(user.GetProperty("mustChangePassword").GetBoolean());
        // The sign-in cookies work over plain http on 127.0.0.1: no Secure flag
        var setCookies = setup.Headers.GetValues("Set-Cookie").ToList();
        Assert.Contains(setCookies, c => c.StartsWith("cv_access=", StringComparison.Ordinal));
        Assert.Contains(setCookies, c => c.StartsWith("cv_refresh=", StringComparison.Ordinal));
        Assert.All(setCookies, c => Assert.DoesNotContain("secure", c, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/profile")).StatusCode);

        var again = await desktop.Client().PostAsync("/api/setup/desktop", Setup(username: "zweite"));
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("setup.already_done", await again.CodeAsync());

        var after = await desktop.BootstrapAsync();
        Assert.False(after.GetProperty("setupRequired").GetBoolean());
        Assert.True(after.GetProperty("hasAccounts").GetBoolean());
        Assert.False(after.GetProperty("setupCreatesPersonAccount").GetBoolean());
        Assert.True(after.GetProperty("registrationOpen").GetBoolean());

        // The administrator signs in with the fixed name; it manages, it has no content
        var admin = desktop.Client();
        var login = await admin.PostAsync("/api/auth/login", new { username = "Administrator", password = AdminPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal("admin", (await login.JsonAsync()).GetProperty("user").GetProperty("role").GetString());
        Assert.False((await login.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal("auth.admin_no_content", await (await admin.GetAsync("/api/profile")).CodeAsync());
        var listed = (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray().ToList();
        var users = listed.Select(u => u.GetProperty("username").GetString()!).ToList();
        Assert.Equal(new[] { "Administrator", "anna" }, users.Order(StringComparer.Ordinal).ToArray());
        Assert.All(listed, u => Assert.False(u.GetProperty("mustChangePassword").GetBoolean()));
        var log = await (await admin.GetAsync("/api/admin/activity?action=setup.completed")).JsonAsync();
        Assert.Equal(1, log.GetProperty("total").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/account/sessions")).StatusCode);

        // Registration is always open in the program, whatever the setting says
        var registered = await desktop.Client().PostAsync("/api/auth/register", new { username = "bernd", displayName = "Bernd", password = PersonPassword });
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        Assert.Equal("user", (await registered.JsonAsync()).GetProperty("user").GetProperty("role").GetString());

        // Refresh and sign-out like on a server
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/auth/refresh")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);

        // The emergency reset exists in the program too (the code goes to the data folder)
        Assert.Equal(HttpStatusCode.OK, (await desktop.Client().PostAsync("/api/auth/emergency-reset/request")).StatusCode);
        Assert.True(File.Exists(Path.Combine(desktop.DataDir, "emergency-token")));

        // CSRF still applies
        var noCsrf = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Put, "/api/account/preferences")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { theme = "light" }),
        }, csrf: false);
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
    }

    [Fact]
    public async Task Without_a_person_part_the_setup_signs_in_as_the_administrator()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        // A person account already exists (e.g. restored data without an admin): the setup only creates the administrator
        await using (var scope = desktop.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var accounts = scope.ServiceProvider.GetRequiredService<Services.Accounts>();
            await accounts.CreateAsync("vorhanden", "Vorhanden", PersonPassword, Roles.User, TestContext.Current.CancellationToken);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        var before = await desktop.BootstrapAsync();
        Assert.True(before.GetProperty("setupRequired").GetBoolean());
        Assert.True(before.GetProperty("hasAccounts").GetBoolean());
        Assert.False(before.GetProperty("setupCreatesPersonAccount").GetBoolean());

        var setup = await desktop.Client().PostAsync("/api/setup/desktop", new { adminPassword = AdminPassword });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        var user = (await setup.JsonAsync()).GetProperty("user");
        Assert.Equal("Administrator", user.GetProperty("username").GetString());
        Assert.Equal("admin", user.GetProperty("role").GetString());
    }

    [Fact]
    public async Task An_old_Administrator_without_content_is_reused_by_the_setup()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        Guid oldId;
        await using (var scope = desktop.App.Services.CreateAsyncScope())
        {
            // What normal admin actions leave behind: the account was demoted and disabled, had 2FA and a session
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var accounts = scope.ServiceProvider.GetRequiredService<Services.Accounts>();
            var old = await accounts.CreateAsync("Administrator", "Administrator", "old-password-1234", Roles.User, TestContext.Current.CancellationToken);
            old.Disabled = true;
            old.TotpEnabled = true;
            oldId = old.Id;
            db.Sessions.Add(new Session
            {
                Id = Guid.NewGuid(), UserId = old.Id, CreatedAt = DateTime.UtcNow, LastUsedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddDays(1),
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        Assert.True((await desktop.BootstrapAsync()).GetProperty("setupRequired").GetBoolean());

        var setup = await desktop.Client().PostAsync("/api/setup/desktop", Setup());
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);

        await using (var scope = desktop.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var reused = await db.Users.AsNoTracking().SingleAsync(u => u.NormalizedUsername == "administrator", TestContext.Current.CancellationToken);
            Assert.Equal(oldId, reused.Id);
            Assert.Equal(Roles.Admin, reused.Role);
            Assert.False(reused.Disabled);
            Assert.False(reused.TotpEnabled);
            Assert.All(await db.Sessions.Where(s => s.UserId == oldId).ToListAsync(TestContext.Current.CancellationToken), s => Assert.NotNull(s.RevokedAt));
        }
        Assert.Equal(HttpStatusCode.OK, (await desktop.Client().PostAsync("/api/auth/login", new { username = "Administrator", password = AdminPassword })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await desktop.Client().PostAsync("/api/auth/login", new { username = "Administrator", password = "old-password-1234" })).StatusCode);
    }

    [Fact]
    public async Task An_enabled_old_Administrator_is_no_person_so_the_setup_still_creates_the_first_person()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        await using (var scope = desktop.App.Services.CreateAsyncScope())
        {
            // Demoted by another admin but still enabled, without content: it would count as a person account if it were not turned into the admin
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var accounts = scope.ServiceProvider.GetRequiredService<Services.Accounts>();
            await accounts.CreateAsync("Administrator", "Administrator", "old-password-1234", Roles.User, TestContext.Current.CancellationToken);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        var before = await desktop.BootstrapAsync();
        Assert.True(before.GetProperty("setupRequired").GetBoolean());
        Assert.True(before.GetProperty("setupCreatesPersonAccount").GetBoolean());

        var setup = await desktop.Client().PostAsync("/api/setup/desktop", Setup());
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        Assert.Equal("anna", (await setup.JsonAsync()).GetProperty("user").GetProperty("username").GetString());

        var admin = desktop.Client();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/auth/login", new { username = "Administrator", password = AdminPassword })).StatusCode);
        var users = (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray()
            .ToDictionary(u => u.GetProperty("username").GetString()!, u => u.GetProperty("role").GetString());
        Assert.Equal("admin", users["Administrator"]);
        Assert.Equal("user", users["anna"]);
    }

    [Fact]
    public async Task An_old_Administrator_with_content_is_not_taken_over_by_the_setup()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        await using (var scope = desktop.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var accounts = scope.ServiceProvider.GetRequiredService<Services.Accounts>();
            var old = await accounts.CreateAsync("Administrator", "Administrator", "old-password-1234", Roles.User, TestContext.Current.CancellationToken);
            db.Profiles.Add(new UserProfile { Id = Guid.NewGuid(), UserId = old.Id, FirstName = "Ada", LastName = "Admin", Email = "ada@example.org" });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        var setup = await desktop.Client().PostAsync("/api/setup/desktop", Setup());
        Assert.Equal(HttpStatusCode.Conflict, setup.StatusCode);
        Assert.Equal("user.username_taken", await setup.CodeAsync());
        await using (var scope = desktop.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var old = await db.Users.AsNoTracking().SingleAsync(u => u.NormalizedUsername == "administrator", TestContext.Current.CancellationToken);
            Assert.Equal(Roles.User, old.Role);
        }
    }

    [Fact]
    public async Task The_legacy_owner_becomes_the_first_person_and_keeps_its_data()
    {
        var data = Path.Combine(Path.GetTempPath(), "cv-server-tests", Guid.NewGuid().ToString("N"));
        try
        {
            Guid ownerId;
            await using (var old = await DesktopInstance.StartAsync(data))
            {
                // What earlier versions created automatically: the owner (role admin, no password) with its profile
                await using var scope = old.App.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = DateTime.UtcNow;
                var owner = new User
                {
                    Id = Guid.NewGuid(), Username = "owner", NormalizedUsername = "owner", DisplayName = "Erika Muster", Role = Roles.Admin,
                    IsLocalOwner = true, CreatedAt = now, UpdatedAt = now,
                };
                db.Users.Add(owner);
                db.Profiles.Add(new UserProfile { Id = Guid.NewGuid(), UserId = owner.Id, FirstName = "Erika", LastName = "Muster", Phone = "0123 456", CreatedAt = now, UpdatedAt = now });
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
                ownerId = owner.Id;
            }

            // The update starts: the owner has content and role admin, but the cleanup leaves it for the setup
            await using var desktop = await DesktopInstance.StartAsync(data);
            var before = await desktop.BootstrapAsync();
            Assert.True(before.GetProperty("setupRequired").GetBoolean());
            Assert.False(before.GetProperty("hasAccounts").GetBoolean());
            Assert.True(before.GetProperty("setupCreatesPersonAccount").GetBoolean());
            Assert.Equal("Erika Muster", before.GetProperty("legacyOwnerName").GetString());
            // The owner cannot sign in with its old name
            Assert.Equal("auth.invalid_credentials", await (await desktop.Client().PostAsync("/api/auth/login", new { username = "owner", password = PersonPassword })).CodeAsync());

            var client = desktop.Client();
            var setup = await client.PostAsync("/api/setup/desktop", Setup(username: "erika", displayName: "Erika Muster"));
            Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
            var user = (await setup.JsonAsync()).GetProperty("user");
            Assert.Equal(ownerId.ToString(), user.GetProperty("id").GetString());
            Assert.Equal("erika", user.GetProperty("username").GetString());
            Assert.Equal("user", user.GetProperty("role").GetString());
            var profile = await (await client.GetAsync("/api/profile")).JsonAsync();
            Assert.Equal("0123 456", profile.GetProperty("phone").GetString());

            var after = await desktop.BootstrapAsync();
            Assert.Equal(JsonValueKind.Null, after.GetProperty("legacyOwnerName").ValueKind);
            Assert.False(after.GetProperty("setupRequired").GetBoolean());

            var admin = desktop.Client();
            (await admin.PostAsync("/api/auth/login", new { username = "administrator", password = AdminPassword })).EnsureSuccessStatusCode();
            var log = await (await admin.GetAsync("/api/admin/activity?action=setup.legacy_owner_converted")).JsonAsync();
            Assert.Equal(1, log.GetProperty("total").GetInt32());
            Assert.Equal("erika", log.GetProperty("items")[0].GetProperty("target").GetString());
            var list = (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray().ToList();
            Assert.True(list.Single(u => u.GetProperty("username").GetString() == "erika").GetProperty("hasContent").GetBoolean());
            Assert.Equal(0, (await (await admin.GetAsync("/api/admin/activity?action=user.role_auto_user")).JsonAsync()).GetProperty("total").GetInt32());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestFiles.DeleteDirectory(data);
        }
    }

    [Fact]
    public async Task Sessions_end_with_the_program_and_the_step_up_applies()
    {
        var data = Path.Combine(Path.GetTempPath(), "cv-server-tests", Guid.NewGuid().ToString("N"));
        try
        {
            TestClient admin;
            await using (var first = await DesktopInstance.StartAsync(data))
            {
                (await first.Client().PostAsync("/api/setup/desktop", Setup())).EnsureSuccessStatusCode();
                admin = first.Client();
                (await admin.PostAsync("/api/auth/login", new { username = "Administrator", password = AdminPassword })).EnsureSuccessStatusCode();

                // Opening the registration setting weakens the protection: password again, like on a server
                var refused = await admin.PutAsync("/api/admin/settings", new { registrationOpen = true, requireTwoFactor = false });
                Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
                Assert.Equal("auth.reauth_failed", await refused.CodeAsync());
                Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync("/api/admin/settings", new { registrationOpen = true, requireTwoFactor = false, password = AdminPassword })).StatusCode);
                // A backup download needs the password too
                var backup = await admin.PostAsync("/api/admin/backups");
                Assert.Equal(HttpStatusCode.Created, backup.StatusCode);
                var id = (await backup.JsonAsync()).GetProperty("id").GetString();
                Assert.Equal("auth.reauth_failed", await (await admin.PostAsync($"/api/admin/backups/{id}/download", new { })).CodeAsync());
                Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/admin/backups/{id}/download", new { password = AdminPassword })).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
            }

            // The next start of the program: the old sign-in is over (also via refresh)
            await using var second = await DesktopInstance.StartAsync(data);
            var continued = second.Continue(admin);
            var me = await continued.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
            Assert.Equal("auth.invalid", await me.CodeAsync());
            Assert.Equal("auth.refresh_invalid", await (await second.Continue(admin).PostAsync("/api/auth/refresh")).CodeAsync());
            var fresh = second.Client();
            (await fresh.PostAsync("/api/auth/login", new { username = "Administrator", password = AdminPassword })).EnsureSuccessStatusCode();
            Assert.Equal(HttpStatusCode.OK, (await fresh.GetAsync("/api/auth/me")).StatusCode);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestFiles.DeleteDirectory(data);
        }
    }

    [Fact]
    public async Task Keys_of_the_desktop_program_are_encrypted_with_dpapi()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI exists only on Windows.");
        var data = Path.Combine(Path.GetTempPath(), "cv-server-tests", Guid.NewGuid().ToString("N"));
        try
        {
            await (await DesktopInstance.StartAsync(data)).DisposeAsync();
            var keys = Path.Combine(data, "keys");
            Assert.StartsWith("<", File.ReadAllText(Path.Combine(keys, "jwt-signing.key")).TrimStart(), StringComparison.Ordinal);
            var ring = Directory.GetFiles(Path.Combine(keys, "dataprotection"), "key-*.xml");
            Assert.NotEmpty(ring);
            Assert.All(ring, file => Assert.Contains("DpapiXmlDecryptor", File.ReadAllText(file), StringComparison.Ordinal));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestFiles.DeleteDirectory(data);
        }
    }

    [Fact]
    public async Task The_windows_program_reads_the_update_status()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        var client = desktop.Client();
        (await client.PostAsync("/api/setup/desktop", Setup())).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/updates/status")).StatusCode);
    }
}
