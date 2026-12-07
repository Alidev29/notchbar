# NotchBar

[العربية](README.md) · **English**

A small notch at the top-center of your Windows screen. It shows the **clock**, and when something plays (YouTube, Spotify, …) it shows the **track** with playback controls.
Built to be **very light** on your PC.

<p align="center"><i>Small while you work → grows when you rest the mouse on it</i></p>

## Features

- **Clock** all the time, and the date when expanded.
- **Now playing**: artwork, title, channel or artist, progress bar.
- **Full control**: play/pause, previous, next, and click the bar to jump within the track.
- **Several sources**: the mouse wheel over the notch moves between them (stopping at the first and the last), or click a source at the bottom of the expanded notch.
- **Click the title** to go to its browser tab or app. (Can be turned off)
- **Sounds**: volume and mute for every app that plays sound, games included.
- **Output per app**: a button next to each app in the sound list opens your devices (speakers, headphones, HDMI display…) so you can choose where its sound goes, or "Automatic — Windows default".
- **New track peek**: the notch opens for two seconds to show what started playing, then shrinks back.
- **Timer and Pomodoro**: click the clock on the expanded notch for a 5 / 10 / 15 / 30 / 60 minute timer, or a Pomodoro session (25/5 or 50/10, 4 rounds then a long break). Between phases the notch grows a little and offers a button to start the break or the next round when you're ready. The countdown shows on the small notch, with a sound when time is up.
- **Battery**: level on the expanded notch, and an icon on the small one while charging or below 20%.
- **Microphone**: a red dot while any app uses it, with a mute button on the expanded notch. To hide it for a while (e.g. while recording your screen): right-click the NotchBar icon in the taskbar → "Hide the microphone indicator".
- **Pause the other source** automatically when a new one starts. (Optional)
- **Hover delay**: instant, 0.3, 0.6, 1 or 1.5 seconds.
- **Click through the small notch**: buttons of the app underneath stay clickable; the notch expands when the mouse rests on it. (Can be turned off)
- **Background opacity** from 30% to 100%, with a "Default" button.
- **Fullscreen** (games or video): it hides, and comes back when you move the mouse to the top edge. (Configurable)
- **3 shapes**: attached, mini, glass.
- **Mods (preview)**: new shapes and colors for the notch, and animated backgrounds, some moving with the sound. Anyone can make one with a text file; they are drawings only and can't run programs. [How to make a mod](docs/MODS.md)
- **Dark / light / follow Windows**, **5 accent colors**, digits **12:45 or ١٢:٤٥**, **12 or 24 hour** clock.
- **English or Arabic**, or follow the Windows display language.
- Starts with Windows (can be turned off).

## Download and run

1. From the [Releases](../../releases) page, download one of:
   - `NotchBar-win-x64.zip` (about 64 MB): runs on any PC, nothing to install. **If unsure, pick this one.**
   - `NotchBar-win-x64-small.zip` (about 6 MB): needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0). If it's missing, Windows shows a download link when you start it.
2. Unzip and run `NotchBar.exe`.
3. The notch appears at the top of the screen, with a small icon next to the clock in the taskbar.

> Windows SmartScreen may warn you because the file isn't signed: click "More info", then "Run anyway".

**Settings:** click the NotchBar icon in the taskbar, or right-click the expanded notch.
**Quit:** right-click the NotchBar icon in the taskbar → "Quit NotchBar".

Works on Windows 10 (version 2004 or newer) and Windows 11, 64-bit.

## Why it's light

| | |
|---|---|
| Nothing polls in the background | Windows tells the app when the track changes |
| One timer, once a second | For the clock, fullscreen detection, timer, battery and microphone checks |
| Drawn on the CPU | The window is tiny, so the GPU pipeline isn't loaded |
| Settings window | Only loaded while open, and its memory is released when closed |
| Animated sound bars | 20 frames per second only, and they stop when the notch expands or the sound stops |
| Taskbar icon | Plain Windows API, no extra libraries |
| Sound list | Reads levels only while open, and is fully released when closed |
| Go to tab | Looks for the tab only at the moment you click |

## Privacy

- **It never goes online**, collects no data and sends nothing anywhere.
- It only reads from Windows: what's playing, sound levels, which apps use the microphone (the same thing Windows shows in the taskbar), and the battery level. It never records or listens to the microphone.
- Settings and the error log are text files on your PC only, in `%AppData%\NotchBar`.

## Notes

- Sound shows from any app that appears in the Windows media flyout (the volume button in the taskbar). Apps that don't appear there won't appear in the notch.
- It runs on the main display only.
- Two videos in **the same browser**: the browser usually reports only one of them to Windows.
- Volume and output are **per app**, not per tab (to route Chrome tabs to different speakers, use an extension such as AudioPick).
- The output choice uses the same mechanism as Windows' "Sound settings → Volume mixer / App volume and device preferences", and Windows remembers it per app. Some apps need their sound stopped and restarted to switch. Microsoft doesn't document this interface, so if it doesn't work on a PC the button hides itself.
- The "glass" shape is transparent without a blur effect in this version.
- Settings are saved in `%AppData%\NotchBar\settings.json`, and the error log (if any) in `log.txt` next to it.
- **Found a problem?** Settings → About → "Report a problem", and attach the error log if there is one.

## Build from source

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) on Windows:

```bash
dotnet run --project src/NotchBar
```

Single exe (full build):

```bash
dotnet publish src/NotchBar -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

Small build (needs the .NET 8 Desktop Runtime):

```bash
dotnet publish src/NotchBar -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish-small
```

Every push to `main` builds both automatically (GitHub Actions), and every `v*` tag creates a release.

## Project layout

```
src/NotchBar/
  App.cs                    Start-up, single instance, wiring
  NotchWindow.xaml(.cs)     The notch: sizes, animation, fullscreen, menu, timer, status
  SettingsWindow.xaml(.cs)  Settings window
  Services/
    MediaService.cs         Playing sources and their controls (Windows Media Controls)
    AudioMixer.cs           Volume per app (Windows Core Audio)
    AudioPolicy.cs          Output device per app
    SourceFocus.cs          Go to the track's tab or app
    AppSettings.cs          Load and save settings
    ThemeManager.cs         Dark and light colors
    TrayIcon.cs             Taskbar icon
    Native.cs               Windows calls (fullscreen, memory, …)
    ClockFormat.cs          Time, date and digits
    Lang.cs                 Arabic and English
    FocusTimer.cs           Timer and Pomodoro
    Power.cs                Battery
    Mic.cs                  Microphone use and mute
    Log.cs                  Error log
    AutoStart.cs            Start with Windows
    ModManager.cs           Reads mods and watches their folder
    ModXaml.cs              Checks mod drawings and loads them safely
    ModData.cs              What mods can draw with (sound level, track…)
mods/                       Example mods (copied to the mods folder on first run)
docs/MODS.md                How to make a mod
docs/mockups/               Design mockups (HTML)
```

## License

[MIT](LICENSE): use, change and share it freely, keeping the license notice. Changes between versions are in [CHANGELOG.md](CHANGELOG.md).
