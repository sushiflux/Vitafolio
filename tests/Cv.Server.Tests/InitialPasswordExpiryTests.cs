using System.Net;
using System.Net.Http.Json;
using Cv.Server.Configuration;
using Cv.Server.Data;
using Cv.Server.Errors;
using Cv.Server.Security;
using Cv.Server.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cv.Server.Tests;

/// <summary>
/// An initial password an admin set is valid for 7 days. The JWT check runs on the real clock, so these tests move the server clock into
/// the past while the admin hands out the password (the admin's own token was issued on the real clock before) and sign in on the real clock.
/// </summary>
public sealed class InitialPasswordExpiryTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private static readonly TimeSpan Lifetime = Cv.Server.Services.Accounts.InitialPasswordLifetime;

    [Fact]
    public async Task An_expired_initial_password_refuses_the_correct_password_but_a_wrong_one_fails_as_usual()
    {
        var admin = await server.AdminAsync();
        string id;
        using (server.Clock.Freeze(DateTimeOffset.UtcNow - Lifetime - TimeSpan.FromHours(1)))
        {
            id = await CreateAsync(admin, "verfallen", "start6");
        }

        var wrong = await server.Client().PostAsync("/api/auth/login", new { username = "verfallen", password = "falsch-1" });
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Equal("auth.invalid_credentials", await wrong.CodeAsync());

        var client = server.Client();
        var expired = await client.PostAsync("/api/auth/login", new { username = "verfallen", password = "start6" });
        Assert.Equal(HttpStatusCode.Forbidden, expired.StatusCode);
        Assert.Equal("application/problem+json", expired.Content.Headers.ContentType?.MediaType);
        Assert.Equal("auth.initial_password_expired", await expired.CodeAsync());
        Assert.False(client.Cookies.ContainsKey("cv_access"));
        Assert.True(Listed(await ListAsync(admin), "verfallen").GetProperty("initialPasswordExpired").GetBoolean());

        var log = await (await admin.GetAsync("/api/admin/activity?action=auth.login_failed")).JsonAsync();
        Assert.Contains(log.GetProperty("items").EnumerateArray(), i => i.GetProperty("target").GetString() == "verfallen"
            && i.GetProperty("details").GetProperty("reason").GetString() == "initial_password_expired");

        // A new initial password from the admin opens the account again
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/users/{id}/password", new { newPassword = "neues6", reauth = ServerFixture.AdminReauth })).StatusCode);
        var listed = Listed(await ListAsync(admin), "verfallen");
        Assert.False(listed.GetProperty("initialPasswordExpired").GetBoolean());
        Assert.True(listed.GetProperty("mustChangePassword").GetBoolean());
        await ServerFixture.SignInAndReplaceInitialPasswordAsync(server.Client(), "verfallen", "neues6", "eigenes-pw8");
    }

    [Fact]
    public async Task A_session_stops_working_once_the_initial_password_expires()
    {
        var admin = await server.AdminAsync();
        using (server.Clock.Freeze(DateTimeOffset.UtcNow - Lifetime + TimeSpan.FromMinutes(2)))
        {
            await CreateAsync(admin, "sitzung", "start6");
        }
        var client = server.Client();
        var login = await client.PostAsync("/api/auth/login", new { username = "sitzung", password = "start6" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);

        using (server.Clock.Freeze(DateTimeOffset.UtcNow + TimeSpan.FromMinutes(5)))
        {
            // Every authenticated call, even the own password change, is refused like a disabled account (401, the session is gone)
            var me = await client.GetAsync("/api/auth/me");
            Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
            Assert.Equal("auth.initial_password_expired", await me.CodeAsync());
            var change = await client.PostAsync("/api/account/password", new { currentPassword = "start6", newPassword = "eigenes-pw8" });
            Assert.Equal("auth.initial_password_expired", await change.CodeAsync());

            // The refresh ends the session for good (and clears the cookies; they are put back to show the session is gone)
            var cookies = new Dictionary<string, string>(client.Cookies);
            var refresh = await client.PostAsync("/api/auth/refresh");
            Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
            Assert.Equal("auth.initial_password_expired", await refresh.CodeAsync());
            Assert.False(client.Cookies.ContainsKey("cv_access"));
            foreach (var (name, value) in cookies) client.Cookies[name] = value;
        }
        Assert.Equal("auth.invalid", await (await client.GetAsync("/api/auth/me")).CodeAsync());
    }

    [Fact]
    public async Task The_own_password_before_the_expiry_clears_the_timestamp_and_an_admin_reset_sets_it_again()
    {
        var admin = await server.AdminAsync();
        var id = await CreateAsync(admin, "rechtzeitig", "start6");
        var created = await ReadUserAsync(id);
        Assert.True(created.MustChangePassword);
        Assert.NotNull(created.InitialPasswordSetAt);

        await ServerFixture.SignInAndReplaceInitialPasswordAsync(server.Client(), "rechtzeitig", "start6", "eigenes-pw8");
        var own = await ReadUserAsync(id);
        Assert.False(own.MustChangePassword);
        Assert.Null(own.InitialPasswordSetAt);
        Assert.False(Listed(await ListAsync(admin), "rechtzeitig").GetProperty("initialPasswordExpired").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/users/{id}/password", new { newPassword = "neues6", reauth = ServerFixture.AdminReauth })).StatusCode);
        var reset = await ReadUserAsync(id);
        Assert.True(reset.MustChangePassword);
        Assert.NotNull(reset.InitialPasswordSetAt);
    }

    [Fact]
    public void The_rule_counts_from_the_timestamp_and_fails_closed_without_one()
    {
        var setAt = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        var user = new User { MustChangePassword = true, InitialPasswordSetAt = setAt };
        Assert.False(Cv.Server.Services.Accounts.InitialPasswordExpired(user, setAt + Lifetime - TimeSpan.FromSeconds(1)));
        Assert.True(Cv.Server.Services.Accounts.InitialPasswordExpired(user, setAt + Lifetime));
        Assert.False(Cv.Server.Services.Accounts.InitialPasswordExpired(new User { MustChangePassword = false, InitialPasswordSetAt = setAt }, setAt + Lifetime * 2));
        Assert.True(Cv.Server.Services.Accounts.InitialPasswordExpired(new User { MustChangePassword = true }, setAt));
    }

    private async Task<User> ReadUserAsync(string id)
    {
        using var scope = server.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Users.AsNoTracking().SingleAsync(u => u.Id == Guid.Parse(id), TestContext.Current.CancellationToken);
    }

    private static async Task<string> CreateAsync(TestClient admin, string username, string password)
    {
        var created = await admin.PostAsync("/api/admin/users", new { username, displayName = username, password, role = "user" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.JsonAsync();
        Assert.False(body.GetProperty("initialPasswordExpired").GetBoolean());
        return body.GetProperty("id").GetString()!;
    }

    private static async Task<System.Text.Json.JsonElement> ListAsync(TestClient admin) => await (await admin.GetAsync("/api/admin/users")).JsonAsync();

    private static System.Text.Json.JsonElement Listed(System.Text.Json.JsonElement list, string username) =>
        list.EnumerateArray().Single(u => u.GetProperty("username").GetString() == username);
}

/// <summary>
/// A low account budget (3) and a test-only way to choose the client address per request (header <c>X-Test-Client-Ip</c>), so requests
/// can come from different networks.
/// </summary>
public sealed class ClientNetworkFixture : ServerFixture
{
    public const string Header = "X-Test-Client-Ip";

    protected override Dictionary<string, string?> Settings
    {
        get
        {
            var settings = base.Settings;
            settings["RateLimits:AccountAttempts"] = "3";
            return settings;
        }
    }

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<IStartupFilter, ClientIpFilter>();

    private sealed class ClientIpFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                if (IPAddress.TryParse(context.Request.Headers[Header].ToString(), out var ip)) context.Connection.RemoteIpAddress = ip;
                return nextMiddleware(context);
            });
            next(app);
        };
    }
}

