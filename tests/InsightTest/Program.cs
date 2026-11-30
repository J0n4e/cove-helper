using System;
using System.Linq;
using CoveHelper;

int fails = 0;
void Check(bool ok, string name) { Console.WriteLine((ok ? "ok   " : "FAIL ") + name); if (!ok) fails++; }
string[] Codes(InsightAdviceDto[] a) => a.Select(x => x.Code).ToArray();

// Busy
Check(PlaybackInsightLogic.BusyReason(1, false) == null, "1 sw transcode: not busy");
Check(PlaybackInsightLogic.BusyReason(2, false) != null, "2 sw transcodes: busy");
Check(PlaybackInsightLogic.BusyReason(3, true) == null, "3 hw transcodes: not busy");
Check(PlaybackInsightLogic.BusyReason(4, true) != null, "4 hw transcodes: busy");

// Acceleration labels
Check(PlaybackInsightLogic.PickAcceleration(new[] { "h264_vaapi", "hevc_vaapi", "h264_qsv" }) == "VAAPI", "majority VAAPI");
Check(PlaybackInsightLogic.PickAcceleration(new[] { "h264_nvenc", "hevc_cuvid" }) == "NVENC", "nvidia");
Check(PlaybackInsightLogic.PickAcceleration(new string[0]) == "None", "none");

var idle = new InsightServerDto { ToneMapping = true };
var busy = new InsightServerDto { ActiveTranscodes = 2, Busy = true, BusyReason = "2 transcodes running without hardware encoding", ToneMapping = true };
var local = new InsightUserDto { CanTranscode = true, CanRemux = true };
var plain = new InsightSourceDto { Bitrate = 8_000_000, Video = new InsightVideoDto { Codec = "h264" } };

Check(Codes(PlaybackInsightLogic.Advise(idle, local, plain)).Length == 0, "nothing to say");
Check(Codes(PlaybackInsightLogic.Advise(busy, local, plain)).SequenceEqual(new[] { "serverBusy" }), "serverBusy");
Check(Codes(PlaybackInsightLogic.Advise(idle, new InsightUserDto { CanTranscode = false, CanRemux = true }, plain)).Contains("noTranscodePermission"), "noTranscodePermission");

var remote = new InsightUserDto { CanTranscode = true, CanRemux = true, IsRemote = true, RemoteBitrateLimit = 4_000_000 };
Check(Codes(PlaybackInsightLogic.Advise(idle, remote, plain)).Contains("remoteBitrateLimit"), "remote above limit");
Check(!Codes(PlaybackInsightLogic.Advise(idle, new InsightUserDto { CanTranscode = true, IsRemote = false, RemoteBitrateLimit = 4_000_000 }, plain)).Contains("remoteBitrateLimit"), "local ignores limit");
Check(!Codes(PlaybackInsightLogic.Advise(idle, new InsightUserDto { CanTranscode = true, IsRemote = true, RemoteBitrateLimit = 20_000_000 }, plain)).Contains("remoteBitrateLimit"), "below limit");

var subs = new InsightSourceDto
{
    Bitrate = 8_000_000, Video = new InsightVideoDto { Codec = "hevc" },
    Subtitles = new[]
    {
        new InsightSubtitleDto { Index = 3, Codec = "PGSSUB", NeedsBurnIn = true },
        new InsightSubtitleDto { Index = 4, Codec = "subrip", IsTextBased = true, ExtractionNeeded = true }
    }
};
var all = Codes(PlaybackInsightLogic.Advise(idle, local, subs));
Check(all.Contains("imageSubtitleBurnIn") && all.Contains("textSubtitleClientDraw"), "both subtitle kinds");
var only4 = Codes(PlaybackInsightLogic.Advise(idle, local, subs, 4));
Check(!only4.Contains("imageSubtitleBurnIn") && only4.Contains("textSubtitleClientDraw"), "selected text sub only");
var only3 = Codes(PlaybackInsightLogic.Advise(idle, local, subs, 3));
Check(only3.Contains("imageSubtitleBurnIn") && !only3.Contains("textSubtitleClientDraw"), "selected image sub only");

var hdr = new InsightSourceDto { Video = new InsightVideoDto { Codec = "hevc", Hdr = "HDR 10" } };
Check(Codes(PlaybackInsightLogic.Advise(new InsightServerDto { ToneMapping = false }, local, hdr)).Contains("hdrNoToneMapping"), "hdr without tone mapping");
Check(!Codes(PlaybackInsightLogic.Advise(idle, local, hdr)).Contains("hdrNoToneMapping"), "hdr with tone mapping");

Check(PlaybackInsightLogic.IsImageSubtitleCodec("PGSSUB") && PlaybackInsightLogic.IsImageSubtitleCodec("dvdsub") && !PlaybackInsightLogic.IsImageSubtitleCodec("ass"), "image codecs");

Console.WriteLine(fails == 0 ? "ALL PASSED" : fails + " FAILED");
return fails == 0 ? 0 : 1;
