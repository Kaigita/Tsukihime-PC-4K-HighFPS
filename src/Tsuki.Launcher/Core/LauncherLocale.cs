namespace Tsuki.Launcher.Core;

/// <summary>Launcher-only preference. Never read or write the game's language, settings.ini or save.dat here.</summary>
public static class LauncherLocale
{
    /// <summary>Adjacent to launcher.log, also carried by the portable profile copy.</summary>
    public const string FileName = "launcher.locale";

    /// <summary>Recognised preferences win. A Chinese Windows UI selects simplified Chinese, otherwise English.</summary>
    public static bool IsChinese(string? preference, string? uiLanguage)
    {
        string? selected = preference?.Trim();
        if (string.Equals(selected, "zh", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(selected, "en", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(uiLanguage, "zh", StringComparison.OrdinalIgnoreCase)
            || uiLanguage?.StartsWith("zh-", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>A missing, oversized, damaged or inaccessible file behaves like a first run.</summary>
    public static bool Load(string directory, string? uiLanguage)
    {
        try
        {
            using var file = File.OpenRead(Path.Combine(directory, FileName));
            if (file.Length is > 0 and <= 32)
            {
                using var reader = new StreamReader(file);
                return IsChinese(reader.ReadToEnd(), uiLanguage);
            }
        }
        catch (Exception e) when (FileProblem(e))
        {
            // A preference is optional, including when the profile has not been created yet.
        }

        return IsChinese(null, uiLanguage);
    }

    /// <summary>Persist an explicit selection. A failed write leaves the current UI usable.</summary>
    public static bool TrySave(string directory, bool chinese)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, FileName);
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            using var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            file.Write(chinese ? "zh"u8 : "en"u8);
            file.SetLength(2);
            return true;
        }
        catch (Exception e) when (FileProblem(e))
        {
            return false;
        }
    }

    private static bool FileProblem(Exception e) => e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
