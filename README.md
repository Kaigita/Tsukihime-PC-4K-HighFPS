# Tsukihime PC port · Enhanced 1.0.8 for Windows x64

<p align="center"><img width="520" alt="Tsukihime logo" src="assets/branding/tsukihime-logo.png" /></p>

The **[setup guide](docs/SETUP_GUIDE.md)** covers everything in detail. Windows downloads include it as `SETUP_GUIDE.txt`, also on the launcher's Help & about page.

**Windows 增强版** · 下载此分支发布页的 **Tsuki-Enhanced-1.0.8-win-x64.zip**，完整解压后运行 **TsukihimeLauncher.exe**。请自行提供 PS4 游戏文件。启动器右上角可以切换中文与英文。两个增强选项首次运行均开启，帧率默认为自动。详见[中英文说明](docs/ENHANCED.md)。

**Windows Enhanced** · This fork is based on [upstream v0.1.12](https://github.com/Take00C/Tsukihime-Native-PC-Port/tree/v0.1.12). Its Windows ZIP includes both programs and the runtime. The launcher has no online updater. See the [enhanced edition guide](docs/ENHANCED.md) for display behavior, manual upgrades and source builds. Linux and macOS instructions below describe the upstream ports.

A native Windows and Linux port of *TSUKIHIME -A piece of blue glass moon-*, with an experimental macOS build. It plays your own extracted PS4 game files directly, without converting them.

## Download and play

First get your game files: dump your own copy from your PS4, or extract your own `.pkg` backup, into a folder containing `eboot.bin`, `image/`, `data/` and `sce_sys/`. If you have the update, keep its folder next to the game folder.

### Windows

1. Download the **Tsuki-Enhanced-1.0.8-win-x64.zip** asset from this fork's release and extract the entire ZIP into a writable directory. The source archive is for developers.
2. Start `TsukihimeLauncher.exe`.
3. On **Game files**, click **Browse…** and pick your game folder. The ready check distinguishes missing files from playable variations of the game.
4. Optional: choose your language, windowed or fullscreen, and create a desktop shortcut.
5. Press **PLAY**. Next time you can start `Tsukihime.exe` or the shortcut directly.

Everything it needs is included: no .NET, Python or emulator to install.

### Linux

1. Download `Tsukihime-vX.Y.Z-linux-x64.tar.gz` from [Releases](https://github.com/Take00C/Tsukihime-Native-PC-Port/releases).
2. Extract it and run `./TsukihimeLauncher` in the extracted folder.
3. On **Game files**, click **Browse…** and pick your game folder, then press **PLAY**. (Or run `./Tsukihime --game /path/to/CUSA47999`.)

.NET, SDL and FFmpeg are included. Steam Deck uses the same download: see the **Steam Deck** section of the [Linux guide](docs/LINUX.md).

### macOS (experimental)

1. Download the Apple silicon (`macos-arm64`) or Intel (`macos-x64`) ZIP from [Releases](https://github.com/Take00C/Tsukihime-Native-PC-Port/releases). **About This Mac** says **Chip** on Apple silicon, **Processor** on Intel.
2. Safari unzips it; otherwise double-click it in Finder. Move `Tsukihime.app` to Applications.
3. Open it. When macOS says it was not opened, click **Done**, then within an hour use **System Settings > Privacy & Security > Open Anyway**.
4. On **Game files**, pick your game folder and press **PLAY**.

It has not been tested on a real Mac yet: please [report problems in Issues](https://github.com/Take00C/Tsukihime-Native-PC-Port/issues). Details: [macOS guide](docs/MACOS.md).

### Updating

- **Windows Enhanced**. Close the game and launcher, back up your profile, then extract the next Enhanced ZIP into a new directory. Copy the complete portable save folder over before first launch if you use portable mode. A normal profile is shared between installations.
- **Upstream Linux and macOS**. Follow the update instructions for the corresponding upstream release.

Saves, settings and your game folder are kept: `%APPDATA%\Tsuki` (Windows), `~/.config/Tsuki` (Linux), `~/Library/Application Support/Tsuki` (macOS).
On Windows and Linux, an existing `save` folder beside the programs enables portable saves; the Saves page copies profiles safely, and relative game paths resolve from the program folder.

## Requirements

- Windows 10 or 11, 64-bit, Linux x86-64, or macOS 15 or newer (experimental).
- A graphics driver supporting OpenGL 3.3. Integrated graphics are supported.
- Your own extracted PS4 game files (`CUSA47999`, about 44 GB).
- About 260 MB for the Windows port, separate from the game files.
- On Linux, glibc 2.34 or newer; the launcher also needs fontconfig and FreeType. A source build also needs FFmpeg 9 shared libraries; the Linux guide lists them.

The game files are only read, never changed. The setup guide explains the supported folder layouts, including separate base-game and update folders.

## Features

- Japanese, English, Simplified Chinese and Traditional Chinese, according to the languages in your files.
- Original voices, music, sound effects and movies.
- 140 save slots with thumbnails, quick save/load, backlog voice replay and rewind.
- Auto and skip modes, flowchart, gallery and PS4 or shadPS4 save import.
- The PS4's 30 trophies as achievements, with a launcher page and optional notifications in the game.
- Keyboard, mouse, PlayStation and Xbox controller support with matching button prompts.
- Windowed or borderless fullscreen, remembered window size and F12 screenshots.
- Optional text output for dictionary tools through native text hooks, the clipboard or a local WebSocket feed.

## Screenshots

<p align="center">
  <img width="48%" alt="Tsukihime PC port screenshot 1" src="https://github.com/user-attachments/assets/17b113af-6c33-4785-964b-e635377908fa" />
  <img width="48%" alt="Tsukihime PC port screenshot 2" src="https://github.com/user-attachments/assets/78e890b9-9da2-4d87-817c-40601b702f6f" />
  <img width="48%" alt="Tsukihime PC port screenshot 3" src="https://github.com/user-attachments/assets/b424d8e7-3434-41b7-ae4e-70e6535355f2" />
  <img width="48%" alt="Tsukihime PC port screenshot 4" src="https://github.com/user-attachments/assets/16ec727f-6bc6-49cc-9dcb-201d9c2febca" />
  <img width="48%" alt="Tsukihime PC port screenshot 5" src="https://github.com/user-attachments/assets/00a63570-0757-447a-b95c-a61624800b5f" />
  <img width="48%" alt="Tsukihime PC port screenshot 6" src="https://github.com/user-attachments/assets/28158d84-44d7-4974-b643-5d64e7fd4577" />
</p>

## Status and support

The port was developed against **CUSA47999, update 1.01**. Other builds are checked at startup and may be refused if required tables or files cannot be found. Only languages present in your game files are offered. Current source version is **0.1.12**. The Windows launcher also shows the fork version **1.0.8**. The Linux download is newer and less tested than the Windows one.

Report problems through Issues with reproduction steps and the relevant log. Include the build information and your operating system, graphics card and driver. See [CONTRIBUTING.md](CONTRIBUTING.md) for details. Do not attach game files, saves, story text or screenshots of the game.

## Credits and licence

Linux support and the shorter guides are by **CateDesu**. Menu code and effects include translations from [knife](https://github.com/AuroraWright/knife) by AuroraWright. The program uses FFmpeg, SDL3, .NET, Silk.NET, SDL3-CS, FFmpeg.AutoGen and, in the Unix launcher, Avalonia. Their credits, licences and translated-file notices are in [THIRD_PARTY.md](docs/THIRD_PARTY.md).

Source code is licensed under **MPL-2.0**. See [LICENSE](LICENSE).

This is an unofficial fan program, unaffiliated with TYPE-MOON, Aniplex, HuneX or Sony. TSUKIHIME and its assets belong to their rights holders. This program contains no game data and does not provide game files or links to sources of them. You must supply the files from your own copy.
