using System.Net;
using System.Text;
using Cv.Server.Tests.Support;

namespace Cv.Server.Tests;

/// <summary>
/// Answers the framework produces itself (not our code) still carry a stable error code in our problem format, so the UI can say what
/// went wrong instead of a generic status text.
/// </summary>
public sealed class FrameworkClientErrorTests(ServerFixture server) : IClassFixture<ServerFixture>
{
    [Theory]
    [InlineData("application/xml", "<login><username>a</username></login>")]
    [InlineData("text/plain", "username=a")]
    public async Task A_body_that_is_no_json_is_answered_with_415_and_its_own_code(string contentType, string body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login") { Content = new StringContent(body, Encoding.UTF8, contentType) };
        var response = await server.Client().SendAsync(request);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var json = await response.JsonAsync();
        Assert.Equal("request.unsupported_media_type", json.GetProperty("code").GetString());
        Assert.Equal(415, json.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(json.GetProperty("traceId").GetString()));
    }

    [Fact]
    public async Task A_bare_not_found_of_a_controller_carries_the_not_found_code()
    {
        var person = await server.PersonAsync();
        var response = await person.GetAsync($"/api/applications/{Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("not_found", await response.CodeAsync());
    }

    [Fact]
    public async Task A_wrong_method_on_an_existing_address_gets_a_coded_answer()
    {
        // GET on the POST-only sign-in: answered by the API fallback (an endpoint without method restriction), never an empty body
        var response = await server.Client().GetAsync("/api/auth/login");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("not_found", await response.CodeAsync());
    }

    [Fact]
    public async Task Asking_for_xml_still_gets_json_and_no_406()
    {
        var admin = await server.AdminAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        request.Headers.Accept.ParseAdd("application/xml");
        var response = await admin.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }
}
