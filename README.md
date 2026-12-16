<p align="center">
  <img src="assets/brand/icon-512.png" alt="meniq mark" width="120" />
</p>

<h1 align="center">meniq</h1>

<p align="center">
  <strong>Optical Liquid Glass Dynamic Notch, Docked Glass Taskbar, Start &amp; Quick Control Center, Multi-Script Lyrics Studio, Desktop Templates &amp; Mobile PWA for Windows 10 and 11.</strong>
</p>

## Quick Install (Windows 10 / 11 x64)

1. Download **`meniq-Setup-x64.exe`** (1-click per-user installer, zero UAC prompt, Start Menu + optional auto-start) or **`meniq-Portable-x64.exe`** from [GitHub Releases](https://github.com/VanshdeepSi/meniq/releases).
2. All releases include verified `SHA256SUMS.txt` checksums checked automatically by meniq's built-in updater.

## Highlights

- **Dynamic Notch & Docked Liquid Glass Taskbar**: Precision hardware optical Liquid Glass across Notch, Docked Glass Bar / Floating Pill Taskbar, themed Start Menu (instant cached fuzzy launcher + calculator), anchored Quick Control Center (`Wi-Fi`, `Bluetooth`, `Night Light`, `Focus Assist`, `Keep Awake`, `Mic Mute`, `Brightness`, `Volume`, and 1-click Audio Output switcher), live DWM window hover previews, and spring-animated tray overflow.
- **Exclusive Notch Alerts & Focus Discipline**: Captures Windows toast notifications directly into the Notch Alerts tab while keeping unwanted default toast banners quiet when enabled.
- **Creative Lyrics Studio**: HarfBuzz multi-script text shaping (Gurmukhi, Devanagari, Arabic/Urdu RTL, CJK, Latin, Emoji), synced LRCLIB / TTML lyrics, custom fonts, and desktop-layer glass or floating presets.
- **Downloads Auto-Catch Shelf & File Magic**: Real-time Downloads & Win+Shift+S screenshot catching with OLE copy drag-and-drop, HEIC/WebP conversion, `&lt; 1 MB` compression, multi-image PDF export, OCR text snip, Color Loupe, and Keep Awake.
- **Live & 4K Desktop Templates ([meniq Hub](https://meniq-beta.vercel.app))**: Real-time interactive SkSL shaders, hardware-decoded video wallpapers that pause automatically when covered or in games, synchronized widgets + iOS-style Smart Stack, and 1-click **Publish to meniq Hub**.
- **meniq Link (iPhone & Mobile OLED PWA)**: Persistent-token QR / 6-digit PIN pairing over Wi-Fi, USB tethering, or Cloudflare Quick Tunnel with multi-touch trackpad, clipboard & file drop sync, and handheld Control Center controls.

## Building & Packaging from Source

### Prerequisites
- .NET 10 SDK (`net10.0-windows10.0.19041.0`)
- Windows 10 or Windows 11 (optional: Inno Setup 6 for `meniq-Setup-x64.exe`)
- Optional for `meniq-hub`: Node.js 20+

### Desktop Build, Installer & Portable Binary
```powershell
dotnet build OpenPixel.csproj -c Release
.\scripts\build-installer.ps1
```

### Templates Website (`meniq-hub`)
Live deployment: **[https://meniq-beta.vercel.app](https://meniq-beta.vercel.app)**

```powershell
cd meniq-hub
npm install
npm run build
```

## License

Source is available for inspection and personal use under [LICENSE](LICENSE).
