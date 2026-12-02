using Cv.Server.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cv.Server.Tests;

/// <summary>
/// Outside development the framework's per-request Information logs are off, so the setup code stays visible in the container log;
/// an operator's own setting for the category wins. Built but never started. Same collection as the desktop tests (host creation
/// is watched process-wide).
/// </summary>
[Collection(nameof(DesktopCollection))]
public sealed class ServerLoggingTests
{
    private const string RequestCategory = "Microsoft.AspNetCore.Hosting.Diagnostics";

    [Fact]
    public void Production_defaults_framework_request_logs_to_warning_and_keeps_own_logs()
    {
        WithLoggerFactory([], factory =>
        {
            Assert.False(Enabled(factory, RequestCategory, LogLevel.Information));
            Assert.True(Enabled(factory, RequestCategory, LogLevel.Warning));
            Assert.False(Enabled(factory, "System.Net.Http.HttpClient.updates.LogicalHandler", LogLevel.Information));
            Assert.True(Enabled(factory, "System.Net.Http.HttpClient.updates.LogicalHandler", LogLevel.Warning));
            Assert.True(Enabled(factory, "Cv.Server.Auth.SetupToken", LogLevel.Information));
            Assert.True(Enabled(factory, "Cv.Server", LogLevel.Information));
            Assert.True(Enabled(factory, "Microsoft.Hosting.Lifetime", LogLevel.Information));
        });
    }

    /// <summary>
    /// The base class of the own authentication handler writes "was challenged" / "was not authenticated" at Information for every
    /// request without a valid session; anonymous requests have no rate limit, so these lines could bury the setup code just as well.
    /// </summary>
    [Fact]
    public void Production_defaults_the_per_request_lines_of_the_authentication_handler_to_warning()
    {
        WithLoggerFactory([], factory =>
        {
            Assert.False(Enabled(factory, AuthHandlerCategory, LogLevel.Information));
            Assert.True(Enabled(factory, AuthHandlerCategory, LogLevel.Warning));
        });
        WithLoggerFactory(["--Logging:LogLevel:Cv.Server=Information"], factory =>
            Assert.True(Enabled(factory, AuthHandlerCategory, LogLevel.Information)));
    }

    private const string AuthHandlerCategory = "Cv.Server.Auth.CvAuthenticationHandler";

    [Fact]
    public void Operator_setting_for_the_category_turns_the_request_log_back_on()
    {
        WithLoggerFactory(["--Logging:LogLevel:Microsoft.AspNetCore=Information"], factory =>
            Assert.True(Enabled(factory, RequestCategory, LogLevel.Information)));
    }

    [Fact]
    public void Operator_setting_for_a_prefix_of_the_category_also_wins()
    {
        WithLoggerFactory(["--Logging:LogLevel:Microsoft=Information"], factory =>
            Assert.True(Enabled(factory, RequestCategory, LogLevel.Information)));
        WithLoggerFactory(["--Logging:LogLevel:System=Debug"], factory =>
            Assert.True(Enabled(factory, "System.Net.Http.HttpClient.updates.LogicalHandler", LogLevel.Debug)));
    }

    [Fact]
    public void Operator_default_level_does_not_override_the_quiet_framework_categories()
    {
        WithLoggerFactory(["--Logging:LogLevel:Default=Information"], factory =>
            Assert.False(Enabled(factory, RequestCategory, LogLevel.Information)));
    }

    private static bool Enabled(ILoggerFactory factory, string category, LogLevel level) => factory.CreateLogger(category).IsEnabled(level);

    private static void WithLoggerFactory(string[] extraArgs, Action<ILoggerFactory> check)
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "cv-server-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var app = ServerApp.Build(new ServerAppOptions
            {
                Mode = HostMode.Server,
                DataDirectory = dataDir,
                BackupDirectory = Path.Combine(dataDir, "backups"),
                Channel = "dev",
            }, ["--environment", "Production", "--Backups:Automatic=false", .. extraArgs]);
            try
            {
                check(app.Services.GetRequiredService<ILoggerFactory>());
            }
            finally
            {
                app.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            TestFiles.DeleteDirectory(dataDir);
        }
    }
}
