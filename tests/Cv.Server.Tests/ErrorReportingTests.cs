using System.Collections.Concurrent;
using System.Net;
using Cv.Server.Errors;
using Cv.Server.Tests.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cv.Server.Tests;

/// <summary>One log line as the server wrote it.</summary>
public sealed record CapturedLog(LogLevel Level, string Category, string Message, Exception? Exception);

/// <summary>A log provider that keeps every line in memory, so a test can look at what the server logged.</summary>
public sealed class LogCapture : ILoggerProvider
{
    private readonly ConcurrentQueue<CapturedLog> _entries = new();

    public IReadOnlyList<CapturedLog> Entries => [.. _entries];

    public ILogger CreateLogger(string categoryName) => new Capturing(categoryName, _entries);

    public void Dispose()
    {
    }

    private sealed class Capturing(string category, ConcurrentQueue<CapturedLog> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            sink.Enqueue(new CapturedLog(logLevel, category, formatter(state, exception), exception));
    }
}

/// <summary>A test-only endpoint that fails the way a bug does: an exception nobody planned for, with an inner cause.</summary>
[Route("api/test-boom")]
public sealed class BoomController : ControllerBase
{
    [HttpGet]
    [AllowAnonymous]
    public IActionResult Get() => throw new InvalidOperationException("boom raw-detail", new IOException("inner cause"));
}

/// <summary>The normal test server plus the capturing log provider and the failing endpoint.</summary>
public sealed class ErrorReportingFixture : ServerFixture
{
    public LogCapture Logs { get; } = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ILoggerProvider>(Logs);
        services.AddControllers().AddApplicationPart(typeof(BoomController).Assembly);
    }
}

/// <summary>
/// An unexpected error: the answer carries a fixed text and a traceId, and the log line of the exception carries exactly that id; the raw text
/// (type and message, never a stack trace) is in the answer for signed-in admins only.
/// </summary>
public sealed class ErrorReportingTests(ErrorReportingFixture server) : IClassFixture<ErrorReportingFixture>
{
    private static async Task<(string? TraceId, string Raw)> BoomAsync(TestClient client)
    {
        var response = await client.GetAsync("/api/test-boom");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var problem = await response.JsonAsync();
        Assert.Equal("server.error", problem.GetProperty("code").GetString());
        Assert.Equal("An unexpected error occurred on the server.", problem.GetProperty("detail").GetString());
        return (problem.GetProperty("traceId").GetString(), problem.GetRawText());
    }

    [Fact]
    public async Task The_500_log_line_names_the_same_id_the_answer_carries_as_traceId_and_keeps_the_stack_trace()
    {
        var (traceId, _) = await BoomAsync(server.Client());

        Assert.False(string.IsNullOrWhiteSpace(traceId));
        var line = Assert.Single(server.Logs.Entries, e => e.Level == LogLevel.Error && e.Message.Contains("Unerwarteter Fehler bei GET /api/test-boom", StringComparison.Ordinal)
            && e.Message.Contains(traceId!, StringComparison.Ordinal));
        Assert.Contains($"(Fehler-ID {traceId})", line.Message, StringComparison.Ordinal);
        // The stack trace and the raw text stay in the log
        Assert.IsType<InvalidOperationException>(line.Exception);
        Assert.Contains("BoomController", line.Exception!.StackTrace, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_a_signed_in_admin_gets_the_raw_text_and_never_a_stack_trace()
    {
        var admin = await server.AdminAsync();
        var person = await server.PersonAsync();

        var (_, anonymous) = await BoomAsync(server.Client());
        var (_, normal) = await BoomAsync(person);
        var (_, privileged) = await BoomAsync(admin);

        foreach (var body in new[] { anonymous, normal })
        {
            Assert.DoesNotContain("technical", body, StringComparison.Ordinal);
            Assert.DoesNotContain("raw-detail", body, StringComparison.Ordinal);
            Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);
        }
        using var parsed = System.Text.Json.JsonDocument.Parse(privileged);
        var technical = parsed.RootElement.GetProperty("technical").GetString()!;
        Assert.Equal("System.InvalidOperationException: boom raw-detail -> System.IO.IOException: inner cause", technical);
        Assert.DoesNotContain("   at ", privileged, StringComparison.Ordinal);
        Assert.DoesNotContain("BoomController", privileged, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_error_the_app_names_itself_never_carries_the_raw_text_field_even_for_an_admin()
    {
        var admin = await server.AdminAsync();

        var response = await admin.GetAsync("/api/nothing-here");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.False((await response.JsonAsync()).TryGetProperty("technical", out _));
    }

    [Fact]
    public void The_raw_text_is_cut_to_a_fixed_length()
    {
        var text = ApiProblem.DescribeException(new InvalidOperationException(new string('x', 5000)));

        Assert.True(text.Length <= 2003);
        Assert.EndsWith("...", text, StringComparison.Ordinal);
    }
}

/// <summary>The Windows program (real Kestrel, desktop mode): a file log of the server part, and the raw text for its admin too.</summary>
[Collection(nameof(DesktopCollection))]
public sealed class DesktopServerLogTests
{
    private const string AdminPassword = "admin-password-123";

    [Fact]
    public async Task Warnings_and_errors_of_the_server_land_in_logs_server_log_with_the_id_the_user_saw()
    {
        await using var desktop = await DesktopInstance.StartAsync();
        // The same unexpected failure as above, on an endpoint added to the running program
        ((IEndpointRouteBuilder)desktop.App).MapGet("/api/test-boom", (Func<IResult>)(() => throw new InvalidOperationException("boom raw-detail"))).AllowAnonymous();
        var anonymous = desktop.Client();

        var response = await anonymous.GetAsync("/api/test-boom");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var problem = await response.JsonAsync();
        var traceId = problem.GetProperty("traceId").GetString()!;
        Assert.False(problem.TryGetProperty("technical", out _));
        var file = Path.Combine(desktop.DataDir, "logs", "server.log");
        var content = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        var line = Assert.Single(content.Split('\n'), l => l.Contains("Unerwarteter Fehler bei GET /api/test-boom", StringComparison.Ordinal));
        Assert.Contains($"(Fehler-ID {traceId})", line, StringComparison.Ordinal);
        Assert.Contains(" FEHLER ", line, StringComparison.Ordinal);
        // The exception with its stack trace follows the line; the log of the program itself (information) is not in this file
        Assert.Contains("System.InvalidOperationException: boom raw-detail", content, StringComparison.Ordinal);
        Assert.DoesNotContain("startet (", content, StringComparison.Ordinal);

        // Several accounts exist in the program too: the raw text is for the admin account only
        Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsync("/api/setup/desktop", new { adminPassword = AdminPassword, username = "anna", displayName = "Anna Muster", password = "person-password-123" })).StatusCode);
        var person = desktop.Continue(anonymous);
        var admin = desktop.Client();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/auth/login", new { username = "Administrator", password = AdminPassword })).StatusCode);
        var asPerson = await (await person.GetAsync("/api/test-boom")).JsonAsync();
        var asAdmin = await (await admin.GetAsync("/api/test-boom")).JsonAsync();
        Assert.False(asPerson.TryGetProperty("technical", out _));
        Assert.Equal("System.InvalidOperationException: boom raw-detail", asAdmin.GetProperty("technical").GetString());
    }
}

public sealed class ServerLogFileProviderTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cv-server-tests", Guid.NewGuid().ToString("N"));

