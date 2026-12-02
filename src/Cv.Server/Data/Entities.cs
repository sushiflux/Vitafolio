namespace Cv.Server.Data;

public static class Roles
{
    public const string Admin = "admin";
    public const string User = "user";

    public static bool IsValid(string? role) => role is Admin or User;
}

/// <summary>An account, created by setup, by an admin or by self-registration (both modes). Admins manage the app and own no content.</summary>
public sealed class User
{
    public Guid Id { get; set; }

    /// <summary>As entered (shown in the UI).</summary>
    public string Username { get; set; } = "";

    /// <summary>Lower-case form, unique - usernames are case-insensitive.</summary>
    public string NormalizedUsername { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public string Role { get; set; } = Roles.User;

    /// <summary>Framework PasswordHasher output; empty for the legacy desktop owner (who never signs in).</summary>
    public string PasswordHash { get; set; } = "";

    public bool Disabled { get; set; }

    /// <summary>The owner account earlier versions of the Windows program created automatically; the desktop setup converts it into a person account.</summary>
    public bool IsLocalOwner { get; set; }

    /// <summary>
    /// The password was set by an admin (an initial password): the account must choose its own at the next sign-in before it can do
    /// anything else (<c>PasswordChangeFilter</c>). Cleared by every password the person sets themselves.
    /// </summary>
    public bool MustChangePassword { get; set; }

    /// <summary>
    /// When the admin set the initial password (UTC); set together with <see cref="MustChangePassword"/> and cleared with it. An initial
    /// password is valid for <c>Accounts.InitialPasswordLifetime</c> only, then the account is unusable until an admin sets a new one.
    /// </summary>
    public DateTime? InitialPasswordSetAt { get; set; }

    public bool TotpEnabled { get; set; }

    /// <summary>The confirmed TOTP secret, encrypted with ASP.NET Core Data Protection (key ring in the data directory).</summary>
    public string? TotpSecretProtected { get; set; }

    /// <summary>A secret created by "setup" and not yet confirmed with a code.</summary>
    public string? TotpPendingSecretProtected { get; set; }

    /// <summary>The last accepted TOTP time step: a code of this or an earlier step is never accepted again (replay protection).</summary>
    public long? TotpLastUsedStep { get; set; }

    /// <summary>"de" | "en"; null = not chosen yet (the UI follows the browser).</summary>
    public string? Language { get; set; }

    /// <summary>"system" | "light" | "dark".</summary>
    public string Theme { get; set; } = "system";

    /// <summary>How dates are shown in the app: "auto" (follows the UI language) | "dmy" | "ymd_slash" | "iso". Stored dates are always ISO.</summary>
    public string DateFormat { get; set; } = "auto";

    /// <summary>The version whose "What's new" this person has seen (tag form); null = none yet. Set on first contact, so nothing is shown after a first installation.</summary>
    public string? WhatsNewSeenVersion { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? LastLoginAt { get; set; }

    public List<RecoveryCode> RecoveryCodes { get; set; } = [];

    public List<Session> Sessions { get; set; } = [];

    public UserProfile? Profile { get; set; }

    public List<CoverLetter> CoverLetters { get; set; } = [];

    public List<JobApplication> Applications { get; set; } = [];

    public UserAiConfig? AiConfig { get; set; }
}

/// <summary>One 2FA recovery code (SHA-256 hash of a high-entropy random code), usable once.</summary>
public sealed class RecoveryCode
{
    public long Id { get; set; }

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public string CodeHash { get; set; } = "";

    public DateTime CreatedAt { get; set; }

    public DateTime? UsedAt { get; set; }
}

/// <summary>
/// A sign-in on one device = one refresh-token family. Every refresh rotates the token; presenting an already rotated token again
/// revokes the whole session (the token was probably stolen).
/// </summary>
public sealed class Session
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime LastUsedAt { get; set; }

    /// <summary>Sliding: moved forward by every refresh.</summary>
    public DateTime ExpiresAt { get; set; }

    public DateTime? RevokedAt { get; set; }

    /// <summary>logout | revoked | refresh_reuse | password_changed | user_disabled | password_set | setup_reset.</summary>
    public string? RevokedReason { get; set; }

    public string? Ip { get; set; }

    public string? UserAgent { get; set; }

    public List<RefreshToken> RefreshTokens { get; set; } = [];
}

/// <summary>One refresh token of a session (only its SHA-256 hash is stored).</summary>
public sealed class RefreshToken
{
    public long Id { get; set; }

    public Guid SessionId { get; set; }

    public Session? Session { get; set; }

