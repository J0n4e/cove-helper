using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Services;
using CoveHelper.Configuration;

namespace CoveHelper
{
    public class PlaybackInsightStatusDto
    {
        public bool Enabled { get; set; }
        public long Requests { get; set; }
        public string LastRequestUtc { get; set; }
        public int ActiveTranscodes { get; set; }
        public string HardwareAcceleration { get; set; }
        public string Error { get; set; }
    }

    public class PlaybackInsightInfoDto
    {
        public bool Enabled { get; set; }
        public long Requests { get; set; }
    }

    /// <summary>
    /// Playback Insight: server-side facts PlaybackInfo doesn't give (load, hardware codecs, tone mapping, user
    /// limits, subtitle costs) from stored MediaStreams — no ffprobe. Hardware codecs come from Emby's internal
    /// ICodecManager (Emby.Server.MediaEncoding, not in the SDK) via reflection; on failure those fields are null/empty.
    /// </summary>
    public class PlaybackInsight : IServerEntryPoint
    {
        private static PlaybackInsight _current;
        private static long _requests;
        private static string _lastRequestUtc, _error;

        private readonly ISessionManager _sessions;
        private readonly ILibraryManager _library;
        private readonly IMediaSourceManager _mediaSources;
        private readonly IServerConfigurationManager _config;
        private readonly MediaBrowser.Common.IApplicationHost _appHost;
        private readonly ILogger _logger;

        private HwInfo _hwCache;
        private DateTime _hwCacheUtc;

        private class HwInfo
        {
            public string Acceleration;
            public string[] DecodeCodecs = new string[0];
            public bool Encode;
        }

        public PlaybackInsight(ISessionManager sessions, ILibraryManager library, IMediaSourceManager mediaSources,
            IServerConfigurationManager config, IServerApplicationHost appHost, ILogManager logManager)
        {
            _sessions = sessions; _library = library; _mediaSources = mediaSources; _config = config; _appHost = appHost;
            _logger = logManager.GetLogger("CoveHelper");
        }

        private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

        public void Run()
        {
            _current = this;
            _logger.Info("CoveHelper: Playback Insight ready (enabled: {0})", Config.PlaybackInsight);
        }

        public void Dispose() { if (_current == this) _current = null; }

        public static bool Enabled => Config.PlaybackInsight;

        public static PlaybackInsightInfoDto Info() => new PlaybackInsightInfoDto { Enabled = Enabled, Requests = System.Threading.Interlocked.Read(ref _requests) };

        public static PlaybackInsightStatusDto Snapshot()
        {
            var me = _current;
            var st = new PlaybackInsightStatusDto { Enabled = Enabled, Requests = System.Threading.Interlocked.Read(ref _requests), LastRequestUtc = _lastRequestUtc, Error = _error };
            if (me == null) { st.Error = st.Error ?? "Not running: restart the server."; return st; }
            try
            {
                st.ActiveTranscodes = me.CountStreams().Item1;
                st.HardwareAcceleration = me.Hardware(me.Encoding()).Acceleration;
            }
            catch (Exception ex) { st.Error = ex.Message; }
            return st;
        }

        /// <summary>Thrown as HTTP errors by the service.</summary>
        public class InsightException : Exception
        {
            public int Status;
            public InsightException(int status, string msg) : base(msg) { Status = status; }
        }

        public static PlaybackInsightDto Build(User user, IRequest request, string itemId, string mediaSourceId, int? subtitleIndex)
        {
            var me = _current ?? throw new InsightException(503, "Playback Insight is not running");
            if (!Enabled) throw new InsightException(404, "Playback Insight is off");
            if (user == null) throw new InsightException(401, "Not signed in");
            System.Threading.Interlocked.Increment(ref _requests);
            _lastRequestUtc = NewItemsWatcher.Iso(DateTimeOffset.UtcNow);
            try
            {
                var r = me.BuildCore(user, request, itemId, mediaSourceId, subtitleIndex);
                _error = null;
                return r;
            }
            catch (InsightException) { throw; }
            catch (Exception ex)
            {
                _error = ex.Message;
                me._logger.ErrorException("CoveHelper: Playback Insight failed for item {0}", ex, itemId);
                throw;
            }
        }

