using System.Net;
using Cv.Server.Auth;
using Cv.Server.Tests.Support;

namespace Cv.Server.Tests;

/// <summary>
/// Own passwords (setup, registration, own change) need 8 characters. Own server: the setup itself is tested with a short password, so
/// the fixture's admin helper (with its long password) is not used here.
/// </summary>
public sealed class OwnPasswordLengthTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private const string AdminPassword = "acht-ad8";

    [Fact]
    public async Task Setup_registration_and_own_change_reject_seven_and_accept_eight_characters()
    {
        var admin = server.Client();
        var token = server.SetupToken();
        var shortSetup = await admin.PostAsync("/api/setup", new { username = "chefin", displayName = "Chefin", password = "sieben7", setupToken = token });
        AssertMinLength(await shortSetup.JsonAsync(), "password", min: 8, actual: 7);
        var setup = await admin.PostAsync("/api/setup", new { username = "chefin", displayName = "Chefin", password = AdminPassword, setupToken = token });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        Assert.False((await setup.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync("/api/admin/settings", new { registrationOpen = true, requireTwoFactor = false, password = AdminPassword })).StatusCode);
        var shortRegister = await server.Client().PostAsync("/api/auth/register", new { username = "gast", displayName = "Gast", password = "sieben7" });
        AssertMinLength(await shortRegister.JsonAsync(), "password", min: 8, actual: 7);
        var person = server.Client();
        var registered = await person.PostAsync("/api/auth/register", new { username = "gast", displayName = "Gast", password = "acht-pw8" });
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        Assert.False((await registered.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await person.GetAsync("/api/profile")).StatusCode);

        var shortChange = await person.PostAsync("/api/account/password", new { currentPassword = "acht-pw8", newPassword = "sieben7" });
        AssertMinLength(await shortChange.JsonAsync(), "newPassword", min: 8, actual: 7);
        Assert.Equal(HttpStatusCode.NoContent, (await person.PostAsync("/api/account/password", new { currentPassword = "acht-pw8", newPassword = "neu-pw88" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.Client().PostAsync("/api/auth/login", new { username = "gast", password = "neu-pw88" })).StatusCode);

        // The new password must differ from the current one (also for the admin's own account)
        var same = await admin.PostAsync("/api/account/password", new { currentPassword = AdminPassword, newPassword = AdminPassword });
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        var problem = await same.JsonAsync();
        Assert.Equal("account.password_unchanged", problem.GetProperty("code").GetString());
        Assert.Equal("account.password_unchanged", problem.GetProperty("errors").GetProperty("newPassword")[0].GetProperty("code").GetString());
        // A wrong current password is still answered as such, even when both fields are equal
        var wrong = await admin.PostAsync("/api/account/password", new { currentPassword = "falsch-pw", newPassword = "falsch-pw" });
        Assert.Equal("password.current_invalid", await wrong.CodeAsync());
    }

    internal static void AssertMinLength(System.Text.Json.JsonElement problem, string field, int min, int actual)
    {
        Assert.Equal("validation.failed", problem.GetProperty("code").GetString());
        var error = problem.GetProperty("errors").GetProperty(field)[0];
        Assert.Equal("validation.min_length", error.GetProperty("code").GetString());
        Assert.Equal(min, error.GetProperty("params").GetProperty("min").GetInt32());
        Assert.Equal(actual, error.GetProperty("params").GetProperty("actual").GetInt32());
    }
}

/// <summary>A password an admin sets for another account is an initial one: 6 characters, and the account must replace it first.</summary>
public sealed class InitialPasswordTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task Admin_create_takes_six_characters_and_the_account_must_change_it_before_anything_else()
    {
        var admin = await server.AdminAsync();
        var tooShort = await admin.PostAsync("/api/admin/users", new { username = "neu", displayName = "Neu", password = "fuenf", role = "user" });
        OwnPasswordLengthTests.AssertMinLength(await tooShort.JsonAsync(), "password", min: 6, actual: 5);

        var created = await admin.PostAsync("/api/admin/users", new { username = "neu", displayName = "Neu", password = "start6", role = "user" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True((await created.JsonAsync()).GetProperty("mustChangePassword").GetBoolean());
        Assert.True(Listed(await ListAsync(admin), "neu").GetProperty("mustChangePassword").GetBoolean());
        var log = await (await admin.GetAsync("/api/admin/activity?action=user.created")).JsonAsync();
        Assert.Contains(log.GetProperty("items").EnumerateArray(), i => i.GetProperty("details").GetProperty("initial").GetBoolean());

        var client = server.Client();
        var login = await client.PostAsync("/api/auth/login", new { username = "neu", password = "start6" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True((await login.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());

        // Everything else is closed until the own password is set
        foreach (var path in new[] { "/api/profile", "/api/applications", "/api/account/sessions" })
        {
            var blocked = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
            Assert.Equal("auth.password_change_required", await blocked.CodeAsync());
            Assert.Equal("application/problem+json", blocked.Content.Headers.ContentType?.MediaType);
        }
        Assert.Equal("auth.password_change_required", await (await client.PostAsync("/api/account/2fa/totp/setup")).CodeAsync());

        // ... except who am I, preferences, refresh and the own password change
        var me = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, me.StatusCode);
        Assert.True((await me.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        var preferences = await client.PutAsync("/api/account/preferences", new { language = "en" });
        Assert.Equal(HttpStatusCode.OK, preferences.StatusCode);
        Assert.True((await preferences.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        var refresh = await client.PostAsync("/api/auth/refresh");
        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.True((await refresh.JsonAsync()).GetProperty("user").GetProperty("mustChangePassword").GetBoolean());

        // The own password follows the own rule (8), not the initial one
        var tooShortOwn = await client.PostAsync("/api/account/password", new { currentPassword = "start6", newPassword = "sieben7" });
        OwnPasswordLengthTests.AssertMinLength(await tooShortOwn.JsonAsync(), "newPassword", min: 8, actual: 7);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/account/password", new { currentPassword = "start6", newPassword = "eigenes8" })).StatusCode);

        var after = await (await client.GetAsync("/api/auth/me")).JsonAsync();
        Assert.False(after.GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/profile")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/account/sessions")).StatusCode);
        Assert.False(Listed(await ListAsync(admin), "neu").GetProperty("mustChangePassword").GetBoolean());
    }

    [Fact]
    public async Task Sign_out_works_while_the_change_is_due()
    {
        var admin = await server.AdminAsync();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/admin/users", new { username = "abmelder", displayName = "Ab", password = "start6", role = "user" })).StatusCode);
        var client = server.Client();
        (await client.PostAsync("/api/auth/login", new { username = "abmelder", password = "start6" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/auth/logout")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task An_initial_password_cannot_be_kept_by_changing_it_to_itself()
    {
        var admin = await server.AdminAsync();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/admin/users", new { username = "gleich", displayName = "Gleich", password = "start-passwort", role = "user" })).StatusCode);
        var client = server.Client();
        (await client.PostAsync("/api/auth/login", new { username = "gleich", password = "start-passwort" })).EnsureSuccessStatusCode();
        var same = await client.PostAsync("/api/account/password", new { currentPassword = "start-passwort", newPassword = "start-passwort" });
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Equal("account.password_unchanged", (await same.JsonAsync()).GetProperty("errors").GetProperty("newPassword")[0].GetProperty("code").GetString());
        Assert.Equal("auth.password_change_required", await (await client.GetAsync("/api/profile")).CodeAsync());
    }

    [Fact]
    public async Task Admin_set_password_takes_six_characters_and_flags_the_account_again()
    {
        var admin = await server.AdminAsync();
        var (person, id) = await server.UserAsync(admin, "zuruecksetzen");
        Assert.Equal(HttpStatusCode.OK, (await person.GetAsync("/api/profile")).StatusCode);

        var tooShort = await admin.PostAsync($"/api/admin/users/{id}/password", new { newPassword = "fuenf", reauth = ServerFixture.AdminReauth });
        OwnPasswordLengthTests.AssertMinLength(await tooShort.JsonAsync(), "newPassword", min: 6, actual: 5);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/users/{id}/password", new { newPassword = "neues6", reauth = ServerFixture.AdminReauth })).StatusCode);
        Assert.True(Listed(await ListAsync(admin), "zuruecksetzen").GetProperty("mustChangePassword").GetBoolean());
        var log = await (await admin.GetAsync("/api/admin/activity?action=user.password_set")).JsonAsync();
        Assert.True(log.GetProperty("items")[0].GetProperty("details").GetProperty("initial").GetBoolean());

        // The old session ended (as before); the new sign-in must replace the password first
        Assert.Equal(HttpStatusCode.Unauthorized, (await person.GetAsync("/api/auth/me")).StatusCode);
        var again = server.Client();
        await ServerFixture.SignInAndReplaceInitialPasswordAsync(again, "zuruecksetzen", "neues6", "wieder-eigenes");
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/api/profile")).StatusCode);
    }

    [Fact]
    public async Task An_admin_account_created_by_an_admin_must_change_its_password_too()
    {
        var admin = await server.AdminAsync();
        var created = await admin.PostAsync("/api/admin/users", new { username = "zweitadmin", displayName = "Zweit", password = "start6", role = "admin", reauth = ServerFixture.AdminReauth });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True((await created.JsonAsync()).GetProperty("mustChangePassword").GetBoolean());
        var second = server.Client();
        (await second.PostAsync("/api/auth/login", new { username = "zweitadmin", password = "start6" })).EnsureSuccessStatusCode();
        Assert.Equal("auth.password_change_required", await (await second.GetAsync("/api/admin/users")).CodeAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await second.PostAsync("/api/account/password", new { currentPassword = "start6", newPassword = "zweit-eigenes" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/admin/users")).StatusCode);
    }

    private static async Task<System.Text.Json.JsonElement> ListAsync(TestClient admin) => await (await admin.GetAsync("/api/admin/users")).JsonAsync();

    private static System.Text.Json.JsonElement Listed(System.Text.Json.JsonElement list, string username) =>
        list.EnumerateArray().Single(u => u.GetProperty("username").GetString() == username);
}

/// <summary>Initial password and instance-wide 2FA together: the password comes first, then the 2FA setup. Own server (2FA affects every account).</summary>
public sealed class PasswordChangeBeforeTwoFactorTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Fact]
    public async Task With_both_demands_the_password_comes_first_then_the_two_factor_setup()
    {
        var admin = await server.AdminAsync();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync("/api/admin/users", new { username = "beides", displayName = "Beides", password = "start6", role = "user" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync("/api/admin/settings", new { registrationOpen = false, requireTwoFactor = true })).StatusCode);

        var client = server.Client();
        var login = await (await client.PostAsync("/api/auth/login", new { username = "beides", password = "start6" })).JsonAsync();
        Assert.True(login.GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        Assert.True(login.GetProperty("user").GetProperty("mustSetupTwoFactor").GetBoolean());

        // Password first: normal endpoints and even the 2FA setup answer with the password demand
        Assert.Equal("auth.password_change_required", await (await client.GetAsync("/api/profile")).CodeAsync());
        Assert.Equal("auth.password_change_required", await (await client.GetAsync("/api/account/sessions")).CodeAsync());
        Assert.Equal("auth.password_change_required", await (await client.PostAsync("/api/account/2fa/totp/setup")).CodeAsync());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsync("/api/account/preferences", new { theme = "dark" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/account/password", new { currentPassword = "start6", newPassword = "eigenes8" })).StatusCode);

        // Then the 2FA filter as before
        var me = await (await client.GetAsync("/api/auth/me")).JsonAsync();
        Assert.False(me.GetProperty("user").GetProperty("mustChangePassword").GetBoolean());
        Assert.True(me.GetProperty("user").GetProperty("mustSetupTwoFactor").GetBoolean());
        Assert.Equal("auth.twofactor_setup_required", await (await client.GetAsync("/api/profile")).CodeAsync());
        var setup = await client.PostAsync("/api/account/2fa/totp/setup");
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        var secret = Base32.Decode((await setup.JsonAsync()).GetProperty("secret").GetString()!);
        // Still the fresh session of the sign-in: the forced setup needs no password again
        var enable = await client.PostAsync("/api/account/2fa/totp/enable", new { code = Totp.Compute(secret, Totp.Step(DateTimeOffset.UtcNow)) });
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/profile")).StatusCode);
    }
}
