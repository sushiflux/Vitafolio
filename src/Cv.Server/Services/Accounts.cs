using System.Security.Cryptography;
using Cv.Server.Data;
using Cv.Server.Errors;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Cv.Server.Services;

/// <summary>Creating accounts and checking passwords - shared by setup, registration and the admin area.</summary>
public sealed class Accounts(AppDbContext db, IPasswordHasher<User> hasher, TimeProvider time)
{
    // Verified against for unknown usernames, so a wrong username takes as long as a wrong password
    private static readonly Lazy<string> DummyHash = new(() =>
        new PasswordHasher<User>().HashPassword(new User(), Convert.ToBase64String(RandomNumberGenerator.GetBytes(24))));

    public static string Normalize(string username) => username.Trim().ToLowerInvariant();

    /// <summary>
    /// Validates the input, checks the username is free and adds the account (not saved yet). For setup and registration: the person
    /// chose the password themselves.
    /// </summary>
    public Task<User> CreateAsync(string? username, string? displayName, string? password, string role, CancellationToken ct) =>
        CreateCoreAsync(username, displayName, password, role, initialPassword: false, ct);

    /// <summary>
    /// Like <see cref="CreateAsync"/>, for an admin creating the account for somebody else: the shorter initial-password rule applies and
    /// the account must choose its own password at its first sign-in (<see cref="User.MustChangePassword"/>).
    /// </summary>
    public Task<User> CreateWithInitialPasswordAsync(string? username, string? displayName, string? password, string role, CancellationToken ct) =>
        CreateCoreAsync(username, displayName, password, role, initialPassword: true, ct);

