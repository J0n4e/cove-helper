using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Logging;
using CoveHelper.Configuration;

namespace CoveHelper
{
    public class UpdateStatusDto
    {
        public string InstalledVersion { get; set; }
        public string LatestSeenVersion { get; set; }
        public string LastCheckUtc { get; set; }
        public string LastResult { get; set; }
        public string PendingVersion { get; set; }
        public bool RestartPending { get; set; }
        public bool AutoUpdate { get; set; }
        public bool AutoRestart { get; set; }
        public bool CanSelfRestart { get; set; }
        public bool Checking { get; set; }
    }

    /// <summary>
    /// Self-update from GitHub releases of J0n4e/cove-helper. Only installs a CoveHelper.dll whose
    /// CoveHelper.dll.sig is a valid RSASSA-PKCS1-v1_5 / SHA-256 signature made with the release key.
    /// Afterwards: IApplicationHost.NotifyPendingRestart() (dashboard shows "restart required") and,
    /// if AutoRestart is on, IApplicationHost.Restart() once no session is playing.
    /// </summary>
    public class UpdateManager : IServerEntryPoint
    {
        private const string LatestReleaseUrl = "https://api.github.com/repos/J0n4e/cove-helper/releases/latest";
        private const string DllName = "CoveHelper.dll";
        private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
        private static readonly TimeSpan RestartPoll = TimeSpan.FromMinutes(1);

        // Public half of the release signing key (RSA 3072, e = 65537).
        private const string ModulusB64 = "jzArtrxZMpCIeEBRd/VmoDTkJFYKcK0QA0XR4D+RhZO5KsizqSpXKS8NFw7zx+nkN2D2AXvHFEPejotCw9DuYqQQYZiQM3FFfBWKSA9hGMoth8xWzqEEv7vtJ2MP5zwHqGB235f7r8UlUIJUiywQFClX6R64OJpovgJ13Vmqox5QPpPaoVF9gciO0e9XmgrLGpHzG/wt2L67+T4ANeAw8xJfgAkFB6G/u69iz8HjDYcM3JAqYbAnUBWdoKkYP6YMVCy5m/70+PVui8c+alUVh0CoNhrJDspIVCYcqs29gUlQxs4RumWgGEW39zl1Q5whpaJ22Fhcwajcmc/zRkRKTZBfqX66CMlmdloZvEJpIel7G0yBvy+uKkZcM5aMoIOPAfHFLqueemhcSiozrollpXODp3yihAXv0TSBkPUBmjxTe8Wlldqe66tNKSto600LdBl+yvMZ0xszQri9LNo2Gdqc/TCiBBALhfQoUE84+ZjfypxftGxHUH7pN/kltM0H";

        private static UpdateManager _current;

        private readonly MediaBrowser.Common.IApplicationHost _appHost;
        private readonly ISessionManager _sessionManager;
        private readonly IApplicationPaths _appPaths;
        private readonly ILogger _logger;
        private readonly SemaphoreSlim _checkLock = new SemaphoreSlim(1, 1);
        private Timer _checkTimer, _restartTimer;
        private volatile bool _checking;
        private string _latestSeen, _lastResult = "Not checked yet", _pendingVersion;
        private DateTimeOffset? _lastCheck;

        public UpdateManager(IServerApplicationHost appHost, ISessionManager sessionManager, IApplicationPaths appPaths, ILogManager logManager)
        {
            _appHost = appHost;
            _sessionManager = sessionManager;
            _appPaths = appPaths;
            _logger = logManager.GetLogger("CoveHelper");
        }

        private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

        public static Version InstalledVersion => typeof(Plugin).Assembly.GetName().Version;

        public static string VersionString(Version v) => v == null ? null : v.Major + "." + v.Minor + "." + Math.Max(0, v.Build);

        public void Run()
        {
            _current = this;
            _checkTimer = new Timer(_ => { var t = CheckAsync(false); }, null, FirstCheck, CheckInterval);
            _logger.Info("CoveHelper: updater started (v{0}, AutoUpdate={1}, AutoRestart={2}); first check in 2 min, then every 6 h",
                VersionString(InstalledVersion), Config.AutoUpdate, Config.AutoRestart);
        }