/// <summary>
/// While an account has an initial password, wrong passwords count per account from every network; afterwards (and for unknown names)
/// per account and network as before.
/// </summary>
public sealed class InitialPasswordLockoutTests(ClientNetworkFixture server) : IClassFixture<ClientNetworkFixture>
{
    private const string NetworkA = "203.0.113.10";
    private const string NetworkB = "198.51.100.20";

    [Fact]
    public async Task Sign_in_failures_on_an_initial_password_lock_the_account_for_every_network()
    {
        var admin = await server.AdminAsync();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/admin/users", new { username = "neuling", displayName = "Neuling", password = "start6", role = "user" })).StatusCode);

        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(server.Client(), NetworkA, "neuling", "falsch-1")).StatusCode);

        // Another network, even with the right password: the account's own budget is spent
        var limited = await LoginAsync(server.Client(), NetworkB, "neuling", "start6");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("account", (await limited.JsonAsync()).GetProperty("params").GetProperty("scope").GetString());
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(server.Client(), "2001:db8:9::1", "Neuling", "start6")).StatusCode);
    }

    [Fact]
    public async Task A_new_initial_password_from_the_admin_lifts_a_lockout()
    {
        var admin = await server.AdminAsync();
        var created = await admin.PostAsync("/api/admin/users", new { username = "gesperrt", displayName = "Gesperrt", password = "start6", role = "user" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.JsonAsync()).GetProperty("id").GetString();

        // The budget (3 in this fixture) is spent from two networks together
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(server.Client(), NetworkA, "gesperrt", "falsch-1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(server.Client(), NetworkB, "gesperrt", "falsch-2")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(server.Client(), NetworkA, "gesperrt", "falsch-3")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(server.Client(), NetworkB, "gesperrt", "start6")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/users/{id}/password", new { newPassword = "neues6", reauth = ServerFixture.AdminReauth })).StatusCode);
        var login = await LoginAsync(server.Client(), "192.0.2.30", "gesperrt", "neues6");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True((await login.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
    }

    [Fact]
    public async Task An_account_with_its_own_password_keeps_the_budget_per_network()
    {
        var admin = await server.AdminAsync();
        await server.UserAsync(admin, "eigen", password: "eigenes-pw8");

        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(server.Client(), NetworkA, "eigen", "falsch-1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(server.Client(), NetworkA, "eigen", "eigenes-pw8")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(server.Client(), NetworkB, "eigen", "eigenes-pw8")).StatusCode);
    }

    [Fact]
    public async Task Unknown_names_are_still_counted_per_network()
    {
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(server.Client(), NetworkA, "niemand", "falsch-1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(server.Client(), NetworkA, "niemand", "falsch-1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(server.Client(), NetworkB, "niemand", "falsch-1")).StatusCode);
    }

    [Fact]
    public async Task Wrong_current_passwords_in_the_forced_change_share_the_account_budget_across_networks()
    {
        var admin = await server.AdminAsync();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/admin/users", new { username = "wechsler", displayName = "Wechsler", password = "start6", role = "user" })).StatusCode);
        var client = server.Client();
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, NetworkA, "wechsler", "start6")).StatusCode);

        for (var i = 0; i < 3; i++)
        {
            var wrong = await ChangeAsync(client, NetworkA, "falsch-1", "eigenes-pw8");
            Assert.Equal("password.current_invalid", await wrong.CodeAsync());
        }
        var limited = await ChangeAsync(client, NetworkB, "start6", "eigenes-pw8");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("account", (await limited.JsonAsync()).GetProperty("params").GetProperty("scope").GetString());
    }

    private static Task<HttpResponseMessage> LoginAsync(TestClient client, string ip, string username, string password) =>
        SendAsync(client, ip, "/api/auth/login", new { username, password });

    private static Task<HttpResponseMessage> ChangeAsync(TestClient client, string ip, string current, string next) =>
        SendAsync(client, ip, "/api/account/password", new { currentPassword = current, newPassword = next });

    private static Task<HttpResponseMessage> SendAsync(TestClient client, string ip, string path, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add(ClientNetworkFixture.Header, ip);
        return client.SendAsync(request);
    }
}

