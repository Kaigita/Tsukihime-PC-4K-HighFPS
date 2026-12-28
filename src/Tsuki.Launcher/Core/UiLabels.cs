namespace Tsuki.Launcher.Core;

/// <summary>Short, fixed labels supplied by the launcher. Unknown strings pass through unchanged.</summary>
internal static class UiLabels
{
    private static readonly Dictionary<string, string> Labels = CreateLabels();

    public static string Translate(string label) => Labels.GetValueOrDefault(label, label);

    private static Dictionary<string, string> CreateLabels()
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Play"] = "首页",
            ["Game files"] = "游戏文件",
            ["Display"] = "显示",
            ["Language & sound"] = "语言与声音",
            ["Controls"] = "操作",
            ["Saves"] = "存档",
            [LauncherTexts.AchievementsTitle] = "成就",
            ["Help & about"] = "帮助与关于",
            ["PLAY"] = "开始游戏",
            ["RUNNING"] = "运行中",
            ["Create"] = "创建",
            ["Replace"] = "替换",
            ["Restore"] = "恢复",
            ["Import"] = "导入",
            ["Restore this backup?"] = "恢复此备份？",
            ["Import this PS4 save?"] = "导入此 PS4 存档？",
            ["Replace the shortcut?"] = "替换快捷方式？",
            ["Replace the shortcuts?"] = "替换这些快捷方式？",
            ["Unknown"] = "未知",
            ["unknown"] = "未知",
            ["not detected"] = "未检测到",
            ["No controller detected"] = "未检测到手柄",
            ["Choose Auto or enter 61–240 FPS."] = "请选择自动，或输入 61 到 240 之间的整数。",
            ["Could not save settings.ini."] = "无法保存 settings.ini，请检查写入权限。",
            ["There is no log yet. The game writes one each time it runs."] = "还没有日志。运行游戏后会自动生成。",
            ["There is nothing to back up yet."] = "还没有可备份的存档。",
            ["Close and reopen the launcher before using the profile you just copied."] = "请重新打开启动器后再使用刚复制的用户数据。",
            ["The game program or its libraries are missing (see Help)."] = "缺少游戏程序或依赖库，请查看帮助。",
            ["The game files are not complete: see the problems on this page."] = "游戏文件不完整，请查看本页列出的问题。",
            ["Choose your game folder first."] = "请先选择游戏目录。",
            [LauncherTexts.GameAlreadyRunning] = "游戏已在运行。",
            [LauncherTexts.PortableCopyRunning] = "请等待用户数据复制完成。",
            ["The game is already running in another window."] = "游戏已在其他窗口中运行。",
            ["Enter / Space / Z / left click"] = "Enter / 空格 / Z / 鼠标左键",
            ["Esc / right click"] = "Esc / 鼠标右键",
            ["Arrow keys"] = "方向键",
            ["Ctrl (held)"] = "按住 Ctrl",
            ["Tab / middle click (wheel button)"] = "Tab / 鼠标中键",
            ["Mouse wheel up / Page Up / I"] = "滚轮向上 / Page Up / I",
            ["Mouse wheel / Page Up / Page Down"] = "滚轮 / Page Up / Page Down",
            ["Backspace (held)"] = "按住 Backspace",
            ["Advance the text, decide in menus"] = "推进文本，在菜单中确认",
            ["System menu in the story; back in menus; on the title, asks to quit"] = "剧情中打开系统菜单，菜单中返回，标题画面请求退出",
            ["Back in menus; hide or show the message window"] = "菜单中返回，隐藏或显示文本框",
            ["Hide or show the message window"] = "隐藏或显示文本框",
            ["Move the cursor; Up opens the mode panel in the story"] = "移动光标，剧情中按上键打开模式面板",
            ["Move the cursor in the menus (same as the arrow keys)"] = "在菜单中移动光标（同方向键）",
            ["Previous / next tab or page in menus"] = "切换到上一页或下一页",
            ["Fast-forward"] = "快进",
            ["Toggle latched skip"] = "开启或关闭持续跳过",
            ["Toggle auto mode"] = "开启或关闭自动模式",
            ["Backlog (in the story)"] = "剧情中查看历史文本",
            ["Scroll lists and pages in menus"] = "在菜单中滚动列表或页面",
            ["Rewind (back in menus)"] = "回退，菜单中返回",
            ["Quick save / quick load"] = "快速保存 / 快速读取",
            ["Next / previous scene"] = "下一场景 / 上一场景",
            ["Replay the voice"] = "重播语音",
            ["System menu; copy a slot in the save list"] = "打开系统菜单，存档列表中复制存档",
            ["Delete the slot under the cursor in the save list"] = "删除当前选中的存档",
            ["Fullscreen on / off (the same as Config › System › Display Mode)"] = "切换全屏与窗口模式",
            ["Screenshot: a PNG at the window's size into Pictures › Tsukihime (a short message follows; Config › System › Screenshot Notify turns it off). Print Screen stays Windows' own"] = "按窗口尺寸保存 PNG 至“图片 › Tsukihime”。可在 Config › System › Screenshot Notify 关闭截图提示。Print Screen 仍由 Windows 处理。",
            ["Platinum"] = "白金",
            ["Gold"] = "金",
            ["Silver"] = "银",
            ["Bronze"] = "铜",
            [LauncherTexts.AchievementEarned] = "已解锁",
            [LauncherTexts.AchievementLocked] = "未解锁",
            [LauncherTexts.AchievementsNothingEarned] = "尚未解锁成就。继续推进剧情即可获得。",
            [LauncherTexts.AchievementsNothingLocked] = "已解锁所有成就。",
        };

        for (int id = 0; id <= 30; id++)
        {
            labels[LauncherTexts.AchievementsTab(LauncherTexts.AchievementsTabAll, id)] = $"全部 ({id})";
            labels[LauncherTexts.AchievementsTab(LauncherTexts.AchievementsTabEarned, id)] = $"已解锁 ({id})";
            labels[LauncherTexts.AchievementsTab(LauncherTexts.AchievementsTabLocked, id)] = $"未解锁 ({id})";
            if (id < 30)
            {
                var (name, detail) = Achievement(id);
                labels[LauncherTexts.AchievementFallbackName(id)] = name;
                labels[LauncherTexts.AchievementDetail(id)] = detail;
            }
        }

        return labels;
    }

    private static (string Name, string Detail) Achievement(int id) => id switch
    {
        0 => ("全部成就", "获得其他所有成就。"),
        <= 4 => ($"第 {id} 天", $"完成第 {id} 天。"),
        <= 13 => ($"爱尔奎特线 · 第 {id} 天", $"完成爱尔奎特线第 {id} 天。"),
        14 => ("爱尔奎特线 · 最后一天", "完成爱尔奎特线。"),
        <= 23 => ($"希耶尔线 · 第 {id - 10} 天", $"完成希耶尔线第 {id - 10} 天。"),
        24 => ("希耶尔线 · 第 14 天（路线一）", "完成通往希耶尔线第一个结局的第 14 天。"),
        25 => ("希耶尔线 · 第 14 天（路线二）", "完成通往希耶尔线第二个结局的第 14 天。"),
        26 => ("希耶尔线 · 第一个结局", "达成希耶尔线第一个结局。"),
        27 => ("希耶尔线 · 第二个结局", "达成希耶尔线第二个结局。"),
        28 => ("第一课", "参加一次希耶尔的课程。"),
        _ => ("全部课程", "参加希耶尔的全部 25 节课。"),
    };
}