        public static UpdateStatusDto Snapshot()
        {
            var me = _current;
            var cfg = Config;
            var dto = new UpdateStatusDto
            {
                InstalledVersion = VersionString(InstalledVersion),
                AutoUpdate = cfg.AutoUpdate,
                AutoRestart = cfg.AutoRestart
            };
            if (me == null) { dto.LastResult = "Updater not running"; return dto; }
            dto.LatestSeenVersion = me._latestSeen;
            dto.LastCheckUtc = me._lastCheck?.ToString("o");
            dto.LastResult = me._lastResult;
            dto.PendingVersion = me._pendingVersion;
            dto.Checking = me._checking;
            try { dto.RestartPending = me._appHost.HasPendingRestart; dto.CanSelfRestart = me._appHost.CanSelfRestart; } catch { }
            return dto;
        }

        /// <summary>Manual "Check now" from the settings page (installs even if AutoUpdate is off).</summary>
        public static async Task<UpdateStatusDto> CheckNowAsync()
        {
            var me = _current;
            if (me != null) await me.CheckAsync(true).ConfigureAwait(false);
            return Snapshot();
        }

        private async Task CheckAsync(bool manual)
        {
            if (!manual && !Config.AutoUpdate)
            {
                _logger.Info("CoveHelper: {0}", "automatic update check skipped (AutoUpdate is off)");
                return;
            }
            if (!await _checkLock.WaitAsync(0).ConfigureAwait(false)) return;
            _checking = true;
            try
            {
                _logger.Info("CoveHelper: checking for updates ({0})", manual ? "manual" : "scheduled");
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
                {
                    http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "CoveHelper/" + VersionString(InstalledVersion));
                    http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/vnd.github+json");

                    var json = await http.GetStringAsync(LatestReleaseUrl).ConfigureAwait(false);
                    _lastCheck = DateTimeOffset.UtcNow;
                    var tag = Regex.Match(json, "\"tag_name\"\\s*:\\s*\"([^\"]+)\"").Groups[1].Value;
                    var latest = ParseTag(tag);
                    if (latest == null) { Result("Error: latest release has no usable tag ('" + tag + "')"); return; }
                    _latestSeen = VersionString(latest);
                    var installed = InstalledVersion;
                    var current = new Version(installed.Major, installed.Minor, Math.Max(0, installed.Build));
                    _logger.Info("CoveHelper: latest release {0}, running {1}", tag, VersionString(current));

                    if (latest <= current) { Result("Up to date"); return; }
                    if (_pendingVersion == VersionString(latest))
                    {
                        Result("Updated to v" + _pendingVersion + " — restart pending");
                        return;
                    }

                    var dllUrl = AssetUrl(json, DllName);
                    var sigUrl = AssetUrl(json, DllName + ".sig");
                    if (dllUrl == null || sigUrl == null) { Result("Release " + tag + " has no CoveHelper.dll + CoveHelper.dll.sig — not installed"); return; }

                    _logger.Info("CoveHelper: downloading {0}", dllUrl);
                    var dll = await http.GetByteArrayAsync(dllUrl).ConfigureAwait(false);
                    _logger.Info("CoveHelper: downloading {0}", sigUrl);
                    var sig = await http.GetByteArrayAsync(sigUrl).ConfigureAwait(false);
                    _logger.Info("CoveHelper: downloaded {0} bytes + {1} byte signature; verifying", dll.Length, sig.Length);

                    if (!VerifySignature(dll, sig))
                    {
                        Result("Signature invalid — not installed (" + tag + ")");
                        return;
                    }
                    _logger.Info("CoveHelper: signature valid for {0}", tag);

                    Install(dll);
                    _pendingVersion = VersionString(latest);
                    Result("Updated to v" + _pendingVersion + " — restart pending");
                    try { _appHost.NotifyPendingRestart(); } catch (Exception ex) { _logger.ErrorException("CoveHelper: NotifyPendingRestart failed", ex); }
                    StartRestartWatcher();
                }
            }
            catch (Exception ex)
            {
                _lastCheck = DateTimeOffset.UtcNow;
                Result("Error: " + ex.Message);
                _logger.ErrorException("CoveHelper: update check failed", ex);
            }
            finally
            {
                _checking = false;
                _checkLock.Release();
            }
        }

