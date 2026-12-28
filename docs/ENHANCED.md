# Tsuki Enhanced 1.0.9 · Windows x64

[中文](#中文) · [English](#english) · [Build from source](#build-from-source)

## 中文

### 第一次使用

1. 在 Windows 10 或 11 的 Intel / AMD 64 位电脑上，下载并完整解压 `Tsuki-Enhanced-1.0.9-win-x64.zip`。请使用可写目录，保留两个程序、所有动态库和子目录。需要支持 OpenGL 3.3 的显卡驱动。压缩包随附 .NET 10、SDL3 和 FFmpeg。
2. 运行 `TsukihimeLauncher.exe`。本包不含游戏、译文或存档。请准备自己的 PS4 游戏文件，在「游戏文件」页选中包含 `eboot.bin`、`image`、`data` 和 `sce_sys` 的文件夹。程序目录下的 `Game` 也可以被识别。主要适配版本为 CUSA47999 1.01。
3. 在首页启动游戏。第一次启动时，启动器跟随 Windows 界面语言。中文环境显示简体中文，其他环境或识别失败时显示英文。点右上角的 `中文` 或 `EN` 随时切换。选择保存在当前配置目录的 `launcher.locale` 中。游戏内的文字、配音和语言选项保持独立。

### 两个画面选项

| 选项 | 新配置 | 行为 |
| --- | --- | --- |
| 4K 渲染增强 | 开 | 内部合成画布为 3840 × 2160。关闭后为 1920 × 1080。输出仍按窗口或桌面实际尺寸适配。 |
| 高帧率 | 开，自动 | 自动跟随当前显示器刷新率，上限 240 FPS。可选 90、120、144、160、240，也可输入 61–240 的整数并按回车。关闭时上限为 60 FPS。 |

两个选项可以独立开关。下一次启动游戏时生效，旧配置中明确关闭的选项仍会关闭。帧率上限位于高帧率选项内。刷新率无法识别时按 60 Hz 处理。实际帧率取决于显示器、驱动和硬件负载，游戏逻辑仍按 60 Hz 推进。原始影片和逐帧素材的时间轴保持不变。非循环影片播完后，连续到达的逻辑帧会沿用最终播放时间，避免影片结束后计时继续增长。

4K 合成不会修改屏幕分辨率或重绘原画。在 720p、1080p 和 1440p 屏幕上，超采样会额外占用显存和渲染时间。若分配大画布失败，程序会尝试在本次运行中回退到 1080p。原版点阵字库、注音、颜色、描边和文字特效沿用游戏的数据。缩放、字形边缘采样和抗锯齿由渲染器处理。没有新增 AI 超分、DLSS 或插帧选项。Windows 的「全屏」使用无边框桌面窗口。

### 1.0.9 启动速度与首页横幅

启动器创建好窗口就显示首页。游戏目录和运行环境通过检查后就能开始游戏，无需等横幅或动画。读图期间，横幅位置延续窗口原有的深蓝渐变，下面的按钮不会移动。

原版背景和标题读好后一起淡入，时长约 0.25 秒。启动器没有设置固定等待时间。关闭 Windows 动画时图片直接显示。切回首页或重新检查同一目录不会重播横幅淡入。图片来自自己的游戏文件，只缓存在内存中。

未选择游戏或无法读取图片时，启动器仍然显示内置备用图。可以在「游戏文件」页更换目录。重新选择目录后，旧目录迟到的图片不会覆盖新结果。

### 1.0.7 首页快捷设置

- 「窗口尺寸」在首页「全屏」旁，与「显示」页同步。开启全屏后，两处尺寸选择都会变灰并锁定。关闭全屏会恢复上次的窗口尺寸。可选尺寸取决于所选显示器的可用区域。
- 首页底栏左侧改为「创建桌面快捷方式」，原先的状态摘要已移除。快捷方式直接启动游戏。替换同名快捷方式前会先请你确认。
- 「按键提示」里的「自动」会根据最近使用的键盘、鼠标或手柄切换提示图标。帧率的「自动」单独跟随显示器刷新率。

### 1.0.6 启动器说明

首页开关更名为「4K 渲染增强」，渲染方式和已有设置保持不变。「窗口尺寸」下方始终显示「仅影响窗口大小，与游戏内部渲染分辨率无关。全屏模式下不生效。」

### 1.0.5 显示设置修复

修复了在「显示」页点击窗口尺寸可能导致的闪退。分辨率、显示器、游戏语言和按键提示会在完成选择后保存。保存失败时，选中项会恢复原值。切换显示器时，暂时放不下的窗口尺寸仍会保留。

「窗口尺寸」只影响窗口模式。无边框全屏跟随桌面分辨率。在 1920 × 1080 或 2560 × 1440 窗口中，开启增强均以 3840 × 2160 合成，再缩到窗口大小。关闭后均以 1920 × 1080 合成。窗口选项只列出宽和高都不超过当前显示器可用区域 90% 的尺寸。

### 1.0.4 兼容性修复

除了原先的基准程序，Windows 版也识别 CUSA47999 1.01 的另一份已知程序。它必须同时匹配文件长度、完整 SHA-256、按内容定位的表地址和记录数。通过后，启动器显示就绪，游戏不会再弹出版本不匹配提示。日志仍区分两个版本。数据文件缺失、结构损坏或未知版本仍会分别报告。

### 手动升级和回退

Windows 启动器不检查、下载或安装新版本。旧配置中的 `update_check` 不会触发联网更新。游戏本身的基础包与补丁目录识别保持不变。

先退出游戏和启动器，备份配置与存档，把新 ZIP 解压到新目录。普通模式沿用 `%APPDATA%\Tsuki`。便携模式请把原来的整个 `save` 文件夹复制到新程序旁。移动后检查「游戏文件」的位置。保留原程序和备份，确认可正常读取进度后再整理旧目录。不要混用不同版本的 DLL。

## English

Extract **Tsuki-Enhanced-1.0.9-win-x64.zip** into a writable folder on 64-bit Windows 10 or 11. Keep both programs, all DLLs and subfolders together. The package includes .NET 10, SDL3 and FFmpeg. A graphics driver supporting OpenGL 3.3 is required. Supply your own extracted PS4 game files. The primary target is CUSA47999 1.01.

Open `TsukihimeLauncher.exe`. Use **Game files** to select the folder containing `eboot.bin`, `image`, `data` and `sce_sys`, or put that folder beside the programs under the name `Game`. Start the game from **Play**. More layouts are covered in the [setup guide](SETUP_GUIDE.md).

The Windows launcher follows the Windows UI language on first use. Chinese locales select Simplified Chinese. All others default to English. The small caption button switches immediately between English and Chinese. The choice is stored per profile in `launcher.locale`. The game's language is independent.

Both enhancements default to **on**. Explicit choices in existing profiles are respected. Changes apply on the next game launch.

- **4K Rendering Enhancement** doubles the internal render dimensions to 3840 × 2160. Final output fits the actual window or display. On lower-resolution displays this costs extra GPU time and memory. If allocating the larger targets fails, the renderer can retry at 1080p for that session. Turning this option off uses a 1920 × 1080 canvas. Original bitmap fonts, ruby, colors and scripted effects are retained. This build uses conventional GPU filtering and antialiasing.
- **High frame rate** defaults to Auto, following the active display up to 240 FPS. Choose 90, 120, 144, 160 or 240, or type a whole number from 61 to 240 and press Enter. The display and available performance limit actual presentation. An unknown refresh rate falls back to 60 Hz. Turning this option off caps presentation at 60 FPS. Game logic runs at 60 Hz and movies retain their original timing. After a non-looping movie ends, extra ticks retain its last timestamp.

Windows fullscreen uses a borderless desktop window. The launcher does not check for, download or install releases. A legacy `update_check` key has no effect on Windows. Local game patch detection is independent of program updates.

To upgrade manually, close both programs, back up your profile and extract the new ZIP into a fresh directory. Normal profiles stay in `%APPDATA%\Tsuki`. In portable mode, copy the complete `save` folder next to the new executables before launching. Check relative game paths after moving. Keep the old programs and backup until you verify your progress.

## Faster startup and the Play banner in 1.0.9

The launcher shows its window as soon as it is built. You can start the game as soon as the required checks pass. The banner area keeps the window's own blue gradient while the artwork loads, so the controls stay in place.

The moon and logo fade in together over 250 ms when ready. There is no fixed wait. Turning off Windows animations skips the fade. Returning to Play or checking the same folder again does not replay it. The artwork comes from your game files and stays in memory.

When no game is configured or the art is unreadable, the launcher uses its built-in banner. Choose another folder on **Game files**. A delayed result from the previous folder cannot overwrite the new artwork.

## Play page in 1.0.7

- **Window size** sits beside **Fullscreen** on Play and shares its value with Display. Fullscreen locks both selectors. Switching back restores your window size. Available presets depend on the selected monitor's work area.
- **Create desktop shortcut** replaces the status line on the left of the Play footer. The shortcut launches the game directly. Replacing an existing link requires confirmation.
- **Auto** under **Button prompts** follows your last input device. The separate frame rate **Auto** follows your display's refresh rate.

## Launcher wording in 1.0.6

The Play page now calls the option **4K Rendering Enhancement**. The Window Size hint stays the same for every preset and display mode. Rendering and saved preferences are unchanged.

## Display settings in 1.0.5

Fixed a Windows launcher crash when selecting a window size. Window size, monitor, game language and button prompt lists now commit a completed selection and restore the last saved choice if a write fails. A size that temporarily does not fit another monitor stays saved.

Window size applies only in windowed mode. Borderless fullscreen follows the desktop resolution. A 1920 × 1080 or 2560 × 1440 window receives a 3840 × 2160 render with the enhancement on and a 1920 × 1080 render with it off. Presets must fit within 90% of both work area dimensions.

## Compatibility in 1.0.4

The original CUSA47999 1.01 binary and a second registered 1.01 binary are distinguished by length and full SHA-256. The second also needs all table addresses and record counts to match after content lookup. The launcher, game and strict developer commands now use the same result. Logs still identify the variant. Other releases keep the upstream content-based checks.

## Build from source

This Windows fork is based on [v0.1.12](https://github.com/Take00C/Tsukihime-Native-PC-Port/tree/v0.1.12), commit `228ccf5698ee5fbc1545e62bbbdda9200d513205`. The launcher shows the fork version alongside the upstream version. Upstream Linux and macOS workflows are separate.

Use a fresh source tree, PowerShell 7, a Windows x64 .NET 10 SDK and NuGet access. The release was built with SDK 10.0.405. Provide the extracted [upstream Windows release](https://github.com/Take00C/Tsukihime-Native-PC-Port/releases/tag/v0.1.12) as the source of the four FFmpeg DLLs. The packaging script checks each DLL against the pinned hashes, publishes into an empty location, runs the distribution check, and verifies the extracted ZIP. It needs no game files. Run from the source root.

```powershell
pwsh.exe -NoProfile -File .\tools\Publish-Enhanced.ps1 -DependencyDirectory "D:\Tsuki-v0.1.12" -OutputDirectory "D:\Tsuki-output"
```

Only the ZIP in the output folder is the player download. The source ZIP, matching FFmpeg source archive and checksums are separate release assets. For credits and component licenses see [THIRD_PARTY.md](THIRD_PARTY.md), [LICENSE](../LICENSE) and the notices in the binary package's `licenses` folder. The FFmpeg revision is `e47273f4d9227152dcbf543cebaf9e2430ddbcc4`.

## Reproducing the data checks

Use a private checkout, your own CUSA47999 data, Python 3.14 with the packages from `requirements-dev.txt`, and FFmpeg 9 plus ffprobe on PATH. Local references never belong in a release. For the full data suite, set up the upstream fixtures first. The following commands cover the affected reference sets. Set `TSUKI_GAME_DIR` to the actual game root. Run in PowerShell 7 from the repository root with the virtual environment active.

```powershell
$env:PYTHONPATH = (Resolve-Path .\tools).Path
$env:TSUKI_GAME_DIR = "D:\Games\CUSA47999"
python -m oracle.engine_layout
python -m oracle.textbox export --game $env:TSUKI_GAME_DIR --procs 4
python -m oracle.script --game $env:TSUKI_GAME_DIR --procs 4
python -m oracle.audio --game $env:TSUKI_GAME_DIR
```

- The original frozen 601 layout results and exact ID list are absent from the public tree. The new generator uses the original layout routine in Unicorn. It follows the sampling rule in section 10.4 of `docs/formats/textbox.md` in the source archive with an explicit selection of 480 regular lines, 40 markup or dash cases, one empty line and 80 bubble layouts. Neither the Python model nor the C# renderer supplies the answers. The file includes both input fingerprints. Use a fresh private directory when switching datasets. The generator refuses to overwrite an existing file.
- Scripts, localized text and artwork are checked independently because patches can replace them separately. Known alternate expectations are selected by exact input hashes. The tests still compare the decoded scripts, labels, references, picture hashes and glyph records. The S4 sample count depends on the script-weighted selection. Generate the deep inventories and run `src/Spikes/S4.BigPicture/oracle/s4_oracle.py` before `python -m oracle.run slice --game $env:TSUKI_GAME_DIR --quick`.
- For the two 48 kHz AAC movie fixtures, different FFmpeg command-line builds can include padding in the last packet. The reference hashes only playable samples as specified by the stream duration. Missing or partial stereo frames and an entire extra AAC packet remain failures. The player output is still checked against the exact audio length and digest.
