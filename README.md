<p align="center">
  <img src="assets/brand/icon-512.png" alt="meniq mark" width="112" />
</p>

<h1 align="center">meniq</h1>

<p align="center">
  <strong>A native optical Liquid Glass Dynamic Notch, Docked Glass Taskbar, themed Start Menu, Quick Control Center, multi-script Lyrics Studio, live shader wallpapers, and mobile companion built for Windows 10 and 11.</strong>
</p>

<p align="center">
  <a href="https://github.com/VanshdeepSi/meniq/releases/latest">Download Windows Installer</a> &nbsp;&middot;&nbsp;
  <a href="https://meniq-beta.vercel.app">Browse Desktop Templates (meniq Hub)</a> &nbsp;&middot;&nbsp;
  <a href="#features">Features</a> &nbsp;&middot;&nbsp;
  <a href="#screenshots">Screenshots</a> &nbsp;&middot;&nbsp;
  <a href="#building-from-source">Build</a>
</p>

---

## What It Does

`meniq` replaces disjointed Windows desktop overlays with one lightweight native suite written in C# (.NET 10), SkiaSharp, HarfBuzz, and Win32/DWM APIs (~45 MB RAM, `< 0.5%` idle CPU, EcoQoS power-throttling opt-out so laptop battery performance stays crisp):

- Sits cleanly at the top center edge as a morphing **Dynamic Notch / Island** for live media controls, synced lyrics, captured Windows notifications, Downloads drag-and-drop shelf, clipboard history, hardware controls, and system stats.
- Replaces or upgrades the bottom bar with a **Liquid Glass Taskbar** (either **Docked Glass** flush at the bottom edge or a **Floating Pill**), paired with a **Themed Start Menu** and an anchored **Quick Control Center** above the system tray.
- Shapes song lyrics natively across **Latin, Gurmukhi, Devanagari, Arabic/Urdu (RTL), CJK, and Emoji** with synced TTML/LRC highlighting directly on your desktop wallpaper layer or floating bar.
- Pairs directly with your phone over local Wi-Fi, USB tethering, or Cloudflare Tunnel as an installable mobile PWA (**meniq Link**) with a multi-touch trackpad, clipboard bridge, and file drop straight into the Notch Shelf.

---

<h2 id="screenshots">Screenshots</h2>

<p align="center">
  <img src="docs/screenshots/desktop-notch-taskbar.jpg" alt="meniq Dynamic Notch and Liquid Glass Taskbar on desktop" width="100%" />
  <br />
  <sub><strong>Dynamic Notch &amp; Docked Glass Taskbar</strong> &mdash; Top notch switcher paired with the bottom Liquid Glass taskbar and running indicators.</sub>
</p>

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/control-center.png" alt="meniq Quick Control Center" width="100%" />
      <br />
      <sub><strong>Quick Control Center</strong> &mdash; Wi-Fi, Bluetooth, Night Light, Focus Assist, Keep Awake, Mic Mute, Brightness, Volume &amp; Audio Output switcher.</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/start-menu.png" alt="meniq Themed Start Menu" width="100%" />
      <br />
      <sub><strong>Themed Start Menu</strong> &mdash; Async cached app search, inline math evaluator, right-click pin/admin actions &amp; power rail.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/settings-studio.png" alt="meniq Settings Studio" width="100%" />
      <br />
      <sub><strong>Settings Studio</strong> &mdash; Live interactive notch preview, cached 144 Hz scrolling, widget gallery &amp; appearance controls.</sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/lyrics-studio.png" alt="meniq Creative Lyrics Studio" width="100%" />
      <br />
      <sub><strong>Creative Lyrics Studio</strong> &mdash; Multi-script HarfBuzz rendering, word-by-word sync &amp; frosted album ambient blur.</sub>
    </td>
  </tr>
</table>

<p align="center">
  <img src="docs/screenshots/radial-converter.png" alt="meniq Radial File Converter" width="380" />
  <br />
  <sub><strong>Radial File Converter (<code>Alt+Q</code> / <code>Fn</code>)</strong> &mdash; Hold over selected files in Explorer to convert images, audio, video, or PDFs on the spot.</sub>
</p>

---

<h2 id="features">Features</h2>

### 1. Dynamic Notch & Island
- **144 Hz Physical Springs:** Morphs between a slim edge indicator (auto-minimizing over maximized windows), resting media pill, and expanded tabs.
- **Exclusive Notch Alerts:** Captures Windows toast notifications into the Alerts tab via `UserNotificationListener` + `wpndatabase.db` watching while suppressing duplicate Windows popup banners when enabled.
- **Auto-Catch Downloads & File Shelf:** Watches your `Downloads` folder and screenshots in real time with FIFO limits, live previews, native OLE drag-and-drop into browsers/apps, and safe cleanup rules.
- **1-Click Audio Studio:** Switch default speaker/headphone or mic devices and adjust per-app volume sliders without opening Windows Settings.
- **Media, Clipboard, GitHub, AI Usage & System Monitor:** Live SMTC artwork and playback controls, searchable clipboard cards (including OTP detection), GitHub activity, and CPU/GPU/RAM/temp telemetry.