        private void Result(string text)
        {
            _lastResult = text;
            _logger.Info("CoveHelper: update: {0}", text);
        }

        internal static Version ParseTag(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            var m = Regex.Match(tag.Trim(), "^v?(\\d+)\\.(\\d+)(?:\\.(\\d+))?$");
            if (!m.Success) return null;
            return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
                m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
        }

        private static string AssetUrl(string json, string name)
        {
            foreach (Match m in Regex.Matches(json, "\"browser_download_url\"\\s*:\\s*\"([^\"]+)\""))
            {
                var url = m.Groups[1].Value;
                if (url.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)) return url;
            }
            return null;
        }

        internal static bool VerifySignature(byte[] data, byte[] signature)
        {
            try
            {
                using (var rsa = RSA.Create())
                {
                    rsa.ImportParameters(new RSAParameters
                    {
                        Modulus = Convert.FromBase64String(ModulusB64),
                        Exponent = new byte[] { 1, 0, 1 }
                    });
                    return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private string TargetPath()
        {
            // Emby loads plugins from bytes (Assembly.Load(byte[])), so Assembly.Location is empty;
            // BasePlugin.AssemblyFilePath holds the real file path.
            var p = Plugin.Instance?.AssemblyFilePath;
            if (string.IsNullOrEmpty(p)) p = typeof(Plugin).Assembly.Location;
            if (string.IsNullOrEmpty(p)) p = Path.Combine(_appPaths.PluginsPath, DllName);
            return p;
        }

        private void Install(byte[] dll)
        {
            var target = TargetPath();
            var tmp = Path.Combine(Path.GetDirectoryName(target), DllName + ".new");
            _logger.Info("CoveHelper: writing {0}", tmp);
            File.WriteAllBytes(tmp, dll);
            try
            {
                File.Copy(tmp, target, true);
                File.Delete(tmp);
                _logger.Info("CoveHelper: installed new {0} at {1}", DllName, target);
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: could not replace " + target + "; the verified update was left at " + tmp, ex);
                throw new IOException("could not replace " + target + " (verified file kept as " + tmp + "): " + ex.Message, ex);
            }
        }

        private void StartRestartWatcher()
        {
            if (_restartTimer != null) return;
            _restartTimer = new Timer(_ => RestartIfIdle(), null, RestartPoll, RestartPoll);
            _logger.Info("CoveHelper: restart watcher started (AutoRestart={0})", Config.AutoRestart);
        }

        private void RestartIfIdle()
        {
            try
            {
                if (!Config.AutoRestart) return;
                if (!_appHost.CanSelfRestart)
                {
                    _logger.Info("CoveHelper: {0}", "Emby cannot restart itself here; leaving the restart-required notice");
                    _restartTimer?.Dispose(); _restartTimer = null;
                    return;
                }
                var playing = _sessionManager.Sessions.Count(s => s.NowPlayingItem != null);
                if (playing > 0)
                {
                    if (Config.VerboseLogging) _logger.Info("CoveHelper: restart postponed, {0} session(s) playing", playing);
                    return;
                }
                _logger.Info("CoveHelper: nobody is playing; restarting Emby to finish the update to v{0}", _pendingVersion);
                _restartTimer?.Dispose(); _restartTimer = null;
                _appHost.Restart();
            }
            catch (Exception ex)
            {
                _logger.ErrorException("CoveHelper: automatic restart failed", ex);
            }
        }

        public void Dispose()
        {
            _checkTimer?.Dispose(); _checkTimer = null;
            _restartTimer?.Dispose(); _restartTimer = null;
            if (_current == this) _current = null;
        }
    }
}
