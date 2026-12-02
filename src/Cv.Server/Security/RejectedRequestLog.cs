namespace Cv.Server.Security;

/// <summary>
/// The log line for requests the per-IP rate limiter turned away (429). The framework's own line about it is hidden in production
/// (<c>ServerApp.QuietFrameworkLogs</c>), so without this an operator would not see a guessing attack at all. One line per client network
/// (IPv6 by /64, like the limiter) and policy per <see cref="Interval"/>, so a flood cannot fill the log. The memory is bounded: at most
/// <see cref="MaxTracked"/> pairs are remembered; when an attacker with very many networks fills that, old pairs are dropped and, if all
/// are still fresh, one summary line per interval stands in for the rest.
/// </summary>
public sealed class RejectedRequestLog(TimeProvider time, ILogger<RejectedRequestLog> logger)
{
    /// <summary>The shortest time between two lines for the same network and policy.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>How many network/policy pairs are remembered at most.</summary>
    public const int MaxTracked = 1024;

    private const int PathMax = 200;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _lastLogged = new(StringComparer.Ordinal);
    private DateTimeOffset _overflowLoggedAt = DateTimeOffset.MinValue;

    /// <summary>Called from the limiter's <c>OnRejected</c> for every 429 it answers.</summary>
    public void Report(HttpContext context, string? policy)
    {
        var network = ClientPartition.Key(context.Connection.RemoteIpAddress);
        policy = string.IsNullOrEmpty(policy) ? "-" : policy;
        var now = time.GetUtcNow();
        bool overflow;
        lock (_gate)
        {
            if (_lastLogged.TryGetValue(network + "|" + policy, out var last) && now - last < Interval) return;
            overflow = !Track(network + "|" + policy, now);
            if (overflow)
            {
                if (now - _overflowLoggedAt < Interval) return;
                _overflowLoggedAt = now;
            }
        }
        if (overflow)
        {
            logger.LogWarning("Zu viele Anfragen von sehr vielen verschiedenen Netzen abgewiesen (zuletzt {Network}, Regel {Policy}); einzelne Meldungen für {Seconds} Sekunden zusammengefasst.",
                network, policy, (int)Interval.TotalSeconds);
            return;
        }
        // The path only (never the query string, which may carry values), cleaned so it cannot forge further log lines
        var path = LogText.Clean(context.Request.Path.Value ?? "/");
        if (path.Length > PathMax) path = path[..PathMax];
        logger.LogWarning("Zu viele Anfragen von {Network} auf {Path} abgewiesen (Regel {Policy}).", network, path, policy);
    }

    // Under the lock. False when the table is full of pairs that are all still within their interval.
    private bool Track(string key, DateTimeOffset now)
    {
        if (!_lastLogged.ContainsKey(key) && _lastLogged.Count >= MaxTracked)
        {
            // Entries older than the interval no longer hold anything back, so they can go
            foreach (var stale in _lastLogged.Where(e => now - e.Value >= Interval).Select(e => e.Key).ToList()) _lastLogged.Remove(stale);
            if (_lastLogged.Count >= MaxTracked) return false;
        }
        _lastLogged[key] = now;
        return true;
    }

    /// <summary>For tests: how many pairs are remembered right now.</summary>
    internal int TrackedCount
    {
        get
        {
            lock (_gate) return _lastLogged.Count;
        }
    }
}
