using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenPixel.Core;

namespace OpenPixel.Services
{
    /// <summary>
    /// Event-driven FileSystemWatcher for Windows Downloads & optional custom folder.
    /// Zero idle CPU, ignores temporary browser partial files, waits for write-lock release,
    /// and feeds completed downloads into the Notch Shelf with FIFO eviction.
    /// </summary>
    public static class DownloadsWatcherService
    {
        private static readonly object Gate = new();
        private static readonly List<FileSystemWatcher> Watchers = new();
        private static readonly ConcurrentDictionary<string, CancellationTokenSource> Pending = new(StringComparer.OrdinalIgnoreCase);
        private static GlobalAppState _state;

        private static readonly string[] IgnoredExtensions =
        {
            ".crdownload", ".part", ".tmp", ".opdownload", ".download", ".partial", ".uploading", ".ini", ".lnk"
        };

        public static void Start(GlobalAppState state)
        {
            if (state == null) return;
            lock (Gate)
            {
                _state = state;
                RebuildWatchersLocked();
            }
        }

        public static void Restart(GlobalAppState state)
        {
            if (state != null) _state = state;
            lock (Gate)
            {
                RebuildWatchersLocked();
            }
        }

        public static void Stop()
        {
            lock (Gate)
            {
                StopWatchersLocked();
                foreach (var kv in Pending)
                {
                    try { kv.Value.Cancel(); kv.Value.Dispose(); } catch { }
                }
                Pending.Clear();
            }
        }

        private static void StopWatchersLocked()
        {
            foreach (var w in Watchers)
            {
                try
                {
                    w.EnableRaisingEvents = false;
                    w.Dispose();
                }
                catch { }
            }
            Watchers.Clear();
        }

        private static void RebuildWatchersLocked()
        {
            StopWatchersLocked();
            if (_state?.Settings == null || !_state.Settings.AutoCatchDownloads) return;

            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string winDl = ConfigManager.GetWindowsDownloadsDirectory();
            if (!string.IsNullOrWhiteSpace(winDl) && Directory.Exists(winDl))
                dirs.Add(Path.GetFullPath(winDl));

            string customDl = _state.Settings.CustomDownloadsWatchDirectory;
            if (!string.IsNullOrWhiteSpace(customDl) && Directory.Exists(customDl))
                dirs.Add(Path.GetFullPath(customDl));

            foreach (string dir in dirs)
            {
                try
                {
                    var fsw = new FileSystemWatcher(dir)
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                        InternalBufferSize = 32768
                    };
                    fsw.Created += OnFsEvent;
                    fsw.Changed += OnFsEvent;
                    fsw.Renamed += OnRenamedEvent;
                    fsw.EnableRaisingEvents = true;
                    Watchers.Add(fsw);
                }
                catch (Exception ex)
                {
                    ConfigManager.LogCrash("DownloadsWatcherService.StartWatcher:" + dir, ex);
                }
            }
        }

        private static void OnFsEvent(object sender, FileSystemEventArgs e)
        {
            ScheduleCandidate(e.FullPath);
        }

        private static void OnRenamedEvent(object sender, RenamedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(e.OldFullPath) && Pending.TryRemove(e.OldFullPath, out var oldCts))
            {
                try { oldCts.Cancel(); oldCts.Dispose(); } catch { }
            }
            ScheduleCandidate(e.FullPath);
        }

        public static bool ShouldIgnoreFileName(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return true;
            string name = Path.GetFileName(fullPath);
            if (string.IsNullOrWhiteSpace(name)) return true;
            if (name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith(".", StringComparison.Ordinal)) return true;
            if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase)) return true;

            string ext = Path.GetExtension(name).ToLowerInvariant();
            foreach (string ign in IgnoredExtensions)
            {
                if (ext == ign) return true;
            }
            return false;
        }

        private static void ScheduleCandidate(string fullPath)
        {
            if (_state?.Settings == null || !_state.Settings.AutoCatchDownloads) return;
            if (ShouldIgnoreFileName(fullPath)) return;
            try
            {
                if (Directory.Exists(fullPath)) return;
            }
            catch { return; }

            var cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;
            Pending.AddOrUpdate(fullPath, cts, (_, prev) =>
            {
                try { prev.Cancel(); prev.Dispose(); } catch { }
                return cts;
            });

            _ = Task.Run(() => WaitAndIngestAsync(fullPath, token, cts), token);
        }

        private static async Task WaitAndIngestAsync(string fullPath, CancellationToken ct, CancellationTokenSource cts)
        {
            try
            {
                // Initial 400ms settle delay for browser rename / write flush
                await Task.Delay(400, ct).ConfigureAwait(false);
                if (ShouldIgnoreFileName(fullPath)) return;

                long deadlineMs = Environment.TickCount64 + 15000;
                long prevLen = -1;
                while (!ct.IsCancellationRequested && Environment.TickCount64 < deadlineMs)
                {
                    if (!File.Exists(fullPath))
                    {
                        await Task.Delay(250, ct).ConfigureAwait(false);
                        continue;
                    }

                    bool unlocked = false;
                    long curLen = 0;
                    try
                    {
                        var fi = new FileInfo(fullPath);
                        if ((fi.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.Temporary)) != 0)
                            return;
                        curLen = fi.Length;
                        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                        unlocked = true;
                    }
                    catch (IOException)
                    {
                        unlocked = false;
                    }
                    catch
                    {
                        return;
                    }

                    if (unlocked && curLen >= 0 && curLen == prevLen)
                    {
                        var st = _state;
                        if (st != null && st.Settings.AutoCatchDownloads && !ShouldIgnoreFileName(fullPath))
                        {
                            WindowsSystemHooks.AddBrowserDownloadToShelf(st, fullPath);
                        }
                        return;
                    }
                    prevLen = curLen;
                    await Task.Delay(260, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch { }
            finally
            {
                if (Pending.TryRemove(new KeyValuePair<string, CancellationTokenSource>(fullPath, cts)))
                {
                    try { cts.Dispose(); } catch { }
                }
            }
        }
    }
}
