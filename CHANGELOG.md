# Changelog

## meniq v1.0.0 — 2026-12-15

### Highlights
- **Hardware DWM Obsidian Liquid Glass**: Replaced CPU screen-capture blur across the Dynamic Notch, Bottom Taskbar, Hover Previews, and Context Menus with native Windows DWM Acrylic composition tinted deep Obsidian (`#0A0C12`) for crisp text legibility and 0ms readback overhead.
- **Zero-Ghosting Smart Taskbar**: Fixed dynamic `SPI_SETWORKAREA` work-area resizing when switching between desktop and maximized windows in Smart and Auto-Hide modes, tightened WinEvent debounce, and added strict Hover Preview / Context Menu mutual exclusion.
- **meniq Link Apple Control Center OLED PWA**: Complete redesign of the `/ios` mobile web app with pitch `#050608` OLED styling, custom vector icons, side-by-side interactive vertical Brightness & Master Volume capsules, bottom-pinned dock navigation, and iOS confirmation sheets for Power actions.
- **Direct Setup Publishing to meniq Hub**: Added 1-click **Publish to meniq Hub** inside Settings (`Templates & Walls`) plus `GET /api/templates/current` and live active-PC import in `meniq-hub` Template Builder.
- **Quick Tools Utility Grid**: Upgraded Notch Launcher with instant `OCR Text`, `Color Pick`, and `Keep Awake` pills alongside `Screenshot`, `Snip`, `Record`, and compact app shortcuts.
