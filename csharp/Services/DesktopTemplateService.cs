using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using OpenPixel.Core;
using OpenPixel.Rendering;
using OpenPixel.UI;

namespace OpenPixel.Services
{
    public sealed class TemplateWidgetSpec
    {
        public int Type { get; set; }
        public double NormX { get; set; }
        public double NormY { get; set; }
        public double NormW { get; set; } = 0.0;
        public double NormH { get; set; } = 0.0;
        public int ScalePercent { get; set; } = 100;
        public int StyleMode { get; set; } = 0;
        public int OpacityPercent { get; set; } = 100;
        public float GlassBlurOverride { get; set; } = -1.0f;
        public float CornerRadiusDip { get; set; } = 22.0f;
        public int CustomAccentArgb { get; set; } = 0;
        public string Archetype { get; set; } = "";
        public string Align { get; set; } = "left";
        public string FontFamily { get; set; } = "";
        public string AccentHex { get; set; } = "";
        public string Label { get; set; } = "";
        public string SizeClass { get; set; } = "medium";
        public List<int> StackTypes { get; set; } = new();
    }

    public sealed class ShaderUniformSpec
    {
        public float Speed { get; set; } = 1.0f;
        public string AccentA { get; set; } = "#60A5FA";
        public string AccentB { get; set; } = "#818CF8";
        public float Intensity { get; set; } = 1.0f;
        public bool MouseReactive { get; set; } = true;
        public bool AudioReactive { get; set; } = true;
    }

    public sealed class TemplateWallpaperSpec
    {
        public int ProceduralTheme { get; set; } = 0;
        public string BuiltInWallpaperName { get; set; } = "";
        public string CustomWallpaperPath { get; set; } = "";
        public string WallpaperType { get; set; } = "static"; // "static" | "shader" | "video"
        public string ShaderId { get; set; } = "";
        public ShaderUniformSpec ShaderUniforms { get; set; } = new();
        public string LiveVideoUrl { get; set; } = "";
    }

    public sealed class TemplateNotchSpec
    {
        public IslandShape Shape { get; set; } = IslandShape.Notch;
        public SurfaceTheme Theme { get; set; } = SurfaceTheme.LiquidGlass;
        public float GlassBlurRadius { get; set; } = 20.0f;
        public int AccentColorArgb { get; set; } = 0;
        public bool NotchAutoHide { get; set; } = true;
    }

    public sealed class TemplateTaskbarSpec
    {
        public bool Enabled { get; set; } = true;
        public bool AutoHideMaximized { get; set; } = false;
        public bool DockMagnification { get; set; } = true;
    }

    public sealed class TemplateLyricsSpec
    {
        public LyricsPresetId Preset { get; set; } = LyricsPresetId.AppleLiquidGlass;
        public bool FloatingEnabled { get; set; } = false;
        public bool DesktopLayerEnabled { get; set; } = false;
        public LyricsLayoutTemplate FloatingLayout { get; set; } = LyricsLayoutTemplate.CompactStrip;
        public double NormX { get; set; } = 0.25;
        public double NormY { get; set; } = 0.72;
        public double NormW { get; set; } = 0.50;
        public double NormH { get; set; } = 0.14;
        public bool ShowTranslation { get; set; } = true;
        public bool ShowRomanization { get; set; } = false;
        public string Align { get; set; } = "center";
        public string FontFamily { get; set; } = "";
        public string AccentHex { get; set; } = "";
        public string GlowColor { get; set; } = "";
    }

