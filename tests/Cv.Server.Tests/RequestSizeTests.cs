using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Cv.Server.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Cv.Server.Tests;

/// <summary>
/// The 1 MB cap of every request body (Kestrel's own limit, so it runs on a real loopback server like the Windows program, not on the test
/// server, which does not enforce it) and the endpoints that raise it for themselves.
/// </summary>
[Collection(nameof(DesktopCollection))]
public sealed class RequestSizeTests
{
    private const string AdminPassword = "admin-password-123";
    private const string PersonPassword = "person-password-123";

    private static async Task<TestClient> PersonAsync(DesktopInstance desktop)
    {
        var client = desktop.Client();
        var setup = await client.PostAsync("/api/setup/desktop", new { adminPassword = AdminPassword, username = "anna", displayName = "Anna Muster", password = PersonPassword });
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        return client;
    }

    /// <summary>
    /// Sends a JSON body that is over the cap with <c>Expect: 100-continue</c>. Kestrel sees the Content-Length is too large and answers 413 before
    /// the client has written the body, so the answer always arrives (without it the server could close the connection while the client is still
    /// writing, and the client would see a reset instead of the 413).
    /// </summary>
    private static Task<HttpResponseMessage> SendOversizedAsync(TestClient client, HttpMethod method, string path, object body)
    {
        var request = new HttpRequestMessage(method, path) { Content = System.Net.Http.Json.JsonContent.Create(body) };
        request.Headers.ExpectContinue = true;
        return client.SendAsync(request);
    }

    private static object ApplicationBody(string jobDescription, string notes) => new
    {
        jobTitle = "Senior Fullstack Engineer",
        company = "Acme Technologies GmbH",
        status = "draft",
        jobDescription,
        notes,
    };

    [Fact]
    public async Task The_default_cap_is_one_megabyte()
    {
        Assert.Equal(1024 * 1024, ServerApp.MaxRequestBodyBytes);
        await using var desktop = await DesktopInstance.StartAsync();

        var server = desktop.App.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions>>().Value;

        Assert.Equal(ServerApp.MaxRequestBodyBytes, server.Limits.MaxRequestBodySize);
    }

    [Fact]
    public async Task A_body_of_two_megabytes_to_the_anonymous_sign_in_is_refused_with_a_problem_answer()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        var client = desktop.Client();
        var body = new { username = "anna", password = new string('x', 2 * 1024 * 1024) };

        var response = await SendOversizedAsync(client, HttpMethod.Post, "/api/auth/login", body);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.JsonAsync();
        Assert.Equal(413, problem.GetProperty("status").GetInt32());
        Assert.Equal("request.invalid", problem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task A_body_just_below_the_cap_still_reaches_the_endpoint()
    {
        await using var desktop = await DesktopInstance.StartAsync();

        var response = await desktop.Client().PostAsync("/api/auth/login", new { username = "anna", password = new string('x', 900 * 1024) });

        // Read and judged by the endpoint (wrong sign-in or invalid field), not cut off by the cap
        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task The_largest_valid_application_is_still_accepted()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        var person = await PersonAsync(desktop);
        // The longest allowed texts, in characters that JSON writes as six-byte escapes (the worst case for the body size)
        var body = ApplicationBody(new string('ä', 32768), new string('ö', 16384));
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(body).Length > 280_000);

        var created = await person.PostAsync("/api/applications", body);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.JsonAsync()).GetProperty("id").GetString();
        var updated = await person.PutAsync($"/api/applications/{id}", body);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
    }

    [Fact]
    public async Task Saving_an_application_may_exceed_the_default_cap_but_not_its_own_limit()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        var person = await PersonAsync(desktop);

        // 1.5 MB: past the default cap, inside the endpoint's own limit - read, then refused by the field rules
        var over = await person.PostAsync("/api/applications", ApplicationBody("x", new string('x', 1_500_000)));
        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
        Assert.Equal("validation.failed", await over.CodeAsync());

        // 2.5 MB: past the endpoint's own limit
        var way = await SendOversizedAsync(person, HttpMethod.Post, "/api/applications", ApplicationBody("x", new string('x', 2_500_000)));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, way.StatusCode);
    }

    [Fact]
    public async Task The_endpoints_with_their_own_limit_keep_it_in_both_directions()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        var person = await PersonAsync(desktop);

        // JSON import: 5 MB of its own, so 1.2 MB is read (and judged by the import rules)
        var import = await person.PostAsync("/api/profile/json-resume/import", new { basics = new { name = "A B", summary = new string('x', 1_200_000) } });
        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, import.StatusCode);

        // The preview options allow 2 KB: smaller than the default
        var small = await SendOversizedAsync(person, HttpMethod.Put, "/api/profile/preview-options", new { font = new string('x', 5000) });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, small.StatusCode);
    }

    [Fact]
    public async Task A_backup_upload_is_not_cut_off_by_the_default_cap()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        await PersonAsync(desktop);
        var admin = desktop.Client();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/auth/login", new { username = "Administrator", password = AdminPassword })).StatusCode);
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[2 * 1024 * 1024]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "backup.zip");
        form.Add(new StringContent(AdminPassword), "password");

        var response = await admin.SendAsync(new HttpRequestMessage(HttpMethod.Post, "/api/admin/backups/upload") { Content = form });

        // 2 MB of zeros is no backup: the upload code looked at it and said so itself
        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.StartsWith("backup.", (await response.CodeAsync()) ?? "", StringComparison.Ordinal);
    }
}
