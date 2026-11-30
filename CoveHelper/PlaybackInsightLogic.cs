using System;
using System.Collections.Generic;
using System.Linq;

namespace CoveHelper
{
    // ---- GET /CoveHelper/Playback/Insight contract (used by the Cove app; keep names and casing) ----

    public class InsightServerDto
    {
        public int ActiveTranscodes { get; set; }
        public int ActiveStreams { get; set; }
        /// <summary>"VAAPI", "QSV", "NVENC", "AMF", "VideoToolbox", "V4L2", "MediaCodec", "D3D11", "None" (no usable hardware codec); null = unknown.</summary>
        public string HardwareAcceleration { get; set; }
        public string[] HardwareDecodeCodecs { get; set; } = new string[0];
        public bool HardwareEncode { get; set; }
        public bool ToneMapping { get; set; }
        public bool Busy { get; set; }
        public string BusyReason { get; set; }
    }

    public class InsightUserDto
    {
        public bool CanTranscode { get; set; }
        public bool CanRemux { get; set; }
        /// <summary>bits/s; user policy, else the server-wide limit; null = no limit.</summary>
        public int? RemoteBitrateLimit { get; set; }
        public bool IsRemote { get; set; }
    }

    public class InsightVideoDto
    {
        public string Codec { get; set; }
        public string Profile { get; set; }
        public double? Level { get; set; }
        public int? BitDepth { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        /// <summary>"HDR 10", "HDR 10+", "HLG", "Dolby Vision"; null = SDR/unknown.</summary>
        public string Hdr { get; set; }
        public bool DolbyVision { get; set; }
    }

    public class InsightAudioDto
    {
        public int Index { get; set; }
        public string Codec { get; set; }
        public int? Channels { get; set; }
        public string Language { get; set; }
        public bool IsDefault { get; set; }
    }

    public class InsightSubtitleDto
    {
        public int Index { get; set; }
        public string Codec { get; set; }
        public string Language { get; set; }
        public string Title { get; set; }
        public bool IsExternal { get; set; }
        public bool IsTextBased { get; set; }
        /// <summary>Image-based (PGS, VobSub, DVB): can only be shown by burning it into the video.</summary>
        public bool NeedsBurnIn { get; set; }
        /// <summary>Embedded text track: the server has to extract it from the file (cached afterwards).</summary>
        public bool ExtractionNeeded { get; set; }
    }

    public class InsightSourceDto
    {
        public string Container { get; set; }
        public int? Bitrate { get; set; }
        public InsightVideoDto Video { get; set; }
        public InsightAudioDto[] Audio { get; set; } = new InsightAudioDto[0];
        public InsightSubtitleDto[] Subtitles { get; set; } = new InsightSubtitleDto[0];
    }

    public class InsightAdviceDto
    {
        public string Code { get; set; }
        public string Text { get; set; }
    }

    public class PlaybackInsightDto
    {
        public InsightServerDto Server { get; set; }
        public InsightUserDto User { get; set; }
        public InsightSourceDto Source { get; set; }
        public InsightAdviceDto[] Advice { get; set; } = new InsightAdviceDto[0];
    }

    /// <summary>Emby-free rules (tested in tests/InsightTest).</summary>
    public static class PlaybackInsightLogic
    {
        /// <summary>Transcodes at which the server counts as busy without / with hardware encoding.</summary>
        public const int BusySoftwareTranscodes = 2, BusyHardwareTranscodes = 4;

        /// <summary>
        /// Busy = at least 2 video/audio re-encodes running and no hardware encoder, or at least 4 with one.
        /// Remuxes (video and audio copied) and direct plays are not counted. Returns the reason or null.
        /// </summary>
        public static string BusyReason(int activeTranscodes, bool hardwareEncode)
        {
            if (!hardwareEncode && activeTranscodes >= BusySoftwareTranscodes)
                return activeTranscodes + " transcodes running without hardware encoding";
            if (activeTranscodes >= BusyHardwareTranscodes)
                return activeTranscodes + " transcodes running";
            return null;
        }

