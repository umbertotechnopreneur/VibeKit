> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Apps\ThermalRight Panel\README.md`<br>
> **Path relative to the VibeKit repository root** `Apps/ThermalRight Panel/README.md`

# TermalRight VibeWare

**[Quick Start](docs/quick-start.md)** · [Illustrated PDF for the earlier Windows interface](docs/quick-start.pdf)

[![VibeKit CI](https://github.com/umbertotechnopreneur/VibeKit/actions/workflows/monorepo.yml/badge.svg?branch=main)](https://github.com/umbertotechnopreneur/VibeKit/actions/workflows/monorepo.yml)
![Windows and Linux](https://img.shields.io/badge/platform-Windows%20%7C%20Linux-0078D4)
[![License: MIT](https://img.shields.io/badge/license-MIT-2EA44F)](LICENSE)

I made this free, open-source app for my Thermalright Trofeo Vision LCD. It puts music, artwork and PC sensor readings on the screen. I'm [Umberto Giacobbi](https://umbertogiacobbi.biz).

*Real app captures of an earlier Windows interface.*

## Music from your apps

Spotify is shown here. Other players that share a Windows media session work too. See the song, artwork, playback progress, real output spectrum and stereo VU meters.

| Ribbon | Halo |
| --- | --- |
| ![Spotify playback in the Ribbon theme](docs/screenshots/ribbon-music.png) | ![Spotify playback in the Halo theme](docs/screenshots/halo-music.png) |

## Your PC on the display

System themes cycle through pages for CPU, GPU, RAM, temperatures, power and fans. I can choose a page and change the font and colors.

Each System theme has six rotating pages. Theme files let me change what they show and how long each page stays on screen.

| Temperatures · Quiet | Power and cooling · Ledger |
| --- | --- |
| ![Real temperature readings and history in Quiet](docs/screenshots/quiet-temperatures.png) | ![Real CPU, GPU and fan readings in Ledger](docs/screenshots/ledger-cooling.png) |

## Make it your own

Choose from 30 Music, System and Codex themes. Pick a theme and page in the studio, adjust its appearance and send it to the display. An optional Codex plugin shows local activity too.

For any theme, adjust hue, saturation, brightness and contrast. Choose a refresh interval of 25, 50, 100, 250, 500 or 1,000 ms, and Poor, Low, Medium or High image quality. Change page timings in the theme files, or let the studio switch themes every 20 seconds.

| Music in the studio | System pages in the studio |
| --- | --- |
| ![Studio with the Orbit music theme](docs/screenshots/studio-music.png) | ![Studio with the Ledger system theme](docs/screenshots/studio-system.png) |

<details>
<summary>Two more real screens</summary>

| Orbit · music | Matrix · hardware |
| --- | --- |
| ![Orbit music](docs/screenshots/orbit-music.png) | ![Matrix hardware readings](docs/screenshots/matrix-readings.png) |

</details>

## Built with care

I want the display software to respect your computer's resources. My development approach includes reviewing third-party dependencies and their sources, and investigating memory and performance. This hobby project still needs further security and performance review; see the limits below.

## A small app that runs on your PC

Every theme is a Python script. Python is a widely used programming language that is simple to read and learn. A theme is **a small app that runs on your PC**: it can read the data supplied by the engine, draw charts, arrange information and change pages. You can change its colors, layout and behavior. The [theme guide](docs/theme-packs.md) shows where to start.

I built this for my Thermalright Trofeo Vision LCD, a 6.86-inch USB screen (1280 × 480). Thermalright sells it in [black](https://www.thermalright.com/product/trofeo-vision-lcd-black/) and [white](https://www.thermalright.com/product/trofeo-vision-lcd-white/). [Hardware details](docs/protocol-notes.md).

This is an independent, unofficial project. I do not work for Thermalright, and I am not affiliated with or sponsored by Thermalright. Thermalright does not endorse this project. All trademarks and registered trademarks belong to their respective owners.

## Get it

Start with the [build and packaging guide](docs/build.md). Binary downloads are not yet published in VibeKit.

| Platform | Package | Features |
| --- | --- | --- |
| Windows | WinUI 3 studio, MSI or portable ZIP for x64 and ARM64 | Local preview, USB output, Windows media and audio, supported hardware readings |
| Linux | GTK 4 studio, Debian package for amd64 | Local preview and supported Linux sensor readings |

Both packages use the separately installed Microsoft .NET Runtime 10 for the matching architecture. The Windows packages include the Windows App SDK runtime. The Linux package declares GTK 4 as a system dependency. Extract the full folder before opening a portable Windows ZIP.

**On Windows, approve the administrator prompt when opening TermalRight VibeWare.**

> [!IMPORTANT]
> **A real display is worth a thousand successful builds**
>
> Windows is the USB hardware target. Linux USB output, media sessions and audio are unavailable. **macOS is unsupported**.
>
> Own a compatible display and want to help with a port? [Tell me your display model and operating system](https://github.com/umbertotechnopreneur/VibeKit/issues/new?title=%5BThermalRight%20Panel%5D%20). A working preview alone does not establish USB output, audio or sensor support.

[How to use TermalRight VibeWare](PORTABLE.md) · [Sensor setup](docs/sensors.md).

**Themes run Python code on your PC. For now, only download themes from [this official repository](https://github.com/umbertotechnopreneur/VibeKit/tree/main/Apps/ThermalRight%20Panel).**

I made this hobby project in a few days on holiday because I wanted lighter display software that I could change to suit me. I learned from other people's public work and used AI to help write it. [Credits](docs/protocol-notes.md#sources-studied).

The software is open source under the [MIT license](LICENSE); the hardware is sold separately. Some included components have their own [licenses](THIRD_PARTY_NOTICES.md). This hobby project is provided as is, without any warranty.

You are welcome to try it with other screens, use the code and share what you learn.

## More tools

[VoiceDucker](https://github.com/umbertotechnopreneur/VibeKit/tree/main/Apps/VoiceDucker) · [Ulanzi Dock](https://github.com/umbertotechnopreneur/VibeKit/tree/main/Apps/UlanziDeck)

## A note on security

I care about what goes into this project. Before I add a third-party library or prebuilt binary, including files supplied without source code, I scan the downloaded package, its extracted files and any dependencies with Microsoft Windows Defender. I keep new imports aside until the scan finishes without detections.

I check the source, version and scan result during preparation. If the scan fails or flags something, I leave the import out.

---

### This is VibeWare · [Manifesto](https://umbertogiacobbi.biz/vibeware/manifesto)

I created TermalRight VibeWare with AI assistance. I define its purpose, guide the implementation, and take responsibility for checking functionality, performance, and security. VibeWare is my initiative for building useful software openly with AI; I ask you to judge the result and the evidence behind it.

To learn what VibeWare means and why I created it, read the [VibeWare manifesto](https://umbertogiacobbi.biz/vibeware/manifesto).

[TermalRight VibeWare on GitHub](https://github.com/umbertotechnopreneur/VibeKit/tree/main/Apps/ThermalRight%20Panel) · [VibeWare on GitHub](https://github.com/umbertotechnopreneur/VibeWare) · [umbertogiacobbi.biz](https://umbertogiacobbi.biz)

*You are welcome to explore, adapt and reuse the open-source VibeWare materials under the project license — my contribution to the developer community.*

[Terms](https://umbertogiacobbi.biz/terms/) · [Privacy](https://umbertogiacobbi.biz/privacy/)

<p align="right">
  <a href="https://umbertogiacobbi.biz/vibeware/manifesto">
    <img src="src/ThermalrightVibeWare.Studio/Assets/vibeware-logo.png" alt="VibeWare floppy logo — read the manifesto" width="160">
  </a><br>
  <em>Human intent, AI execution, and plenty of tokens</em>
</p>

> **File name** `README.md`<br>
> **Full path** `E:\vibekit\Apps\ThermalRight Panel\README.md`<br>
> **Path relative to the VibeKit repository root** `Apps/ThermalRight Panel/README.md`