    private string LogFile => Path.Combine(_folder, "logs", "server.log");

    [Fact]
    public void Only_warnings_and_errors_are_written_with_the_exception_text()
    {
        using var provider = new ServerLogFileProvider(LogFile);
        var logger = provider.CreateLogger("Cv.Test");

        logger.LogInformation("nur Information");
        logger.LogWarning("eine Warnung");
        logger.LogError(new InvalidOperationException("kaputt"), "ein Fehler");

        var text = File.ReadAllText(LogFile);
        Assert.DoesNotContain("nur Information", text, StringComparison.Ordinal);
        Assert.Contains(" WARN  Cv.Test: eine Warnung", text, StringComparison.Ordinal);
        Assert.Contains(" FEHLER Cv.Test: ein Fehler", text, StringComparison.Ordinal);
        Assert.Contains("System.InvalidOperationException: kaputt", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_file_rolls_over_at_the_size_limit_and_keeps_one_old_copy()
    {
        using var provider = new ServerLogFileProvider(LogFile, maxBytes: 200);
        var logger = provider.CreateLogger("Cv.Test");

        for (var i = 0; i < 10; i++) logger.LogWarning("Zeile {Number} mit etwas Text, damit die Datei wächst", i);

        Assert.True(File.Exists(LogFile + ".1"));
        Assert.True(new FileInfo(LogFile).Length < 400);
        Assert.Contains("Zeile 9", File.ReadAllText(LogFile), StringComparison.Ordinal);
        Assert.False(File.Exists(LogFile + ".2"));
    }

    [Fact]
    public void A_rollover_that_fails_does_not_drop_the_line()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
        File.WriteAllText(LogFile, new string('x', 300) + Environment.NewLine);
        // The old copy is held open without sharing, as an editor could: the move onto it fails on Windows
        using var held = new FileStream(LogFile + ".1", FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        using var provider = new ServerLogFileProvider(LogFile, maxBytes: 200);

        provider.CreateLogger("Cv.Test").LogWarning("trotzdem geschrieben");

        Assert.Contains("trotzdem geschrieben", File.ReadAllText(LogFile), StringComparison.Ordinal);
    }

    [Fact]
    public void A_log_that_cannot_be_written_never_throws()
    {
        Directory.CreateDirectory(_folder);
        // The "logs" folder is a file: every write fails
        File.WriteAllText(Path.Combine(_folder, "logs"), "in the way");
        using var provider = new ServerLogFileProvider(LogFile);

        var exception = Record.Exception(() => provider.CreateLogger("Cv.Test").LogError("geht nicht"));

        Assert.Null(exception);
    }

    public void Dispose() => TestFiles.DeleteDirectory(_folder);
}
