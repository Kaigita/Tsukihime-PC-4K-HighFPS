namespace Tsuki.Launcher.Core;

/// <summary>Format the Windows UI from the same structured data as the English view. No changes to the selected device, language or file path.</summary>
internal static class ChineseUi
{
    internal static string Status(LauncherProfile profile, MonitorEntry? monitor)
    {
        (int w, int h) = profile.EffectiveWindowSize(monitor?.WorkArea);
        string size = profile.Fullscreen
            ? monitor is null ? "全屏" : $"{monitor.Width} × {monitor.Height}  ·  全屏"
            : $"{w} × {h}  ·  窗口";
        string prompts = profile.Settings.Prompts switch
        {
            Tsuki.Ui.PromptSetting.Keyboard => "键鼠提示",
            Tsuki.Ui.PromptSetting.PlayStation => "PlayStation 提示",
            Tsuki.Ui.PromptSetting.Xbox => "Xbox 提示",
            _ => "自动提示",
        };
        return $"{size}  ·  {LauncherProfile.LanguageName(profile.Language).Native}  ·  {prompts}";
    }

    internal static string Save(SaveSummary save) => save.WriteError is not null ? "无法写入存档目录：" + save.WriteError
        : save.Error is not null ? "无法读取 save.dat：" + save.Error
        : !save.Exists ? "首次运行游戏时会创建存档" : $"{save.Slots} 个存档";

    internal static string Folder(GameFolderInfo folder) => folder.State switch
    {
        FolderState.NotSet => "请选择 CUSA47999 游戏目录。",
        FolderState.Missing => "游戏目录不存在。",
        FolderState.NotTheGame => "未找到 eboot.bin，请选择包含该文件和 image 文件夹的游戏目录。",
        FolderState.PkgFile => "请先解包 .pkg，再选择 CUSA47999 游戏目录。",
        FolderState.UpdateOnly => "只找到了更新目录，请将游戏本体目录放在同一级。",
        FolderState.Several => "此目录中有多个游戏，请选择其中一个。",
        FolderState.Incomplete => "游戏文件不完整，请检查下方的文件列表。",
        _ => folder.IsVerifiedBuild ? "就绪" : "就绪 · 与基准版本不同",
    };

    internal static string Chip(GameFolderInfo folder)
    {
        string title = folder.TitleId ?? "CUSA47999";
        return folder.State switch
        {
            FolderState.NotSet or FolderState.Missing => $"{title}  ·  未选择游戏目录",
            FolderState.Ready => $"{title}  ·  游戏版本 {folder.AppVersion ?? "未知"}" + (folder.IsVerifiedBuild ? "" : "  ·  与基准版本不同"),
            FolderState.Incomplete => $"{title}  ·  游戏文件不完整",
            _ => $"{title}  ·  请检查游戏目录",
        };
    }

    internal static string Build(GameFolderInfo folder)
    {
        if (folder.BuildName is not { } build)
        {
            return "未知";
        }

        const string known = "known build: ";
        return build.StartsWith(known, StringComparison.Ordinal)
            ? "已知版本 · " + build[known.Length..]
            : "版本信息 · " + build;
    }

    internal static string Title(GameFolderInfo folder) => folder.TitleId is null ? "未知"
        : $"{folder.TitleId}  ·  版本 {folder.AppVersion ?? "?"}" +
            (folder.IsReady && folder.SfoVersion is { } sfo && sfo != folder.AppVersion ? $"（param.sfo 标记为 {sfo}）" : string.Empty);

    internal static ReadyRow Localize(ReadyRow row, GameFolderInfo folder, string? appExe, IReadOnlyList<string> missing,
        IReadOnlyList<string> graphics, SaveSummary saves)
    {
        // The shared check remains authoritative for warnings and page navigation.
        (string title, string detail) = row.Title switch
        {
            "Game folder" => ("游戏目录", FolderDetail(folder)),
            "Game files" => ("游戏文件", folder.IsReady ? $"已检查 {folder.Archives} 个数据包和 {folder.Movies} 个视频"
                : folder.State == FolderState.Incomplete ? "游戏文件不完整，请查看“游戏文件”。" : "等待选择游戏目录"),
            "Game program" => ("游戏程序", appExe is null ? $"启动器目录中缺少 {GameLauncher.AppFileName}"
                : missing.Count > 0 ? "缺少 " + string.Join("、", missing) : "已找到游戏程序和 FFmpeg 动态库"),
            "Graphics" => ("图形设备", (graphics.Count == 0 ? string.Empty : graphics[0] + "。") + "游戏启动时会检查 OpenGL 3.3 支持。"),
            "Saves" => ("存档", Save(saves)),
            _ => (row.Title, row.Detail),
        };
        return row with { Title = title, Detail = detail };
    }

    private static string FolderDetail(GameFolderInfo folder)
    {
        if (!folder.IsReady)
        {
            return Folder(folder);
        }

        string update = folder.PatchFolder is { } patch ? $" · 更新目录 {Path.GetFileName(patch)}" : string.Empty;
        return $"{Chip(folder)}{update}";
    }
}
