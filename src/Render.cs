using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Filmorez
{
    public class BannerAsset { public string Path; public bool Still; public double Duration; public bool HasAudio; public string Key; }

    public static class Render
    {
        static readonly string[] ImgExt = { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };
        static readonly string[] VidExt = { ".mp4", ".mov", ".webm", ".mkv", ".avi", ".gif", ".m4v" };

        public static BannerAsset PickBanner(Settings s, Random rnd)
        {
            if (s.BannerPath == "off") return null;
            string p = s.BannerPath;
            if (string.IsNullOrEmpty(p)) p = System.IO.Path.Combine(Tools.AppDir, "banners");
            var files = new List<string>();
            if (File.Exists(p)) files.Add(p);
            else if (Directory.Exists(p))
                foreach (string f in Directory.GetFiles(p))
                { string e = System.IO.Path.GetExtension(f).ToLowerInvariant(); if (Array.IndexOf(ImgExt, e) >= 0 || Array.IndexOf(VidExt, e) >= 0) files.Add(f); }
            if (files.Count == 0) return null;
            string file = System.IO.Path.GetFullPath(files[rnd.Next(files.Count)]);
            var a = new BannerAsset { Path = file, Still = Array.IndexOf(ImgExt, System.IO.Path.GetExtension(file).ToLowerInvariant()) >= 0 };
            MediaInfo mi = Tools.Probe(file);
            a.Duration = a.Still ? s.BannerImageSeconds : mi.Duration;
            a.HasAudio = !a.Still && mi.HasAudio;
            if (a.Duration <= 0.2) return null;
            a.Key = s.BannerKey == "off" ? null : s.BannerKey != "auto" ? s.BannerKey.TrimStart('#') : DetectKey(a);
            return a;
        }

        /// <summary>Зелёный/синий фон по рамке кадра - как в ContentMaking.</summary>
        static string DetectKey(BannerAsset a)
        {
            var times = new List<double> { 0 };
            if (!a.Still && a.Duration > 0.5) times.AddRange(new[] { a.Duration * 0.25, a.Duration * 0.5, a.Duration * 0.75 });
            foreach (double t in times)
            {
                var buf = new List<byte>();
                try
                {
                    Tools.Stream(new[] { "-v", "error", "-nostdin", "-ss", Tools.F(t), "-i", a.Path, "-frames:v", "1", "-vf", "scale=96:96:flags=neighbor,format=rgba", "-f", "rawvideo", "-" },
                        delegate(byte[] b, int n) { for (int i = 0; i < n; i++) buf.Add(b[i]); });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { continue; }
                if (buf.Count < 96 * 96 * 4) continue;
                long[] g = new long[4], bl = new long[4]; int border = 0;
                for (int y = 0; y < 96; y++)
                    for (int x = 0; x < 96; x++)
                    {
                        if (x >= 5 && x < 91 && y >= 5 && y < 91) continue;
                        border++; int o = (y * 96 + x) * 4; int r = buf[o], gg = buf[o + 1], b2 = buf[o + 2], al = buf[o + 3];
                        if (al < 128) continue;
                        if (gg > 110 && gg - r > 55 && gg - b2 > 45) { g[0] += r; g[1] += gg; g[2] += b2; g[3]++; }
                        else if (b2 > 110 && b2 - r > 70 && b2 - gg > 45) { bl[0] += r; bl[1] += gg; bl[2] += b2; bl[3]++; }
                    }
                long[] best = g[3] >= bl[3] ? g : bl;
                if (best[3] >= border * 0.35) return (best[0] / best[3]).ToString("X2") + (best[1] / best[3]).ToString("X2") + (best[2] / best[3]).ToString("X2");
            }
            return null;
        }

        static string Encoder(string pref)
        {
            if (pref == "cpu") return "cpu";
            foreach (string e in new[] { "nvenc", "qsv", "amf" })
            {
                if (pref != "auto" && pref != e) continue;
                string err;
                int code = Tools.Run(Tools.Ffmpeg, new[] { "-hide_banner", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=black:s=256x256:d=0.2", "-frames:v", "1", "-c:v", "h264_" + e, "-f", "null", "-" }, null, out err, null);
                if (code == 0) return e;
            }
            return "cpu";
        }

        static string Enc(string e, int crf)
        {
            switch (e)
            {
                case "nvenc": return "-c:v h264_nvenc -preset p5 -rc vbr -cq " + (crf + 1) + " -b:v 0 -profile:v high";
                case "qsv": return "-c:v h264_qsv -global_quality " + (crf + 1) + " -preset medium";
                case "amf": return "-c:v h264_amf -quality quality -rc cqp -qp_i " + crf + " -qp_p " + (crf + 2);
                default: return "-c:v libx264 -preset medium -crf " + crf + " -profile:v high";
            }
        }

        /// <summary>Один ролик: обрезка -> кадр -> субтитры -> (баннер с заморозкой) -> звук -> mp4.</summary>
        public static void Clip(string src, MediaInfo mi, double start, double len, Settings s, string work, Reframe.Result rf, bool hasAss, BannerAsset banner, double bannerAtSec, string outFile, Action<double> progress)
        {
            int W = s.Width, H = s.Height, fps = s.Fps;
            int N = (int)Math.Floor(len * fps);
            var g = new StringBuilder();
            string v = "[0:v:0]";
            if (rf != null)
            {
                if (rf.CmdFile != null && new FileInfo(rf.CmdFile).Length > 0) v += "sendcmd=f=" + System.IO.Path.GetFileName(rf.CmdFile) + ",";
                v += "scale=" + rf.ScaleW + ":" + rf.ScaleH + ":eval=frame:flags=bilinear,crop=" + rf.CropW + ":" + rf.CropH + ":" + rf.InitX + ":" + rf.InitY + ",scale=" + W + ":" + H + ":flags=lanczos";
            }
            else v += "scale=" + W + ":" + H + ":force_original_aspect_ratio=increase:flags=lanczos,crop=" + W + ":" + H;
            v += ",setsar=1,fps=" + fps + ",format=yuv420p";
            if (s.Sharpen) v += ",unsharp=5:5:0.6:5:5:0.0";
            if (s.Atmosphere) v += ",eq=contrast=1.04:saturation=1.05,vignette=PI/5,noise=alls=6:allf=t";
            v += ",trim=end_frame=" + N + ",setpts=PTS-STARTPTS";
            if (hasAss) v += ",ass=captions.ass:fontsdir=fonts";
            g.Append(v + "[vs];\n");

            string vout = "[vs]", aout = null;
            var inputs = new List<string> { "-ss", Tools.F(start), "-t", Tools.F(len), "-i", src };
            if (banner != null)
            {
                int bf = (int)Math.Round(banner.Duration * fps);
                int b0 = Math.Max(1, Math.Min(N - 2, (int)Math.Round(bannerAtSec * fps)));
                double tb = b0 / (double)fps, te = tb + bf / (double)fps;
                if (banner.Still) inputs.AddRange(new[] { "-loop", "1", "-t", Tools.F(banner.Duration), "-i", banner.Path });
                else inputs.AddRange(new[] { "-t", Tools.F(banner.Duration), "-i", banner.Path });
                string F = Tools.F(fps);
                g.Append("[vs]loop=loop=" + bf + ":size=1:start=" + b0 + ",setpts=N/(" + F + "*TB)[vl];\n");
                string dim = "[vl]";
                if (s.BannerDim > 0)
                {
                    g.Append("[vl]drawbox=x=0:y=0:w=iw:h=ih:color=black@" + Tools.F(s.BannerDim / 100) + ":t=fill:enable='between(n," + b0 + "," + (b0 + bf - 1) + ")'[vd];\n");
                    dim = "[vd]";
                }
                int tw = (int)(W * s.BannerWidth / 100) / 2 * 2, thmax = (int)(H * 0.85) / 2 * 2;
                string key = banner.Key != null ? "colorkey=0x" + banner.Key + ":" + Tools.F(s.ChromaStrength / 100) + ":0.08," : "";
                g.Append("[1:v:0]fps=" + F + "," + key + "format=yuva420p,scale=" + tw + ":" + thmax + ":force_original_aspect_ratio=decrease,setsar=1,setpts=PTS-STARTPTS+" + Tools.F(tb) + "/TB[bn];\n");
                g.Append(dim + "[bn]overlay=x=(W-w)/2:y=" + Tools.F(H * s.BannerY / 100) + "-h/2:eof_action=pass:enable='between(t," + Tools.F(tb) + "," + Tools.F(te) + ")'[vo];\n");
                vout = "[vo]";
                if (mi.HasAudio)
                {
                    string fmt = "aformat=sample_rates=48000:channel_layouts=stereo:sample_fmts=fltp";
                    g.Append("[0:a:0]" + fmt + ",asetpts=PTS-STARTPTS,asplit=2[am1][am2];\n");
                    g.Append("[am1]atrim=0:" + Tools.F(tb) + ",asetpts=PTS-STARTPTS[a1];\n[am2]atrim=start=" + Tools.F(tb) + ",asetpts=PTS-STARTPTS[a3];\n");
                    if (banner.HasAudio && s.BannerSound) g.Append("[1:a:0]" + fmt + ",atrim=0:" + Tools.F(banner.Duration) + ",volume=" + Tools.F(s.BannerVolume / 100) + ",asetpts=PTS-STARTPTS[a2];\n");
                    else g.Append("anullsrc=r=48000:cl=stereo,atrim=0:" + Tools.F(banner.Duration) + ",asetpts=PTS-STARTPTS[a2];\n");
                    g.Append("[a1][a2][a3]concat=n=3:v=0:a=1" + (s.NormalizeAudio ? ",loudnorm=I=-14:TP=-1.5:LRA=11" : "") + "[ao];\n");
                    aout = "[ao]";
                }
            }
            else if (mi.HasAudio)
            {
                g.Append("[0:a:0]aformat=sample_rates=48000:channel_layouts=stereo:sample_fmts=fltp,asetpts=PTS-STARTPTS" + (s.NormalizeAudio ? ",loudnorm=I=-14:TP=-1.5:LRA=11" : "") + "[ao];\n");
                aout = "[ao]";
            }
            string graph = g.ToString().TrimEnd('\n', ';');
            graph = graph.Replace(vout + ";", vout + ";");

            var args = new List<string> { "-hide_banner", "-nostdin", "-y" };
            args.AddRange(inputs);
            args.AddRange(new[] { "-filter_complex", graph.Replace("\r", "").Replace("\n", ""), "-map", vout });   // inline: -filter_complex_script удалён в ffmpeg 8
            if (aout != null) args.AddRange(new[] { "-map", aout });
            string enc = Encoder(s.Encoder);
            Log.W("  кодирование: " + (enc == "cpu" ? "процессор (x264)" : "видеокарта (" + enc + ")"));
            args.AddRange(Enc(enc, s.Crf).Split(' '));
            args.AddRange(new[] { "-pix_fmt", "yuv420p", "-r", fps.ToString(), "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", "-t", Tools.F(len + (banner != null ? banner.Duration : 0)), outFile });
            string err;
            double total = len + (banner != null ? banner.Duration : 0);
            int code = Tools.Run(Tools.Ffmpeg, args, work, out err, delegate(double t) { if (progress != null) progress(Math.Min(1, t / total)); });
            if (code != 0 || !File.Exists(outFile))
            {
                string tail = err.Length > 1500 ? err.Substring(err.Length - 1500) : err;
                throw new Exception("ffmpeg завершился с ошибкой:\n" + tail);
            }
        }
    }
}
