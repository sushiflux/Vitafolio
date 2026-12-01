// Copyright (c) 2026 SushiFlux
using Cv.Server.Updates;
using Velopack;

namespace Cv.Desktop.Tests;

/// <summary>
/// The tag of a release (v2026.11.12.13.557-nightly) and the version of its Windows package (2026.11.12-13.557.Nightly, see scripts/build-windows.ps1)
/// are two spellings of one build. The app's update rule (ReleaseVersion) and Velopack's package order (SemVer) must rank any two builds the same
/// way, otherwise an offered update would be refused as a downgrade or a real update would never be offered.
/// </summary>
public sealed class PackageVersionTests
{
    /// <summary>The package version <c>build-windows.ps1</c> gives to the build of a tag.</summary>
    private static string PackageVersion(string tag)
    {
        var version = ReleaseVersion.Parse(tag)!.Value;
        var core = $"{version.Year}.{version.Month}.{version.Commit}";
        if (version.IsRelease) return core;
        var label = version.IsBeta ? "Beta" : "Nightly";
        return $"{core}-{version.Prompts}.{version.Lines}.{label}";
    }

    // No two pre-releases share year.month.commit: every commit word makes a new commit (see the next test for why that matters)
    private static readonly string[] Tags =
    [
        "v2026.11.12",
        "v2026.11.11.13.557-beta",
        "v2026.11.12.13.557-nightly",
        "v2026.11.12.13.1000-nightly",
        "v2026.11.12.14.2-nightly",
        "v2026.11.13.1.1-nightly",
        "v2026.11.14.1.1-beta",
        "v2026.11.13",
        "v2026.12.20.9.9-beta",
        "v2027.1.1",
    ];

    public static TheoryData<string, string> Pairs()
    {
        var data = new TheoryData<string, string>();
        foreach (var a in Tags)
        {
            foreach (var b in Tags) data.Add(a, b);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Two_builds_rank_the_same_by_tag_and_by_package_version(string a, string b)
    {
        var byTag = ReleaseVersion.Parse(a)!.Value.CompareTo(ReleaseVersion.Parse(b)!.Value);
        var packageA = SemanticVersion.Parse(PackageVersion(a));
        var packageB = SemanticVersion.Parse(PackageVersion(b));
        var byPackage = packageA > packageB ? 1 : packageA < packageB ? -1 : 0;
        Assert.Equal(Math.Sign(byTag), byPackage);
    }

    [Theory]
    [InlineData("v2026.11.12.13.557-nightly", "2026.11.12-13.557.Nightly")]
    [InlineData("v2026.11.12.13.557-beta", "2026.11.12-13.557.Beta")]
    [InlineData("v2026.12.13.0.145-nightly", "2026.12.13-0.145.Nightly")]
    [InlineData("v2026.11.12", "2026.11.12")]
    public void The_package_version_of_a_tag_is_the_one_the_build_script_writes(string tag, string package) => Assert.Equal(package, PackageVersion(tag));

    [Fact]
    public void The_same_core_never_carries_two_channels_so_the_channel_word_only_ever_breaks_ties_of_one_build()
    {
        // Every commit word makes a new commit, so the core (year.month.commit) of two pre-releases always differs and the core decides first.
        // The word at the end ("Beta" < "Nightly") would only matter for equal cores and equal counters, which does not occur: the app's own rule
        // (channel first) works on the tag, not on the package version.
        var nightly = SemanticVersion.Parse(PackageVersion("v2026.11.13.1.1-nightly"));
        var beta = SemanticVersion.Parse(PackageVersion("v2026.11.14.1.1-beta"));
        Assert.True(beta > nightly);
        Assert.True(SemanticVersion.Parse("2026.11.13") > SemanticVersion.Parse("2026.11.13-1.1.Nightly"));
        Assert.True(SemanticVersion.Parse("2026.11.13") > SemanticVersion.Parse("2026.11.13-1.1.Beta"));
    }

    [Theory]
    [InlineData("2026.12.14-0.1.Nightly", "2026.12.13-alpha.0.145")] // the first Nightly (old label) must see the next one as newer
    [InlineData("2026.12.14-0.1.Beta", "2026.12.13-alpha.0.145")]
    [InlineData("2026.12.14-0.1.Nightly", "2026.11.7")]
    [InlineData("2026.12.14-0.1.Nightly", "2026.12.13-0.145.Nightly")]
    [InlineData("2026.12.13-0.145.Nightly", "2026.12.13-0.99.Nightly")]
    [InlineData("2026.12.13-1.0.Nightly", "2026.12.13-0.999.Nightly")]
    [InlineData("2026.12.13", "2026.12.13-alpha.0.145")]
    public void A_new_label_package_is_newer_than_what_older_builds_installed(string newer, string older) =>
        Assert.True(SemanticVersion.Parse(newer) > SemanticVersion.Parse(older));

    [Theory]
    [InlineData("2026.12.13-0.145.Nightly")]
    [InlineData("2026.12.13-0.145.Beta")]
    [InlineData("2026.12.13")]
    public void The_package_version_is_valid_for_the_strict_semver_parser_of_velopacks_setup_program(string version) =>
        // Velopack's Setup.exe and Update.exe parse the version with the Rust semver crate: ASCII letters, digits, "-" and "." only, no leading zero in a number.
        // The 3-part core is what "vpk pack" enforces (NugetUtil.ThrowIfVersionNotSemverCompliant).
        Assert.Matches(@"^\d+\.\d+\.\d+(-(0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(\.(0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*)?$", version);

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Cv.slnx"))) return dir.FullName;
        }
        throw new InvalidOperationException("Cv.slnx not found above the test folder.");
    }

    [Fact]
    public void The_build_script_packs_exactly_that_version_and_channel()
    {
        var script = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "scripts", "build-windows.ps1"));
        Assert.Contains("$label = if ($channel -eq 'nightly') { 'Nightly' } else { 'Beta' }", script);
        Assert.Contains("$semver = if ($counters) { \"$semver-$counters.$label\" } else { \"$semver-$label\" }", script);
        Assert.Contains("'--channel', $channel", script);
    }
}
