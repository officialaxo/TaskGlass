# TaskGlass

A liquid glass taskbar for Windows. It hides the normal taskbar and puts a floating, rounded glass bar in its place that still does a taskbar's job. The glass is live: it bends whatever is behind it.

## Features

- One glass bar per monitor, in ten themes: clear, tinted, frosted, matte, smoke, pastel, iridescent, adaptive, aurora and chrome
- The same look on every monitor, or a theme, features and size of its own for each, with presets from everything to minimal
- Pinned and running apps, with window previews, drag to reorder, pin and unpin, and recent files
- Notification badges on app icons, and a highlight on apps that want attention
- Glass Start menu and search (apps, settings, files)
- Glass panels for volume, network, calendar and notifications
- A volume slider for every app
- Weather on the bar, with the next hours and days (off until you switch it on in the settings)
- Quick toggles: Bluetooth, night light, dark mode, keep awake and more
- Music controls with album art and a small visualizer, and CPU, memory and GPU load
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
| Right-click an app, a window preview or a tray icon | Its options |
| Middle-click an app | A new window |

In the settings, pick "Same on all" or a single screen at the top. Theme, features and size then count for that choice.

Settings are saved in `settings.json` next to `TaskGlass.exe`.

Exiting brings the normal taskbar back. A small second process does the same if TaskGlass crashes or is killed. If the taskbar ever stays hidden, restart Windows Explorer from Task Manager.

## How it works

Everything is C# and WPF, with no packages to install.

| File | What it does |
| --- | --- |
| `App.cs` | Startup, monitors and shared timers |
| `Glass.cs` | Captures the screen behind the bar and bends it into glass |
| `Bar.cs` | The bar itself |
| `Look.cs`, `Themes.cs` | How each bar looks and what is on it, and the kinds of glass |
| `Shell.cs` | Settings, and hiding and restoring the Windows taskbar |
| `Apps.cs`, `Recent.cs`, `Previews.cs` | App icons, recent files and window previews |
| `Badges.cs` | Notification badges on app icons |
| `StartMenu.cs`, `Search.cs` | Start menu and search |
| `Popups.cs`, `Panels.cs`, `Quick.cs`, `SettingsPanel.cs` | Glass menus and panels |
| `Audio.cs`, `Network.cs`, `Media.cs`, `Notices.cs`, `Stats.cs`, `Tray.cs` | Information from Windows |
| `Mixer.cs` | Volume per app |
| `Weather.cs` | Weather on the bar and its panel |
| `Visualizer.cs` | The moving wave next to the song |
| `Flyouts.cs`, `WinKey.cs` | Windows' own menus, and the Windows key |
| `Axolotl.cs`, `AxolotlArt.cs` | The axolotl |
| `Extras.cs` | Hooks for your own additions, from an optional `private` folder that is not in this repository |
| `Native.cs`, `Ui.cs` | Windows API calls and shared controls |

## Privacy

TaskGlass sends nothing anywhere, with one exception you have to switch on yourself: weather. It asks [Open-Meteo.com](https://open-meteo.com/) every half hour and sends a position rounded to about 10 km, either from Windows or from the city you pick, plus the city names you search for. The screen behind the glass is only held in memory long enough to draw it. The visualizer listens to what your speakers play, never the microphone, only while music plays, and keeps none of it. Choosing "Search the web" opens Google in your browser.

The Windows key is handled by a keyboard hook, which some antivirus programs may point out. It only acts on Windows key shortcuts and stores nothing; see `src/WinKey.cs`.

## License

Weather data comes from [Open-Meteo.com](https://open-meteo.com/) (CC BY 4.0; its free service is for non-commercial use).

[MIT](LICENSE). Windows and the Windows logo are trademarks of Microsoft. This project is not affiliated with Microsoft.