/// <summary>The limiter itself: an account with an initial password has one budget for all networks.</summary>
public sealed class InitialPasswordAttemptLimiterTests
{
    private static AccountAttemptLimiter Limiter(int attempts) => new(new ServerSettings
    {
        Mode = HostMode.Server,
        DataDirectory = Path.GetTempPath(),
        BackupDirectory = Path.GetTempPath(),
        Channel = "release",
        RateLimits = new RateLimitSettings { AccountAttempts = attempts },
    }, NullLogger<AccountAttemptLimiter>.Instance);

    [Fact]
    public void Failures_on_an_initial_password_cost_every_network_and_the_two_budgets_are_separate()
    {
        using var limiter = Limiter(2);
        var flagged = new User { NormalizedUsername = "lena", MustChangePassword = true };
        limiter.RecordFailure(TestDoubles.Context("203.0.113.9"), flagged);
        limiter.RecordFailure(TestDoubles.Context("192.0.2.1"), flagged);

        var refused = Assert.Throws<ApiException>(() => limiter.EnsureAllowed(TestDoubles.Context("198.51.100.20"), flagged));
        Assert.Equal(StatusCodes.Status429TooManyRequests, refused.Status);
        Assert.Equal("account", refused.Parameters!["scope"]);

        // Once the person has an own password, the per-network budget applies again (it was never touched)
        limiter.EnsureAllowed(TestDoubles.Context("198.51.100.20"), new User { NormalizedUsername = "lena" });
    }

