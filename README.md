# Slate

**A clean, lightweight video player for Windows.**

Slate plays almost any video or audio file you throw at it, and gets out of the way while it does. It's built on [mpv](https://mpv.io), so it handles MKV, MP4, HEVC, AV1, HDR, subtitles and hardware decoding out of the box, with a simple dark interface instead of a wall of menus.

![Slate playing a video](docs/screenshot.png)

## Why Slate?

Slate started as a fix for a few everyday annoyances with VLC and other desktop players:

- **Resume that actually works.** Many players only save your position when they close cleanly, and then ask whether you want to continue. Slate saves every 15 seconds and when you switch files, so a crash, a forced shutdown or a flat laptop battery costs you 15 seconds at most. It doesn't ask; it just picks up where you were, with a short message and Backspace to start over. It recognises files by name and size, so moving your downloads into a library folder doesn't lose your place. Files you've finished start fresh instead of reopening at the credits.
- **Dark by default.** The window, title bar, controls and menus are all dark from the first launch. There are no skins to install and no settings to find.
- **Binge-friendly.** When an episode ends, the next file in the folder starts automatically, sorted the way Explorer sorts them, so episode 10 doesn't play before episode 2.
- **Nothing in the way.** There's no media library, no streaming services and no menus full of options you'll never use. In fullscreen, the controls float over the picture and disappear when you stop moving the mouse.
- **One window.** Double-clicking another file in Explorer plays it in the Slate window you already have, instead of opening a second player.

Under the hood, playback is handled by mpv, which is widely regarded as one of the best-quality video engines available.

## Download

Get the latest version from the **[Releases page](https://github.com/jusssig/slate/releases/latest)**:

- **Slate-Setup-x.y.z.exe**: installer. It adds a Start menu entry, can set Slate as your default player, and uninstalls cleanly. No admin rights needed.
- **Slate-x.y.z-portable.zip**: unzip it anywhere and run `Slate.exe`. Nothing gets installed.

Slate needs 64-bit Windows 10 or 11.

> **"Windows protected your PC"?** Slate isn't code-signed yet, so Windows SmartScreen warns about it the first time you run it. Click **More info › Run anyway**.

## Features

- **Plays nearly everything.** If mpv can play it, Slate can.
- **Reliable resume.** See above for how it works.
- **Plays the next file automatically.** You can turn this off from the right-click menu.
- **Dark interface throughout**, including a title bar that matches the app on Windows 11.
- **Keyboard media keys work**, with play/pause, next and previous even when Slate isn't the active window. It also appears in the Windows media flyout with the title and a seek bar.
- **Clean fullscreen.** The controls float over the video and fade away when you stop moving the mouse.
- **Seek bar previews.** Hover over the seek bar to see a preview frame, the time and the chapter name. Turn previews off from the right-click menu.
- **Frameless window mode.** Press B to hide the title bar for just the video in a window. Drag the video to move it, drag the edges to resize, and it remembers your choice.
- **Right-click menu** for audio tracks, subtitles (including loading external files), speed, aspect ratio, screenshots and always-on-top.
- **One window.** Opening another file from Explorer plays it in the window you already have.
- **Light.** There's no library manager, no streaming service, no updater running in the background. It's just a player.

## Keyboard shortcuts

| Key / mouse | Action |
|---|---|
| Space | Play / pause |
| ← / → | Seek 5 s (hold Shift for 30 s) |
| ↑ / ↓, mouse wheel | Volume |
| M | Mute |
| F, Enter, double-click | Fullscreen |
| Esc | Exit fullscreen |
| B | Show / hide the window frame |
| O, Ctrl+O | Open file |
| N / P, Page Down / Page Up | Next / previous file |
| Backspace | Start the current file from the beginning |
| . / , | Step one frame forward / back |
| S | Subtitles on / off |
| C / A | Cycle subtitle / audio track |
| Shift+S | Screenshot (saved to `Pictures\Slate`) |
| Right-click | Menu |

You can also drag files onto the window. If you drop several files, they're added as a playlist.

## Building from source

Slate is under 2,000 lines of C# (.NET 10, Windows Forms), with mpv doing the playback.

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), or run `winget install Microsoft.DotNet.SDK.10`.
2. Get **libmpv-2.dll**. It's not in the repo because it's too large for GitHub.
   - Download `mpv-dev-x86_64-<date>-git-<hash>.7z` from the [mpv-winbuild releases](https://github.com/zhongfly/mpv-winbuild/releases/latest). Click **Show all assets** to find it. Use the `-v3-` version instead for a slightly faster build on CPUs from about 2015 onwards.
   - Extract `libmpv-2.dll` into the project folder, next to `Slate.csproj`.
3. Run it:
   ```
   dotnet run
   ```

### Making a release

```
pwsh -ExecutionPolicy Bypass -File .\build-release.ps1 -Version 0.1.0
```

This creates the portable zip and, if [Inno Setup 6](https://jrsoftware.org/isinfo.php) is installed (`winget install JRSoftware.InnoSetup`), the installer as well. Both go in `dist\`.

### Code layout

| File | What it does |
|---|---|
| `Mpv.cs` | Small wrapper around the libmpv client API |
| `MainForm.cs` | The window, controls, shortcuts, fullscreen and right-click menu |
| `Controls.cs` | Custom-drawn buttons, sliders, the menu theme and floating windows |
| `Storage.cs` | Settings and resume positions (`%APPDATA%\Slate`) |
| `WindowsIntegration.cs` | Single-window mode, file associations, next file in folder |
| `MediaControls.cs` | Keyboard media keys and the Windows media flyout |
| `AboutForm.cs` | The About window |
| `Thumbnails.cs` | Seek bar preview frames |

## Contributing

Issues and pull requests are welcome. Slate aims to stay small and fast, so features that add heavy dependencies or background processes probably won't be merged. If in doubt, open an issue first.

## License

Slate is licensed under the [GNU GPL v3](LICENSE). It uses mpv and FFmpeg; see [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