    private async Task<User> CreateCoreAsync(string? username, string? displayName, string? password, string role, bool initialPassword,
        CancellationToken ct)
    {
        var errors = new FieldErrors();
        InputRules.Username(errors, "username", username);
        InputRules.DisplayName(errors, "displayName", displayName);
        if (initialPassword) InputRules.InitialPassword(errors, "password", password);
        else InputRules.Password(errors, "password", password);
        errors.ThrowIfAny();

        var normalized = Normalize(username!);
        await EnsureUsernameFreeAsync(username!, ct);
        var now = time.GetUtcNow().UtcDateTime;
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = username!,
            NormalizedUsername = normalized,
            DisplayName = displayName!.Trim(),
            Role = role,
            MustChangePassword = initialPassword,
            InitialPasswordSetAt = initialPassword ? now : null,
            CreatedAt = now,
            UpdatedAt = now,
        };
        user.PasswordHash = hasher.HashPassword(user, password!);
        db.Users.Add(user);
        return user;
    }

    /// <summary>The username (case does not matter) is not used by another account yet; otherwise 409 at the field.</summary>
    public async Task EnsureUsernameFreeAsync(string username, CancellationToken ct)
    {
        var normalized = Normalize(username);
        if (await db.Users.AnyAsync(u => u.NormalizedUsername == normalized, ct))
        {
            throw ApiException.Field("username", "user.username_taken", "This username is already taken.", StatusCodes.Status409Conflict);
        }
    }

    /// <summary>True when the password matches; upgrades an outdated hash format on the way (not saved yet).</summary>
    public bool CheckPassword(User? user, string password)
    {
        if (user is null || string.IsNullOrEmpty(user.PasswordHash))
        {
            hasher.VerifyHashedPassword(new User(), DummyHash.Value, password);
            return false;
        }
        var result = hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = hasher.HashPassword(user, password);
        }
        return result is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;
    }

    /// <summary>
    /// Replaces the password. <paramref name="initial"/>: an admin set it for somebody else, so the account must choose its own at the next
    /// sign-in; every other caller (own change, setup, emergency reset) is the person themselves and clears that demand.
    /// </summary>
    public void SetPassword(User user, string password, bool initial = false)
    {
        var now = time.GetUtcNow().UtcDateTime;
        user.PasswordHash = hasher.HashPassword(user, password);
        user.MustChangePassword = initial;
        // A new initial password starts a new lifetime; an own password ends it
        user.InitialPasswordSetAt = initial ? now : null;
        user.UpdatedAt = now;
    }

    /// <summary>
    /// How long an initial password set by an admin stays usable. It is only meant to be handed over and replaced at once; one that is
    /// never used must not stay a valid (and short) password for good.
    /// </summary>
    public static readonly TimeSpan InitialPasswordLifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// True when the account still has an admin-set initial password that is older than <see cref="InitialPasswordLifetime"/>: then it
    /// cannot sign in and its sessions stop working until an admin sets a new one. A flagged account without a timestamp counts as
    /// expired (fail closed); the migration that added the timestamp filled it for every flagged account.
    /// </summary>
    public static bool InitialPasswordExpired(User user, DateTime utcNow) =>
        user.MustChangePassword && (user.InitialPasswordSetAt is not { } setAt || utcNow - setAt >= InitialPasswordLifetime);

    /// <summary>Enabled admins other than <paramref name="except"/> - the "never remove the last admin" rule.</summary>
    public Task<int> OtherActiveAdminsAsync(Guid except, CancellationToken ct) =>
        ActiveAdmins(db).CountAsync(u => u.Id != except, ct);

    /// <summary>
    /// Enabled admin accounts that can sign in. The legacy owner of the Windows program (role admin, no password) is not one: while only
    /// it exists, the setup is still due.
    /// </summary>
    public static IQueryable<User> ActiveAdmins(AppDbContext db) =>
        db.Users.Where(u => u.Role == Roles.Admin && !u.Disabled && !u.IsLocalOwner);

    /// <summary>The setup is due as long as no active admin exists (both modes).</summary>
    public static async Task<bool> SetupRequiredAsync(AppDbContext db, CancellationToken ct) => !await ActiveAdmins(db).AnyAsync(ct);

    public Task<bool> HasContentAsync(Guid userId, CancellationToken ct) => HasContentAsync(db, userId, ct);

    public static async Task<bool> HasContentAsync(AppDbContext db, Guid userId, CancellationToken ct) =>
        (await ContentOwnersAsync(db, userId, ct)).Contains(userId);

    /// <summary>
    /// The accounts that own application data (all accounts, or only <paramref name="only"/>). Content is at least one of: an application,
    /// a cover letter, an attachment, an own AI configuration, or a master profile with any entry (name, contact data, photo, a building
    /// block). The profile created automatically on first access, holding only the name taken from the display name, does not count -
    /// otherwise merely opening the profile page would lock an account out of the admin role.
    /// </summary>
    public static async Task<HashSet<Guid>> ContentOwnersAsync(AppDbContext db, Guid? only, CancellationToken ct)
    {
        IQueryable<Guid> Scope(IQueryable<Guid> ids) => only is { } id ? ids.Where(x => x == id) : ids;

        var owners = await Scope(db.Applications.Select(a => a.UserId))
            .Union(Scope(db.CoverLetters.Select(c => c.UserId)))
            .Union(Scope(db.Attachments.Select(a => a.UserId)))
            .Union(Scope(db.AiConfigs.Select(c => c.UserId)))
            .Union(Scope(db.Profiles.Where(p =>
                    (p.AcademicTitle != null && p.AcademicTitle != "") || (p.ProfessionalTitle != null && p.ProfessionalTitle != "")
                    || (p.Email != null && p.Email != "") || (p.Phone != null && p.Phone != "")
                    || (p.Street != null && p.Street != "") || (p.PostalCode != null && p.PostalCode != "")
                    || (p.City != null && p.City != "") || (p.Country != null && p.Country != "")
                    || (p.DateOfBirth != null && p.DateOfBirth != "") || (p.PlaceOfBirth != null && p.PlaceOfBirth != "")
                    || (p.Nationality != null && p.Nationality != "") || (p.MaritalStatus != null && p.MaritalStatus != "")
                    || (p.Website != null && p.Website != "") || (p.LinkedIn != null && p.LinkedIn != "")
                    || (p.GitHub != null && p.GitHub != "") || (p.Xing != null && p.Xing != "")
                    || (p.Bio != null && p.Bio != "") || p.PhotoPath != null
                    || p.Experiences.Any() || p.Educations.Any() || p.Skills.Any() || p.Languages.Any()
                    || p.Certificates.Any() || p.Interests.Any() || p.CustomSections.Any())
                .Select(p => p.UserId)))
            .ToListAsync(ct);
        var result = owners.ToHashSet();

        // A name alone counts only when it differs from the one the automatic profile took from the display name
        var named = await db.Profiles.AsNoTracking()
            .Where(p => (only == null || p.UserId == only) && (p.FirstName != "" || p.LastName != ""))
            .Select(p => new { p.UserId, p.FirstName, p.LastName, DisplayName = p.User!.DisplayName })
            .ToListAsync(ct);
        foreach (var profile in named.Where(p => !result.Contains(p.UserId)))
        {
            if (!IsAutoNamed(profile.FirstName, profile.LastName, profile.DisplayName))
            {
                result.Add(profile.UserId);
            }
        }
        return result;
    }

    /// <summary>True while the profile still carries exactly the names taken from <paramref name="displayName"/> (nothing typed by the person).</summary>
    public static bool IsAutoNamed(UserProfile profile, string displayName) => IsAutoNamed(profile.FirstName, profile.LastName, displayName);

    private static bool IsAutoNamed(string firstName, string lastName, string displayName)
    {
        var (first, last) = SplitDisplayName(displayName);
        return string.Equals(firstName.Trim(), first, StringComparison.Ordinal) && string.Equals(lastName.Trim(), last, StringComparison.Ordinal);
    }

    /// <summary>The first and last name a new master profile starts with: the display name split at the first blank.</summary>
    public static (string First, string Last) SplitDisplayName(string displayName)
    {
        var words = displayName.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return (words.Length > 0 ? words[0] : "", words.Length > 1 ? string.Join(" ", words.Skip(1)) : "");
    }
}