    [Fact]
    public void Reset_clears_the_account_budget_and_the_per_network_budgets_of_that_account_only()
    {
        using var limiter = Limiter(1);
        var network = TestDoubles.Context("203.0.113.9");
        limiter.RecordFailure(network, "lena", initialPassword: true);
        limiter.RecordFailure(network, "lena");
        limiter.RecordFailure(network, "mia", initialPassword: true);

        limiter.Reset("lena");
        limiter.EnsureAllowed(network, "lena", initialPassword: true);
        limiter.EnsureAllowed(network, "lena");
        Assert.Throws<ApiException>(() => limiter.EnsureAllowed(network, "mia", initialPassword: true));

        // Counting goes on normally after a reset
        limiter.RecordFailure(network, "lena", initialPassword: true);
        Assert.Throws<ApiException>(() => limiter.EnsureAllowed(TestDoubles.Context("198.51.100.20"), "lena", initialPassword: true));
    }
}

/// <summary>The operator's log line for requests the per-IP limiter turns away.</summary>
public sealed class RejectedRequestLogTests
{
    private static (RejectedRequestLog Log, TestDoubles.CapturingLogger<RejectedRequestLog> Lines, TestDoubles.FixedTime Time) Create()
    {
        var time = new TestDoubles.FixedTime(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var lines = new TestDoubles.CapturingLogger<RejectedRequestLog>();
        return (new RejectedRequestLog(time, lines), lines, time);
    }

    private static DefaultHttpContext Request(string ip, string path, string query = "")
    {
        var context = TestDoubles.Context(ip);
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query);
        return context;
    }