        private PlaybackInsightDto BuildCore(User user, IRequest request, string itemId, string mediaSourceId, int? subtitleIndex)
        {
            if (string.IsNullOrWhiteSpace(itemId)) throw new InsightException(400, "ItemId is required");
            BaseItem item = null;
            try { item = _library.GetItemById(itemId); } catch { }
            if (item == null || !item.IsVisibleStandalone(user)) throw new InsightException(404, "Item not found");

            var enc = Encoding();
            var hw = Hardware(enc);
            var counts = CountStreams();
            var server = new InsightServerDto
            {
                ActiveTranscodes = counts.Item1,
                ActiveStreams = counts.Item2,
                HardwareAcceleration = hw.Acceleration,
                HardwareDecodeCodecs = hw.DecodeCodecs,
                HardwareEncode = hw.Encode,
                ToneMapping = enc != null && ((enc.EnableHardwareToneMapping && hw.Encode) || enc.EnableSoftwareToneMapping)
            };
            server.BusyReason = PlaybackInsightLogic.BusyReason(server.ActiveTranscodes, server.HardwareEncode);
            server.Busy = server.BusyReason != null;

            var policy = user.Policy;
            int? limit = null;
            if (policy != null && policy.RemoteClientBitrateLimit > 0) limit = policy.RemoteClientBitrateLimit;
            else if (_config.Configuration.RemoteClientBitrateLimit > 0) limit = _config.Configuration.RemoteClientBitrateLimit;
            bool remote = false;
            try { remote = request != null && !request.IsInLocalNetwork(); } catch { try { remote = request != null && !request.IsLocal; } catch { } }
            var u = new InsightUserDto
            {
                CanTranscode = policy?.EnableVideoPlaybackTranscoding ?? true,
                CanRemux = policy?.EnablePlaybackRemuxing ?? true,
                RemoteBitrateLimit = limit,
                IsRemote = remote
            };

            var sources = _mediaSources.GetStaticMediaSources(item, false, false, null, user) ?? new List<MediaBrowser.Model.Dto.MediaSourceInfo>();
            var src = sources.FirstOrDefault(s => string.Equals(s.Id, mediaSourceId, StringComparison.OrdinalIgnoreCase)) ?? sources.FirstOrDefault();
            if (!string.IsNullOrEmpty(mediaSourceId) && src != null && !string.Equals(src.Id, mediaSourceId, StringComparison.OrdinalIgnoreCase))
                throw new InsightException(404, "Media source not found");
            var streams = src?.MediaStreams ?? new List<MediaStream>();
            if (streams.Count == 0) { try { streams = _mediaSources.GetMediaStreams(item) ?? streams; } catch { } }

            var v = streams.FirstOrDefault(s => s.Type == MediaStreamType.Video);
            var source = new InsightSourceDto
            {
                Container = src?.Container,
                Bitrate = src?.Bitrate,
                Video = v == null ? null : new InsightVideoDto
                {
                    Codec = v.Codec, Profile = v.Profile, Level = v.Level, BitDepth = v.BitDepth, Width = v.Width, Height = v.Height,
                    Hdr = v.ExtendedVideoType == ExtendedVideoTypes.None ? null
                        : v.ExtendedVideoType == ExtendedVideoTypes.DolbyVision ? "Dolby Vision" : v.GenerateVideoRange(true),
                    DolbyVision = v.ExtendedVideoType == ExtendedVideoTypes.DolbyVision
                },
                Audio = streams.Where(s => s.Type == MediaStreamType.Audio).Select(s => new InsightAudioDto
                {
                    Index = s.Index, Codec = s.Codec, Channels = s.Channels, Language = s.Language, IsDefault = s.IsDefault
                }).ToArray(),
                Subtitles = streams.Where(s => s.Type == MediaStreamType.Subtitle).Select(s =>
                {
                    bool text = s.IsTextSubtitleStream && !PlaybackInsightLogic.IsImageSubtitleCodec(s.Codec);
                    return new InsightSubtitleDto
                    {
                        Index = s.Index, Codec = s.Codec, Language = s.Language, Title = s.Title, IsExternal = s.IsExternal,
                        IsTextBased = text, NeedsBurnIn = !text, ExtractionNeeded = text && !s.IsExternal
                    };
                }).ToArray()
            };
            if (source.Bitrate == null && v?.BitRate != null) source.Bitrate = v.BitRate;

            return new PlaybackInsightDto
            {
                Server = server, User = u, Source = source,
                Advice = PlaybackInsightLogic.Advise(server, u, source, subtitleIndex)
            };
        }

