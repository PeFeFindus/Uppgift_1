# Cookie Clicker Bot

A Windows desktop app that automates clicking in Cookie Clicker running in
Opera. It also tracks Golden Cookies, reindeer, and wrinklers, and displays
purchase recommendations and session activity.

> This project is an unofficial fan-made tool and is not affiliated with or
> endorsed by the Cookie Clicker developers.

## Requirements

- Windows 10 or later
- .NET 10 SDK
- Opera desktop browser
- Cookie Clicker open in Opera

## Getting started

1. Start Opera with its DevTools endpoint bound to loopback. For example, from
   PowerShell:

   ```powershell
   & "C:\Program Files\Opera\launcher.exe" `
     --remote-debugging-address=127.0.0.1 `
     --remote-debugging-port=9222 `
     "--user-data-dir=$env:LOCALAPPDATA\CookieClickerBot\OperaProfile"
   ```

   If Opera is installed elsewhere, update the executable path. Using a
   separate browser profile can avoid conflicts with an already-running Opera
   instance.
2. In that Opera window, open
   [Cookie Clicker](https://orteil.dashnet.org/cookieclicker/).
3. Build and launch the app from this directory:

   ```powershell
   dotnet restore .\CookieClickerBot.csproj
   dotnet run --project .\CookieClickerBot.csproj
   ```

4. Choose the click batch size and click **Start bot**. Use **Settings** to
   configure wrinkler popping or optional image diagnostics.

The app connects to `127.0.0.1:9222`. Keep the DevTools endpoint on loopback:
it provides control of the browser and should not be exposed to a network.

## Detection and image processing

`CookieClickerAutomation` owns the CDP connection, game actions, and run loop.
`CookieDetector` parses game-state results and coordinates optional visual
checks; `CookieImageProcessor` owns OpenCV decoding and template matching.

The default detection path reads Cookie Clicker's live game state through the
Chrome DevTools Protocol (CDP). It evaluates the game's `Game.shimmers` and
`Game.wrinklers` collections to identify Golden Cookies, reindeer, and active
wrinklers. This browser/API path drives the bot's actions.

Optional image diagnostics provide a separate visual check:

1. In **Settings**, enable screenshot template matching and choose an image
   containing a Golden Cookie at the same on-screen scale as the game. No
   template image is included with the project.
2. At the configured interval, the app captures the page as a PNG over CDP.
   OpenCV decodes the screenshot and uses normalized cross-correlation
   (`CCoeffNormed`) to compare it with the selected template.
3. Matches above the configured confidence threshold appear in the detection
   results panel with confidence and screenshot coordinates. Up to ten
   overlapping matches are suppressed per screenshot.

Image matching is diagnostic only: it does not click or replace browser/API
detection. It can be sensitive to template scale, animation, and visual
changes in the game.

## Settings and logs

Settings are stored at
`%LOCALAPPDATA%\CookieClickerBot\settings.json`. They include click batch size,
wrinkler-pop mode and timer, image-diagnostics enablement, template path,
confidence threshold, and screenshot interval.

The activity panel displays recent events and errors. A detailed log is written
to `%LOCALAPPDATA%\CookieClickerBot\logs\bot.log`.

## Build and publish

Build a Release version:

```powershell
dotnet build .\CookieClickerBot.csproj --configuration Release
```

To publish a self-contained 64-bit Windows build:

```powershell
dotnet publish .\CookieClickerBot.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained true
```

## Troubleshooting

- **Cookie Clicker tab not found:** confirm the game is open in Opera started
  with remote debugging on port `9222`.
- **Could not connect:** check that Opera is still running and that no other
  process is using port `9222`.
- **No image matches:** confirm diagnostics are enabled, the template file
  exists, and its scale resembles the game image. Image diagnostics are
  optional and do not affect the browser/API detector.
