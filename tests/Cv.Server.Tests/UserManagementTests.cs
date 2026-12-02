using System.Net;
using System.Text.Json;
using Cv.Server.Data;
using Cv.Server.Services;
using Cv.Server.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cv.Server.Tests;

/// <summary>Admin accounts only manage the app: no content endpoints for them, no admin role for accounts with content.</summary>
public sealed class AdminContentRuleTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private static readonly (HttpMethod Method, string Path)[] ContentEndpoints =
    [
        (HttpMethod.Get, "/api/profile"),
        (HttpMethod.Put, "/api/profile"),
        (HttpMethod.Get, "/api/profile/guide-answers"),
        (HttpMethod.Get, "/api/profile/json-resume"),
        (HttpMethod.Post, "/api/profile/json-resume/import"),
        (HttpMethod.Post, "/api/profile/photo"),
        (HttpMethod.Post, "/api/profile/experiences"),
        (HttpMethod.Post, "/api/profile/preview/pdf"),
        (HttpMethod.Post, "/api/profile/export/docx"),
        (HttpMethod.Get, "/api/applications"),
        (HttpMethod.Get, "/api/applications/stats"),
        (HttpMethod.Get, "/api/applications/content-suggestion"),
        (HttpMethod.Post, "/api/applications"),
        (HttpMethod.Post, "/api/applications/dossiers/archive"),
        (HttpMethod.Get, "/api/cover-letters"),
        (HttpMethod.Post, "/api/cover-letters"),
        (HttpMethod.Get, "/api/attachments"),
        (HttpMethod.Get, "/api/ai/config"),
        (HttpMethod.Put, "/api/ai/config"),
        (HttpMethod.Post, "/api/ai/test-connection"),
        (HttpMethod.Post, "/api/ai/prompt"),
        (HttpMethod.Post, "/api/ai/parse"),
        (HttpMethod.Post, "/api/ai/generate"),
    ];

    [Fact]
    public async Task Admins_get_admin_no_content_on_every_content_endpoint_and_keep_their_own_area()
    {
        var admin = await server.AdminAsync();
        foreach (var (method, path) in ContentEndpoints)
        {
            var request = new HttpRequestMessage(method, path);
            if (method != HttpMethod.Get) request.Content = System.Net.Http.Json.JsonContent.Create(new { });
            var response = await admin.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{method} {path}: {(int)response.StatusCode}");
            Assert.Equal("auth.admin_no_content", await response.CodeAsync());
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }

        // The admin's own area stays open
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/ai/admin-config")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/admin/users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync("/api/account/preferences", new { theme = "dark" })).StatusCode);

        // A person account works as before; without a sign-in it is still 401
        var person = await server.PersonAsync();
        Assert.Equal(HttpStatusCode.OK, (await person.GetAsync("/api/profile")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await person.GetAsync("/api/ai/config")).StatusCode);
        var anonymous = await server.Client().GetAsync("/api/profile");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal("auth.required", await anonymous.CodeAsync());
    }

    [Fact]
    public async Task Accounts_with_content_cannot_become_admin_and_the_list_says_which_have_content()
    {
        var admin = await server.AdminAsync();
        var empty = await CreateAsync(admin, "leer", "Lea Leer");
        var withApplication = await CreateAsync(admin, "bewirbt", "Ben Bewerber");
        var withPhone = await CreateAsync(admin, "telefon", "Tina Telefon");
        var renamed = await CreateAsync(admin, "umbenannt", "Uwe Umbenannt");
        var withAi = await CreateAsync(admin, "kiuser", "Kai Ki");

        // The automatic profile (name taken from the display name) is no content, neither is saving that very name
        Assert.Equal(HttpStatusCode.OK, (await empty.Client.GetAsync("/api/profile")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await empty.Client.PutAsync("/api/profile", new { firstName = "Lea", lastName = "Leer" })).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await withApplication.Client.PostAsync("/api/applications", new { jobTitle = "Lead", company = "Firma", status = "draft" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await withPhone.Client.PutAsync("/api/profile", new { firstName = "Tina", lastName = "Telefon", phone = "0123 456" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await renamed.Client.PutAsync("/api/profile", new { firstName = "Uwe", lastName = "Anders" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await withAi.Client.PutAsync("/api/ai/config", new { provider = "copy_paste", model = "gpt-4o-mini", pseudonymize = false })).StatusCode);

        var list = (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray()
            .ToDictionary(u => u.GetProperty("username").GetString()!, u => u.GetProperty("hasContent").GetBoolean());
        Assert.False(list["leer"]);
        Assert.True(list["bewirbt"]);
        Assert.True(list["telefon"]);
        Assert.True(list["umbenannt"]);
        Assert.True(list["kiuser"]);
        Assert.False(list["admin"]);

        foreach (var account in new[] { withApplication, withPhone, renamed, withAi })
        {
            var refused = await admin.PatchAsync($"/api/admin/users/{account.Id}", new { role = "admin" });
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("user.role_has_content", await refused.CodeAsync());
        }
        // Nothing of the refused change was saved (one request, one transaction)
        var refusedWithName = await admin.PatchAsync($"/api/admin/users/{withApplication.Id}", new { role = "admin", displayName = "Neu" });
        Assert.Equal("user.role_has_content", await refusedWithName.CodeAsync());
        var bewirbt = (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray().Single(u => u.GetProperty("username").GetString() == "bewirbt");
        Assert.Equal("user", bewirbt.GetProperty("role").GetString());
        Assert.Equal("Ben Bewerber", bewirbt.GetProperty("displayName").GetString());

        // Without content: admin and back
        var promoted = await admin.PatchAsync($"/api/admin/users/{empty.Id}", new { role = "admin", reauth = ServerFixture.AdminReauth });
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        Assert.False((await promoted.JsonAsync()).GetProperty("hasContent").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"/api/admin/users/{empty.Id}", new { role = "user" })).StatusCode);

        // Content endpoints follow the role at once (the role is read on every request)
        Assert.Equal(HttpStatusCode.OK, (await empty.Client.GetAsync("/api/profile")).StatusCode);
    }

    [Fact]
    public async Task Renaming_an_account_keeps_the_automatic_profile_free_of_content()
    {
        var admin = await server.AdminAsync();
        var promotable = await CreateAsync(admin, "umbenennbar", "Rita Alt");
        var typed = await CreateAsync(admin, "eigenername", "Egon Alt");
        // Opening the profile page creates the profile from the display name
        Assert.Equal(HttpStatusCode.OK, (await promotable.Client.GetAsync("/api/profile")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await typed.Client.GetAsync("/api/profile")).StatusCode);
        // A name the person typed themselves is not the automatic one and must not be touched by the rename
        Assert.Equal(HttpStatusCode.OK, (await typed.Client.PutAsync("/api/profile", new { firstName = "Egon", lastName = "Selbst" })).StatusCode);

        var renamedResponse = await admin.PatchAsync($"/api/admin/users/{promotable.Id}", new { displayName = "Rita Neu Name" });
        Assert.Equal(HttpStatusCode.OK, renamedResponse.StatusCode);
        Assert.False((await renamedResponse.JsonAsync()).GetProperty("hasContent").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"/api/admin/users/{typed.Id}", new { displayName = "Egon Neu" })).StatusCode);

        var list = (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray()
            .ToDictionary(u => u.GetProperty("username").GetString()!, u => u.GetProperty("hasContent").GetBoolean());
        Assert.False(list["umbenennbar"]);
        Assert.True(list["eigenername"]);
        var profile = await (await promotable.Client.GetAsync("/api/profile")).JsonAsync();
        Assert.Equal("Rita", profile.GetProperty("firstName").GetString());
        Assert.Equal("Neu Name", profile.GetProperty("lastName").GetString());

        // The renamed person with only the automatic profile can still become an admin, and the cleanup at start leaves the role alone
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"/api/admin/users/{promotable.Id}", new { role = "admin", reauth = ServerFixture.AdminReauth })).StatusCode);
        await AdminContentCleanup.RunAsync(server.Factory.Services, NullLogger.Instance, TestContext.Current.CancellationToken);
        var after = (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray()
            .Single(u => u.GetProperty("username").GetString() == "umbenennbar");
        Assert.Equal("admin", after.GetProperty("role").GetString());
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"/api/admin/users/{promotable.Id}", new { role = "user" })).StatusCode);
    }

    [Fact]
    public async Task A_filled_in_profile_keeps_its_names_when_the_account_is_renamed()
    {
        var admin = await server.AdminAsync();
        var full = await CreateAsync(admin, "vollprofil", "Max Mustermann");
        Assert.Equal(HttpStatusCode.OK, (await full.Client.PutAsync("/api/profile", new { firstName = "Max", lastName = "Mustermann", phone = "0123 456" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync($"/api/admin/users/{full.Id}", new { displayName = "Max M." })).StatusCode);

        var profile = await (await full.Client.GetAsync("/api/profile")).JsonAsync();
        Assert.Equal("Max", profile.GetProperty("firstName").GetString());
        Assert.Equal("Mustermann", profile.GetProperty("lastName").GetString());
    }

    [Fact]
    public async Task The_desktop_setup_does_not_exist_on_a_server()
    {
        var response = await server.Client().PostAsync("/api/setup/desktop", new { adminPassword = "admin-password-123" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private async Task<(TestClient Client, string Id)> CreateAsync(TestClient admin, string username, string displayName)
    {
        var initial = ServerFixture.InitialPasswordFor("user-password-123");
        var created = await admin.PostAsync("/api/admin/users", new { username, displayName, password = initial, role = "user" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.False((await created.JsonAsync()).GetProperty("hasContent").GetBoolean());
        var id = (await created.JsonAsync()).GetProperty("id").GetString()!;
        var client = server.Client();
        await ServerFixture.SignInAndReplaceInitialPasswordAsync(client, username, initial, "user-password-123");
        return (client, id);
    }
}

/// <summary>A test server over a data folder the test owns, so the same data can be started again (what happens at start).</summary>
public sealed class SharedDataServer(string dataDir) : ServerFixture(dataDir);

/// <summary>The cleanup at start and after a restore: admin accounts with content become normal accounts.</summary>
public sealed class AdminContentCleanupTests : IDisposable
{
    private readonly string _data = Path.Combine(Path.GetTempPath(), "cv-server-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task At_start_an_admin_with_content_becomes_a_user_and_without_an_admin_the_setup_is_due_again()
    {
        string personId;
        await using (var first = new SharedDataServer(_data))
        {
            await first.InitializeAsync();
            var admin = await first.AdminAsync();
            var (person, id) = await first.UserAsync(admin, "ehemals");
            personId = id;
            Assert.Equal(HttpStatusCode.Created, (await person.PostAsync("/api/applications", new { jobTitle = "Lead", company = "Firma", status = "draft" })).StatusCode);
            // The state of an older version: the only admin is the account with application data
            using var scope = first.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Users.Where(u => u.Username == "ehemals").ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, Roles.Admin), Ct);
            await db.Users.Where(u => u.Username == "admin").ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, Roles.User), Ct);
        }

        await using var second = new SharedDataServer(_data);
        await second.InitializeAsync();
        var bootstrap = await (await second.Client().GetAsync("/api/bootstrap")).JsonAsync();
        Assert.True(bootstrap.GetProperty("setupRequired").GetBoolean());
        Assert.True(bootstrap.GetProperty("setupTokenRequired").GetBoolean());
        Assert.True(bootstrap.GetProperty("hasAccounts").GetBoolean());
        Assert.False(bootstrap.GetProperty("registrationOpen").GetBoolean());
        Assert.False(bootstrap.GetProperty("setupCreatesPersonAccount").GetBoolean());
        Assert.Equal(JsonValueKind.Null, bootstrap.GetProperty("legacyOwnerName").ValueKind);
        // A new setup code was created and announced
        var token = second.SetupToken();
        Assert.Matches(@"^([A-Z2-9]{4}-){6}[A-Z2-9]{4}$", token);

        // The former admin keeps its data as a normal account
        var former = second.Client();
        var login = await former.PostAsync("/api/auth/login", new { username = "ehemals", password = "user-password-123" });
        Assert.Equal("user", (await login.JsonAsync()).GetProperty("user").GetProperty("role").GetString());
        Assert.Single((await (await former.GetAsync("/api/applications")).JsonAsync()).EnumerateArray());
        // Registration stays closed until there is an admin again
        Assert.Equal("setup.required", await (await second.Client().PostAsync("/api/auth/register", new { username = "gast", displayName = "Gast", password = "guest-password-1" })).CodeAsync());

        // The setup is allowed again (with the code) and makes a new admin
        var setup = await second.Client().PostAsync("/api/setup", new { username = "neuadmin", displayName = "Neu", password = ServerFixture.AdminPassword, setupToken = token });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        Assert.Equal("", second.SetupToken());
        var newAdmin = second.Client();
        (await newAdmin.PostAsync("/api/auth/login", new { username = "neuadmin", password = ServerFixture.AdminPassword })).EnsureSuccessStatusCode();
        var log = await (await newAdmin.GetAsync("/api/admin/activity?action=user.role_auto_user")).JsonAsync();
        Assert.Equal(1, log.GetProperty("total").GetInt32());
        Assert.Equal("ehemals", log.GetProperty("items")[0].GetProperty("target").GetString());
        Assert.Equal(personId, log.GetProperty("items")[0].GetProperty("details").GetProperty("userId").GetString());

        // Idempotent: a second run changes nothing
        Assert.Equal(0, await AdminContentCleanup.RunAsync(second.Factory.Services, NullLogger.Instance, Ct));
    }

    [Fact]
    public async Task After_a_restore_an_admin_with_content_becomes_a_user()
    {
        await using var server = new SharedDataServer(_data);
        await server.InitializeAsync();
        var admin = await server.AdminAsync();
        var (person, _) = await server.UserAsync(admin, "imbackup");
        Assert.Equal(HttpStatusCode.Created, (await person.PostAsync("/api/applications", new { jobTitle = "Lead", company = "Firma", status = "draft" })).StatusCode);
        using (var scope = server.Factory.Services.CreateScope())
        {
            // An older backup in which the account with data was an admin
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Users.Where(u => u.Username == "imbackup").ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, Roles.Admin), Ct);
        }
        var created = await admin.PostAsync("/api/admin/backups");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.JsonAsync()).GetProperty("id").GetString();
        var restored = await admin.PostAsync($"/api/admin/backups/{id}/restore", new { password = ServerFixture.AdminPassword });
        Assert.Equal(HttpStatusCode.OK, restored.StatusCode);

        var again = await server.AdminAsync();
        var users = (await (await again.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray().ToList();
        Assert.Equal("user", users.Single(u => u.GetProperty("username").GetString() == "imbackup").GetProperty("role").GetString());
        Assert.Equal("admin", users.Single(u => u.GetProperty("username").GetString() == "admin").GetProperty("role").GetString());
        // An admin remained, so no setup code
        Assert.Equal("", server.SetupToken());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        TestFiles.DeleteDirectory(_data);
    }
}
