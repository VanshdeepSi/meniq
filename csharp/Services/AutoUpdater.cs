using System;
using System.IO;
using System.Threading.Tasks;
using OpenPixel.Core;

namespace OpenPixel.Services
{
    /// <summary>
    /// Version metadata holder for OpenPixel Ultimate.
    /// Upstream GitHub Releases OTA auto-updating is permanently disabled so
    /// official releases can never overwrite this custom build.
    /// </summary>
    public static class AutoUpdater
    {
        public const bool EnableAutoUpdates = false;
        public const string CurrentVersion = OpenPixel.Core.AppVersion.Value;

        public static string AvailableVersion => "";
        public static bool HasStagedUpdate => false;

        private static string UpdateDataRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "OpenPixel");

        public static void ShowInstalledUpdateNotice(GlobalAppState state)
        {
            CleanupAnyStagedUpdates();
        }

        public static void StartBackgroundLoop(GlobalAppState state, Action notifyUiWake, Action requestGracefulExit)
        {
            if (!EnableAutoUpdates)
            {
                CleanupAnyStagedUpdates();
                return;
            }
        }

        public static Task CheckAndDownloadAsync(
            GlobalAppState state, Action notifyUiWake, Action requestGracefulExit, bool autoApply)
            => Task.CompletedTask;

        public static void ApplyStagedUpdateAndRestart(Action requestGracefulExit)
        {
        }

        public static void CleanupAnyStagedUpdates()
        {
            try
            {
                string root = UpdateDataRoot;
                string updatesDir = Path.Combine(root, "updates");
                if (Directory.Exists(updatesDir))
                    Directory.Delete(updatesDir, recursive: true);
                foreach (string file in new[] { "last_update.txt", "last_attempt.txt" })
                {
                    string p = Path.Combine(root, file);
                    if (File.Exists(p)) File.Delete(p);
                }
            }
            catch { }
        }

        public static bool IsNewerVersion(string remoteTag, string localVersion) => false;
    }
}