    public string TokenHash { get; set; } = "";

    public DateTime CreatedAt { get; set; }

    /// <summary>Set when the token was exchanged for a new one; a later use of this token is a reuse.</summary>
    public DateTime? RotatedAt { get; set; }
}

/// <summary>An instance-wide setting edited by admins (key/value, value as text).</summary>
public sealed class AppSetting
{
    public string Key { get; set; } = "";

    public string Value { get; set; } = "";

    public DateTime UpdatedAt { get; set; }
}

/// <summary>Append-only record of who did what (no foreign key to the user: entries outlive deleted accounts).</summary>
public sealed class ActivityEntry
{
    public long Id { get; set; }

    public DateTime At { get; set; }

    public Guid? ActorId { get; set; }

    public string? ActorName { get; set; }

    public string Action { get; set; } = "";

    public string? Target { get; set; }

    public string? Ip { get; set; }

    /// <summary>A JSON object, or null.</summary>
    public string? Details { get; set; }
}

/// <summary>Master profile for a user containing personal details, contact info, bio and photo.</summary>
public sealed class UserProfile
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public string FirstName { get; set; } = "";

    public string LastName { get; set; } = "";

    public string? AcademicTitle { get; set; }

    public string? ProfessionalTitle { get; set; }

    public string? Email { get; set; }

    public string? Phone { get; set; }

    public string? Street { get; set; }

    public string? PostalCode { get; set; }

    public string? City { get; set; }

    public string? Country { get; set; }

    public string? DateOfBirth { get; set; }

    public string? PlaceOfBirth { get; set; }

    public string? Nationality { get; set; }

    public string? MaritalStatus { get; set; }

    public string? Website { get; set; }

    public string? LinkedIn { get; set; }

    public string? GitHub { get; set; }

    public string? Xing { get; set; }

    public string? Bio { get; set; }

    public string? PhotoPath { get; set; }

    /// <summary>The last choices on "Preview and export" (design, language, accent colour, font, photo) as a JSON object; null until something was saved.</summary>
    public string? PreviewOptionsJson { get; set; }

    /// <summary>The answers of the click-through guide (situation, years of experience, plan, what to explain, region) as a JSON object; null until something was saved.</summary>
    public string? GuideAnswersJson { get; set; }

    /// <summary>What "Preview and export" shows: whether the suggestion is followed and the own decisions per entry (a JSON object); null until something was saved.</summary>
    public string? CvContentSettingsJson { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public List<Experience> Experiences { get; set; } = [];

    public List<Education> Educations { get; set; } = [];

    public List<Skill> Skills { get; set; } = [];

    public List<LanguageSkill> Languages { get; set; } = [];

    public List<Certificate> Certificates { get; set; } = [];

    public List<Interest> Interests { get; set; } = [];

    public List<CustomSection> CustomSections { get; set; } = [];
}

/// <summary>A work experience station (Berufserfahrung).</summary>
public sealed class Experience
{
    public Guid Id { get; set; }

    public Guid ProfileId { get; set; }

    public UserProfile? Profile { get; set; }

    public string JobTitle { get; set; } = "";

    public string Employer { get; set; } = "";

    public string? EmploymentType { get; set; }

    public string? City { get; set; }

    public string? Country { get; set; }

    public string StartDate { get; set; } = "";

    public string? EndDate { get; set; }

    public bool IsCurrent { get; set; }

    public string? Description { get; set; }

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>An educational milestone (Ausbildung / Studium / Schule).</summary>
public sealed class Education
{
    public Guid Id { get; set; }

    public Guid ProfileId { get; set; }

    public UserProfile? Profile { get; set; }

    public string Degree { get; set; } = "";

    public string? FieldOfStudy { get; set; }

    public string Institution { get; set; } = "";

    public string? City { get; set; }

    public string? Country { get; set; }

    public string StartDate { get; set; } = "";

    public string? EndDate { get; set; }

    public bool IsCurrent { get; set; }

    public string? Grade { get; set; }

    public string? Description { get; set; }

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>A skill or competence with rating level 1-5.</summary>
public sealed class Skill
{
    public Guid Id { get; set; }

    public Guid ProfileId { get; set; }

    public UserProfile? Profile { get; set; }

    public string Name { get; set; } = "";

    public string? Category { get; set; }

    public int Level { get; set; }

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>A language skill with CEFR level (A1-C2 / native).</summary>
public sealed class LanguageSkill
{
    public Guid Id { get; set; }

    public Guid ProfileId { get; set; }

    public UserProfile? Profile { get; set; }

