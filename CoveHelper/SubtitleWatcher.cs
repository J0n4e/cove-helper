using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.IO;
using MediaBrowser.Model.Logging;
using CoveHelper.Configuration;

namespace CoveHelper
{
    public class SubtitleScanDto
    {
        public string File { get; set; }
        public string Item { get; set; }
        public string Utc { get; set; }
    }

    public class SubtitleWatcherStatusDto
    {
        public bool Enabled { get; set; }
        public bool Running { get; set; }
        public int Folders { get; set; }
        public long Scans { get; set; }
        public SubtitleScanDto LastSubtitleScan { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Watches the folders of all video libraries for new subtitle files and queues the same refresh as
    /// the dashboard's "Scan for new and updated files" (MetadataRefreshMode.Default, no replace) for the
    /// video(s) beside it. In 4.10.2 FFProbeProvider.HasChanged compares the external subtitle files, so a
    /// Default refresh picks the new subtitle up without touching metadata or images.
    /// </summary>
    public class SubtitleWatcher : IServerEntryPoint
    {
        private static readonly string[] SubtitleExts = { ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx", ".sup", ".smi" };
        private static readonly HashSet<string> VideoExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".mts", ".webm", ".mpg", ".mpeg", ".flv", ".iso", ".vob", ".divx", ".3gp", ".ogv", ".strm", ".rmvb", ".asf", ".wtv" };
        private static readonly HashSet<string> NonVideoTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "music", "books", "photos", "audiobooks", "playlists", "boxsets", "livetv", "games", "podcasts", "channels" };
        private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(10);
        private static readonly TimeSpan Rebuild = TimeSpan.FromMinutes(30);

        private static SubtitleWatcher _current;

        private readonly ILibraryManager _libraryManager;
        private readonly IProviderManager _providerManager;
        private readonly IFileSystem _fileSystem;
        private readonly ILogger _logger;
        private readonly object _lock = new object();
        private readonly Dictionary<string, FileSystemWatcher> _watchers = new Dictionary<string, FileSystemWatcher>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, PendingDir> _pending = new ConcurrentDictionary<string, PendingDir>(StringComparer.Ordinal);
        private Timer _rebuildTimer;
        private long _scans;
        private SubtitleScanDto _last;
        private string _error;
        private bool _errorLogged, _disposed;

        private sealed class PendingDir
        {
            public Timer Timer;
            public readonly HashSet<string> Files = new HashSet<string>(StringComparer.Ordinal);
        }

        public SubtitleWatcher(ILibraryManager libraryManager, IProviderManager providerManager, IFileSystem fileSystem, ILogManager logManager)
        {
            _libraryManager = libraryManager;
            _providerManager = providerManager;
            _fileSystem = fileSystem;
            _logger = logManager.GetLogger("CoveHelper");
        }

        private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

        public static SubtitleWatcherStatusDto Snapshot()
        {
            var me = _current;
            int folders = 0;
            if (me != null) lock (me._lock) folders = me._watchers.Count;
            return new SubtitleWatcherStatusDto
            {
                Enabled = Config.WatchSubtitles,
                Running = me != null && Config.WatchSubtitles && folders > 0,
                Folders = folders,
                Scans = me == null ? 0 : Interlocked.Read(ref me._scans),
                LastSubtitleScan = me?._last,
                Error = me?._error
            };
        }

        public void Run()
        {
            _current = this;
            // First build after 30 s (libraries are loaded by then), then every 30 min (library changes, setting toggles).
            _rebuildTimer = new Timer(_ => RebuildWatchers(), null, TimeSpan.FromSeconds(30), Rebuild);
            _logger.Info("CoveHelper: Subtitle Watcher started (WatchSubtitles={0})", Config.WatchSubtitles);
        }

        /// <summary>Called on the timer and when the configuration is saved.</summary>
        public static void Reconfigure() => _current?.RebuildWatchers();

        private void RebuildWatchers()
        {
            try
            {
                if (_disposed) return;
                var wanted = new HashSet<string>(StringComparer.Ordinal);
                if (Config.WatchSubtitles)
                {
                    foreach (var vf in _libraryManager.GetVirtualFolders() ?? new List<MediaBrowser.Model.Entities.VirtualFolderInfo>())
                    {
                        if (vf == null || (!string.IsNullOrEmpty(vf.CollectionType) && NonVideoTypes.Contains(vf.CollectionType))) continue;
                        foreach (var loc in vf.Locations ?? new string[0])
                            if (!string.IsNullOrWhiteSpace(loc) && Directory.Exists(loc)) wanted.Add(Path.GetFullPath(loc));
                    }
                }
                var errors = new List<string>();
                lock (_lock)
                {
                    foreach (var path in _watchers.Keys.Where(p => !wanted.Contains(p)).ToList())
                    {
                        try { _watchers[path].Dispose(); } catch { }
                        _watchers.Remove(path);
                    }
                    foreach (var path in wanted.Where(p => !_watchers.ContainsKey(p)))
                    {
                        FileSystemWatcher w = null;
                        try
                        {
                            w = new FileSystemWatcher(path)
                            {
                                IncludeSubdirectories = true,
                                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                                InternalBufferSize = 64 * 1024
                            };
                            w.Created += OnFileEvent;
                            w.Renamed += OnFileEvent;
                            w.Error += (s, ev) => OnWatcherError(path, ev.GetException());
                            w.EnableRaisingEvents = true;
                            _watchers[path] = w;
                        }
                        catch (Exception ex)
                        {
                            try { w?.Dispose(); } catch { }
                            errors.Add(path + ": " + ex.Message);
                        }
                    }
                }
                if (errors.Count > 0)
                {
                    _error = "not available for " + errors.Count + " folder(s) (" + errors[0] + (errors[0].IndexOf("inotify", StringComparison.OrdinalIgnoreCase) >= 0 ? "" : "; in Docker the inotify watch limit may be too low") + ")";
                    if (!_errorLogged)
                    {
                        _errorLogged = true;
                        _logger.Warn("CoveHelper: Subtitle watcher: not available ({0})", string.Join("; ", errors));
                    }
                }
                else _error = null;
            }
            catch (Exception ex)
            {
                _error = ex.Message;
                _logger.ErrorException("CoveHelper: Subtitle watcher could not (re)build its folder watchers", ex);
            }
        }

        private void OnWatcherError(string path, Exception ex)
        {
            _error = "watcher for " + path + " failed: " + (ex?.Message ?? "unknown error") + " (restarted on the next 30 min rebuild)";
            _logger.Warn("CoveHelper: Subtitle watcher error on {0}: {1}", path, ex?.Message ?? "unknown");
            lock (_lock)
            {
                if (_watchers.TryGetValue(path, out var w)) { try { w.Dispose(); } catch { } _watchers.Remove(path); }
            }
        }

        private void OnFileEvent(object sender, FileSystemEventArgs e)
        {
            try
            {
                if (!Config.WatchSubtitles) return;
                var file = e.FullPath;
                var ext = Path.GetExtension(file);
                if (string.IsNullOrEmpty(ext) || !SubtitleExts.Contains(ext, StringComparer.OrdinalIgnoreCase)) return;
                var dir = Path.GetDirectoryName(file);
                if (string.IsNullOrEmpty(dir)) return;
                var pending = _pending.GetOrAdd(dir, _ => new PendingDir());
                lock (pending)
                {
                    pending.Files.Add(file);
                    if (pending.Timer == null) pending.Timer = new Timer(_ => Flush(dir), null, Debounce, Timeout.InfiniteTimeSpan);
                    else pending.Timer.Change(Debounce, Timeout.InfiniteTimeSpan);
                }
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: Subtitle watcher event error", ex);
            }
        }

        private void Flush(string dir)
        {
            if (!_pending.TryRemove(dir, out var pending)) return;
            string[] files;
            lock (pending) { files = pending.Files.ToArray(); pending.Timer?.Dispose(); }
            try
            {
                var videos = FindVideos(dir);
                // Subtitles in a "Subs"-style subfolder belong to the video(s) one level up.
                if (videos.Count == 0) { var parent = Path.GetDirectoryName(dir); if (!string.IsNullOrEmpty(parent)) videos = FindVideos(parent); }
                if (videos.Count == 0)
                {
                    _logger.Info("CoveHelper: new subtitle {0}, but no library video found beside it", files[0]);
                    return;
                }
                // Prefer videos whose file name starts the subtitle's name (Movie.en.srt → Movie.mkv).
                var matched = videos.Where(v => files.Any(f => Path.GetFileName(f).StartsWith(Path.GetFileNameWithoutExtension(v.Path) ?? "\0", StringComparison.OrdinalIgnoreCase))).ToList();
                if (matched.Count == 0) matched = videos.Count <= 20 ? videos : new List<BaseItem>();
                foreach (var item in matched)
                {
                    var options = new MetadataRefreshOptions(new DirectoryService(_logger, _fileSystem))
                    {
                        MetadataRefreshMode = MetadataRefreshMode.Default,
                        ImageRefreshMode = MetadataRefreshMode.Default,
                        ReplaceAllMetadata = false,
                        ReplaceAllImages = false,
                        EnableSubtitleDownloading = false
                    };
                    _providerManager.QueueRefresh(item.InternalId, options, RefreshPriority.High);
                    Interlocked.Increment(ref _scans);
                    _last = new SubtitleScanDto { File = Path.GetFileName(files[0]), Item = item.Name, Utc = DateTimeOffset.UtcNow.ToString("o") };
                    _logger.Info("CoveHelper: new subtitle {0}, refreshing {1}", files[0], item.Name);
                }
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: Subtitle watcher could not refresh items in " + dir, ex);
            }
        }

        private List<BaseItem> FindVideos(string dir)
        {
            var result = new List<BaseItem>();
            if (!Directory.Exists(dir)) return result;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                if (!VideoExts.Contains(Path.GetExtension(f) ?? "")) continue;
                var item = _libraryManager.FindByPath(f, false);
                if (item is Video && !result.Any(r => r.InternalId == item.InternalId)) result.Add(item);
            }
            return result;
        }

        public void Dispose()
        {
            _disposed = true;
            _rebuildTimer?.Dispose();
            lock (_lock) { foreach (var w in _watchers.Values) { try { w.Dispose(); } catch { } } _watchers.Clear(); }
            foreach (var p in _pending.Values) p.Timer?.Dispose();
            _pending.Clear();
            if (_current == this) _current = null;
        }
    }
}
