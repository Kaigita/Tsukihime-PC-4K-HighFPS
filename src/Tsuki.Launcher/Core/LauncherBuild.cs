using System.Reflection;

namespace Tsuki.Launcher.Core;

/// <summary>The running launcher: its version and whether it is a personal build.</summary>
/// <param name="InformationalVersion">The assembly's informational version ("0.1.3+&lt;commit&gt;").</param>
/// <param name="Version">Its X.Y.Z (0.0.0 when it has none).</param>
/// <param name="IsPersonal">A personal build (package K28): the TsukiPersonalBuild metadata, a "-personal" version or PERSONAL_BUILD.txt beside the program.</param>
public sealed partial record LauncherBuild(string InformationalVersion, ReleaseVersion Version, bool IsPersonal)
{
    /// <summary>Marker written next to personal builds.</summary>
    public const string PersonalNote = "PERSONAL_BUILD.txt";

    /// <summary>The metadata key of a personal build (src/Tsuki.PersonalIcon.targets).</summary>
    public const string PersonalKey = "TsukiPersonalBuild";

    /// <summary>Reads the build of <paramref name="assembly"/> installed in <paramref name="appDirectory"/>.</summary>
    public static LauncherBuild Of(Assembly assembly, string appDirectory)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        string info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        ReleaseVersion version = ReleaseVersion.TryParseInformational(info, out ReleaseVersion v) ? v : default;
        bool personal = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(m => m.Key == PersonalKey && string.Equals(m.Value, "true", StringComparison.OrdinalIgnoreCase))
            || info.Contains("-personal", StringComparison.OrdinalIgnoreCase)
            || File.Exists(Path.Combine(appDirectory, PersonalNote));
        return new LauncherBuild(info, version, personal);
    }
}
