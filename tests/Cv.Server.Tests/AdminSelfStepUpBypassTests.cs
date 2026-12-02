using System.Net;
using Cv.Server.Auth;
using Cv.Server.Tests.Support;

namespace Cv.Server.Tests;

/// <summary>
/// An admin session alone (no password, no 2FA code) must not be enough to get past the step-up of backups and settings. Two ways were
/// closed: replacing the own password or 2FA through the admin actions (refused for the own account), and handing out sign-ins the caller
/// knows - creating an admin, making an account one, setting a password, resetting 2FA - which now ask the acting admin's own step-up.
/// </summary>
public sealed class AdminSelfStepUpBypassTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    private const string Password = "step-admin-password-1";
    private const string ChosenByAttacker = "attacker-chosen-password-1";

    [Fact]
    public async Task A_stolen_admin_session_can_neither_reset_its_own_2fa_nor_set_its_own_password_and_the_step_up_still_holds()
    {
        var first = await server.AdminAsync();
        var (setupClient, id) = await server.UserAsync(first, "stepadmin", "admin", Password);

        // The second admin turns on 2FA and signs in with password and code: this is the session the attacker holds
        var secret = await EnableTotpAsync(setupClient, Password);
        using var frozen = server.Clock.Freeze();
        var step = Totp.Step(server.Clock.GetUtcNow());
        var stolen = server.Client();
        var challenge = (await (await stolen.PostAsync("/api/auth/login", new { username = "stepadmin", password = Password })).JsonAsync()).GetProperty("challengeId").GetString();
        Assert.Equal(HttpStatusCode.OK, (await stolen.PostAsync("/api/auth/login/2fa", new { challengeId = challenge, code = Totp.Compute(secret, step + 1) })).StatusCode);

        // The two admin actions on the own account are refused with their own codes - even with a step-up - and nothing changed
        var reset = await stolen.PostAsync($"/api/admin/users/{id}/reset-2fa", new { reauth = new { password = Password } });
        Assert.Equal(HttpStatusCode.Conflict, reset.StatusCode);
        Assert.Equal("user.self_reset_2fa", await reset.CodeAsync());
        var password = await stolen.PostAsync($"/api/admin/users/{id}/password", new { newPassword = ChosenByAttacker });
        Assert.Equal(HttpStatusCode.Conflict, password.StatusCode);
        Assert.Equal("user.self_password", await password.CodeAsync());
        Assert.True(await TwoFactorOnAsync(first, id));

        // The step-up still asks for the real password and a code: the attacker's password opens nothing
        var download = await stolen.PostAsync("/api/admin/backups/current/download", new { password = ChosenByAttacker });
        Assert.Equal(HttpStatusCode.Forbidden, download.StatusCode);
        Assert.Equal("auth.reauth_failed", await download.CodeAsync());
        var withoutCode = await stolen.PostAsync("/api/admin/backups/current/download", new { password = Password });
        Assert.Equal(HttpStatusCode.Forbidden, withoutCode.StatusCode);
        Assert.Equal("auth.reauth_failed", await withoutCode.CodeAsync());

        // The old password still signs in; the attacker's does not
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Client().PostAsync("/api/auth/login", new { username = "stepadmin", password = ChosenByAttacker })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await server.Client().PostAsync("/api/auth/login", new { username = "stepadmin", password = Password })).StatusCode);
    }

    [Fact]
    public async Task A_stolen_admin_session_cannot_create_an_admin_with_a_known_password_and_use_it_for_the_backup()
    {
        var first = await server.AdminAsync();
        var (stolen, _) = await server.UserAsync(first, "stolenadmin", "admin", Password);

        // Step 1 of the chain fails: no admin account without the acting admin's password
        var created = await stolen.PostAsync("/api/admin/users",
            new { username = "attackeradmin", displayName = "Attacker", password = ChosenByAttacker, role = "admin" });
        Assert.Equal(HttpStatusCode.Forbidden, created.StatusCode);
        Assert.Equal("auth.reauth_failed", await created.CodeAsync());
        var guessed = await stolen.PostAsync("/api/admin/users",
            new { username = "attackeradmin", displayName = "Attacker", password = ChosenByAttacker, role = "admin", reauth = new { password = ChosenByAttacker } });
        Assert.Equal(HttpStatusCode.Forbidden, guessed.StatusCode);
        Assert.Equal("auth.reauth_failed", await guessed.CodeAsync());

        // So the rest of the chain has nothing to work with
        var attacker = server.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await attacker.PostAsync("/api/auth/login", new { username = "attackeradmin", password = ChosenByAttacker })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await attacker.PostAsync("/api/admin/backups/current/download", new { password = ChosenByAttacker })).StatusCode);
        Assert.DoesNotContain(await UsernamesAsync(first), name => name == "attackeradmin");

        // The same goes for the other ways to a known sign-in: an empty account made admin, a password set for another admin
        var (_, memberId) = await server.UserAsync(first, "stolenmember");
        var (_, otherAdminId) = await server.UserAsync(first, "stolenother", "admin");
        Assert.Equal("auth.reauth_failed", await (await stolen.PatchAsync($"/api/admin/users/{memberId}", new { role = "admin" })).CodeAsync());
        Assert.Equal("auth.reauth_failed", await (await stolen.PostAsync($"/api/admin/users/{otherAdminId}/password", new { newPassword = ChosenByAttacker })).CodeAsync());
        Assert.Equal("auth.reauth_failed", await (await stolen.PostAsync($"/api/admin/users/{otherAdminId}/reset-2fa", new { })).CodeAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.Client().PostAsync("/api/auth/login", new { username = "stolenother", password = ChosenByAttacker })).StatusCode);
    }

    [Fact]
    public async Task Each_of_the_four_actions_needs_the_step_up_a_wrong_password_is_refused_and_the_right_one_works()
    {
        var first = await server.AdminAsync();
        var (actor, _) = await server.UserAsync(first, "actor4", "admin", Password);
        var (member, memberId) = await server.UserAsync(first, "member4");
        var (_, promotableId) = await server.UserAsync(first, "promote4");
        await EnableTotpAsync(member, "user-password-123");
        var right = new { password = Password };
        var wrong = new { password = "not-the-password-1" };

        var actions = new (string Name, Func<object?, Task<HttpResponseMessage>> Send, HttpStatusCode Success)[]
        {
            ("create admin", reauth => actor.PostAsync("/api/admin/users", new { username = "newadmin4", displayName = "Neu", password = "new-admin-password-1", role = "admin", reauth }), HttpStatusCode.Created),
            ("promote", reauth => actor.PatchAsync($"/api/admin/users/{promotableId}", new { role = "admin", reauth }), HttpStatusCode.OK),
            ("password", reauth => actor.PostAsync($"/api/admin/users/{memberId}/password", new { newPassword = "member-new-password-1", reauth }), HttpStatusCode.NoContent),
            ("reset 2fa", reauth => actor.PostAsync($"/api/admin/users/{memberId}/reset-2fa", new { reauth }), HttpStatusCode.OK),
        };
        foreach (var (name, send, success) in actions)
        {
            foreach (var refused in new[] { null, wrong })
            {
                var response = await send(refused);
                Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{name} without a right step-up: {response.StatusCode}");
                Assert.Equal("auth.reauth_failed", await response.CodeAsync());
            }
            var done = await send(right);
            Assert.True(done.StatusCode == success, $"{name} with the step-up: {done.StatusCode} {await done.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        }

        // Everything took effect only with the step-up
        var users = (await (await first.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray().ToList();
        Assert.Equal("admin", users.Single(u => u.GetProperty("username").GetString() == "newadmin4").GetProperty("role").GetString());
        Assert.Equal("admin", users.Single(u => u.GetProperty("id").GetString() == promotableId).GetProperty("role").GetString());
        Assert.False(users.Single(u => u.GetProperty("id").GetString() == memberId).GetProperty("twoFactorEnabled").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await server.Client().PostAsync("/api/auth/login", new { username = "member4", password = "member-new-password-1" })).StatusCode);
        // The member's old session ended with the new password
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task An_acting_admin_with_2fa_also_gives_the_code()
    {
        var first = await server.AdminAsync();
        var (actor, _) = await server.UserAsync(first, "actor2fa", "admin", Password);
        var (_, memberId) = await server.UserAsync(first, "member2fa");
        var secret = await EnableTotpAsync(actor, Password);
        using var frozen = server.Clock.Freeze();
        var step = Totp.Step(server.Clock.GetUtcNow());

        var passwordOnly = await actor.PostAsync($"/api/admin/users/{memberId}/password", new { newPassword = "member-new-password-2", reauth = new { password = Password } });
        Assert.Equal(HttpStatusCode.Forbidden, passwordOnly.StatusCode);
        Assert.Equal("auth.reauth_failed", await passwordOnly.CodeAsync());
        Assert.True((await passwordOnly.JsonAsync()).GetProperty("params").GetProperty("twoFactorRequired").GetBoolean());

        var withCode = await actor.PostAsync($"/api/admin/users/{memberId}/password",
            new { newPassword = "member-new-password-2", reauth = new { password = Password, code = Totp.Compute(secret, step + 1) } });
        Assert.Equal(HttpStatusCode.NoContent, withCode.StatusCode);
    }

    [Fact]
    public async Task Person_accounts_renames_and_answers_known_beforehand_need_no_step_up()
    {
        var first = await server.AdminAsync();
        var (actor, _) = await server.UserAsync(first, "actorfree", "admin", Password);

        // A normal person account, a rename, a demotion and saving an admin as admin: no step-up
        var created = await actor.PostAsync("/api/admin/users", new { username = "plainperson", displayName = "Plain", password = "plain-password-12", role = "user" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var personId = (await created.JsonAsync()).GetProperty("id").GetString();
        Assert.Equal(HttpStatusCode.OK, (await actor.PatchAsync($"/api/admin/users/{personId}", new { displayName = "Plain Neu", role = "user" })).StatusCode);
        var (_, otherAdminId) = await server.UserAsync(first, "otheradminfree", "admin");
        Assert.Equal(HttpStatusCode.OK, (await actor.PatchAsync($"/api/admin/users/{otherAdminId}", new { displayName = "Anders", role = "admin" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await actor.PatchAsync($"/api/admin/users/{otherAdminId}", new { role = "user" })).StatusCode);

        // A taken name and invalid fields are answered before the step-up (no 2FA code is used up for them)
        var taken = await actor.PostAsync("/api/admin/users", new { username = "PLAINPERSON", displayName = "x", password = "plain-password-12", role = "admin" });
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal("user.username_taken", await taken.CodeAsync());
        var invalid = await actor.PostAsync($"/api/admin/users/{personId}/password", new { newPassword = "short" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("validation.failed", await invalid.CodeAsync());
    }

    [Fact]
    public async Task Enabling_a_disabled_admin_needs_the_step_up_in_both_body_shapes_and_a_failed_attempt_is_logged()
    {
        var first = await server.AdminAsync();
        var (actor, _) = await server.UserAsync(first, "actorenable", "admin", Password);
        var (_, sleeperId) = await server.UserAsync(first, "sleeper1", "admin");
        var (_, sleeper2Id) = await server.UserAsync(first, "sleeper2", "admin");
        Assert.Equal(HttpStatusCode.OK, (await first.PatchAsync($"/api/admin/users/{sleeperId}", new { disabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first.PatchAsync($"/api/admin/users/{sleeper2Id}", new { disabled = true })).StatusCode);
        var failedBefore = await FailedStepUpsAsync(first);

        var shapes = new (string Id, Func<object?, object> Body)[]
        {
            (sleeperId!, reauth => new { disabled = false, reauth }),
            (sleeper2Id!, reauth => new { role = "admin", disabled = false, reauth }),
        };
        foreach (var (id, body) in shapes)
        {
            foreach (var refused in new[] { null, new { password = "not-the-password-1" } })
            {
                var response = await actor.PatchAsync($"/api/admin/users/{id}", body(refused));
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Equal("auth.reauth_failed", await response.CodeAsync());
                Assert.True(await IsDisabledAsync(first, id), "the account must stay disabled after a refused attempt");
            }
        }
        // The four refusals stay in the activity log (the check runs outside the transaction)
        Assert.Equal(failedBefore + 4, await FailedStepUpsAsync(first));

        foreach (var (id, body) in shapes)
        {
            var done = await actor.PatchAsync($"/api/admin/users/{id}", body(new { password = Password }));
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
            Assert.False(await IsDisabledAsync(first, id));
        }
        Assert.Equal("admin", await RoleOfAsync(first, sleeperId!));
    }

    [Fact]
    public async Task Enabling_a_disabled_admin_also_asks_the_code_when_the_acting_admin_has_2fa()
    {
        var first = await server.AdminAsync();
        var (actor, _) = await server.UserAsync(first, "actorenable2fa", "admin", Password);
        var (_, sleeperId) = await server.UserAsync(first, "sleeper3", "admin");
        Assert.Equal(HttpStatusCode.OK, (await first.PatchAsync($"/api/admin/users/{sleeperId}", new { disabled = true })).StatusCode);
        var secret = await EnableTotpAsync(actor, Password);
        using var frozen = server.Clock.Freeze();
        var step = Totp.Step(server.Clock.GetUtcNow());

        var passwordOnly = await actor.PatchAsync($"/api/admin/users/{sleeperId}", new { disabled = false, reauth = new { password = Password } });
        Assert.Equal(HttpStatusCode.Forbidden, passwordOnly.StatusCode);
        Assert.Equal("auth.reauth_failed", await passwordOnly.CodeAsync());
        Assert.True(await IsDisabledAsync(first, sleeperId!));

        var withCode = await actor.PatchAsync($"/api/admin/users/{sleeperId}",
            new { disabled = false, reauth = new { password = Password, code = Totp.Compute(secret, step + 1) } });
        Assert.Equal(HttpStatusCode.OK, withCode.StatusCode);
        Assert.False(await IsDisabledAsync(first, sleeperId!));
    }

    [Fact]
    public async Task Enabling_a_normal_account_disabling_an_admin_and_demoting_a_disabled_admin_need_no_step_up()
    {
        var first = await server.AdminAsync();
        var (actor, _) = await server.UserAsync(first, "actorplain", "admin", Password);
        var (_, personId) = await server.UserAsync(first, "sleepingperson");
        var (_, adminId) = await server.UserAsync(first, "sleepingadmin", "admin");
        var (_, demotedId) = await server.UserAsync(first, "sleepingdemoted", "admin");

        // Disabling an admin stays free
        Assert.Equal(HttpStatusCode.OK, (await actor.PatchAsync($"/api/admin/users/{adminId}", new { disabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await actor.PatchAsync($"/api/admin/users/{demotedId}", new { disabled = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await actor.PatchAsync($"/api/admin/users/{personId}", new { disabled = true })).StatusCode);

        // Enabling a normal account stays free
        Assert.Equal(HttpStatusCode.OK, (await actor.PatchAsync($"/api/admin/users/{personId}", new { disabled = false })).StatusCode);
        Assert.False(await IsDisabledAsync(first, personId!));

        // A disabled admin that is demoted in the same request ends as a normal account: no admin rights are handed out
        Assert.Equal(HttpStatusCode.OK, (await actor.PatchAsync($"/api/admin/users/{demotedId}", new { role = "user", disabled = false })).StatusCode);
        Assert.False(await IsDisabledAsync(first, demotedId!));
        Assert.Equal("user", await RoleOfAsync(first, demotedId!));

        // Sending the role unchanged while the account stays disabled is not an enabling either
        Assert.Equal(HttpStatusCode.OK, (await actor.PatchAsync($"/api/admin/users/{adminId}", new { role = "admin", disabled = true })).StatusCode);
        Assert.True(await IsDisabledAsync(first, adminId!));
    }

    private static async Task<bool> IsDisabledAsync(TestClient admin, string id) =>
        (await UserAsync(admin, id)).GetProperty("disabled").GetBoolean();

    private static async Task<string?> RoleOfAsync(TestClient admin, string id) =>
        (await UserAsync(admin, id)).GetProperty("role").GetString();

    private static async Task<System.Text.Json.JsonElement> UserAsync(TestClient admin, string id) =>
        (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray().Single(u => u.GetProperty("id").GetString() == id);

    private static async Task<int> FailedStepUpsAsync(TestClient admin) =>
        (await (await admin.GetAsync("/api/admin/activity?action=auth.reauth_failed")).JsonAsync()).GetProperty("total").GetInt32();

    [Fact]
    public async Task The_own_password_is_still_changed_under_my_account_with_the_current_one()
    {
        var first = await server.AdminAsync();
        var (self, id) = await server.UserAsync(first, "stepself", "admin", Password);
        Assert.Equal("user.self_password", await (await self.PostAsync($"/api/admin/users/{id}/password", new { newPassword = "another-password-12", reauth = new { password = Password } })).CodeAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await self.PostAsync("/api/account/password", new { currentPassword = Password, newPassword = "another-password-12" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await self.GetAsync("/api/auth/me")).StatusCode);
    }

    private async Task<byte[]> EnableTotpAsync(TestClient client, string password)
    {
        var setup = await (await client.PostAsync("/api/account/2fa/totp/setup")).JsonAsync();
        var secret = Base32.Decode(setup.GetProperty("secret").GetString()!);
        // One step before the current one: the tests then use the current and the next step without a replay
        using var frozen = server.Clock.Freeze();
        var step = Totp.Step(server.Clock.GetUtcNow());
        var enabled = await client.PostAsync("/api/account/2fa/totp/enable", new { code = Totp.Compute(secret, step - 1), currentPassword = password });
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        return secret;
    }

    private static async Task<bool> TwoFactorOnAsync(TestClient admin, string id)
    {
        var users = (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray();
        return users.Single(u => u.GetProperty("id").GetString() == id).GetProperty("twoFactorEnabled").GetBoolean();
    }

    private static async Task<List<string>> UsernamesAsync(TestClient admin) =>
        (await (await admin.GetAsync("/api/admin/users")).JsonAsync()).EnumerateArray().Select(u => u.GetProperty("username").GetString()!).ToList();
}
