using Cv.Server.Configuration;
using Cv.Server.Errors;
using Cv.Server.Security;

namespace Cv.Server.Tests;

/// <summary>The operator's log for a locked account: one line per partition and lock window, not one per rejected attempt.</summary>
public sealed class AccountLockoutLogTests
{
    private static (AccountAttemptLimiter Limiter, TestDoubles.CapturingLogger<AccountAttemptLimiter> Lines, TestDoubles.FixedTime Time) Create()
    {
        var time = new TestDoubles.FixedTime(new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero));
        var lines = new TestDoubles.CapturingLogger<AccountAttemptLimiter>();
        var limiter = new AccountAttemptLimiter(new ServerSettings
        {
            Mode = HostMode.Server,
            DataDirectory = Path.GetTempPath(),
            BackupDirectory = Path.GetTempPath(),
            Channel = "release",
            RateLimits = new RateLimitSettings { AccountAttempts = 1 },
        }, lines, time);
        return (limiter, lines, time);
    }

    private static void Reject(AccountAttemptLimiter limiter, string ip, string account, bool initialPassword) =>
        Assert.Throws<ApiException>(() => limiter.EnsureAllowed(TestDoubles.Context(ip), account, initialPassword));

    [Fact]
    public void A_flagged_account_logs_once_for_all_networks_and_again_after_the_window()
    {
        var (limiter, lines, time) = Create();
        using var _ = limiter;
        limiter.RecordFailure(TestDoubles.Context("203.0.113.9"), "lena", initialPassword: true);

        foreach (var ip in new[] { "203.0.113.9", "192.0.2.1", "198.51.100.20", "2001:db8:1:2::1", "2001:db8:3:4::1" })
        {
            Reject(limiter, ip, "lena", initialPassword: true);
            Reject(limiter, ip, "lena", initialPassword: true);
        }
        var line = Assert.Single(lines.Lines);
        Assert.Contains("'lena' mit Erstpasswort", line, StringComparison.Ordinal);

        time.Now += TimeSpan.FromMinutes(15);
        Reject(limiter, "192.0.2.1", "lena", initialPassword: true);
        Assert.Equal(2, lines.Lines.Count);
    }

    [Fact]
    public void A_normal_account_logs_once_per_network_and_window()
    {
        var (limiter, lines, time) = Create();
        using var _ = limiter;
        foreach (var ip in new[] { "203.0.113.9", "192.0.2.1", "2001:db8:1:2::1" })
        {
            limiter.RecordFailure(TestDoubles.Context(ip), "mia");
        }

        foreach (var ip in new[] { "203.0.113.9", "192.0.2.1", "2001:db8:1:2::1", "2001:db8:1:2::ffff" })
        {
            Reject(limiter, ip, "mia", initialPassword: false);
            Reject(limiter, ip, "mia", initialPassword: false);
        }
        // Three partitions (the two addresses of one /64 are one network), one line each
        Assert.Equal(3, lines.Lines.Count);
        Assert.All(lines.Lines, l => Assert.DoesNotContain("Erstpasswort", l, StringComparison.Ordinal));

        time.Now += TimeSpan.FromMinutes(15);
        Reject(limiter, "203.0.113.9", "mia", initialPassword: false);
        Assert.Equal(4, lines.Lines.Count);
    }

    [Fact]
    public void Very_many_partitions_neither_grow_the_memory_nor_flood_the_log()
    {
        var (limiter, lines, time) = Create();
        using var _ = limiter;
        var accounts = AccountAttemptLimiter.MaxLoggedPartitions + 200;
        for (var i = 0; i < accounts; i++)
        {
            var name = "konto" + i;
            limiter.RecordFailure(TestDoubles.Context("203.0.113.9"), name, initialPassword: true);
            Reject(limiter, "203.0.113.9", name, initialPassword: true);
        }
        Assert.Equal(AccountAttemptLimiter.MaxLoggedPartitions, limiter.LoggedPartitionCount);
        // One line per tracked partition plus a single summary line for the rest
        Assert.Equal(AccountAttemptLimiter.MaxLoggedPartitions + 1, lines.Lines.Count);
        Assert.Contains("sehr viele verschiedene Konten", lines.Lines[^1], StringComparison.Ordinal);

        time.Now += TimeSpan.FromMinutes(15);
        Reject(limiter, "203.0.113.9", "konto0", initialPassword: true);
        Assert.Contains("'konto0'", lines.Lines[^1], StringComparison.Ordinal);
        Assert.True(limiter.LoggedPartitionCount <= AccountAttemptLimiter.MaxLoggedPartitions);
    }

    [Fact]
    public void A_name_cannot_forge_log_lines()
    {
        var (limiter, lines, _) = Create();
        using var _l = limiter;
        limiter.RecordFailure(TestDoubles.Context("203.0.113.9"), "x\nfake line");
        Reject(limiter, "203.0.113.9", "x\nfake line", initialPassword: false);
        Assert.DoesNotContain('\n', Assert.Single(lines.Lines));
    }
}
