using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Cv.Server.Configuration;
using Cv.Server.Data;
using Cv.Server.Errors;

namespace Cv.Server.Security;

/// <summary>
/// A second brake next to the per-IP limits: wrong passwords and codes per account and client network (default 20 per 15 minutes). Only
/// failures count, and the budget belongs to the pair account + network, so a stranger guessing at somebody else's account uses up their
/// own budget and never locks the real owner out. Sign-in, 2FA, step-up, password change and enabling 2FA share one budget, so spreading
/// guesses over several endpoints gains nothing. A reached limit is logged in German.
/// <para>
/// Exception: while an account still has an initial password an admin set (<c>User.MustChangePassword</c>), its budget belongs to the
/// account alone, whatever network the attempts come from. The initial password may be short (6 characters) and the owner has not chosen
/// a password yet, so there is no owner to protect from a lockout, while an attacker with many networks would otherwise get the full
/// budget once per network. The two kinds of budget have separate keys, so failures do not carry over when an admin sets an initial
/// password or the person replaces it. An admin handing out an initial password also clears the account's failures (<see cref="Reset"/>),
/// so an attacker cannot keep a new account locked against the password the admin just gave out.
/// </para>
/// </summary>
public sealed class AccountAttemptLimiter : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter;
    private readonly RateLimitSettings _limits;
    private readonly ILogger<AccountAttemptLimiter> _logger;

    /// <summary>How many partitions the lockout log remembers at most.</summary>
    public const int MaxLoggedPartitions = 1024;

    private enum LogDecision { Line, Summary, Skip }

    private readonly TimeProvider _time;
    private readonly Lock _logGate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastLogged = new(StringComparer.Ordinal);
    private DateTimeOffset _summaryLoggedAt = DateTimeOffset.MinValue;

    /// <summary>The shortest time between two lockout lines for the same partition: one lock window.</summary>
    private TimeSpan LogInterval => _limits.AccountWindow;

    public AccountAttemptLimiter(ServerSettings settings, ILogger<AccountAttemptLimiter> logger, TimeProvider? time = null)
    {
        _limits = settings.RateLimits;
        _logger = logger;
        _time = time ?? TimeProvider.System;
        _limiter = PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = _limits.AccountAttempts,
            Window = _limits.AccountWindow,
            QueueLimit = 0,
            AutoReplenishment = true,
        }));
    }

    /// <summary>
    /// Throws 429 <c>rate_limited</c> (scope <c>account</c>) when this client's budget for the account is used up (with
    /// <paramref name="initialPassword"/>: the account's own budget). Costs nothing.
    /// </summary>
    /// <param name="initialPassword">The account still has an admin-set initial password: count per account only, from any network.</param>
    public void EnsureAllowed(HttpContext context, string account, bool initialPassword = false)
    {
        // Zero permits only asks whether the window still has room
        using var lease = _limiter.AttemptAcquire(Key(context, account, initialPassword), 0);
        if (lease.IsAcquired) return;
        var seconds = lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? (int)Math.Ceiling(retryAfter.TotalSeconds)
            : (int)_limits.AccountWindow.TotalSeconds;
        var name = LogText.Clean(account);
        if (name.Length > 64) name = name[..64];
        // One line per partition and lock window: every further rejected attempt would otherwise write a line again, and an account with
        // an initial password is counted from all networks, so a flood from many networks would fill the log
        var partition = initialPassword ? $"{name}|*" : $"{name}|{ClientPartition.Key(context.Connection.RemoteIpAddress)}";
        var decision = ShouldLog(partition);
        if (decision == LogDecision.Summary)
        {
            _logger.LogWarning("Viele Fehlversuche für sehr viele verschiedene Konten und Netze abgewiesen (zuletzt Konto '{Account}'); einzelne Meldungen für {Seconds} Sekunden zusammengefasst.",
                name, (int)LogInterval.TotalSeconds);
        }
        else if (decision == LogDecision.Skip)
        {
            // Already reported in this lock window; the response below still goes out
        }
        else if (initialPassword)
        {
            _logger.LogWarning("Viele Fehlversuche für das Konto '{Account}' mit Erstpasswort - weitere Versuche von allen Adressen für {Seconds} Sekunden gesperrt (zuletzt IP {Ip}).",
                name, seconds, context.Connection.RemoteIpAddress);
        }
        else
        {
            _logger.LogWarning("Viele Fehlversuche für das Konto '{Account}' - weitere Versuche von dieser Adresse für {Seconds} Sekunden gesperrt (IP {Ip}).",
                name, seconds, context.Connection.RemoteIpAddress);
        }
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        throw new ApiException(StatusCodes.Status429TooManyRequests, "rate_limited",
            $"Too many attempts for this account. Please wait {seconds} seconds and try again.",
            new Dictionary<string, object?> { ["retryAfterSeconds"] = seconds, ["scope"] = "account" });
    }

    // Same approach as RejectedRequestLog: bounded table, stale entries pruned when full, one summary line per interval when it stays full
    private LogDecision ShouldLog(string partition)
    {
        var now = _time.GetUtcNow();
        lock (_logGate)
        {
            if (_lastLogged.TryGetValue(partition, out var last) && now - last < LogInterval) return LogDecision.Skip;
            if (!_lastLogged.ContainsKey(partition) && _lastLogged.Count >= MaxLoggedPartitions)
            {
                foreach (var stale in _lastLogged.Where(e => now - e.Value >= LogInterval).Select(e => e.Key).ToList()) _lastLogged.Remove(stale);
                if (_lastLogged.Count >= MaxLoggedPartitions)
                {
                    if (now - _summaryLoggedAt < LogInterval) return LogDecision.Skip;
                    _summaryLoggedAt = now;
                    return LogDecision.Summary;
                }
            }
            _lastLogged[partition] = now;
            return LogDecision.Line;
        }
    }

    /// <summary>For tests: how many partitions the lockout log remembers right now.</summary>
    internal int LoggedPartitionCount
    {
        get
        {
            lock (_logGate) return _lastLogged.Count;
        }
    }

    /// <summary><see cref="EnsureAllowed(HttpContext, string, bool)"/> for a known account: its initial-password state picks the budget.</summary>
    public void EnsureAllowed(HttpContext context, User user) => EnsureAllowed(context, user.NormalizedUsername, user.MustChangePassword);

    /// <summary>Counts one wrong password or code against this client's budget for the account (or the account's own budget).</summary>
    public void RecordFailure(HttpContext context, string account, bool initialPassword = false)
    {
        using var lease = _limiter.AttemptAcquire(Key(context, account, initialPassword));
    }

    /// <summary><see cref="RecordFailure(HttpContext, string, bool)"/> for a known account.</summary>
    public void RecordFailure(HttpContext context, User user) => RecordFailure(context, user.NormalizedUsername, user.MustChangePassword);

    /// <summary>
    /// Forgets every failure counted for the account, its own budget and those per network. For an admin handing out a new initial
    /// password: otherwise a lockout an attacker keeps up would also block the new password. The partitions cannot be removed one by one,
    /// so the account moves to a new generation of keys; the old partitions run idle and the limiter drops them by itself. The table of
    /// generations only grows with admin actions, at most one entry per account.
    /// </summary>
    public void Reset(string account) => _generations.AddOrUpdate(account, 1, (_, generation) => generation + 1);

    private readonly ConcurrentDictionary<string, int> _generations = new(StringComparer.Ordinal);

    // The generation comes first and ends at the first "#", so no username (which may contain anything at the sign-in) can produce the
    // key of another account. "*" never occurs in a network key (an IP address, "unknown" or "<address>/64"), so the two kinds of key
    // cannot collide either
    private string Key(HttpContext context, string account, bool initialPassword)
    {
        var generation = _generations.TryGetValue(account, out var value) ? value : 0;
        return initialPassword
            ? $"{generation}#{account}|*"
            : $"{generation}#{account}|{ClientPartition.Key(context.Connection.RemoteIpAddress)}";
    }

    public void Dispose() => _limiter.Dispose();
}

/// <summary>The partition key of a client for the per-IP limits: IPv4 as it is, IPv6 by its /64 network (one connection usually owns a whole /64).</summary>
public static class ClientPartition
{
    public static string Key(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        for (var i = 8; i < 16; i++) bytes[i] = 0;
        return new IPAddress(bytes) + "/64";
    }
}

/// <summary>Text that comes from a client and ends up in a log line.</summary>
public static class LogText
{
    /// <summary>
    /// Replaces control characters (line breaks above all) and the Unicode line and paragraph separators with spaces, so a value cannot
    /// forge further log lines.
    /// </summary>
    public static string Clean(string value) =>
        value.Any(IsBreaking) ? string.Concat(value.Select(c => IsBreaking(c) ? ' ' : c)) : value;

    private static bool IsBreaking(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';
}
