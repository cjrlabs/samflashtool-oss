# SamFlashTool

> Download official Samsung firmware and flash it on Windows, in guided steps.

**[samflashtool.com](https://samflashtool.com)** has the overview, screenshots and download.

SamFlashTool is a free Windows app for Samsung Galaxy phones and tablets. It looks up the firmware versions for a model
and region, downloads them directly from Samsung's servers and flashes them over Samsung's download mode (the
Odin protocol). Plug a device in and it reads model, region, installed firmware and bootloader version, and marks the
versions the device would reject.

[![Latest release](https://img.shields.io/github/v/release/cjrlabs/SamFlashTool-OSS?label=release&color=0066cc)](https://github.com/cjrlabs/SamFlashTool-OSS/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/cjrlabs/SamFlashTool-OSS/total?color=0066cc)](https://github.com/cjrlabs/SamFlashTool-OSS/releases)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011%20(x64)-0078d4)](https://github.com/cjrlabs/SamFlashTool-OSS/releases/latest)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

![SamFlashTool showing the firmware page of a Galaxy Tab A7](docs/screenshot.webp)

## What it does

- **Firmware:** lists the available versions for a model and region and downloads them from Samsung's servers (FUS),
  decrypting while downloading. Interrupted downloads resume. Afterwards it extracts the firmware and assigns the
  packages (BL, AP, CP, CSC or HOME_CSC).
- **Device:** reads model, region, installed firmware and bootloader version, over USB debugging (ADB) or in download
  mode. Versions the device would reject (bootloader downgrades) are marked.
- **Flash:** over Samsung's download mode, with MD5 checks, a summary before it starts and progress per package.
  "Keep data" (HOME_CSC) or "Clean install" (CSC). Restarts the device into download mode with one click.
- **Expert mode** (Settings, off by default): PIT and partitions, single images, CSC change, NAND erase and skipping
  checks. Turning it off resets all of these.

Every operation has a **Show details** log. The app is in English and German.

## Install

Download `SamFlashTool.App-stable-Setup.exe` from the
[latest release](https://github.com/cjrlabs/SamFlashTool-OSS/releases/latest) and run it. No admin rights needed. A
portable ZIP is attached to every release as well.

> The app isn't code-signed, so Windows SmartScreen may warn the first time. Choose **More info → Run anyway**.
> Every release is checked on VirusTotal before it goes up.

You also need Samsung's official USB driver (the app tells you when it's missing and links to Samsung's page) and a
USB cable. For automatic detection of a normally started device, turn on USB debugging; in download mode it isn't
needed.

**Updates:** the installed app checks this repository's releases at start and asks before it downloads anything. An
update is only installed if its feed carries our signature, so a fork or a hijacked account can't push one.
**Betas** are published as pre-releases here; watch or star the repository to see them. The app never switches to a
beta on its own.

Requires Windows 10 or 11 (x64).

## How it works

| Part | What it does |
|---|---|
| [samloader-rs](https://github.com/topjohnwu/samloader-rs) | The FUS client, downloader, PIT parser and Odin protocol are a C# port of samloader-rs 2.2.0 (Apache-2.0), itself derived from [Heimdall](https://git.sr.ht/~grimler/Heimdall) (MIT). |
| Samsung USB driver | Provides the COM port the device shows in download mode. The app finds it via SetupAPI; no libusb or WinUSB driver needed. |
| Android platform-tools | `adb` for device detection and the restart into download mode. Downloaded from Google on first start (pinned version, SHA-256 verified); an ADB server that is already running is reused. |
| [Velopack](https://github.com/velopack/velopack) | Installer and updates from this repository's GitHub releases, with our own ECDSA signature on the feed. |

## Build from source

Requires Windows x64 and the .NET SDK 10 or newer.

```bash
dotnet build SamFlashTool.sln                         # build everything
dotnet run --project src/SamLoader.Gui                # start the app
dotnet test SamFlashTool.sln                          # tests
dotnet publish src/SamLoader.Gui -c Release -r win-x64 -o artifacts/publish   # Native AOT
```

- The Native AOT publish needs Visual Studio with **Desktop development with C++**.
- `src/SamLoader.Cli` is a command line tool with the same commands as samloader-rs, for development and testing
  (`dotnet run --project src/SamLoader.Cli -- check-update -m SM-S931B -r EUX -a`).
- Your own builds don't update themselves; updates need the signature of the official releases.

## Caveats

- **Tested hardware:** flashing has been confirmed on one device so far (Galaxy Tab A7 SM-T505, bootloader protocol
  v3). Other devices and protocol versions should work the same way, but they are untested. Reports are welcome.
- **Windows only.** No macOS, Linux or ARM build is planned.

## What it won't do

SamFlashTool only installs official Samsung firmware. It doesn't remove account locks (FRP), unlock, root or force
downgrades. Samsung's and Google's binaries (firmware, USB driver, platform-tools) are never redistributed; the app
downloads them from the official source at runtime. Flashing, erasing and repartitioning always ask first, with a
summary.

## Privacy

**Your device data stays on your PC.** No account, no ads in the app, no telemetry.

**Internet connections** happen only for: update checks (GitHub), firmware versions and downloads (Samsung) and the
Android platform-tools (Google).

## Contributing

Issues are welcome: bugs, devices that behave oddly, ideas. SamFlashTool is developed in a private repository; every
release lands here as one commit with the complete source, tagged with its version. Pull requests are welcome too.
They are applied by hand and show up with the next release, credited to you.

| Where to start | Role |
|---|---|
| `src/SamLoader.Gui` | Avalonia UI: views, view models (MVVM, compiled bindings only), styles, strings, updates |
| `src/SamLoader.Core` | FUS client and downloader, PIT, Odin protocol, flashing, USB (COM port and a simulated device), ADB client |
| `src/SamLoader.Cli` | `samloader` command line tool (development and testing, not shipped) |
| `tests/SamLoader.Tests` | xUnit tests, including an end-to-end flash against the simulated device |

Ground rules: the code stays Native AOT clean (no reflection, `System.Text.Json` with source generation only), and
warnings are errors.

### Translations

Every visible string lives in `src/SamLoader.Gui/Resources/Strings.resx` (English) and `Strings.de.resx` (German). A
new string goes into both. A new language is a new `Strings.<code>.resx` plus an entry in the language list in
Settings.

### Device output

Logs must not contain real IMEIs or serial numbers. Replace them before you attach output to an issue or a pull
request.

## License

[GNU General Public License v3.0](LICENSE). Copyright © 2026 CJR Labs.

Third-party components keep their own licenses: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and
[licenses/](licenses/). The ported samloader-rs code remains under the Apache License 2.0 notice in
[licenses/](licenses/). SamFlashTool is an independent project and is not affiliated with Samsung. Samsung and Galaxy
are trademarks of Samsung Electronics Co., Ltd.

## Credits

Built by [CJR Labs](https://cjrlabs.com), on the shoulders of
[samloader-rs](https://github.com/topjohnwu/samloader-rs),
[Heimdall](https://git.sr.ht/~grimler/Heimdall),
[Avalonia](https://avaloniaui.net),
[Velopack](https://github.com/velopack/velopack),
[CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet),
[K4os.Compression.LZ4](https://github.com/MiloszKrajewski/K4os.Compression.LZ4) and the
[Inter](https://rsms.me/inter/) typeface.