    [Fact]
    public void One_line_per_network_and_policy_per_minute_with_path_but_no_query()
    {
        var (log, lines, time) = Create();
        log.Report(Request("203.0.113.9", "/api/auth/login", "?password=geheim"), "login");
        log.Report(Request("203.0.113.9", "/api/auth/login"), "login");
        var line = Assert.Single(lines.Lines);
        Assert.Equal("Zu viele Anfragen von 203.0.113.9 auf /api/auth/login abgewiesen (Regel login).", line);

        // Same /64, same policy: still the same network
        log.Report(Request("2001:db8:1:2::1", "/api/auth/login"), "login");
        log.Report(Request("2001:db8:1:2::ffff", "/api/auth/login"), "login");
        Assert.Equal(2, lines.Lines.Count);
        Assert.Contains("2001:db8:1:2::/64", lines.Lines[1], StringComparison.Ordinal);

        // Another policy of the same network gets its own line; after the interval the first pair speaks again
        log.Report(Request("203.0.113.9", "/api/auth/login/2fa"), "twofactor");
        Assert.Equal(3, lines.Lines.Count);
        time.Now += RejectedRequestLog.Interval;
        log.Report(Request("203.0.113.9", "/api/auth/login"), "login");
        Assert.Equal(4, lines.Lines.Count);
        Assert.DoesNotContain(lines.Lines, l => l.Contains("geheim", StringComparison.Ordinal));
    }

    [Fact]
    public void A_path_cannot_forge_log_lines()
    {
        var (log, lines, _) = Create();
        log.Report(Request("203.0.113.9", "/api/x\nauth.login admin"), "ai");
        Assert.DoesNotContain('\n', Assert.Single(lines.Lines));
    }

    [Fact]
    public void Very_many_networks_neither_grow_the_memory_nor_flood_the_log()
    {
        var (log, lines, time) = Create();
        for (var i = 0; i < RejectedRequestLog.MaxTracked + 500; i++)
        {
            log.Report(Request(new IPAddress(0x0A000000u + (uint)i).ToString(), "/api/auth/login"), "login");
        }
        Assert.Equal(RejectedRequestLog.MaxTracked, log.TrackedCount);
        // One line per tracked network plus a single summary line for the rest
        Assert.Equal(RejectedRequestLog.MaxTracked + 1, lines.Lines.Count);
        Assert.Contains("sehr vielen verschiedenen Netzen", lines.Lines[^1], StringComparison.Ordinal);

        // After the interval the old pairs make room again
        time.Now += RejectedRequestLog.Interval;
        log.Report(Request("192.0.2.200", "/api/auth/login"), "login");
        Assert.Contains("192.0.2.200", lines.Lines[^1], StringComparison.Ordinal);
        Assert.True(log.TrackedCount <= RejectedRequestLog.MaxTracked);
    }
}

/// <summary>The real pipeline: a login limit of 2 and a capturing log provider.</summary>
public sealed class RejectedRequestLogFixture : ServerFixture
{
    public LogCapture Logs { get; } = new();

    protected override Dictionary<string, string?> Settings
    {
        get
        {
            var settings = base.Settings;
            settings["RateLimits:Login"] = "2";
            return settings;
        }
    }

    protected override void ConfigureServices(IServiceCollection services) => services.AddSingleton<ILoggerProvider>(Logs);
}

public sealed class RejectedRequestLogServerTests(RejectedRequestLogFixture server) : IClassFixture<RejectedRequestLogFixture>
{
    [Fact]
    public async Task Two_rejections_from_one_network_write_one_warning_in_an_own_category()
    {
        var client = server.Client();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await client.PostAsync("/api/auth/login?x=geheim", new { username = "x", password = "falsch-1" })).StatusCode);
        }
        Assert.Equal(2, statuses.Count(s => s == HttpStatusCode.TooManyRequests));

        var line = Assert.Single(server.Logs.Entries, e => e.Message.StartsWith("Zu viele Anfragen von", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Warning, line.Level);
        Assert.StartsWith("Cv.Server.", line.Category, StringComparison.Ordinal);
        Assert.Contains("auf /api/auth/login abgewiesen (Regel login)", line.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("geheim", line.Message, StringComparison.Ordinal);
    }
}