    public string Language { get; set; } = "";

    public string Level { get; set; } = "";

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>A certificate or training credential.</summary>
public sealed class Certificate
{
    public Guid Id { get; set; }

    public Guid ProfileId { get; set; }

    public UserProfile? Profile { get; set; }

    public string Title { get; set; } = "";

    public string? Issuer { get; set; }

    public string? IssueDate { get; set; }

    public string? ExpiryDate { get; set; }

    public string? CredentialUrl { get; set; }

    public string? CredentialId { get; set; }

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>An interest, hobby, volunteer role or driver license.</summary>
public sealed class Interest
{
    public Guid Id { get; set; }

    public Guid ProfileId { get; set; }

    public UserProfile? Profile { get; set; }

    public string Name { get; set; } = "";

    public string? Category { get; set; }

    public string? Description { get; set; }

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>A custom resume section with user-defined title.</summary>
public sealed class CustomSection
{
    public Guid Id { get; set; }

    public Guid ProfileId { get; set; }

    public UserProfile? Profile { get; set; }

    public string Title { get; set; } = "";

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public List<CustomSectionItem> Items { get; set; } = [];
}

/// <summary>An entry within a custom resume section.</summary>
public sealed class CustomSectionItem
{
    public Guid Id { get; set; }

    public Guid SectionId { get; set; }

    public CustomSection? Section { get; set; }

    public string Title { get; set; } = "";

    public string? Subtitle { get; set; }

    public string? DateRange { get; set; }

    public string? Description { get; set; }

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>A cover letter (Anschreiben) adhering to DIN 5008 standards.</summary>
public sealed class CoverLetter
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public string Title { get; set; } = "";

    // Sender information (Absender)
    public string? SenderName { get; set; }
    public string? SenderStreet { get; set; }
    public string? SenderPostalCode { get; set; }
    public string? SenderCity { get; set; }
    public string? SenderPhone { get; set; }
    public string? SenderEmail { get; set; }

    // Recipient information (Empfänger nach DIN 5008)
    public string RecipientCompany { get; set; } = "";
    public string? RecipientDepartment { get; set; }
    public string? RecipientContactPerson { get; set; }
    public string? RecipientStreet { get; set; }
    public string? RecipientPostalCode { get; set; }
    public string RecipientCity { get; set; } = "";
    public string? RecipientCountry { get; set; }

    // Letter content
    public string? Place { get; set; }
    public string? Date { get; set; }
    public string Subject { get; set; } = "";
    public string Salutation { get; set; } = "";
    public string Body { get; set; } = "";
    public string Closing { get; set; } = "";
    public string? SignatureName { get; set; }
    public string? SignaturePath { get; set; }
    public string? AttachmentsNote { get; set; }

    // Options
    public string Language { get; set; } = "de";
    public string? Font { get; set; }
    public string? AccentColor { get; set; }

    /// <summary>Fold and punch marks on the left edge of the printed letter (also when the letter is part of a dossier). On unless switched off.</summary>
    public bool IncludeFoldMarks { get; set; } = true;

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public static class ApplicationStatuses
{
    public const string Draft = "draft";
    public const string Applied = "applied";
    public const string Acknowledged = "acknowledged";
    public const string Interview = "interview";
    public const string Offer = "offer";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";

    public static readonly string[] All = [Draft, Applied, Acknowledged, Interview, Offer, Rejected, Withdrawn];

    public static bool IsValid(string? status) => !string.IsNullOrEmpty(status) && All.Contains(status.Trim().ToLowerInvariant());
}

/// <summary>The rule behind "this application needs a follow-up now"; list, detail and statistics all use it, so they can never disagree.</summary>
public static class FollowUp
{
    /// <summary>Without a follow-up date of its own, a sent application is due this many days after it was sent.</summary>
    public const int DefaultDays = 14;

    public static bool IsDue(string status, DateTime? appliedAt, DateTime? followUpAt, DateTime utcNow) =>
        status == ApplicationStatuses.Applied
        && (followUpAt.HasValue
            ? followUpAt.Value <= utcNow
            : appliedAt.HasValue && appliedAt.Value.AddDays(DefaultDays) <= utcNow);
}

public static class RequestDates
{
    /// <summary>
    /// Turns a date from a request into the UTC value that is stored. The database converter does the same on write; doing it when the value
    /// is assigned keeps the answer of the same request identical to what a later read returns (a date without a zone would otherwise come
    /// back without the "Z").
    /// </summary>
    public static DateTime? AsUtc(DateTime? value) =>
        value is null ? null : value.Value.Kind == DateTimeKind.Utc ? value : value.Value.ToUniversalTime();
}

/// <summary>Uploaded certificate, reference letter, credential, or work sample.</summary>
public sealed class Attachment
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public string Title { get; set; } = "";