        /// <summary>(transcodes, streams): sessions playing something; transcodes = not both video and audio copied.</summary>
        private Tuple<int, int> CountStreams()
        {
            int t = 0, s = 0;
            foreach (var se in _sessions.Sessions.ToList())
            {
                if (se?.NowPlayingItem == null) continue;
                s++;
                var ti = se.TranscodingInfo;
                if (ti != null && !(ti.IsVideoDirect && ti.IsAudioDirect)) t++;
            }
            return Tuple.Create(t, s);
        }

        private EncodingOptions Encoding()
        {
            try { return _config.GetConfiguration("encoding") as EncodingOptions; } catch { return null; }
        }

        /// <summary>Hardware codecs (cached 5 min). Reflection into Emby.Server.MediaEncoding's ICodecManager.</summary>
        private HwInfo Hardware(EncodingOptions enc)
        {
            var cached = _hwCache;
            if (cached != null && DateTime.UtcNow - _hwCacheUtc < TimeSpan.FromMinutes(5)) return cached;
            var hw = new HwInfo();
            try
            {
                if (enc != null && enc.GetAccelerationMode() == CodecSelectionModes.NoHardwareCodecs) { hw.Acceleration = "None"; }
                else
                {
                    var mgrType = AppDomain.CurrentDomain.GetAssemblies()
                        .Where(a => a.GetName().Name == "Emby.Server.MediaEncoding")
                        .Select(a => a.GetType("Emby.Server.MediaEncoding.Codecs.Common.Interfaces.ICodecManager", false))
                        .FirstOrDefault(x => x != null);
                    if (mgrType == null) throw new InvalidOperationException("ICodecManager not found");
                    var resolve = typeof(MediaBrowser.Common.IApplicationHost).GetMethod("TryResolve").MakeGenericMethod(mgrType);
                    var mgr = resolve.Invoke(_appHost, null) ?? throw new InvalidOperationException("ICodecManager not resolved");
                    bool allowed = true;
                    try
                    {
                        var task = mgrType.GetMethod("AllowHardwareAcceleration").Invoke(mgr, new object[] { System.Threading.CancellationToken.None });
                        allowed = (bool)task.GetType().GetProperty("Result").GetValue(task);
                    }
                    catch { }
                    var enabledIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var c in (IEnumerable)mgrType.GetMethod("GetEnabledCodecConfigurations").Invoke(mgr, new object[] { enc ?? new EncodingOptions() }))
                    {
                        var id = c?.GetType().GetProperty("CodecId")?.GetValue(c) as string;
                        if (id != null) enabledIds.Add(id);
                    }
                    var frameworks = new List<string>();
                    var decode = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var codec in (IEnumerable)mgrType.GetMethod("GetVideoCodecs").Invoke(mgr, null))
                    {
                        var ct = codec.GetType();
                        if (!(ct.GetProperty("IsHardwareCodec")?.GetValue(codec) is bool isHw) || !isHw) continue;
                        if (!enabledIds.Contains(ct.GetProperty("Id")?.GetValue(codec) as string ?? "")) continue;
                        frameworks.Add(ct.GetProperty("FrameworkCodec")?.GetValue(codec) as string);
                        var dir = ct.GetProperty("Direction")?.GetValue(codec)?.ToString();
                        var media = ct.GetProperty("VideoMediaType")?.GetValue(codec)?.ToString();
                        if (string.Equals(dir, "Encoder", StringComparison.OrdinalIgnoreCase)) hw.Encode = true;
                        else if (!string.IsNullOrEmpty(media)) decode.Add(media.ToLowerInvariant());
                    }
                    if (!allowed) { hw.Acceleration = "None"; hw.Encode = false; decode.Clear(); }
                    else hw.Acceleration = PlaybackInsightLogic.PickAcceleration(frameworks);
                    if (enc != null && !enc.EnableHardwareEncoding) hw.Encode = false;
                    hw.DecodeCodecs = decode.ToArray();
                }
            }
            catch (Exception ex)
            {
                hw = new HwInfo { Acceleration = null };
                _logger.Debug("CoveHelper: Playback Insight: hardware codecs unknown ({0})", ex.Message);
            }
            _hwCache = hw; _hwCacheUtc = DateTime.UtcNow;
            return hw;
        }
    }
}