### 2. Docked Liquid Glass Taskbar, Start Menu & Control Center
- **Two Dock Modes:** Choose **Docked Glass** (flush bottom edge with 16 px top corners) or **Floating Pill** with **Always Visible**, **Smart Intellihide** (hides only when an app overlaps the dock), or **Auto-Hide**.
- **Full Win32 + UWP Pinning & Live Previews:** Pin/unpin desktop or Store apps, drag icons to reorder, hover for live DWM window thumbnails with click-to-focus and close buttons, and press `Win + 1..0` to switch apps.
- **Anchored Quick Control Center:** Click the tray `Wi-Fi / Speaker / Battery` cluster for 2x3 hardware toggles, smooth Brightness and Volume sliders, inline audio output switching, and power mode cycling (`Eco / Balanced / Perf`).
- **Themed Start Menu:** Opens instantly from an async cached index with fuzzy app matching, built-in calculator expressions (`= 42 * 1.5`), and right-click pinning/elevation.

### 3. Creative Lyrics Studio
- **Multi-Script Typography:** Shaped via HarfBuzz across Gurmukhi, Devanagari, Arabic/Urdu RTL, CJK, Latin, and color Emoji.
- **Synced Sources & Layouts:** Pulls LRCLIB and AMLL TTML word-timed lyrics with desktop wallpaper-layer (`WorkerW`) or floating canvas presets.

### 4. Desktop Templates, Live Wallpapers & Widgets
- **34-Preset Native Widget Gallery + Smart Stack:** Flip clocks, dual world clocks, circular gauges, battery rings, live weather, Pomodoro timer, calendar, RSS/stocks, photos, and scrollable Smart Stacks with HSV customizer.
- **Built-In SkSL Shaders & 4K Video Wallpapers:** 10 GPU-light interactive shader presets plus hardware video playback that automatically drops to 0% GPU/CPU when covered by windows or fullscreen games.
- **meniq Hub:** Browse, remix, or 1-click apply 4K and live desktop templates from **[meniq-beta.vercel.app](https://meniq-beta.vercel.app)**.

### 5. Power Utilities & Mobile PWA (`meniq Link`)
- **Quick Start (`Alt + Space`):** Raycast-style app launcher, math/unit converter, and window commands.
- **Easy Snap (`Shift + Drag`):** Customizable multi-monitor window tiling zones.
- **Quick Look (`Space`), OCR Snip (`Ctrl+Shift+O`), Color Loupe (`Ctrl+Alt+C`), Screen Recorder & Game Strip:** Lightweight FPS/CPU/GPU/RAM strip in fullscreen games with screenshot exclusion toggle.
- **meniq Link PWA:** Pair your phone via QR code or 6-digit PIN for wireless 120 Hz trackpad gestures, instant text/link clipboard sync, HEIC/file transfers to the Notch Shelf, remote brightness/volume sliders, and PC lock/sleep timers.

---

## Default Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + Alt + N` | Toggle Dynamic Notch open / closed |
| `Alt + Space` | Open Quick Start app & command launcher |
| `Shift + Drag window` | Snap window into custom Easy Snap zones |
| `Alt + Q` (or hold `Fn`) | Open Radial File Converter over Explorer selection |
| `Ctrl + Alt + S` / `Ctrl + Shift + O` | Screenshot / OCR text snip to clipboard |
| `Ctrl + Alt + C` / `Ctrl + Alt + M` | Color Picker Loupe / Toggle Global Mic Mute |
| `Win + 1..9, 0` | Switch to pinned/running taskbar app |

---

## Installation (Windows 10 / 11 x64)

1. Go to **[GitHub Releases](https://github.com/VanshdeepSi/meniq/releases/latest)**.
2. Choose either:
   - **`meniq-Setup-x64.exe`** &mdash; Per-user installer (`%LOCALAPPDATA%\Programs\meniq`), zero UAC elevation required, creates Start Menu shortcuts and optional auto-start.
   - **`meniq-Portable-x64.exe`** &mdash; Standalone single-file executable ready to run anywhere.
3. Verify checksums anytime against **`SHA256SUMS.txt`**.

---

<h2 id="building-from-source">Building & Packaging from Source</h2>

### Prerequisites
- .NET 10 SDK (`net10.0-windows10.0.19041.0`) on Windows 10/11
- Optional: [Inno Setup 6](https://jrsoftware.org/isinfo.php) to compile `meniq-Setup-x64.exe` locally
- Optional for `meniq-hub`: Node.js 20+

### Desktop App & Windows Installer
```powershell
dotnet build OpenPixel.csproj -c Release
.\scripts\build-installer.ps1
```

This publishes the self-contained single-file binary into `publish\win-x64\meniq.exe` and outputs `dist\meniq-Portable-x64.exe`, `dist\meniq-Setup-x64.exe` (when Inno Setup 6 is installed), and `dist\SHA256SUMS.txt`.

### Templates Website (`meniq-hub`)
Live deployment: **[https://meniq-beta.vercel.app](https://meniq-beta.vercel.app)**

```powershell
cd meniq-hub
npm install
npm run build
```

---

## License

Source is available for inspection and personal use under [LICENSE](LICENSE).