    public string FileName { get; set; } = "";

    public string? Category { get; set; }

    public string ContentType { get; set; } = "application/pdf";

    public long SizeBytes { get; set; }

    /// <summary>Relative to data directory (e.g. "attachments/userId/id.pdf").</summary>
    public string StoragePath { get; set; } = "";

    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>A tracked job application with company, position, status, documents and timeline events.</summary>
public sealed class JobApplication
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public User? User { get; set; }

    public string JobTitle { get; set; } = "";

    public string Company { get; set; } = "";

    public string? Location { get; set; }

    public string? ContactPerson { get; set; }

    public string? ContactEmail { get; set; }

    public string? ContactPhone { get; set; }

    public string? JobPostingUrl { get; set; }

    public string? JobDescription { get; set; }

    public string? SalaryExpectation { get; set; }

    public string Status { get; set; } = ApplicationStatuses.Draft;

    public DateTime? AppliedAt { get; set; }

    public DateTime? FollowUpAt { get; set; }

    // Associated Cover Letter
    public Guid? CoverLetterId { get; set; }

    public CoverLetter? CoverLetter { get; set; }

    // CV design options for this specific application
    public string CvDesign { get; set; } = "classic";

    public string? CvAccentColor { get; set; }

    public string? CvFont { get; set; }

    public string CvLanguage { get; set; } = "de";

    public bool CvShowPhoto { get; set; } = true;

    public string CvPhotoShape { get; set; } = "rounded";

    public bool IncludeCoverSheet { get; set; } = true;

    /// <summary>Comma-separated list of selected Attachment GUIDs included in the dossier.</summary>
    public string? AttachmentIds { get; set; }

    /// <summary>
    /// What this application takes from the master profile, as JSON (see <c>CvSelectionDto</c>): entries shown short or left out, sections left out.
    /// Null means the whole profile; an entry that is not named is shown in full.
    /// </summary>
    public string? CvSelectionJson { get; set; }

    /// <summary>Path to the archived exact sent PDF dossier relative to the data directory.</summary>
    public string? ArchivedPdfPath { get; set; }

    public string? Notes { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public List<ApplicationEvent> Events { get; set; } = [];
}

/// <summary>A timeline entry in the application lifecycle (e.g. status transition, phone screen, interview, feedback).</summary>
public sealed class ApplicationEvent
{
    public Guid Id { get; set; }

    public Guid ApplicationId { get; set; }

    public JobApplication? Application { get; set; }

    public string Status { get; set; } = ApplicationStatuses.Draft;

    public DateTime Date { get; set; }

    public string? Title { get; set; }

    public string? Note { get; set; }

    public DateTime CreatedAt { get; set; }
}

public static class AiProviders
{
    public const string CopyPaste = "copy_paste";
    public const string OpenAi = "openai";
    public const string Anthropic = "anthropic";
    public const string Gemini = "gemini";
    public const string Ollama = "ollama";
    public const string LmStudio = "lmstudio";
    public const string Custom = "custom";

    public static bool IsValid(string? provider) =>
        provider is CopyPaste or OpenAi or Anthropic or Gemini or Ollama or LmStudio or Custom;

    /// <summary>A program on the user's own computer or network: it needs no API key.</summary>
    public static bool IsLocal(string? provider) => provider is Ollama or LmStudio;
}

/// <summary>Per-user AI provider configuration and encrypted API credentials.</summary>
public sealed class UserAiConfig
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public User? User { get; set; }

    /// <summary>Provider identifier from <see cref="AiProviders"/> (default: <see cref="AiProviders.CopyPaste"/>).</summary>
    public string Provider { get; set; } = AiProviders.CopyPaste;

    /// <summary>Selected LLM model (e.g. "gpt-4o-mini", "claude-3-5-haiku-20241022", "gemini-2.5-flash", "llama3.2").</summary>
    public string Model { get; set; } = "gpt-4o-mini";

    /// <summary>Custom endpoint URL for Ollama, LM Studio or private proxies (e.g. "http://localhost:11434").</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Encrypted API key (ASP.NET Core Data Protection). Never sent to the client.</summary>
    public string? ApiKeyProtected { get; set; }

    /// <summary>Whether candidate PII (name, email, phone, address, birthdate) is pseudonymized before sending to AI.</summary>
    public bool Pseudonymize { get; set; } = true;

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}
