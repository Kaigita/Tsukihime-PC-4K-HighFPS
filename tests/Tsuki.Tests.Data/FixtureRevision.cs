using System.Security.Cryptography;
using Tsuki.Data.Verification;

namespace Tsuki.Tests.Data;

/// <summary>
/// Choose frozen expectations by the input file, never by the value under test.
/// An update can replace the eboot, scripts and pictures independently. A different
/// archive keeps the upstream assertions. Per-script and per-record comparisons
/// against the independent Python readers still run for both data sets.
/// </summary>
internal static class FixtureRevision
{
    private const string OfficialSha = "c2843415fdfda5ebbc84f4d55c6cca044a7476436cf0cfdfccac83116beeb918";
    private const string BackportSha = "9e74a735fb794c7aa42e798768eb89c52a81cadf9f2585dd287aff87116a02e4";

    private static readonly Lazy<string> EbootDigest = new(() => Digest("eboot.bin"));
    private static readonly Lazy<bool> AlternateScripts = new(() => Digest("image/allscr.mrg") ==
        "4da27d7a014bb30db443894810e6cd514880777f08c7d18d86c1f42e3b68234f");
    private static readonly Lazy<bool> AlternatePictures = new(() => Digest("image/allpac3.hed") ==
        "5844dfb09a7c6da4747d2b2cf057af7bff3270b86d7ab32764e663be6063005d" &&
        Digest("image/allpac3.mrg") == "854e63a4ea3ed2574c1994e29301475028d1af65291b8d1f9e565c7bce7ea8cf");

    internal static KnownBuild ExpectedBuild => EbootDigest.Value switch
    {
        OfficialSha => KnownBuilds.Verified,
        BackportSha => KnownBuilds.Backport,
        _ => throw new InvalidDataException("No strict test profile for this eboot."),
    };

    internal static bool IsOfficial => ExpectedBuild == KnownBuilds.Verified;
    internal static bool HasAlternateScripts => AlternateScripts.Value;
    internal static bool HasAlternatePictures => AlternatePictures.Value;
    internal static int ScriptBytes => HasAlternateScripts ? 19_617_199 : 19_617_273;
    internal static int ZmCount => HasAlternateScripts ? 42_589 : 42_590;

    private static string Digest(string file)
    {
        using FileStream stream = File.OpenRead(Path.Combine(GameFolder.Require(), file));
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