    public sealed class DesktopTemplateSpec
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public bool IsBuiltIn { get; set; } = false;
        public string CreatedUtc { get; set; } = "";
        public TemplateWallpaperSpec Wallpaper { get; set; } = new();
        public TemplateNotchSpec Notch { get; set; } = new();
        public TemplateTaskbarSpec Taskbar { get; set; } = new();
        public List<TemplateWidgetSpec> Widgets { get; set; } = new();
        public TemplateLyricsSpec Lyrics { get; set; } = new();
    }

    /// <summary>
    /// Built-in lightweight WebP wallpaper extractor & 1-click Desktop Templates engine
    /// storing normalized resolution-independent templates in %LOCALAPPDATA%\meniq\templates\.
    /// </summary>
    public static class DesktopTemplateService
    {
        public static readonly (string FileName, string DisplayName)[] BuiltInWallpapers =
        {
            ("obsidian_silk.webp", "Obsidian Silk"),
            ("aurora_night.webp", "Aurora Night"),
            ("matchday_poster.webp", "Matchday Poster"),
            ("warm_editorial.webp", "Warm Editorial"),
            ("vision_frosted.webp", "Vision Frosted")
        };

        private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

        public static string GetBuiltInWallpaperPath(string fileName)
        {
            EnsureBuiltInWallpapersExtracted();
            return Path.Combine(ConfigManager.GetAppDataDirectory(), "wallpapers", fileName);
        }

        public static void EnsureBuiltInWallpapersExtracted()
        {
            try
            {
                string wpDir = Path.Combine(ConfigManager.GetAppDataDirectory(), "wallpapers");
                Directory.CreateDirectory(wpDir);
                Assembly asm = Assembly.GetExecutingAssembly();
                foreach (var item in BuiltInWallpapers)
                {
                    string dst = Path.Combine(wpDir, item.FileName);
                    if (File.Exists(dst) && new FileInfo(dst).Length > 1024) continue;
                    string resName = "OpenPixel.Wallpapers." + item.FileName;
                    using Stream s = asm.GetManifestResourceStream(resName);
                    if (s == null) continue;
                    using var fs = File.Create(dst);
                    s.CopyTo(fs);
                }
            }
            catch { }
        }

        private static string UndoSnapshotPath => Path.Combine(ConfigManager.GetAppDataDirectory(), "last_setup_undo.json");

        public static bool CanUndo => File.Exists(UndoSnapshotPath);

        public static IReadOnlyList<DesktopTemplateSpec> GetBuiltInTemplates()
        {
            return new List<DesktopTemplateSpec>
            {
                new()
                {
                    Id = "editorial-minimal",
                    Name = "Editorial Minimal",
                    Description = "Warm obsidian linen gradient, large editorial clock & bottom minimal lyrics",
                    IsBuiltIn = true,
                    Wallpaper = new() { ProceduralTheme = 0, BuiltInWallpaperName = "warm_editorial.webp" },
                    Notch = new() { Shape = IslandShape.Notch, Theme = SurfaceTheme.LiquidGlass, GlassBlurRadius = 20.0f, NotchAutoHide = true },
                    Taskbar = new() { Enabled = true, AutoHideMaximized = false, DockMagnification = true },
                    Widgets = new()
                    {
                        new() { Type = (int)WidgetType.DayClock, NormX = 0.04, NormY = 0.12, ScalePercent = 100, StyleMode = 3, OpacityPercent = 100, CornerRadiusDip = 22 },
                        new() { Type = (int)WidgetType.MinimalWeather, NormX = 0.04, NormY = 0.42, ScalePercent = 90, StyleMode = 0, OpacityPercent = 95, CornerRadiusDip = 20 }
                    },
                    Lyrics = new() { Preset = LyricsPresetId.EditorialMinimal, FloatingEnabled = true, FloatingLayout = LyricsLayoutTemplate.CompactStrip, NormX = 0.22, NormY = 0.72, NormW = 0.56, NormH = 0.14 }
                },
                new()
                {
                    Id = "matchday-poster",
                    Name = "Matchday / Poster",
                    Description = "Clean center frame for artwork wallpapers, compact corner clock & bold strip lyrics",
                    IsBuiltIn = true,
                    Wallpaper = new() { ProceduralTheme = 0, BuiltInWallpaperName = "matchday_poster.webp" },
                    Notch = new() { Shape = IslandShape.Notch, Theme = SurfaceTheme.Black, GlassBlurRadius = 16.0f, NotchAutoHide = true },
                    Taskbar = new() { Enabled = true, AutoHideMaximized = false, DockMagnification = true },
                    Widgets = new()
                    {
                        new() { Type = (int)WidgetType.MinimalClock, NormX = 0.03, NormY = 0.05, ScalePercent = 100, StyleMode = 3, OpacityPercent = 100 },
                        new() { Type = (int)WidgetType.NowPlaying, NormX = 0.78, NormY = 0.05, ScalePercent = 90, StyleMode = 0, OpacityPercent = 96, CornerRadiusDip = 20 }
                    },
                    Lyrics = new() { Preset = LyricsPresetId.PosterBold, FloatingEnabled = true, FloatingLayout = LyricsLayoutTemplate.CompactStrip, NormX = 0.24, NormY = 0.76, NormW = 0.52, NormH = 0.13 }
                },
                new()
                {
                    Id = "focus-code",
                    Name = "Focus & Code",
                    Description = "Carbon minimal surface with cleanly aligned Focus Timer, Stats & Todo sidebar",
                    IsBuiltIn = true,
                    Wallpaper = new() { ProceduralTheme = (int)ProceduralWallpaperTheme.CarbonMinimal },
                    Notch = new() { Shape = IslandShape.Notch, Theme = SurfaceTheme.LiquidGlass, GlassBlurRadius = 18.0f, NotchAutoHide = true },
                    Taskbar = new() { Enabled = true, AutoHideMaximized = false, DockMagnification = true },
                    Widgets = new()
                    {
                        new() { Type = (int)WidgetType.FocusTimer, NormX = 0.80, NormY = 0.06, ScalePercent = 95, StyleMode = 0, OpacityPercent = 96, CornerRadiusDip = 18 },
                        new() { Type = (int)WidgetType.PcStats, NormX = 0.80, NormY = 0.21, ScalePercent = 95, StyleMode = 0, OpacityPercent = 96, CornerRadiusDip = 18 },
                        new() { Type = (int)WidgetType.TodoList, NormX = 0.80, NormY = 0.39, ScalePercent = 95, StyleMode = 0, OpacityPercent = 96, CornerRadiusDip = 18 }
                    },
                    Lyrics = new() { Preset = LyricsPresetId.FloatingMinimal, FloatingEnabled = false, DesktopLayerEnabled = false }
                },
                new()
                {
                    Id = "music-sanctuary",
                    Name = "Music Sanctuary",
                    Description = "Adaptive album Chameleon live wallpaper + centered Ambient Dream lyrics + Vinyl",
                    IsBuiltIn = true,
                    Wallpaper = new() { ProceduralTheme = (int)ProceduralWallpaperTheme.AlbumChameleon },
                    Notch = new() { Shape = IslandShape.Island, Theme = SurfaceTheme.LiquidGlass, GlassBlurRadius = 24.0f, NotchAutoHide = true },
                    Taskbar = new() { Enabled = true, AutoHideMaximized = false, DockMagnification = true },
                    Widgets = new()
                    {
                        new() { Type = (int)WidgetType.VinylPlayer, NormX = 0.04, NormY = 0.06, ScalePercent = 105, StyleMode = 0, OpacityPercent = 100, CornerRadiusDip = 24 },
                        new() { Type = (int)WidgetType.AlbumCard, NormX = 0.84, NormY = 0.06, ScalePercent = 95, StyleMode = 0, OpacityPercent = 100, CornerRadiusDip = 24 }
                    },
                    Lyrics = new() { Preset = LyricsPresetId.AmbientDream, FloatingEnabled = true, FloatingLayout = LyricsLayoutTemplate.LeftArtRightLyrics, NormX = 0.20, NormY = 0.36, NormW = 0.60, NormH = 0.36, ShowTranslation = true }
                },
                new()
                {
                    Id = "vision-glass",
                    Name = "Vision Glass",
                    Description = "Bright frosted studio backdrop, Liquid Glass widgets & centered clean dock",
                    IsBuiltIn = true,
                    Wallpaper = new() { ProceduralTheme = 0, BuiltInWallpaperName = "vision_frosted.webp" },
                    Notch = new() { Shape = IslandShape.Island, Theme = SurfaceTheme.PureWhite, GlassBlurRadius = 26.0f, NotchAutoHide = true },
                    Taskbar = new() { Enabled = true, AutoHideMaximized = false, DockMagnification = true },
                    Widgets = new()
                    {
                        new() { Type = (int)WidgetType.Calendar, NormX = 0.04, NormY = 0.08, ScalePercent = 100, StyleMode = 0, OpacityPercent = 96, CornerRadiusDip = 22 },
                        new() { Type = (int)WidgetType.MinimalWeather, NormX = 0.04, NormY = 0.22, ScalePercent = 100, StyleMode = 0, OpacityPercent = 96, CornerRadiusDip = 22 },
                        new() { Type = (int)WidgetType.NowPlaying, NormX = 0.78, NormY = 0.08, ScalePercent = 95, StyleMode = 0, OpacityPercent = 96, CornerRadiusDip = 22 }
                    },
                    Lyrics = new() { Preset = LyricsPresetId.AppleLiquidGlass, FloatingEnabled = true, FloatingLayout = LyricsLayoutTemplate.CompactStrip, NormX = 0.26, NormY = 0.74, NormW = 0.48, NormH = 0.13 }
                },
                new()
                {
                    Id = "pure-clean",
                    Name = "Pure Clean",
                    Description = "Obsidian silk canvas with Notch & Liquid Glass Taskbar only — zero clutter",
                    IsBuiltIn = true,
                    Wallpaper = new() { ProceduralTheme = 0, BuiltInWallpaperName = "obsidian_silk.webp" },
                    Notch = new() { Shape = IslandShape.Notch, Theme = SurfaceTheme.LiquidGlass, GlassBlurRadius = 20.0f, NotchAutoHide = true },
                    Taskbar = new() { Enabled = true, AutoHideMaximized = false, DockMagnification = true },
                    Widgets = new(),
                    Lyrics = new() { Preset = LyricsPresetId.FloatingMinimal, FloatingEnabled = false, DesktopLayerEnabled = false }
                }
            };
        }

        public static List<DesktopTemplateSpec> GetAllTemplates()
        {
            var all = new List<DesktopTemplateSpec>(GetBuiltInTemplates());
            try
            {
                string dir = ConfigManager.GetTemplatesDirectory();
                foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f))
                {
                    try
                    {
                        var spec = JsonSerializer.Deserialize<DesktopTemplateSpec>(File.ReadAllText(file, Encoding.UTF8));
                        if (spec != null && !string.IsNullOrWhiteSpace(spec.Name))
                        {
                            spec.IsBuiltIn = false;
                            if (string.IsNullOrWhiteSpace(spec.Id)) spec.Id = Path.GetFileNameWithoutExtension(file);
                            all.Add(spec);
                        }
                    }
                    catch { }
                }
            }
            catch { }
            return all;
        }

        public static DesktopTemplateSpec CaptureCurrentAsTemplate(GlobalAppState state, string name, string description = "")
        {
            var s = state.Settings;
            var lyr = s.LyricsStudio ?? new LyricsStudioSettings();
            Rectangle wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);

            var widgets = new List<TemplateWidgetSpec>();
            if (s.PinnedWidgets != null)
            {
                foreach (var w in s.PinnedWidgets)
                {
                    if (w == null) continue;
                    widgets.Add(new TemplateWidgetSpec
                    {
                        Type = w.Type,
                        NormX = Math.Clamp((w.X - wa.Left) / Math.Max(1.0, wa.Width), 0.0, 0.92),
                        NormY = Math.Clamp((w.Y - wa.Top) / Math.Max(1.0, wa.Height), 0.0, 0.90),
                        NormW = w.NormW,
                        NormH = w.NormH,
                        ScalePercent = w.ScalePercent > 0 ? w.ScalePercent : 100,
                        StyleMode = w.StyleMode,
                        OpacityPercent = w.OpacityPercent > 0 ? w.OpacityPercent : 100,
                        GlassBlurOverride = w.GlassBlurOverride,
                        CornerRadiusDip = w.CornerRadiusDip > 1.0f ? w.CornerRadiusDip : 22.0f,
                        CustomAccentArgb = w.CustomAccentArgb,
                        Archetype = w.Archetype ?? "",
                        Align = w.Align ?? "left",
                        FontFamily = w.FontFamily ?? "",
                        AccentHex = w.AccentHex ?? "",
                        Label = w.Label ?? "",
                        SizeClass = string.IsNullOrWhiteSpace(w.SizeClass) ? "medium" : w.SizeClass,
                        StackTypes = w.StackTypes != null ? new List<int>(w.StackTypes) : new List<int>()
                    });
                }
            }

            string curStaticWp = "";
            if (!string.IsNullOrWhiteSpace(s.ActiveBuiltInWallpaper))
                curStaticWp = s.ActiveBuiltInWallpaper;

            return new DesktopTemplateSpec
            {
                Id = SanitizeSlug(name),
                Name = name,
                Description = string.IsNullOrWhiteSpace(description) ? "Custom saved desktop template" : description,
                IsBuiltIn = false,
                CreatedUtc = DateTime.UtcNow.ToString("O"),
                Wallpaper = new TemplateWallpaperSpec
                {
                    ProceduralTheme = s.ProceduralWallpaperTheme,
                    BuiltInWallpaperName = curStaticWp,
                    WallpaperType = s.LiveVideoWallpaperEnabled ? "video" : (!string.IsNullOrWhiteSpace(s.LiveShaderId) ? "shader" : "static"),
                    ShaderId = s.LiveShaderId ?? "",
                    ShaderUniforms = new ShaderUniformSpec
                    {
                        Speed = s.LiveShaderSpeed,
                        AccentA = s.LiveShaderAccentA,
                        AccentB = s.LiveShaderAccentB,
                        Intensity = s.LiveShaderIntensity,
                        MouseReactive = s.LiveWallpaperMouseReactive,
                        AudioReactive = s.LiveWallpaperAudioReactive
                    }
                },
                Notch = new TemplateNotchSpec
                {
                    Shape = s.Shape,
                    Theme = s.Theme,
                    GlassBlurRadius = s.GlassBlurRadius,
                    AccentColorArgb = s.AccentColorArgb,
                    NotchAutoHide = s.NotchAutoHide
                },
                Taskbar = new TemplateTaskbarSpec
                {
                    Enabled = s.BottomTaskbarEnabled,
                    AutoHideMaximized = s.TaskbarAutoHideMaximized,
                    DockMagnification = s.TaskbarDockMagnification
                },
                Widgets = widgets,
                Lyrics = new TemplateLyricsSpec
                {
                    Preset = lyr.Preset,
                    FloatingEnabled = lyr.FloatingEnabled,
                    DesktopLayerEnabled = lyr.DesktopLayerLyricsEnabled,
                    FloatingLayout = lyr.FloatingLayout,
                    NormX = lyr.FloatingX >= 0 ? Math.Clamp((lyr.FloatingX - wa.Left) / Math.Max(1.0, wa.Width), 0.0, 0.85) : 0.25,
                    NormY = lyr.FloatingY >= 0 ? Math.Clamp((lyr.FloatingY - wa.Top) / Math.Max(1.0, wa.Height), 0.0, 0.85) : 0.72,
                    NormW = Math.Clamp(lyr.FloatingW / Math.Max(1.0, wa.Width), 0.18, 0.90),
                    NormH = Math.Clamp(lyr.FloatingH / Math.Max(1.0, wa.Height), 0.08, 0.70),
                    ShowTranslation = lyr.ShowTranslation,
                    ShowRomanization = lyr.ShowRomanization
                }
            };
        }

        public static void SaveCustomTemplate(DesktopTemplateSpec spec)
        {
            if (spec == null || string.IsNullOrWhiteSpace(spec.Name)) return;
            if (string.IsNullOrWhiteSpace(spec.Id)) spec.Id = SanitizeSlug(spec.Name);
            spec.IsBuiltIn = false;
            string path = Path.Combine(ConfigManager.GetTemplatesDirectory(), spec.Id + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(spec, JsonOpts), Encoding.UTF8);
        }

        private static readonly object ApplyGate = new();
        public static string PendingUndoTemplateName { get; private set; } = "";

        public static void ApplyTemplate(GlobalAppState state, DesktopTemplateSpec spec, bool recordUndo = true)
        {
            if (state == null || spec == null) return;
            IslandMainForm.InvokeOnUiThread(() => ApplyTemplateOnUiThread(state, spec, recordUndo));
        }

        private static void ApplyTemplateOnUiThread(GlobalAppState state, DesktopTemplateSpec spec, bool recordUndo)
        {
            lock (ApplyGate)
            {
                bool prevFreeze = SkiaLiquidGlass.FreezeBackdropCapture;
                try
                {
                    SkiaLiquidGlass.FreezeBackdropCapture = true;
                    state.WidgetsEditMode = false;

                    if (recordUndo)
                    {
                        DesktopTemplateSpec undo = CaptureCurrentAsTemplate(state, "_undo_previous");
                        File.WriteAllText(UndoSnapshotPath, JsonSerializer.Serialize(undo, JsonOpts), Encoding.UTF8);
                        PendingUndoTemplateName = spec.Name ?? "template";
                    }

                    Rectangle wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
                    var s = state.Settings;

                    // 1. Apply Notch & Surface Theme
                    if (spec.Notch != null)
                    {
                        s.Shape = spec.Notch.Shape;
                        s.Theme = spec.Notch.Theme;
                        s.GlassBlurRadius = Math.Clamp(spec.Notch.GlassBlurRadius, 0.0f, 40.0f);
                        s.AccentColorArgb = spec.Notch.AccentColorArgb;
                        s.NotchAutoHide = spec.Notch.NotchAutoHide;
                        state.SnapThemeBlend(s.Theme);
                        state.NotchSpring.Snap(s.Shape == IslandShape.Notch ? 100.0f : 0.0f);
                    }

                    // 2. Apply Taskbar Preferences (preserve AlwaysAutoHide if user enabled it)
                    if (spec.Taskbar != null)
                    {
                        s.BottomTaskbarEnabled = spec.Taskbar.Enabled;
                        if (spec.Taskbar.AutoHideMaximized && s.TaskbarAutoHideMode == TaskbarAutoHideMode.AlwaysVisible)
                        {
                            s.TaskbarAutoHideMode = TaskbarAutoHideMode.SmartIntellihide;
                            s.TaskbarAutoHideMaximized = true;
                        }
                        s.TaskbarDockMagnification = spec.Taskbar.DockMagnification;
                    }

                    // 3. Apply Wallpaper (Live SkSL Shader OR Looping Video OR Built-In WebP OR Rotating Temp 4K JPG)
                    if (spec.Wallpaper != null)
                    {
                        string wType = (spec.Wallpaper.WallpaperType ?? "").Trim().ToLowerInvariant();
                        bool isVideoMode = wType == "video" || (!string.IsNullOrWhiteSpace(spec.Wallpaper.LiveVideoUrl) && wType != "shader");
                        bool isShaderMode = !isVideoMode && (wType == "shader" || !string.IsNullOrWhiteSpace(spec.Wallpaper.ShaderId) || spec.Wallpaper.ProceduralTheme > 0);

                        if (isVideoMode && !string.IsNullOrWhiteSpace(spec.Wallpaper.CustomWallpaperPath) && File.Exists(spec.Wallpaper.CustomWallpaperPath))
                        {
                            // Keep static poster underneath so paused/locked states show zero black flash
                            if (!Path.GetExtension(spec.Wallpaper.CustomWallpaperPath).Equals(".mp4", StringComparison.OrdinalIgnoreCase) &&
                                !Path.GetExtension(spec.Wallpaper.CustomWallpaperPath).Equals(".webm", StringComparison.OrdinalIgnoreCase))
                            {
                                WallpaperService.ApplyImageFile(state, spec.Wallpaper.CustomWallpaperPath, clearLiveModes: false);
                            }
                            string vidPath = File.Exists(spec.Wallpaper.LiveVideoUrl) ? spec.Wallpaper.LiveVideoUrl : spec.Wallpaper.CustomWallpaperPath;
                            s.ProceduralWallpaperTheme = 0;
                            s.LiveShaderId = "";
                            s.ActiveBuiltInWallpaper = "";
                            s.LiveVideoWallpaperPath = vidPath;
                            s.LiveVideoWallpaperEnabled = true;
                            AuxiliaryWindows.UpdateProceduralWallpaper(state);
                            AuxiliaryWindows.UpdateLiveVideoWallpaper(state);
                        }
                        else if (isShaderMode)
                        {
                            // Set static poster underneath FIRST (never black when occluded or on battery saver)
                            if (!string.IsNullOrWhiteSpace(spec.Wallpaper.CustomWallpaperPath) && File.Exists(spec.Wallpaper.CustomWallpaperPath))
                            {
                                WallpaperService.ApplyImageFile(state, spec.Wallpaper.CustomWallpaperPath, clearLiveModes: false);
                            }
                            s.LiveVideoWallpaperEnabled = false;
                            s.ActiveBuiltInWallpaper = "";
                            if (!string.IsNullOrWhiteSpace(spec.Wallpaper.ShaderId))
                            {
                                string normId = LiveWallpaperShaders.NormalizeId(spec.Wallpaper.ShaderId);
                                var u = spec.Wallpaper.ShaderUniforms ?? new ShaderUniformSpec();
                                s.LiveShaderId = normId;
                                s.ProceduralWallpaperTheme = 0;
                                s.LiveShaderSpeed = Math.Clamp(u.Speed > 0.05f ? u.Speed : 1.0f, 0.25f, 2.0f);
                                s.LiveShaderAccentA = string.IsNullOrWhiteSpace(u.AccentA) ? "#60A5FA" : u.AccentA;
                                s.LiveShaderAccentB = string.IsNullOrWhiteSpace(u.AccentB) ? "#818CF8" : u.AccentB;
                                s.LiveShaderIntensity = Math.Clamp(u.Intensity > 0.05f ? u.Intensity : 1.0f, 0.35f, 1.8f);
                                s.LiveWallpaperMouseReactive = u.MouseReactive;
                                s.LiveWallpaperAudioReactive = u.AudioReactive;
                            }
                            else
                            {
                                s.LiveShaderId = "";
                                s.ProceduralWallpaperTheme = spec.Wallpaper.ProceduralTheme;
                            }
                            AuxiliaryWindows.UpdateLiveVideoWallpaper(state);
                            AuxiliaryWindows.UpdateProceduralWallpaper(state);
                        }
                        else
                        {
                            s.LiveShaderId = "";
                            s.ProceduralWallpaperTheme = 0;
                            s.LiveVideoWallpaperEnabled = false;
                            AuxiliaryWindows.UpdateLiveVideoWallpaper(state);
                            AuxiliaryWindows.UpdateProceduralWallpaper(state);
                            if (!string.IsNullOrWhiteSpace(spec.Wallpaper.BuiltInWallpaperName))
                            {
                                string wpPath = GetBuiltInWallpaperPath(spec.Wallpaper.BuiltInWallpaperName);
                                s.ActiveBuiltInWallpaper = spec.Wallpaper.BuiltInWallpaperName;
                                if (File.Exists(wpPath))
                                {
                                    byte[] raw = File.ReadAllBytes(wpPath);
                                    string tempJpg = WallpaperService.SaveAsRotatingTempWallpaperJpg(raw, spec.Id);
                                    WallpaperService.ApplyImageFile(state, string.IsNullOrEmpty(tempJpg) ? wpPath : tempJpg);
                                }
                            }
                            else if (!string.IsNullOrWhiteSpace(spec.Wallpaper.CustomWallpaperPath) && File.Exists(spec.Wallpaper.CustomWallpaperPath))
                            {
                                WallpaperService.ApplyImageFile(state, spec.Wallpaper.CustomWallpaperPath);
                            }
                        }
                    }

                    // 4. Recreate ALL Desktop Widgets from scratch (zero stale layouts or ghost handles)
                    var pinList = new List<WidgetPinRecord>();
                    if (spec.Widgets != null)
                    {
                        foreach (var tw in spec.Widgets)
                        {
                            if (tw == null) continue;
                            int resolvedType = tw.Type > 0 ? tw.Type : ResolveIosArchetypeType(tw.Archetype, tw.Type);
                            int px = wa.Left + (int)Math.Round(Math.Clamp(tw.NormX, 0.0, 0.92) * wa.Width);
                            int py = wa.Top + (int)Math.Round(Math.Clamp(tw.NormY, 0.0, 0.88) * wa.Height);
                            int accentArgb = tw.CustomAccentArgb != 0 ? tw.CustomAccentArgb : ParseHexArgb(tw.AccentHex);
                            pinList.Add(new WidgetPinRecord
                            {
                                Type = resolvedType,
                                X = px,
                                Y = py,
                                ScalePercent = Math.Clamp(tw.ScalePercent > 0 ? tw.ScalePercent : 100, 60, 200),
                                StyleMode = tw.StyleMode,
                                OpacityPercent = tw.OpacityPercent > 0 ? Math.Clamp(tw.OpacityPercent, 35, 100) : 100,
                                GlassBlurOverride = tw.GlassBlurOverride,
                                CornerRadiusDip = tw.CornerRadiusDip > 1.0f ? tw.CornerRadiusDip : 24.0f,
                                CustomAccentArgb = accentArgb,
                                Archetype = tw.Archetype ?? "",
                                FontFamily = tw.FontFamily ?? "",
                                Align = string.IsNullOrWhiteSpace(tw.Align) ? "left" : tw.Align.Trim().ToLowerInvariant(),
                                AccentHex = tw.AccentHex ?? "",
                                Label = tw.Label ?? "",
                                NormW = tw.NormW > 0 ? Math.Clamp(tw.NormW, 0.06, 0.80) : 0.0,
                                NormH = tw.NormH > 0 ? Math.Clamp(tw.NormH, 0.04, 0.70) : 0.0,
                                SizeClass = string.IsNullOrWhiteSpace(tw.SizeClass) ? "medium" : tw.SizeClass.Trim().ToLowerInvariant(),
                                StackTypes = tw.StackTypes != null ? new List<int>(tw.StackTypes) : new List<int>()
                            });
                        }
                    }
                    AuxiliaryWindows.ApplySavedWidgetRecords(state, pinList, recreateAll: true);

                    // 5. Apply Lyrics Studio Preset & Canvas Placement (always behind open windows by default)
                    s.LyricsStudio ??= new LyricsStudioSettings();
                    if (spec.Lyrics != null)
                    {
                        s.LyricsStudio.ApplyPreset(spec.Lyrics.Preset);
                        s.LyricsStudio.WindowLayerMode = LyricsWindowLayerMode.DesktopBehindApps;
                        s.LyricsStudio.FloatingEnabled = spec.Lyrics.FloatingEnabled;
                        s.LyricsStudio.DesktopLayerLyricsEnabled = spec.Lyrics.DesktopLayerEnabled;
                        s.LyricsStudio.FloatingLayout = spec.Lyrics.FloatingLayout;
                        s.LyricsStudio.ShowTranslation = spec.Lyrics.ShowTranslation;
                        s.LyricsStudio.ShowRomanization = spec.Lyrics.ShowRomanization;
                        if (!string.IsNullOrWhiteSpace(spec.Lyrics.Align))
                        {
                            s.LyricsStudio.Alignment = spec.Lyrics.Align.Trim().ToLowerInvariant() switch
                            {
                                "left" => LyricsAlignment.Left,
                                "right" => LyricsAlignment.Right,
                                _ => LyricsAlignment.Center
                            };
                        }
                        if (!string.IsNullOrWhiteSpace(spec.Lyrics.FontFamily))
                        {
                            s.LyricsStudio.FontFamily = LiquidGlassRenderer.ResolveSafeFontFamily(spec.Lyrics.FontFamily);
                        }
                        int lyrGlow = ParseHexArgb(!string.IsNullOrWhiteSpace(spec.Lyrics.GlowColor) ? spec.Lyrics.GlowColor : spec.Lyrics.AccentHex);
                        if (lyrGlow != 0)
                        {
                            s.LyricsStudio.GradientTextEndArgb = lyrGlow;
                        }
                        s.LyricsStudio.FloatingW = Math.Clamp((int)Math.Round(spec.Lyrics.NormW * wa.Width), 320, Math.Max(360, wa.Width - 40));
                        s.LyricsStudio.FloatingH = Math.Clamp((int)Math.Round(spec.Lyrics.NormH * wa.Height), 96, Math.Max(130, wa.Height - 40));
                        s.LyricsStudio.FloatingX = wa.Left + (int)Math.Round(Math.Clamp(spec.Lyrics.NormX, 0.0, 0.85) * wa.Width);
                        s.LyricsStudio.FloatingY = wa.Top + (int)Math.Round(Math.Clamp(spec.Lyrics.NormY, 0.0, 0.85) * wa.Height);
                    }

                    s.ActiveDesktopTemplateId = spec.Id;
                    AuxiliaryWindows.MarkTemplateAppliedWallpaperStamp(state);
                    AuxiliaryWindows.UpdateBottomTaskbar(state);
                    LyricsWindowManager.SyncAll(state);
                    ConfigManager.SaveAtomic(state);
                    if (s.PinnedWidgets.Count > 0)
                        LogTemplateApply($"Persisted PinnedWidgets[0]: type={s.PinnedWidgets[0].Type}, arch={s.PinnedWidgets[0].Archetype}, align={s.PinnedWidgets[0].Align}, font={s.PinnedWidgets[0].FontFamily}, norm={s.PinnedWidgets[0].NormW:0.00}x{s.PinnedWidgets[0].NormH:0.00}");

                    long nowMs = ConfigManager.GetTickMs();
                    lock (state.SyncRoot)
                    {
                        state.ToastPopupType = TopPopupType.Notice;
                        state.ToastTitle = $"Applied \"{spec.Name}\"";
                        state.ToastSubtitle = recordUndo ? "Desktop template live · Undo in Settings -> Templates" : "Restored previous setup";
                        state.ToastAccent = Color.FromArgb(255, 56, 214, 255);
                        state.ToastIsReminder = false;
                        state.ToastStartMs = nowMs;
                        state.ToastExpireMs = nowMs + 4200;
                        state.ToastActive = true;
                    }
                    WindowsSystemHooks.RequestUiWake();

                    // Wait 160ms for DWM wallpaper settle then perform a single clean glass backdrop refresh
                    _ = System.Threading.Tasks.Task.Run(async () =>
                    {
                        try { await System.Threading.Tasks.Task.Delay(160).ConfigureAwait(false); } catch { }
                        SkiaLiquidGlass.FreezeBackdropCapture = false;
                        IslandMainForm.InvokeOnUiThread(() =>
                        {
                            AuxiliaryWindows.UpdateBottomTaskbar(state);
                            AuxiliaryWindows.ForceRepaintAllWidgets(state);
                            IslandMainForm.ActiveInstance?.RenderIslandNow();
                            try { SkiaSharp.SKGraphics.PurgeResourceCache(); } catch { }
                        });
                    });
                }
                catch (Exception ex)
                {
                    SkiaLiquidGlass.FreezeBackdropCapture = prevFreeze;
                    ConfigManager.LogCrash("DesktopTemplateService.ApplyTemplateOnUiThread", ex);
                }
            }
        }

        private static int ResolveIosArchetypeType(string arch, int fallback) => (arch ?? "").Trim().ToLowerInvariant() switch
        {
            "ios-battery-rings" => (int)WidgetType.IosBatteryRings,
            "ios-smart-stack" => (int)WidgetType.IosSmartStack,
            "ios-weather-sky" => (int)WidgetType.IosWeatherSky,
            "ios-activity-rings" => (int)WidgetType.IosActivityRings,
            "ios-calendar-countdown" => (int)WidgetType.IosCalendarCountdown,
            "ios-world-clock" => (int)WidgetType.IosWorldClock,
            "ios-photos-memory" => (int)WidgetType.IosPhotosMemory,
            "ios-now-playing" => (int)WidgetType.IosNowPlaying,
            _ => fallback
        };

        private static readonly System.Threading.SemaphoreSlim ApplyQueueGate = new(1, 1);
        private static readonly object ApplyCancelLock = new();
        private static System.Threading.CancellationTokenSource _inFlightApplyCts;

        private static void LogTemplateApply(string msg)
        {
            try
            {
                string logPath = Path.Combine(ConfigManager.GetAppDataDirectory(), "template_apply.log");
                File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {msg}{Environment.NewLine}");
            }
            catch { }
        }

        public static void ApplyTemplateFromHubPayloadAsync(GlobalAppState state, string idHint, string jsonBody)
        {
            _ = ApplyTemplateFromHubPayloadAwaitableAsync(state, idHint, jsonBody);
        }

        public static async System.Threading.Tasks.Task<bool> ApplyTemplateFromHubPayloadAwaitableAsync(GlobalAppState state, string idHint, string jsonBody)
        {
            if (state == null) return false;
            System.Threading.CancellationTokenSource myCts;
            lock (ApplyCancelLock)
            {
                try { _inFlightApplyCts?.Cancel(); } catch { }
                myCts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                _inFlightApplyCts = myCts;
            }

            await ApplyQueueGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (myCts.IsCancellationRequested)
                {
                    LogTemplateApply($"Superseded before start: id={idHint}");
                    return false;
                }

                LogTemplateApply($"Starting apply id={idHint}");
                DesktopTemplateSpec chosen = null;
                if (!string.IsNullOrWhiteSpace(jsonBody) && jsonBody.TrimStart().StartsWith("{"))
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(jsonBody);
                        if (doc.RootElement.TryGetProperty("template", out var tplEl) && tplEl.ValueKind == JsonValueKind.Object)
                            chosen = JsonSerializer.Deserialize<DesktopTemplateSpec>(tplEl.GetRawText(), JsonOpts);
                        else
                            chosen = JsonSerializer.Deserialize<DesktopTemplateSpec>(jsonBody, JsonOpts);
                    }
                    catch (Exception ex) { LogTemplateApply("JSON parse error: " + ex.Message); }
                }
                if (chosen == null && !string.IsNullOrWhiteSpace(idHint))
                {
                    foreach (var bt in GetBuiltInTemplates())
                    {
                        if (string.Equals(bt.Id, idHint, StringComparison.OrdinalIgnoreCase))
                        {
                            chosen = bt;
                            break;
                        }
                    }
                }
                if (chosen == null && !string.IsNullOrWhiteSpace(idHint))
                {
                    return await FetchFromHubAndApplyAsync(state, idHint, myCts.Token).ConfigureAwait(false);
                }
                if (chosen == null)
                {
                    LogTemplateApply($"No matching template found for id={idHint}");
                    return false;
                }
                if (string.IsNullOrWhiteSpace(chosen.Id)) chosen.Id = SanitizeSlug(chosen.Name);
                return await ResolveRemoteWallpaperAndApplyAsync(state, chosen, myCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                LogTemplateApply($"Canceled/Timed out apply id={idHint}");
                return false;
            }
            catch (Exception ex)
            {
                LogTemplateApply($"Failed apply id={idHint}: {ex.Message}");
                ConfigManager.LogCrash("DesktopTemplateService.ApplyTemplateFromHubPayloadAwaitableAsync", ex);
                return false;
            }
            finally
            {
                ApplyQueueGate.Release();
                lock (ApplyCancelLock)
                {
                    if (ReferenceEquals(_inFlightApplyCts, myCts)) _inFlightApplyCts = null;
                }
                try { myCts.Dispose(); } catch { }
            }
        }

        public const string DefaultHubUrl = "https://meniq-beta.vercel.app";

        public static string ResolveHubUrl(GlobalAppState state)
        {
            string raw = state?.Settings?.MeniqHubUrl?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(raw) ||
                raw.TrimEnd('/').Equals("http://localhost:5173", StringComparison.OrdinalIgnoreCase) ||
                raw.TrimEnd('/').Equals("http://127.0.0.1:5173", StringComparison.OrdinalIgnoreCase))
            {
                return DefaultHubUrl;
            }
            return raw.TrimEnd('/');
        }

        private static string[] GetHubCandidateBases(GlobalAppState state)
        {
            string primary = ResolveHubUrl(state);
            var list = new List<string> { primary };
            if (!string.Equals(primary, DefaultHubUrl, StringComparison.OrdinalIgnoreCase))
                list.Add(DefaultHubUrl);
            if (primary.Contains("localhost", StringComparison.OrdinalIgnoreCase))
                list.Add(primary.Replace("localhost", "127.0.0.1", StringComparison.OrdinalIgnoreCase));
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        private static async System.Threading.Tasks.Task<bool> FetchFromHubAndApplyAsync(GlobalAppState state, string tplId, System.Threading.CancellationToken ct)
        {
            DesktopTemplateSpec chosen = null;
            string[] bases = GetHubCandidateBases(state);
            foreach (string b in bases)
            {
                try
                {
                    using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(6) };
                    string json = await http.GetStringAsync($"{b}/templates/{Uri.EscapeDataString(tplId)}.meniqtemplate", ct).ConfigureAwait(false);
                    chosen = JsonSerializer.Deserialize<DesktopTemplateSpec>(json, JsonOpts);
                    if (chosen != null)
                    {
                        if (string.IsNullOrWhiteSpace(state.Settings.MeniqHubUrl))
                            state.Settings.MeniqHubUrl = b;
                        break;
                    }
                }
                catch { }
            }
            if (chosen == null) return false;
            if (string.IsNullOrWhiteSpace(chosen.Id)) chosen.Id = SanitizeSlug(chosen.Name);
            return await ResolveRemoteWallpaperAndApplyAsync(state, chosen, ct).ConfigureAwait(false);
        }

        private static bool HasValidMediaMagicBytes(byte[] bytes)
        {
            if (bytes == null || bytes.Length < 12) return false;
            // JPEG: FF D8 FF
            if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return true;
            // PNG: 89 50 4E 47
            if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return true;
            // WebP: RIFF....WEBP
            if (bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
                bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50) return true;
            // BMP: 42 4D
            if (bytes[0] == 0x42 && bytes[1] == 0x4D) return true;
            // GIF: 47 49 46
            if (bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46) return true;
            // MP4/MOV/HEIC ISOBMFF box: ....ftyp
            if (bytes[4] == 0x66 && bytes[5] == 0x74 && bytes[6] == 0x79 && bytes[7] == 0x70) return true;
            // WebM/MKV EBML: 1A 45 DF A3
            if (bytes[0] == 0x1A && bytes[1] == 0x45 && bytes[2] == 0xDF && bytes[3] == 0xA3) return true;
            return false;
        }

        private static async System.Threading.Tasks.Task<byte[]> DownloadUrlFromHubCandidatesAsync(string rawRef, string hubRoot, System.Threading.CancellationToken ct, int timeoutSec = 30)
        {
            if (string.IsNullOrWhiteSpace(rawRef)) return null;
            string r = rawRef.Trim();
            string resolvedUrl = r.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || r.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? r
                : (r.StartsWith("/", StringComparison.Ordinal) ? hubRoot + r : "");
            if (string.IsNullOrWhiteSpace(resolvedUrl)) return null;

            string[] urls = resolvedUrl.Contains("localhost", StringComparison.OrdinalIgnoreCase)
                ? new[] { resolvedUrl, resolvedUrl.Replace("localhost", "127.0.0.1", StringComparison.OrdinalIgnoreCase) }
                : new[] { resolvedUrl };
            foreach (string u in urls)
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        using var wpHttp = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(Math.Max(20, timeoutSec)) };
                        wpHttp.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "meniq/2.0");
                        using var resp = await wpHttp.GetAsync(u, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                        if (!resp.IsSuccessStatusCode)
                        {
                            LogTemplateApply($"HTTP {(int)resp.StatusCode} from {u}");
                            continue;
                        }
                        string mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
                        if (mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
                            mediaType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                            mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) ||
                            mediaType.Contains("javascript", StringComparison.OrdinalIgnoreCase))
                        {
                            LogTemplateApply($"Rejected non-media Content-Type '{mediaType}' from {u}");
                            break;
                        }
                        byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                        if (bytes != null && bytes.Length > 1024 && HasValidMediaMagicBytes(bytes))
                        {
                            LogTemplateApply($"Downloaded {bytes.Length} valid media bytes from {u}");
                            return bytes;
                        }
                        LogTemplateApply($"Rejected invalid/corrupt payload ({bytes?.Length ?? 0} bytes) from {u}");
                        break;
                    }
                    catch (Exception ex) { LogTemplateApply($"Download attempt {attempt + 1} failed ({u}): {ex.Message}"); }
                }
            }
            return null;
        }

        private static async System.Threading.Tasks.Task<bool> ResolveRemoteWallpaperAndApplyAsync(GlobalAppState state, DesktopTemplateSpec chosen, System.Threading.CancellationToken ct = default)
        {
            string hubRoot = ResolveHubUrl(state);
            bool posterDownloadFailed = false;
            if (chosen.Wallpaper != null && chosen.Wallpaper.ProceduralTheme <= 0)
            {
                string origPoster = chosen.Wallpaper.CustomWallpaperPath ?? "";
                bool looksRemotePoster = origPoster.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                                         origPoster.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                         origPoster.StartsWith("/", StringComparison.Ordinal);
                if (!string.IsNullOrWhiteSpace(origPoster) && !File.Exists(origPoster))
                {
                    byte[] posterBytes = await DownloadUrlFromHubCandidatesAsync(origPoster, hubRoot, ct, 30).ConfigureAwait(false);
                    if (posterBytes != null)
                    {
                        string tempWall = WallpaperService.SaveAsRotatingTempWallpaperJpg(posterBytes, chosen.Id);
                        if (!string.IsNullOrEmpty(tempWall))
                        {
                            chosen.Wallpaper.CustomWallpaperPath = tempWall;
                            LogTemplateApply($"Prepared unique rotating temp wallpaper: {tempWall}");
                        }
                        else if (looksRemotePoster)
                        {
                            chosen.Wallpaper.CustomWallpaperPath = "";
                            posterDownloadFailed = true;
                        }
                    }
                    else if (looksRemotePoster)
                    {
                        chosen.Wallpaper.CustomWallpaperPath = "";
                        posterDownloadFailed = true;
                    }
                }
                string vidRef = chosen.Wallpaper.LiveVideoUrl ?? "";
                if (!string.IsNullOrWhiteSpace(vidRef) && !File.Exists(vidRef))
                {
                    byte[] vidBytes = await DownloadUrlFromHubCandidatesAsync(vidRef, hubRoot, ct, 45).ConfigureAwait(false);
                    if (vidBytes != null)
                    {
                        string ext = vidRef.Contains(".webm", StringComparison.OrdinalIgnoreCase) ? ".webm" : ".mp4";
                        string tempVid = WallpaperService.SaveAsRotatingTempLiveVideo(vidBytes, chosen.Id, ext);
                        if (!string.IsNullOrEmpty(tempVid))
                        {
                            chosen.Wallpaper.LiveVideoUrl = tempVid;
                            LogTemplateApply($"Prepared unique rotating temp live video: {tempVid}");
                        }
                    }
                }
            }
            ApplyTemplate(state, chosen, recordUndo: true);
            if (posterDownloadFailed)
            {
                long nowMs = ConfigManager.GetTickMs();
                lock (state.SyncRoot)
                {
                    state.ToastPopupType = TopPopupType.Notice;
                    state.ToastTitle = $"Applied \"{chosen.Name}\" widgets";
                    state.ToastSubtitle = "Wallpaper download failed · kept existing desktop wallpaper";
                    state.ToastAccent = Color.FromArgb(255, 251, 146, 60);
                    state.ToastStartMs = nowMs;
                    state.ToastExpireMs = nowMs + 4200;
                    state.ToastActive = true;
                }
                WindowsSystemHooks.RequestUiWake();
            }
            MeniqLinkProtocol.BroadcastSnapshot(state, "template");
            LogTemplateApply($"Completed apply id={chosen.Id} (posterFailed={posterDownloadFailed})");
            return true;
        }

        public static bool UndoLastTemplate(GlobalAppState state)
        {
            if (state == null || !File.Exists(UndoSnapshotPath)) return false;
            try
            {
                var prev = JsonSerializer.Deserialize<DesktopTemplateSpec>(File.ReadAllText(UndoSnapshotPath, Encoding.UTF8));
                if (prev == null) return false;
                ApplyTemplate(state, prev, recordUndo: false);
                return true;
            }
            catch (Exception ex)
            {
                ConfigManager.LogCrash("DesktopTemplateService.Undo", ex);
                return false;
            }
        }

        public static void ExportTemplateFile(DesktopTemplateSpec spec, string outPath)
        {
            if (spec == null || string.IsNullOrWhiteSpace(outPath)) return;
            File.WriteAllText(outPath, JsonSerializer.Serialize(spec, JsonOpts), Encoding.UTF8);
        }

        public static DesktopTemplateSpec ImportTemplateFile(string inPath)
        {
            if (string.IsNullOrWhiteSpace(inPath) || !File.Exists(inPath)) return null;
            var spec = JsonSerializer.Deserialize<DesktopTemplateSpec>(File.ReadAllText(inPath, Encoding.UTF8));
            if (spec == null || string.IsNullOrWhiteSpace(spec.Name)) return null;
            spec.IsBuiltIn = false;
            SaveCustomTemplate(spec);
            return spec;
        }

        private static int ParseHexArgb(string hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return 0;
            string clean = hex.Trim().TrimStart('#');
            if (clean.Length == 6 && int.TryParse(clean, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int rgb))
                return unchecked((int)(0xFF000000u | (uint)rgb));
            if (clean.Length == 8 && int.TryParse(clean, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int argb))
                return argb;
            return 0;
        }

        public sealed class OnlineHubTemplateEntry
        {
            public string Id { get; set; } = "";
            public string Name { get; set; } = "";
            public string Category { get; set; } = "";
            public string Tagline { get; set; } = "";
            public string Source { get; set; } = "";
            public DesktopTemplateSpec Spec { get; set; }
        }

        private static readonly object OnlineLock = new();
        private static List<OnlineHubTemplateEntry> _cachedOnline = new();
        public static bool OnlineFetchInFlight { get; private set; }
        public static string OnlineStatusNote { get; private set; } = "";

        public static List<OnlineHubTemplateEntry> GetOnlineTemplatesSnapshot()
        {
            lock (OnlineLock) return new List<OnlineHubTemplateEntry>(_cachedOnline);
        }

        private static (string Url, string AnonKey) ResolveSupabaseConfig(GlobalAppState state)
        {
            string url = state?.Settings?.SupabaseUrl ?? "";
            string key = state?.Settings?.SupabaseAnonKey ?? "";
            if (string.IsNullOrWhiteSpace(url) || url.Contains("YOUR_PROJECT_ID", StringComparison.OrdinalIgnoreCase))
            {
                string[] searchDirs =
                {
                    AppContext.BaseDirectory,
                    Directory.GetCurrentDirectory(),
                    Path.Combine(Directory.GetCurrentDirectory(), "meniq-hub"),
                    @"d:\projects\OpenPixel-Ultimate\meniq-hub"
                };
                foreach (string d in searchDirs)
                {
                    foreach (string fn in new[] { ".env.local", ".env.local.txt" })
                    {
                        string p = Path.Combine(d, fn);
                        if (!File.Exists(p)) continue;
                        try
                        {
                            foreach (string rawLine in File.ReadAllLines(p))
                            {
                                string line = rawLine.Trim();
                                if (line.StartsWith("VITE_SUPABASE_URL="))
                                    url = line.Substring("VITE_SUPABASE_URL=".Length).Trim('"', '\'', ' ');
                                else if (line.StartsWith("VITE_SUPABASE_ANON_KEY="))
                                    key = line.Substring("VITE_SUPABASE_ANON_KEY=".Length).Trim('"', '\'', ' ');
                            }
                        }
                        catch { }
                    }
                    if (!string.IsNullOrWhiteSpace(url) && !url.Contains("YOUR_PROJECT_ID", StringComparison.OrdinalIgnoreCase))
                        break;
                }
            }
            return (url?.Trim().TrimEnd('/') ?? "", key?.Trim() ?? "");
        }

        public static async System.Threading.Tasks.Task<List<OnlineHubTemplateEntry>> FetchOnlineTemplatesAsync(GlobalAppState state)
        {
            if (OnlineFetchInFlight) return GetOnlineTemplatesSnapshot();
            OnlineFetchInFlight = true;
            OnlineStatusNote = "Syncing catalog...";
            var results = new List<OnlineHubTemplateEntry>();
            try
            {
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                var (sbUrl, sbKey) = ResolveSupabaseConfig(state);
                bool validSb = sbUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                               !sbUrl.Contains("YOUR_PROJECT_ID", StringComparison.OrdinalIgnoreCase) &&
                               !string.IsNullOrWhiteSpace(sbKey) &&
                               !sbKey.Contains("YOUR_", StringComparison.OrdinalIgnoreCase);

                if (validSb)
                {
                    try
                    {
                        using var req = new System.Net.Http.HttpRequestMessage(
                            System.Net.Http.HttpMethod.Get,
                            $"{sbUrl}/rest/v1/templates?select=*&order=featured.desc,applies_count.desc");
                        req.Headers.TryAddWithoutValidation("apikey", sbKey);
                        req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {sbKey}");
                        using var resp = await http.SendAsync(req).ConfigureAwait(false);
                        if (resp.IsSuccessStatusCode)
                        {
                            string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            using var doc = JsonDocument.Parse(json);
                            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var el in doc.RootElement.EnumerateArray())
                                {
                                    if (!el.TryGetProperty("layout_blueprint", out var bp)) continue;
                                    var spec = JsonSerializer.Deserialize<DesktopTemplateSpec>(bp.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                    if (spec == null) continue;
                                    string w4k = el.TryGetProperty("wallpaper_4k_url", out var wp) ? wp.GetString() ?? "" : "";
                                    if (!string.IsNullOrWhiteSpace(w4k))
                                    {
                                        spec.Wallpaper ??= new TemplateWallpaperSpec();
                                        spec.Wallpaper.CustomWallpaperPath = w4k;
                                    }
                                    if (el.TryGetProperty("wallpaper_type", out var wtEl) && wtEl.ValueKind == JsonValueKind.String)
                                    {
                                        spec.Wallpaper ??= new TemplateWallpaperSpec();
                                        spec.Wallpaper.WallpaperType = wtEl.GetString() ?? "static";
                                    }
                                    if (el.TryGetProperty("shader_id", out var shEl) && shEl.ValueKind == JsonValueKind.String)
                                    {
                                        spec.Wallpaper ??= new TemplateWallpaperSpec();
                                        spec.Wallpaper.ShaderId = shEl.GetString() ?? "";
                                    }
                                    if (el.TryGetProperty("live_video_url", out var lvEl) && lvEl.ValueKind == JsonValueKind.String)
                                    {
                                        spec.Wallpaper ??= new TemplateWallpaperSpec();
                                        spec.Wallpaper.LiveVideoUrl = lvEl.GetString() ?? "";
                                    }
                                    if (el.TryGetProperty("shader_uniforms", out var suEl) && suEl.ValueKind == JsonValueKind.Object)
                                    {
                                        spec.Wallpaper ??= new TemplateWallpaperSpec();
                                        var parsedU = JsonSerializer.Deserialize<ShaderUniformSpec>(suEl.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                        if (parsedU != null) spec.Wallpaper.ShaderUniforms = parsedU;
                                    }
                                    results.Add(new OnlineHubTemplateEntry
                                    {
                                        Id = el.TryGetProperty("id", out var idP) ? idP.GetString() ?? spec.Id : spec.Id,
                                        Name = el.TryGetProperty("name", out var nP) ? nP.GetString() ?? spec.Name : spec.Name,
                                        Category = el.TryGetProperty("category", out var cP) ? cP.GetString() ?? "" : "",
                                        Tagline = el.TryGetProperty("tagline", out var tP) ? tP.GetString() ?? "" : "",
                                        Source = "Supabase Cloud",
                                        Spec = spec
                                    });
                                }
                            }
                        }
                    }
                    catch (Exception ex) { LogTemplateApply($"Supabase fetch fallback: {ex.Message}"); }
                }

                if (results.Count == 0)
                {
                    string[] bases = GetHubCandidateBases(state);
                    foreach (string b in bases)
                    {
                        try
                        {
                            string json = await http.GetStringAsync($"{b}/catalog.json").ConfigureAwait(false);
                            using var doc = JsonDocument.Parse(json);
                            if (doc.RootElement.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var el in arr.EnumerateArray())
                                {
                                    if (!el.TryGetProperty("spec", out var spEl)) continue;
                                    var spec = JsonSerializer.Deserialize<DesktopTemplateSpec>(spEl.GetRawText(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                    if (spec == null) continue;
                                    string w4k = el.TryGetProperty("wallpaper4k", out var wp) ? wp.GetString() ?? "" : "";
                                    if (!string.IsNullOrWhiteSpace(w4k))
                                    {
                                        spec.Wallpaper ??= new TemplateWallpaperSpec();
                                        spec.Wallpaper.CustomWallpaperPath = w4k.StartsWith("/", StringComparison.Ordinal) ? $"{b}{w4k}" : w4k;
                                    }
                                    string wType = el.TryGetProperty("wallpaperType", out var wtp) ? wtp.GetString() ?? "" : "";
                                    string shId = el.TryGetProperty("shaderId", out var shp) ? shp.GetString() ?? "" : "";
                                    string lvUrl = el.TryGetProperty("liveVideoUrl", out var lvp) ? lvp.GetString() ?? "" : "";
                                    if (!string.IsNullOrWhiteSpace(wType) || !string.IsNullOrWhiteSpace(shId) || !string.IsNullOrWhiteSpace(lvUrl))
                                    {
                                        spec.Wallpaper ??= new TemplateWallpaperSpec();
                                        if (!string.IsNullOrWhiteSpace(wType)) spec.Wallpaper.WallpaperType = wType;
                                        if (!string.IsNullOrWhiteSpace(shId)) spec.Wallpaper.ShaderId = shId;
                                        if (!string.IsNullOrWhiteSpace(lvUrl))
                                            spec.Wallpaper.LiveVideoUrl = lvUrl.StartsWith("/", StringComparison.Ordinal) ? $"{b}{lvUrl}" : lvUrl;
                                    }
                                    results.Add(new OnlineHubTemplateEntry
                                    {
                                        Id = el.TryGetProperty("id", out var idP) ? idP.GetString() ?? spec.Id : spec.Id,
                                        Name = el.TryGetProperty("name", out var nP) ? nP.GetString() ?? spec.Name : spec.Name,
                                        Category = el.TryGetProperty("category", out var cP) ? cP.GetString() ?? "" : "",
                                        Tagline = el.TryGetProperty("tagline", out var tP) ? tP.GetString() ?? "" : "",
                                        Source = "meniq Hub",
                                        Spec = spec
                                    });
                                }
                                if (results.Count > 0)
                                {
                                    if (state?.Settings != null && string.IsNullOrWhiteSpace(state.Settings.MeniqHubUrl))
                                        state.Settings.MeniqHubUrl = b;
                                    break;
                                }
                            }
                        }
                        catch { }
                    }
                }

                lock (OnlineLock) _cachedOnline = results;
                OnlineStatusNote = results.Count > 0 ? $"Loaded {results.Count} 4K templates ({results[0].Source})" : "Online Hub unreachable — check internet or configure Supabase";
            }
            catch (Exception ex)
            {
                OnlineStatusNote = "Sync failed: " + ex.Message;
            }
            finally
            {
                OnlineFetchInFlight = false;
            }
            return GetOnlineTemplatesSnapshot();
        }

        private static string SanitizeSlug(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in (name ?? "custom").ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
                else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
            }
            string res = sb.ToString().Trim('-');
            return string.IsNullOrEmpty(res) ? "custom-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() : res;
        }

        public static (string PhaseName, int IlluminationPercent, string Glyph) ComputeMoonPhase(DateTime utcNow)
        {
            // Reference New Moon: 2000-01-06 18:14 UTC
            var refNew = new DateTime(2000, 1, 6, 18, 14, 0, DateTimeKind.Utc);
            const double synodic = 29.53058867;
            double days = (utcNow - refNew).TotalDays;
            double cycle = ((days % synodic) + synodic) % synodic;
            double phase = cycle / synodic; // 0..1
            int illum = (int)Math.Round((1.0 - Math.Cos(phase * 2.0 * Math.PI)) * 50.0);

            string name, glyph;
            if (phase < 0.03 || phase > 0.97) { name = "New Moon"; glyph = "\uD83C\uDF11"; }
            else if (phase < 0.22) { name = "Waxing Crescent"; glyph = "\uD83C\uDF12"; }
            else if (phase < 0.28) { name = "First Quarter"; glyph = "\uD83C\uDF13"; }
            else if (phase < 0.47) { name = "Waxing Gibbous"; glyph = "\uD83C\uDF14"; }
            else if (phase < 0.53) { name = "Full Moon"; glyph = "\uD83C\uDF15"; }
            else if (phase < 0.72) { name = "Waning Gibbous"; glyph = "\uD83C\uDF16"; }
            else if (phase < 0.78) { name = "Last Quarter"; glyph = "\uD83C\uDF17"; }
            else { name = "Waning Crescent"; glyph = "\uD83C\uDF18"; }
            return (name, Math.Clamp(illum, 0, 100), glyph);
        }

        public static void InstallTemplateFromUriAsync(GlobalAppState state, string rawUri)
        {
            if (state == null || string.IsNullOrWhiteSpace(rawUri)) return;
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    if (!Uri.TryCreate(rawUri.Trim(), UriKind.Absolute, out Uri parsed)) return;
                    if (!string.Equals(parsed.Scheme, "meniq", StringComparison.OrdinalIgnoreCase)) return;

                    var qParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    string q = (parsed.Query ?? "").TrimStart('?');
                    foreach (string part in q.Split('&', StringSplitOptions.RemoveEmptyEntries))
                    {
                        int eq = part.IndexOf('=');
                        if (eq <= 0) continue;
                        qParams[Uri.UnescapeDataString(part.Substring(0, eq))] = Uri.UnescapeDataString(part.Substring(eq + 1));
                    }

                    DesktopTemplateSpec chosen = null;
                    if (qParams.TryGetValue("url", out string tplUrl) && !string.IsNullOrWhiteSpace(tplUrl) &&
                        (tplUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || tplUrl.StartsWith("http://localhost", StringComparison.OrdinalIgnoreCase) || tplUrl.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase)))
                    {
                        using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                        string json = await http.GetStringAsync(tplUrl).ConfigureAwait(false);
                        chosen = JsonSerializer.Deserialize<DesktopTemplateSpec>(json);
                    }
                    else if (qParams.TryGetValue("id", out string tplId) && !string.IsNullOrWhiteSpace(tplId))
                    {
                        foreach (var bt in GetBuiltInTemplates())
                        {
                            if (string.Equals(bt.Id, tplId, StringComparison.OrdinalIgnoreCase))
                            {
                                chosen = bt;
                                break;
                            }
                        }
                        if (chosen == null)
                        {
                            string[] bases = GetHubCandidateBases(state);
                            foreach (string b in bases)
                            {
                                try
                                {
                                    using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                                    string json = await http.GetStringAsync($"{b}/templates/{Uri.EscapeDataString(tplId)}.meniqtemplate").ConfigureAwait(false);
                                    chosen = JsonSerializer.Deserialize<DesktopTemplateSpec>(json);
                                    if (chosen != null)
                                    {
                                        if (string.IsNullOrWhiteSpace(state.Settings.MeniqHubUrl))
                                            state.Settings.MeniqHubUrl = b;
                                        break;
                                    }
                                }
                                catch { }
                            }
                        }
                    }

                    if (chosen == null) return;
                    if (string.IsNullOrWhiteSpace(chosen.Id)) chosen.Id = SanitizeSlug(chosen.Name);
                    await ResolveRemoteWallpaperAndApplyAsync(state, chosen).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    ConfigManager.LogCrash("DesktopTemplateService.InstallFromUri", ex);
                }
            });
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, StringBuilder pvParam, uint fWinIni);

        private static string TryGetCurrentWindowsWallpaperPath()
        {
            try
            {
                var sb = new StringBuilder(520);
                if (SystemParametersInfoW(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)sb.Capacity, sb, 0))
                {
                    string p = sb.ToString().TrimEnd('\0');
                    if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
                }
            }
            catch { }
            return "";
        }

        public static async System.Threading.Tasks.Task<(bool Ok, string Message)> PublishCurrentSetupToHubAsync(
            GlobalAppState state, string name, string tagline = "", string category = "Gaming & Minimal")
        {
            if (state == null) return (false, "Missing state");
            try
            {
                string safeName = string.IsNullOrWhiteSpace(name) ? "My meniq Setup" : name.Trim();
                string safeTag = string.IsNullOrWhiteSpace(tagline) ? "Published directly from meniq Desktop." : tagline.Trim();
                DesktopTemplateSpec spec = null;
                IslandMainForm.InvokeOnUiThread(() => spec = CaptureCurrentAsTemplate(state, safeName, safeTag));
                spec ??= CaptureCurrentAsTemplate(state, safeName, safeTag);
                SaveCustomTemplate(spec);

                string hubBase = ResolveHubUrl(state);
                var (sbUrl, sbKey) = ResolveSupabaseConfig(state);
                bool validSb = sbUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                               !sbUrl.Contains("YOUR_PROJECT_ID", StringComparison.OrdinalIgnoreCase) &&
                               !string.IsNullOrWhiteSpace(sbKey) &&
                               !sbKey.Contains("YOUR_", StringComparison.OrdinalIgnoreCase);

                if (validSb)
                {
                    using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(18) };
                    string wpType = spec.Wallpaper?.WallpaperType ?? "static";
                    string accentHex = spec.Notch?.AccentColorArgb != 0
                        ? $"#{(spec.Notch.AccentColorArgb & 0xFFFFFF):X6}"
                        : (spec.Wallpaper?.ShaderUniforms?.AccentA ?? "#60A5FA");
                    string secondaryHex = spec.Wallpaper?.ShaderUniforms?.AccentB ?? "#818CF8";
                    string cdnWallUrl = "";

                    if (wpType == "shader" && !string.IsNullOrWhiteSpace(spec.Wallpaper?.ShaderId))
                    {
                        cdnWallUrl = $"{hubBase}/wallpapers/posters/{spec.Wallpaper.ShaderId}-4k.jpg";
                    }
                    else if (wpType == "static")
                    {
                        string localWall = !string.IsNullOrWhiteSpace(spec.Wallpaper?.BuiltInWallpaperName)
                            ? GetBuiltInWallpaperPath(spec.Wallpaper.BuiltInWallpaperName)
                            : TryGetCurrentWindowsWallpaperPath();
                        if (!string.IsNullOrWhiteSpace(localWall) && File.Exists(localWall))
                        {
                            try
                            {
                                using var skBmp = SkiaSharp.SKBitmap.Decode(localWall);
                                if (skBmp != null && skBmp.Width >= 16 && skBmp.Height >= 16)
                                {
                                    using var img = SkiaSharp.SKImage.FromBitmap(skBmp);
                                    using var jpg = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 88);
                                    if (jpg != null && jpg.Size <= 8_000_000)
                                    {
                                        string key = $"community/{spec.Id}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.jpg";
                                        using var upReq = new System.Net.Http.HttpRequestMessage(
                                            System.Net.Http.HttpMethod.Post,
                                            $"{sbUrl}/storage/v1/object/wallpapers/{key}");
                                        upReq.Headers.TryAddWithoutValidation("apikey", sbKey);
                                        upReq.Headers.TryAddWithoutValidation("Authorization", $"Bearer {sbKey}");
                                        upReq.Headers.TryAddWithoutValidation("x-upsert", "true");
                                        upReq.Content = new System.Net.Http.ByteArrayContent(jpg.ToArray());
                                        upReq.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
                                        using var upResp = await http.SendAsync(upReq).ConfigureAwait(false);
                                        if (upResp.IsSuccessStatusCode)
                                            cdnWallUrl = $"{sbUrl}/storage/v1/object/public/wallpapers/{key}";
                                    }
                                }
                            }
                            catch { }
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(cdnWallUrl))
                    {
                        spec.Wallpaper ??= new TemplateWallpaperSpec();
                        spec.Wallpaper.CustomWallpaperPath = cdnWallUrl;
                    }

                    string uniqueId = $"{spec.Id}-{Guid.NewGuid().ToString("N").Substring(0, 4)}";
                    var rowPayload = new Dictionary<string, object>
                    {
                        ["id"] = uniqueId,
                        ["name"] = safeName,
                        ["category"] = category,
                        ["tagline"] = safeTag,
                        ["credit"] = Environment.UserName,
                        ["credit_url"] = "https://github.com/VanshdeepSi/meniq",
                        ["wallpaper_4k_url"] = cdnWallUrl,
                        ["wallpaper_preview_url"] = cdnWallUrl,
                        ["wallpaper_type"] = wpType,
                        ["shader_id"] = spec.Wallpaper?.ShaderId ?? "",
                        ["shader_uniforms"] = spec.Wallpaper?.ShaderUniforms ?? new ShaderUniformSpec(),
                        ["live_video_url"] = spec.Wallpaper?.LiveVideoUrl ?? "",
                        ["accent_hex"] = accentHex,
                        ["secondary_hex"] = secondaryHex,
                        ["surface_mode"] = ThemeSpec.Get(spec.Notch?.Theme ?? SurfaceTheme.LiquidGlass).IsLight ? "light" : "dark",
                        ["font_family"] = "Inter",
                        ["clock_variant"] = spec.Widgets.Count > 0 && !string.IsNullOrWhiteSpace(spec.Widgets[0].Archetype)
                            ? spec.Widgets[0].Archetype
                            : "bottom-left-editorial",
                        ["badge_text"] = "Community",
                        ["layout_blueprint"] = spec,
                        ["featured"] = false
                    };

                    using var postReq = new System.Net.Http.HttpRequestMessage(
                        System.Net.Http.HttpMethod.Post,
                        $"{sbUrl}/rest/v1/templates");
                    postReq.Headers.TryAddWithoutValidation("apikey", sbKey);
                    postReq.Headers.TryAddWithoutValidation("Authorization", $"Bearer {sbKey}");
                    postReq.Headers.TryAddWithoutValidation("Prefer", "return=minimal");
                    postReq.Content = new System.Net.Http.StringContent(
                        JsonSerializer.Serialize(rowPayload),
                        Encoding.UTF8, "application/json");
                    using var postResp = await http.SendAsync(postReq).ConfigureAwait(false);
                    if (postResp.IsSuccessStatusCode)
                    {
                        OnlineStatusNote = $"Published \"{safeName}\" live to meniq Hub!";
                        await FetchOnlineTemplatesAsync(state).ConfigureAwait(false);
                        IslandMainForm.InvokeOnUiThread(() =>
                        {
                            lock (state.SyncRoot)
                            {
                                state.ToastPopupType = TopPopupType.Notice;
                                state.ToastTitle = "Published to meniq Hub";
                                state.ToastSubtitle = $"{safeName} is now live in the cloud catalog";
                                state.ToastAccent = Color.FromArgb(255, 48, 209, 88);
                                state.ToastActive = true;
                                state.ToastExpireMs = ConfigManager.GetTickMs() + 3400;
                            }
                        });
                        return (true, OnlineStatusNote);
                    }
                }

                // Fallback: launch meniq-hub Builder preloaded via local PC bridge GET /api/templates/current
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        $"{hubBase}/?tab=Template+Builder&importLocal=1") { UseShellExecute = true });
                    OnlineStatusNote = $"Opened meniq Hub Builder with \"{safeName}\"";
                    return (true, OnlineStatusNote);
                }
                catch (Exception openEx)
                {
                    OnlineStatusNote = "Saved locally; open meniq-hub manually: " + openEx.Message;
                    return (false, OnlineStatusNote);
                }
            }
            catch (Exception ex)
            {
                OnlineStatusNote = "Publish failed: " + ex.Message;
                return (false, OnlineStatusNote);
            }
        }
    }
}
