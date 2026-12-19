# Third-party notices

SamFlashTool is free software by CJR Labs, licensed under the GNU General Public License v3.0 (`LICENSE.txt` next to
the application). Source code: https://github.com/cjrlabs/SamFlashTool-OSS. It includes the third-party components
listed below. Each one remains under its own license; the full license texts are in the `licenses` folder next to the
application.

## 1. Ported source code

The firmware download (FUS), PIT, Odin protocol and flashing code is a C# port of the projects below. The port was
modified: translated from Rust to C#, the libusb backend removed, Windows SetupAPI port detection added, and further
changes since.

| Component | Version | License | License text | Source |
|---|---|---|---|---|
| samloader-rs (by topjohnwu) | 2.2.0 | Apache-2.0 | Apache-2.0.txt | https://github.com/topjohnwu/samloader-rs |
| Heimdall (flashing protocol; samloader-rs is a derivative of it) | — | MIT | Heimdall-MIT.txt | https://git.sr.ht/~grimler/Heimdall |

## 2. Compiled into SamFlashTool.exe (.NET / NuGet)

The application is compiled with .NET Native AOT, so the following libraries are part of the executable.

| Component | Version | License | License text |
|---|---|---|---|
| .NET runtime and libraries (incl. System.IO.Ports) | 10.0 | MIT | dotnet-runtime.txt, dotnet-runtime-THIRD-PARTY-NOTICES.txt |
| Avalonia (Avalonia, .Desktop, .Win32, .Skia, .HarfBuzz, .Themes.Fluent, .Fonts.Inter, …) | 12.1.6 | MIT | Avalonia.txt |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | CommunityToolkit.txt |
| SkiaSharp | 3.119.4 | MIT | SkiaSharp.txt |
| HarfBuzzSharp | 8.3.1.3 | MIT | HarfBuzzSharp.txt |
| MicroCom.Runtime | 0.11.6 | MIT | MicroCom.txt |
| Tmds.DBus.Protocol | 0.94.1 | MIT | Tmds.DBus.txt |
| K4os.Compression.LZ4, K4os.Compression.LZ4.Streams | 1.3.8 | MIT | K4os.Compression.LZ4.txt |
| K4os.Hash.xxHash | 1.0.8 | MIT | K4os.Hash.xxHash.txt |
| Velopack (installer and updates) | 1.2.161 | MIT | Velopack.txt |

## 3. Native graphics libraries (from NuGet)

| Component | Files | License | License text |
|---|---|---|---|
| Skia (via SkiaSharp) | libSkiaSharp.dll | BSD-3-Clause and others | Skia-HarfBuzz-native-THIRD-PARTY-NOTICES.txt |
| HarfBuzz (via HarfBuzzSharp) | libHarfBuzzSharp.dll | MIT ("Old MIT") and others | Skia-HarfBuzz-native-THIRD-PARTY-NOTICES.txt |
| ANGLE (via Avalonia.Angle.Windows.Natives) | av_libglesv2.dll | BSD-3-Clause | ANGLE.txt |

## 4. Font

| Component | Used for | License | License text |
|---|---|---|---|
| Inter (via Avalonia.Fonts.Inter) | user interface font | SIL Open Font License 1.1 | Inter-OFL-1.1.txt |

## 5. Downloaded at runtime (not part of SamFlashTool)

| Component | Version | Source | Terms |
|---|---|---|---|
| Android SDK Platform-Tools (adb.exe, AdbWinApi.dll, AdbWinUsbApi.dll) | 37.0.3 | https://dl.google.com/android/repository/ (size and SHA-256 checked) | Android Software Development Kit License (Google); `NOTICE.txt` next to adb.exe |

SamFlashTool does not ship these files. It downloads them once from Google into
`%LocalAppData%\SamFlashTool\platform-tools` the first time it has to start an ADB server. An ADB server that is
already running (e.g. from Android Studio) is used as it is.

Samsung and Galaxy are trademarks of Samsung Electronics Co., Ltd. SamFlashTool is not affiliated with Samsung.
