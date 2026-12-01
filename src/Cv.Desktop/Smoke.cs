using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cv.Desktop.Hosting;
using Cv.Server.Auth;
using Cv.Server.Configuration;
using Cv.Server.Security;
using Microsoft.Web.WebView2.Core;

namespace Cv.Desktop;

/// <summary>
/// <c>--smoke</c>: the program's self test for CI, without a window. Starts the server exactly as the program does (desktop mode, a free
/// loopback port, a temporary data folder), checks <c>/api/health</c>, <c>/api/version</c>, that the desktop cookie is what opens the API
/// (and a missing or wrong one does not), that the UI is served when it is bundled, and that the server stops gracefully. It also does what
/// a person does first: sets the program up (<c>/api/setup/desktop</c>, which signs in), saves a profile and asks for the PDF preview - the
/// answer must be a PDF, and the content security policy of the pages must let a frame show the <c>blob:</c> document the preview is
/// displayed from (<c>frame-src 'self' blob:</c>). Prints one line per check and the result; exit code 0 = everything passed, 1 = something failed.
/// </summary>
internal static class Smoke
{
    public static async Task<int> RunAsync()
    {
        Native.AttachToParentConsole();
        var failures = 0;
        void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "OK      " : "FEHLER  ") + what);
            if (!ok) failures++;
        }

        var dataDirectory = Path.Combine(Path.GetTempPath(), $"{Branding.ProductName}-smoke-{Guid.NewGuid():N}");
        Console.WriteLine($"{Branding.ProductName} {DesktopVersion.Readable("release")} - Smoke-Test (temporäre Daten: {dataDirectory})");
        DesktopServer? server = null;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(150));
            DesktopLog.Init(Path.Combine(dataDirectory, "logs"));
            server = await DesktopServer.StartAsync(new DesktopServerOptions(dataDirectory, "release", Development: false), timeout.Token);
            Check(true, $"Server gestartet auf {server.BaseUri}");

            using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, UseCookies = false }) { BaseAddress = server.BaseUri, Timeout = TimeSpan.FromSeconds(60) };

            using (var health = await http.GetAsync("api/health", timeout.Token))
            {
                var body = await health.Content.ReadAsStringAsync(timeout.Token);
                Check(health.StatusCode == HttpStatusCode.OK && StringProperty(body, "status") == "ok", $"/api/health antwortet {(int)health.StatusCode}: {body}");
            }

            var programCookie = $"{AuthConstants.DesktopCookie}={server.Token}";
            using (var version = await Get(http, "api/version", programCookie, timeout.Token))
            {
                var body = await version.Content.ReadAsStringAsync(timeout.Token);
                var shown = StringProperty(body, "version");
                Check(version.StatusCode == HttpStatusCode.OK && !string.IsNullOrWhiteSpace(shown), $"/api/version antwortet {(int)version.StatusCode}: {shown}");
            }

            // Without the program's cookie the API answers nothing, not even the public parts
            using (var anonymous = await http.GetAsync("api/bootstrap", timeout.Token))
            {
                Check(anonymous.StatusCode == HttpStatusCode.Forbidden, $"/api/bootstrap ohne Cookie: {(int)anonymous.StatusCode} (erwartet 403)");
            }

            using (var wrong = await Get(http, "api/bootstrap", $"{AuthConstants.DesktopCookie}={new string('0', 64)}", timeout.Token))
            {
                Check(wrong.StatusCode == HttpStatusCode.Forbidden, $"/api/bootstrap mit falschem Cookie: {(int)wrong.StatusCode} (erwartet 403)");
            }

            using (var bootstrap = await Get(http, "api/bootstrap", programCookie, timeout.Token))
            {
                Check(bootstrap.StatusCode == HttpStatusCode.OK, $"/api/bootstrap mit dem Programm-Cookie: {(int)bootstrap.StatusCode} (erwartet 200)");
                Check(AllowsBlobFrames(bootstrap), $"Content-Security-Policy der API-Antworten enthält frame-src 'self' blob: {Policy(bootstrap)}");
            }

            // The cookie only opens the door: who someone is, the sign-in decides
            using (var me = await Get(http, "api/auth/me", programCookie, timeout.Token))
            {
                Check(me.StatusCode == HttpStatusCode.Unauthorized, $"/api/auth/me mit dem Programm-Cookie, ohne Anmeldung: {(int)me.StatusCode} (erwartet 401)");
            }

            // The first steps of a person: set the program up (the answer signs in), save a profile, ask for the preview
            var password = $"Smoke-{Guid.NewGuid():N}";
            string? signedIn = null;
            using (var setup = await Send(http, HttpMethod.Post, "api/setup/desktop", programCookie,
                new { adminPassword = $"Admin-{Guid.NewGuid():N}", username = "smoke", displayName = "Smoke Test", password }, timeout.Token))
            {
                // Without the sign-in the next steps cannot work; they are skipped (the check below already fails the run)
                if (setup.StatusCode == HttpStatusCode.OK) signedIn = CookieHeader(programCookie, setup);
                Check(setup.StatusCode == HttpStatusCode.OK, $"/api/setup/desktop richtet das Programm ein und meldet an: {(int)setup.StatusCode} (erwartet 200)");
            }

            if (signedIn is not null)
            {
                using (var profile = await Send(http, HttpMethod.Put, "api/profile", signedIn,
                    new { firstName = "Erika", lastName = "Musterfrau", professionalTitle = "Beispielberufsbezeichnung", email = "erika@example.com" }, timeout.Token))
                {
                    Check(profile.StatusCode == HttpStatusCode.OK, $"/api/profile speichert das Profil: {(int)profile.StatusCode} (erwartet 200)");
                }

                using (var preview = await Send(http, HttpMethod.Post, "api/profile/preview/pdf", signedIn, new { }, timeout.Token))
                {
                    var pdf = await preview.Content.ReadAsByteArrayAsync(timeout.Token);
                    var type = preview.Content.Headers.ContentType?.MediaType;
                    var isPdf = pdf.Length > 4 && pdf[0] == (byte)'%' && pdf[1] == (byte)'P' && pdf[2] == (byte)'D' && pdf[3] == (byte)'F';
                    Check(preview.StatusCode == HttpStatusCode.OK && type == "application/pdf" && isPdf,
                        $"/api/profile/preview/pdf antwortet {(int)preview.StatusCode} {type}, {pdf.Length} Bytes{(isPdf ? ", beginnt mit %PDF" : ", ist kein PDF")}");
                    Check(AllowsBlobFrames(preview), $"Content-Security-Policy der Vorschau-Antwort enthält frame-src 'self' blob: {Policy(preview)}");
                }
            }

            var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html");
            if (File.Exists(webRoot))
            {
                using var ui = await http.GetAsync("", timeout.Token);
                var type = ui.Content.Headers.ContentType?.MediaType;
                Check(ui.StatusCode == HttpStatusCode.OK && type == "text/html", $"Oberfläche wird ausgeliefert: {(int)ui.StatusCode} {type}");
                // The page that shows the preview in a frame: its policy decides whether the blob: document may load
                Check(AllowsBlobFrames(ui), $"Content-Security-Policy der Oberfläche enthält frame-src 'self' blob: {Policy(ui)}");
            }
            else
            {
                Console.WriteLine("HINWEIS  Keine gebaute Oberfläche im Programmordner (wwwroot) - die Auslieferung wurde nicht geprüft.");
            }

            try
            {
                Console.WriteLine($"INFO     WebView2 Runtime {CoreWebView2Environment.GetAvailableBrowserVersionString()}");
            }
            catch (WebView2RuntimeNotFoundException)
            {
                Console.WriteLine("HINWEIS  Die WebView2 Runtime ist auf diesem PC nicht installiert (das Fenster würde das melden).");
            }

            await server.StopAsync();
            server = null;
            Check(true, "Server sauber beendet");
        }
        catch (Exception ex)
        {
            Check(false, $"Smoke-Test abgebrochen: {ex.GetType().Name}: {ex.Message}");
            if (server is not null)
            {
                try { await server.StopAsync(); }
                catch (Exception stopEx) { Console.WriteLine($"HINWEIS  Beenden danach: {stopEx.Message}"); }
            }
        }
        finally
        {
            TryDelete(dataDirectory);
        }

        Console.WriteLine(failures == 0 ? "Smoke-Test bestanden." : $"Smoke-Test FEHLGESCHLAGEN ({failures} Fehler).");
        return failures == 0 ? 0 : 1;
    }

    private static Task<HttpResponseMessage> Get(HttpClient http, string path, string cookie, CancellationToken ct)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", cookie);
        return http.SendAsync(request, ct);
    }

    /// <summary>A request with a JSON body: the program's cookie (and the sign-in), and the header every state-changing request of the API needs.</summary>
    private static Task<HttpResponseMessage> Send(HttpClient http, HttpMethod method, string path, string cookie, object body, CancellationToken ct)
    {
        var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Cookie", cookie);
        request.Headers.Add(SecurityMiddleware.CsrfHeader, "1");
        return http.SendAsync(request, ct);
    }

    /// <summary>The program's cookie plus the cookies the answer sets (the session of the sign-in); the client keeps no cookies itself.</summary>
    private static string CookieHeader(string programCookie, HttpResponseMessage response)
    {
        var set = response.Headers.TryGetValues("Set-Cookie", out var values) ? values.Select(value => value.Split(';', 2)[0]) : [];
        return string.Join("; ", set.Prepend(programCookie));
    }

    private static string Policy(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Content-Security-Policy", out var values) ? string.Join(" | ", values) : "(keine)";

    private static bool AllowsBlobFrames(HttpResponseMessage response) => Policy(response).Contains("frame-src 'self' blob:", StringComparison.Ordinal);

    private static string? StringProperty(string json, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void TryDelete(string directory)
    {
        // The database may still be released a moment after the server stopped
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(300);
            }
        }
        Console.WriteLine($"HINWEIS  Der temporäre Ordner konnte nicht gelöscht werden: {directory}");
    }
}
