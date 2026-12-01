using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Cv.Server.Auth;
using Cv.Server.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Cv.Server.Tests;

/// <summary>
/// On Windows the setup code, the emergency code and the key folder are readable for the current user alone (an ACL without inheritance);
/// the tests read the ACL back from the real files. Windows only: on Linux the same files get mode 600 / 700.
/// </summary>
public sealed class PrivateFileTests : IClassFixture<ServerFixture>, IDisposable
{
    private readonly ServerFixture _server;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cv-server-tests", Guid.NewGuid().ToString("N"));

    public PrivateFileTests(ServerFixture server)
    {
        _server = server;
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier Me()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User!;
    }

    /// <summary>The rule list of a file or folder; the test fails when anyone but the current user has an entry, or when inheritance is still on.</summary>
    [SupportedOSPlatform("windows")]
    private static void AssertOwnerOnly(FileSystemSecurity security, bool protectedDacl, string what)
    {
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        var rule = Assert.Single(rules);
        Assert.True(Me().Equals(rule.IdentityReference), $"{what}: the only entry belongs to {rule.IdentityReference}, not to the current user");
        Assert.Equal(AccessControlType.Allow, rule.AccessControlType);
        Assert.True(rule.FileSystemRights.HasFlag(FileSystemRights.FullControl), what);
        if (protectedDacl) Assert.True(security.AreAccessRulesProtected, $"{what}: inheritance is still switched on");
    }


    [Fact]
    [SupportedOSPlatform("windows")]
    public void A_new_private_folder_and_a_file_in_it_belong_to_the_current_user_alone()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("The ACL exists only on Windows.");
            return;
        }

        var keys = Path.Combine(_folder, "keys");

        Assert.Null(KeyStorage.EnsurePrivateDirectory(keys));
        KeyStorage.WritePrivateFile(Path.Combine(keys, "secret.key"), "secret");

        AssertOwnerOnly(new DirectoryInfo(keys).GetAccessControl(), protectedDacl: true, "keys folder");
        AssertOwnerOnly(new FileInfo(Path.Combine(keys, "secret.key")).GetAccessControl(), protectedDacl: true, "key file");
        Assert.Equal("secret", File.ReadAllText(Path.Combine(keys, "secret.key")));
        // A file that exists is never overwritten by accident
        Assert.Throws<IOException>(() => KeyStorage.WritePrivateFile(Path.Combine(keys, "secret.key"), "again"));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void A_folder_from_an_earlier_version_is_tightened_with_everything_in_it()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("The ACL exists only on Windows.");
            return;
        }

        var keys = Path.Combine(_folder, "old-keys");
        Directory.CreateDirectory(Path.Combine(keys, "dataprotection"));
        File.WriteAllText(Path.Combine(keys, "jwt-signing.key"), "key");
        File.WriteAllText(Path.Combine(keys, "dataprotection", "key-1.xml"), "<key/>");

        Assert.Null(KeyStorage.EnsurePrivateDirectory(keys));

        AssertOwnerOnly(new DirectoryInfo(keys).GetAccessControl(), protectedDacl: true, "keys folder");
        AssertOwnerOnly(new DirectoryInfo(Path.Combine(keys, "dataprotection")).GetAccessControl(), protectedDacl: false, "key ring folder");
        AssertOwnerOnly(new FileInfo(Path.Combine(keys, "jwt-signing.key")).GetAccessControl(), protectedDacl: false, "existing key file");
        AssertOwnerOnly(new FileInfo(Path.Combine(keys, "dataprotection", "key-1.xml")).GetAccessControl(), protectedDacl: false, "existing key ring file");
        Assert.Equal("key", File.ReadAllText(Path.Combine(keys, "jwt-signing.key")));

        // Done a second time (every start does it): same result
        Assert.Null(KeyStorage.EnsurePrivateDirectory(keys));
        AssertOwnerOnly(new FileInfo(Path.Combine(keys, "jwt-signing.key")).GetAccessControl(), protectedDacl: false, "key file after the second start");
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void The_servers_keys_setup_code_and_emergency_code_are_private_on_disk()
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("The ACL exists only on Windows.");
            return;
        }

        var data = _server.DataDir;

        // The setup code exists until the first account is made
        AssertOwnerOnly(new FileInfo(Path.Combine(data, "setup-token")).GetAccessControl(), protectedDacl: true, "setup code");
        AssertOwnerOnly(new DirectoryInfo(Path.Combine(data, "keys")).GetAccessControl(), protectedDacl: true, "keys folder");
        AssertOwnerOnly(new FileInfo(Path.Combine(data, "keys", "jwt-signing.key")).GetAccessControl(), protectedDacl: false, "signing key");

        _server.Factory.Services.GetRequiredService<EmergencyToken>().EnsureAndAnnounce();
        AssertOwnerOnly(new FileInfo(Path.Combine(data, "emergency-token")).GetAccessControl(), protectedDacl: true, "emergency code");
        Assert.NotEmpty(_server.EmergencyToken());
    }

    public void Dispose() => TestFiles.DeleteDirectory(_folder);
}