        /// <summary>Framework codec name (h264_vaapi, hevc_qsv, h264_nvenc, h264_cuvid, …) → acceleration label.</summary>
        public static string AccelerationLabel(string frameworkCodec)
        {
            var f = (frameworkCodec ?? "").ToLowerInvariant();
            if (f.Contains("vaapi")) return "VAAPI";
            if (f.Contains("qsv")) return "QSV";
            if (f.Contains("nvenc") || f.Contains("cuvid") || f.Contains("nvdec") || f.Contains("cuda")) return "NVENC";
            if (f.Contains("amf")) return "AMF";
            if (f.Contains("videotoolbox")) return "VideoToolbox";
            if (f.Contains("v4l2")) return "V4L2";
            if (f.Contains("mediacodec")) return "MediaCodec";
            if (f.Contains("d3d11") || f.Contains("dxva")) return "D3D11";
            if (f.Contains("mmal")) return "MMAL";
            if (f.Contains("omx")) return "OpenMAX";
            return null;
        }

        /// <summary>The most common label of the enabled hardware codecs; "None" when there are none.</summary>
        public static string PickAcceleration(IEnumerable<string> frameworkCodecs)
        {
            var best = (frameworkCodecs ?? Enumerable.Empty<string>()).Select(AccelerationLabel).Where(l => l != null)
                .GroupBy(l => l).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            return best ?? "None";
        }

        public static bool IsImageSubtitleCodec(string codec)
        {
            var c = (codec ?? "").ToLowerInvariant();
            return c == "pgs" || c == "pgssub" || c == "hdmv_pgs_subtitle" || c == "dvdsub" || c == "dvd_subtitle" || c == "vobsub"
                || c == "dvbsub" || c == "dvb_subtitle" || c == "xsub";
        }

        /// <param name="selectedSubtitle">Subtitle index the client plans to show, or null (= judge all tracks).</param>
        public static InsightAdviceDto[] Advise(InsightServerDto server, InsightUserDto user, InsightSourceDto source, int? selectedSubtitle = null)
        {
            var list = new List<InsightAdviceDto>();
            void Add(string code, string text) => list.Add(new InsightAdviceDto { Code = code, Text = text });

            if (user != null && !user.CanTranscode)
                Add("noTranscodePermission", "This user may not have video transcoded: only direct play" + (user.CanRemux ? " or direct stream (remux)" : "") + " will work.");

            if (user != null && user.IsRemote && user.RemoteBitrateLimit.HasValue && user.RemoteBitrateLimit.Value > 0
                && source?.Bitrate != null && source.Bitrate.Value > user.RemoteBitrateLimit.Value)
                Add("remoteBitrateLimit", string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "The file ({0:0.0} Mbps) is above this user's remote limit ({1:0.0} Mbps): the server will transcode.",
                    source.Bitrate.Value / 1e6, user.RemoteBitrateLimit.Value / 1e6));

            if (server != null && server.Busy)
                Add("serverBusy", "The server is busy (" + (server.BusyReason ?? "many transcodes") + "): prefer direct play, or a lower quality if a transcode is needed.");

            var subs = source?.Subtitles ?? new InsightSubtitleDto[0];
            var relevant = selectedSubtitle.HasValue ? subs.Where(s => s.Index == selectedSubtitle.Value).ToArray() : subs;
            var image = relevant.Where(s => s.NeedsBurnIn).ToArray();
            if (image.Length > 0)
                Add("imageSubtitleBurnIn", "Picture subtitle" + (image.Length > 1 ? "s" : "") + " (" + string.Join(", ", image.Select(s => "#" + s.Index + " " + (s.Codec ?? "?"))) + ") can only be burned in: showing "
                    + (image.Length > 1 ? "one" : "it") + " forces a video transcode" + (user != null && !user.CanTranscode ? ", which this user isn't allowed" : "") + ".");
            var text = relevant.Where(s => s.IsTextBased).ToArray();
            if (text.Length > 0)
                Add("textSubtitleClientDraw", "Text subtitle" + (text.Length > 1 ? "s" : "") + " (" + string.Join(", ", text.Select(s => "#" + s.Index)) + ") can be drawn by the app: no burn-in needed"
                    + (text.Any(s => s.ExtractionNeeded) ? " (embedded tracks are extracted by the server first)" : "") + ".");

            if (source?.Video?.Hdr != null && server != null && !server.ToneMapping)
                Add("hdrNoToneMapping", "HDR video (" + source.Video.Hdr + ") but tone mapping is off on the server: a transcode would look washed out. Prefer direct play/stream on an HDR screen.");

            return list.ToArray();
        }
    }
}
