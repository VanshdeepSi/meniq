<p align="center">
  <img src="assets/brand/icon-512.png" alt="meniq mark" width="120" />
</p>

<h1 align="center">meniq</h1>

<p align="center">
  <strong>Dynamic Island, hardware Liquid Glass taskbar, multi-script Lyrics Studio, desktop templates, and mobile PWA companion for Windows 10 and 11.</strong>
</p>

## What Is Included

- **Dynamic Notch & Liquid Glass Taskbar**: Hardware Windows DWM Acrylic backing paired with SkiaSharp rendering, smart intellihide & fullscreen auto-hide, 100% Win32 + UWP pinned apps, live DWM window hover thumbnails, and 1-click Core Audio device switching + per-app mixer.
- **Creative Lyrics Studio**: HarfBuzz multi-script text shaping (Gurmukhi, Devanagari, Arabic/Urdu RTL, CJK, Latin, Emoji), synced LRCLIB / TTML lyrics, custom fonts, and desktop-layer glass or floating presets.
- **Downloads Auto-Catch Shelf & File Magic**: Real-time Downloads & Win+Shift+S screenshot catching with OLE copy drag-and-drop, HEIC/WebP conversion, `< 1 MB` compression, multi-image PDF export, OCR text snip, Color Loupe, and Keep Awake.
- **Live & 4K Desktop Templates ([meniq Hub](https://meniq-beta.vercel.app))**: Real-time interactive SkSL shaders, hardware-decoded video wallpapers that pause automatically when covered or in games, synchronized widgets + iOS-style Smart Stack, and 1-click **Publish to meniq Hub**.
- **meniq Link (iPhone & Mobile OLED PWA)**: Persistent-token QR / 6-digit PIN pairing over Wi-Fi, USB tethering, or Cloudflare Quick Tunnel with multi-touch trackpad, clipboard & file sync, and Control Center Brightness/Volume + PC Power controls.

## Building from Source

### Prerequisites
- .NET 10 SDK (`net10.0-windows10.0.19041.0`)
- Windows 10 or Windows 11
- Optional for `meniq-hub`: Node.js 20+

### Desktop App
```powershell
dotnet build OpenPixel.csproj -c Release
dotnet publish OpenPixel.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishReadyToRun=true -o "$env:LOCALAPPDATA\Programs\meniq"
```

### Templates Website (`meniq-hub`)
Live deployment: **[https://meniq-beta.vercel.app](https://meniq-beta.vercel.app)**

```powershell
cd meniq-hub
npm install
npm run build
```

## Releases
Download prebuilt single-file Windows builds (`meniq-win-x64.exe` / `meniq-win-x64.zip`) from [GitHub Releases](https://github.com/VanshdeepSi/meniq/releases).

## License

Source is available for inspection and personal use under [LICENSE](LICENSE).
