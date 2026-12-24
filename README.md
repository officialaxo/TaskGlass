# TaskGlass

A liquid glass taskbar for Windows. It hides the normal taskbar and puts a floating, rounded glass bar in its place that still does a taskbar's job. The glass is live: it bends whatever is behind it.

## Features

- One clear glass bar per monitor, or tinted with your Windows accent color
- Pinned and running apps, with window previews, drag to reorder, pin and unpin, and recent files
- Notification badges on app icons, and a highlight on apps that want attention
- Glass Start menu and search (apps, settings, files)
- Glass panels for volume, network, calendar and notifications
- Quick toggles: Bluetooth, night light, dark mode, keep awake and more
- Music controls with album art, and CPU, memory and GPU load
- Tray icons, and a clock with seconds and the day of the week
- A pixel axolotl that swims in the glass, climbs out to walk or nap, and makes a :3 face when you click it
- Gets out of the way of full-screen games and videos

## Requirements

- Windows 10 version 2004 or later, 64-bit. Built and tested on Windows 10 22H2. It is written with Windows 11 in mind but has not been tested there yet.
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) to build it, or the .NET 8 Desktop Runtime to run a finished build

## Build and run

```
dotnet build -c Release -o dist
dist\TaskGlass.exe
```

Exit TaskGlass before building again, because Windows locks the running file.

## Using it

| Do this | To get |
| --- | --- |
| Windows key | Start (can be changed in settings) |
| Win+S or Win+Q | Search |
| Win+A | Quick toggles |
| Right-click an empty part of the bar | Settings, Task Manager, Exit |
| Middle-click an app | A new window |

Settings are saved in `settings.json` next to `TaskGlass.exe`.

Exiting brings the normal taskbar back. A small second process does the same if TaskGlass crashes or is killed. If the taskbar ever stays hidden, restart Windows Explorer from Task Manager.

## How it works

Everything is C# and WPF, with no packages to install.

| File | What it does |
| --- | --- |
| `App.cs` | Startup, monitors and shared timers |
| `Glass.cs` | Captures the screen behind the bar and bends it into glass |
| `Bar.cs` | The bar itself |
| `Shell.cs` | Settings, and hiding and restoring the Windows taskbar |
| `Apps.cs`, `Recent.cs`, `Previews.cs` | App icons, recent files and window previews |
| `Badges.cs` | Notification badges on app icons |
| `StartMenu.cs`, `Search.cs` | Start menu and search |
| `Popups.cs`, `Panels.cs`, `Quick.cs`, `SettingsPanel.cs` | Glass menus and panels |
| `Audio.cs`, `Network.cs`, `Media.cs`, `Notices.cs`, `Stats.cs`, `Tray.cs` | Information from Windows |
| `Flyouts.cs`, `WinKey.cs` | Windows' own menus, and the Windows key |
| `Axolotl.cs`, `AxolotlArt.cs` | The axolotl |
| `Native.cs`, `Ui.cs` | Windows API calls and shared controls |

## Privacy

TaskGlass sends nothing anywhere. The screen behind the glass is only held in memory long enough to draw it. Choosing "Search the web" opens Google in your browser.

The Windows key is handled by a keyboard hook, which some antivirus programs may point out. It only acts on Windows key shortcuts and stores nothing; see `src/WinKey.cs`.

## License

[MIT](LICENSE). Windows and the Windows logo are trademarks of Microsoft. This project is not affiliated with Microsoft.
