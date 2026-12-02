using Cv.Server.Auth;
using Cv.Server.Backups;
using Cv.Server.Configuration;
using Cv.Server.Data;
using Cv.Server.Errors;
using Cv.Server.Security;
using Cv.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;

namespace Cv.Server;

/// <summary>
/// The server as one reusable app: its own Program.cs (Docker, development) and the Windows program (in-process) build exactly the same
/// app from here. <see cref="Build"/> also prepares the database (integrity check, WAL, migrations) - the caller only runs the app.
/// </summary>
public static class ServerApp
{
    /// <summary>
    /// How long the host waits for the hosted services to stop - the backup before shutdown runs in that time. Set explicitly instead of relying on the
    /// default: the container's stop timeout (40 seconds in docker-compose.yml and in the Unraid template) must stay above this value, or Docker kills the
    /// app in the middle of the backup.
    /// </summary>
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The default cap of a request body: 1 MB. The largest ordinary JSON body (a saved application) stays far below it.</summary>
    public const long MaxRequestBodyBytes = 1024 * 1024;

    public static WebApplication Build(ServerAppOptions options, string[]? args = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args ?? [],
            // The same name for every host, so nothing depends on which exe started the server
            ApplicationName = typeof(ServerApp).Assembly.GetName().Name,
        });
        if (options.Urls.Length > 0) builder.WebHost.UseUrls(options.Urls);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            // No "Server: Kestrel" header: nothing to tell a scanner
            kestrel.AddServerHeader = false;
            // Every request body is capped, anonymous ones (sign-in, setup) included; endpoints that really take more (uploads, the JSON import)
            // raise the cap for themselves with [RequestSizeLimit]
            kestrel.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
        });

        var settings = ServerSettings.Resolve(options, builder.Configuration, builder.Environment);
        AddServices(builder, settings, options);

        var app = builder.Build();
        LogStart(app, settings);
        PrepareData(app, settings);
        ConfigurePipeline(app, settings);
        return app;
    }

    /// <summary>
    /// Outside development the framework's per-request Information entries (and the health check every 30 s) would bury the one-time setup
    /// code in the container log, so these categories default to Warning. An operator's own setting for the same category (env var
    /// <c>Logging__LogLevel__Microsoft.AspNetCore</c>, argument, any config source) wins: a code filter would otherwise override it.
    /// The same holds for a setting on any dot-separated prefix of the category (<c>Microsoft</c> for <c>Microsoft.AspNetCore</c>;
    /// <c>System.Net.Http</c>, <c>System.Net</c>, <c>System</c> for the HttpClient category), because our longer-category filter would be
    /// the more specific rule and beat it. <c>Default</c> does not count: it is less specific than our rule on purpose.
    /// The own authentication handler counts as framework here: its base class writes "was challenged" / "was not authenticated" at
    /// Information for every request without a valid session, and such requests have no rate limit.
    /// </summary>
    private static void QuietFrameworkLogs(WebApplicationBuilder builder)
    {
        foreach (var category in new[] { "Microsoft.AspNetCore", "System.Net.Http.HttpClient", typeof(Auth.CvAuthenticationHandler).FullName! })
        {
            if (!HasOperatorLogLevel(builder.Configuration, category)) builder.Logging.AddFilter(category, LogLevel.Warning);
        }
    }

    private static bool HasOperatorLogLevel(IConfiguration configuration, string category)
    {
        for (var name = category; ; name = name[..name.LastIndexOf('.')])
        {
            if (!string.IsNullOrEmpty(configuration[$"Logging:LogLevel:{name}"])) return true;
            if (!name.Contains('.')) return false;
        }
    }

    private static void AddServices(WebApplicationBuilder builder, ServerSettings settings, ServerAppOptions options)
    {
        var services = builder.Services;
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Migrations", LogLevel.Warning);
        if (!builder.Environment.IsDevelopment()) QuietFrameworkLogs(builder);
        // The Windows program has no console: warnings and errors of the server (with the "Fehler-ID" of every unexpected error) go to a file
        if (settings.IsDesktop) builder.Logging.AddProvider(new ServerLogFileProvider(Path.Combine(settings.DataDirectory, "logs", "server.log")));

        services.Configure<HostOptions>(host => host.ShutdownTimeout = ShutdownTimeout);
        services.AddSingleton(settings);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<AppVersion>();
        services.AddSingleton<SigningKeyStore>();
        services.AddSingleton<TokenService>();
        services.AddSingleton<LoginChallengeStore>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<SetupToken>();
        services.AddSingleton<EmergencyToken>();
        services.AddSingleton<Documents.TypstRenderer>();
        services.AddSingleton<Documents.DocxRenderer>();
        services.AddSingleton<AccountAttemptLimiter>();
        services.AddSingleton<RejectedRequestLog>();
        services.AddSingleton<Storage.DataFiles>();
        services.AddSingleton<BackupService>();
        services.AddSingleton<BackupSettingsStore>();
        services.AddSingleton<RestoreService>();
        services.AddSingleton<MaintenanceGate>();
        services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddScoped<Accounts>();
        services.AddScoped<ActivityLogger>();
        services.AddScoped<SessionService>();
        services.AddScoped<TwoFactorService>();
        services.AddScoped<StepUp>();
        services.AddSingleton<Ai.AiOutboundGuard>();
        services.AddSingleton<Ai.AiUsageLimiter>();
        services.AddSingleton<Documents.RenderGate>();
        services.AddHttpClient<Ai.IAiClient, Ai.AiClient>(c =>
        {
            c.Timeout = TimeSpan.FromSeconds(60);
        }).ConfigurePrimaryHttpMessageHandler(sp => sp.GetRequiredService<Ai.AiOutboundGuard>().CreateHandler());
        services.AddHttpClient("updates", c =>
        {
            c.Timeout = TimeSpan.FromSeconds(20);
        });
        services.AddSingleton<Updates.IUpdateChannelSetting>(sp => sp.GetRequiredService<SettingsService>());
        services.AddSingleton<Updates.UpdateService>();
        services.AddSingleton<Updates.UpdateScheduleStore>();
        services.AddSingleton<Updates.IUpdateScheduleSetting>(sp => sp.GetRequiredService<Updates.UpdateScheduleStore>());
        services.AddSingleton<Updates.UpdateInstallCoordinator>();
        // The coordinator also takes part in stopping: an update booked for the close gets its backup there
        services.AddHostedService(sp => sp.GetRequiredService<Updates.UpdateInstallCoordinator>());
        services.AddSingleton<Updates.WhatsNewReader>();
        if (options.UpdateInstaller is { } installer) services.AddSingleton(installer);
        else services.AddSingleton<Updates.IUpdateInstaller, Updates.NoUpdateInstaller>();
        services.AddHostedService<Updates.UpdateCheckWorker>();
        services.AddScoped<Ai.AiService>();
        services.AddHostedService<BackupWorker>();
        services.AddHostedService<SessionCleanupWorker>();

        EnsureWritable(settings.DataDirectory, settings.IsDesktop,
            string.Equals(Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER"), "true", StringComparison.OrdinalIgnoreCase));
        KeyStorage.EnsurePrivateDirectory(settings.KeysDirectory);
        var dataProtection = services.AddDataProtection()
            .SetApplicationName("Cv.Server")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(settings.KeysDirectory, "dataprotection")));
        if (OperatingSystem.IsWindows())
        {
            // Windows (desktop program): the key ring is encrypted with DPAPI for the current Windows user
            dataProtection.ProtectKeysWithDpapi();
        }
        else
        {
            // Linux container: no key encryption is available - the protection is the file permissions (see the start log line, which
            // replaces the framework's generic warning "No XML encryptor configured")
            builder.Logging.AddFilter("Microsoft.AspNetCore.DataProtection.KeyManagement.XmlKeyManager", LogLevel.Error);
        }

        var connectionSetup = new SqliteConnectionSetup();
        services.AddDbContext<AppDbContext>(db =>
        {
            db.UseSqlite(SqliteDatabase.ConnectionString(settings.DatabaseFile));
            db.AddInterceptors(connectionSetup);
        });

        services.AddExceptionHandler<ApiExceptionHandler>();
        services.AddProblemDetails();

        services.AddControllers(mvc =>
            {
                mvc.Filters.Add<ApiExceptionFilter>();
                // Order matters: with both demands the initial password is replaced first, then 2FA is set up
                mvc.Filters.Add<PasswordChangeFilter>();
                mvc.Filters.Add<TwoFactorSetupFilter>();
                mvc.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;
            })
            .ConfigureApiBehaviorOptions(api =>
            {
                // A body that cannot be read at all (broken JSON, wrong types): one field-level answer in our own format
                api.InvalidModelStateResponseFactory = context =>
                {
                    var errors = context.ModelState
                        .Where(e => e.Value?.Errors.Count > 0)
                        .ToDictionary(
                            e => string.IsNullOrEmpty(e.Key) ? "body" : JsonFieldName(e.Key),
                            e => (IReadOnlyList<FieldError>)[new FieldError("validation.invalid_value")]);
                    return new ObjectResult(ApiProblem.Create(context.HttpContext, StatusCodes.Status400BadRequest, "validation.failed",
                        "The request body could not be read.", null, errors))
                    {
                        StatusCode = StatusCodes.Status400BadRequest,
                        ContentTypes = { "application/problem+json" },
                    };
                };
            });
        // MVC's own client errors (415 for a body that is no JSON, a bare NotFound()) in our format with a stable code; replaces the default
        services.Replace(ServiceDescriptor.Singleton<Microsoft.AspNetCore.Mvc.Infrastructure.IClientErrorFactory, ApiClientErrorFactory>());

        services.AddAuthentication(AuthConstants.Scheme)
            .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, CvAuthenticationHandler>(AuthConstants.Scheme, null);
        services.AddSingleton<IAuthorizationHandler, ContentAccessHandler>();
        services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, ContentAccessResultHandler>();
        services.AddAuthorizationBuilder()
            .AddPolicy(AuthConstants.AdminPolicy, policy => policy.RequireAuthenticatedUser().RequireRole(Roles.Admin))
            .AddPolicy(AuthConstants.ContentPolicy, policy => policy.RequireAuthenticatedUser().AddRequirements(new ContentAccessRequirement()))
            // Secure by default: an endpoint without [AllowAnonymous] needs a signed-in user
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddRateLimiter(options => RateLimitPolicies.Configure(options, settings.RateLimits));

        if (settings.TrustedProxies.Count > 0 || settings.TrustedNetworks.Count > 0)
        {
            services.Configure<ForwardedHeadersOptions>(forwarded =>
            {
                forwarded.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                forwarded.KnownProxies.Clear();
                forwarded.KnownIPNetworks.Clear();
                foreach (var proxy in settings.TrustedProxies) forwarded.KnownProxies.Add(proxy);
                foreach (var network in settings.TrustedNetworks) forwarded.KnownIPNetworks.Add(network);
            });
        }

        services.AddOpenApi();
    }

    private static void LogStart(WebApplication app, ServerSettings settings)
    {
        app.Logger.LogInformation("{Product} startet ({Mode}, Kanal {Channel}). Datenordner: {DataDir}, Sicherungen: {BackupDir}.",
            Branding.ProductName, settings.IsDesktop ? "Windows-Programm" : "Server", settings.Channel, settings.DataDirectory, settings.BackupDirectory);
        if (OperatingSystem.IsWindows())
        {
            app.Logger.LogInformation("Schlüssel (Datenschutz-Schlüsselbund und Token-Signatur) in {Keys} sind mit DPAPI für den Windows-Benutzer verschlüsselt.", settings.KeysDirectory);
        }
        else
        {
            app.Logger.LogInformation(
                "Schlüssel (Datenschutz-Schlüsselbund und Token-Signatur) liegen unverschlüsselt in {Keys}. Geschützt sind sie durch die Dateirechte: " +
                "der Ordner ist nur für den Benutzer lesbar, unter dem der Server läuft (Container: PUID/PGID). Den Datenordner deshalb nicht für andere " +
                "Benutzer freigeben. Die allgemeine Framework-Warnung 'No XML encryptor configured' wird aus diesem Grund nicht angezeigt.",
                settings.KeysDirectory);
        }
        if (settings.WebRootPath is null)
        {
            app.Logger.LogInformation("Keine gebaute Oberfläche gefunden - nur die API wird ausgeliefert.");
        }
    }

    private static void PrepareData(WebApplication app, ServerSettings settings)
    {
        // Before the database is opened: a restore that was cut off (crash, power failure) is rolled back first
        RestoreWorkspace.RecoverIfNeeded(settings.DataDirectory, app.Logger);
        SqliteDatabase.Prepare(settings.DatabaseFile, app.Services, app.Logger);
        AdminContentCleanup.RunAsync(app.Services, app.Logger, CancellationToken.None).GetAwaiter().GetResult();
        if (settings.IsDesktop) EndAllSessions(app.Services, app.Logger);
        AnnounceSetupTokenIfNeeded(app.Services, settings);
        app.Services.GetRequiredService<EmergencyToken>().CheckTriggerFile();
        // Created now, so a broken key folder stops the start instead of the first sign-in
        app.Services.GetRequiredService<SigningKeyStore>();
        // Documents are rendered with the shipped fonts only; a package without them would silently print in a fallback font
        var missingFonts = Documents.DocumentFonts.Missing();
        if (missingFonts.Count > 0)
        {
            app.Logger.LogError("Die mitgelieferten Schriften fehlen in {Folder} ({Families}); Dokumente würden in einer Ersatzschrift gedruckt. Das Paket ist unvollständig.",
                Documents.DocumentFonts.Directory, string.Join(", ", missingFonts));
        }
        // Once the last hosted service has stopped (the final backup is made): close pooled connections so SQLite folds the WAL back
        app.Lifetime.ApplicationStopped.Register(Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools);
    }

    /// <summary>
    /// Server mode without an active admin (first start, or every admin turned into a normal account by <see cref="AdminContentCleanup"/>):
    /// the one-time setup code is created and written to the log, on every start until the setup is done. The Windows program needs no code.
    /// </summary>
    internal static void AnnounceSetupTokenIfNeeded(IServiceProvider services, ServerSettings settings)
    {
        if (settings.IsDesktop) return;
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (Accounts.SetupRequiredAsync(db, CancellationToken.None).GetAwaiter().GetResult()) services.GetRequiredService<SetupToken>().EnsureAndAnnounce();
    }

    /// <summary>
    /// Windows program: a sign-in lasts as long as the program runs. Sessions left from the previous run end at start, so a restart always
    /// asks for the password again (and a copied cookie of an earlier run is worthless).
    /// </summary>
    private static void EndAllSessions(IServiceProvider services, ILogger logger)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var ended = db.Sessions.Where(s => s.RevokedAt == null)
            .ExecuteUpdate(s => s.SetProperty(x => x.RevokedAt, now).SetProperty(x => x.RevokedReason, "desktop_start"));
        if (ended > 0) logger.LogInformation("{Count} Anmeldung(en) aus dem letzten Programmlauf beendet.", ended);
    }

    private static void ConfigurePipeline(WebApplication app, ServerSettings settings)
    {
        app.UseExceptionHandler();
        // DNS-rebinding protection first (before the UI files); desktop mode also requires the per-run cookie on every API request
        if (settings.IsDesktop) app.UseDesktopHostGuard(settings, app.Logger);
        else app.UseHostGuard(settings, app.Logger);
        if (settings.TrustedProxies.Count > 0 || settings.TrustedNetworks.Count > 0) app.UseForwardedHeaders();
        app.UseSecurityHeaders();
        app.UseMaintenanceGate();

        StaticFileOptions? files = null;
        if (settings.WebRootPath is not null && Directory.Exists(settings.WebRootPath))
        {
            files = new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(settings.WebRootPath),
                ContentTypeProvider = new FileExtensionContentTypeProvider(),
                OnPrepareResponse = ctx =>
                {
                    // Vite puts content-hashed files into /assets: cache them forever; everything else (index.html) is revalidated
                    ctx.Context.Response.Headers.CacheControl = ctx.Context.Request.Path.StartsWithSegments("/assets")
                        ? "public, max-age=31536000, immutable"
                        : "no-cache";
                },
            };
            // Before authentication: the built UI is public, the API behind it is not
            app.UseStaticFiles(files);
        }

        app.UseCsrfHeaderCheck();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapControllers();

        // Unknown API routes: a problem answer, never the UI's index.html
        app.MapFallback("/api/{**rest}", (HttpContext context) =>
                ApiProblem.WriteAsync(context, StatusCodes.Status404NotFound, "not_found", "There is no API endpoint at this address."))
            .AllowAnonymous();
        if (files is not null)
        {
            // Client-side routes of the React app
            app.MapFallbackToFile("index.html", files).AllowAnonymous();
        }

        if (app.Environment.IsDevelopment()) app.MapOpenApi().AllowAnonymous();

        app.MapGet("/api/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
        app.MapGet("/api/version", (AppVersion version) =>
        {
            var v = version.Current;
            return Results.Ok(new { version = v.Version, @short = v.Short, buildId = v.BuildId, channel = v.Channel });
        }).AllowAnonymous();
    }

    /// <summary>
    /// Makes sure the data folder exists and can be written to, and says what is wrong in plain words when it cannot: the path is a file,
    /// access is denied, or another I/O problem (with the original text). The container hint (PUID/PGID) only appears in server mode inside a container.
    /// </summary>
    internal static void EnsureWritable(string dataDirectory, bool desktop, bool inContainer)
    {
        if (File.Exists(dataDirectory))
        {
            throw new InvalidOperationException(
                $"Der Datenordner '{dataDirectory}' ist eine Datei und kein Ordner. Bitte die Einstellung für den Datenordner (DATA_DIR) prüfen.");
        }
        try
        {
            Directory.CreateDirectory(dataDirectory);
            var probe = Path.Combine(dataDirectory, $".write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new InvalidOperationException(DescribeDataFolderProblem(ex, dataDirectory, desktop, inContainer), ex);
        }
    }

    internal static string DescribeDataFolderProblem(Exception ex, string dataDirectory, bool desktop, bool inContainer)
    {
        if (ex is UnauthorizedAccessException)
        {
            var hint = inContainer && !desktop
                // Operator-facing: the usual cause is a data folder owned by another user (container PUID/PGID, Unraid appdata)
                ? "Der Ordner muss dem Benutzer gehören, unter dem der Server läuft (Docker/Unraid: PUID/PGID, Standard 99/100)."
                : "Bitte die Berechtigungen des Ordners prüfen: der Benutzer, unter dem das Programm läuft, braucht dort Schreibrechte.";
            return $"Kein Schreibzugriff auf den Datenordner '{dataDirectory}'. {hint}";
        }
        return $"Der Datenordner '{dataDirectory}' ist nicht benutzbar: {ex.Message}";
    }

    /// <summary>"$.newPassword" / "NewPassword" -> "newPassword".</summary>
    private static string JsonFieldName(string key)
    {
        var name = key.StartsWith("$.", StringComparison.Ordinal) ? key[2..] : key;
        return name.Length > 0 ? char.ToLowerInvariant(name[0]) + name[1..] : "body";
    }
}
