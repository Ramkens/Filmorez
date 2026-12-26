using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Filmorez
{
    /// <summary>Цвет как в референсе: сравнивает уровни кусков фильма с профилем и строит мягкую кривую (1D LUT).</summary>
    public static class Grade
    {
        /// <summary>Записывает grade.cube и, для планов с другим светом, grade1.cube... и команды grade.cmd в папку work. false - цвет не меняем.</summary>
        public static bool Build(string film, MediaInfo mi, Cut cut, Style st, Settings s, string work, List<double> shots)
        {
            if (s.GradeStrength <= 0.01) return false;
            var h = new long[3][]; for (int i = 0; i < 3; i++) h[i] = new long[256];
            int fs = 96 * 72 * 3, fill = 0, idx = 0; var buf = new byte[fs]; const double rate = 2; var per = new Dictionary<int, long[][]>();
            var a = new List<string> { "-v", "error", "-nostdin", "-threads", Guard.Threads.ToString(), "-ss", Tools.F(cut.Start), "-t", Tools.F(cut.End - cut.Start), "-i", film, "-an",
                "-vf", mi.Pre + "crop=min(iw\\,ih*0.9):ih,fps=" + Tools.F(rate) + ",scale=96:72:flags=area,format=rgb24", "-f", "rawvideo", "-" };
            Tools.Stream(a, delegate(byte[] b, int n)
            {
                int off = 0;
                while (off < n)
                {
                    int t = Math.Min(fs - fill, n - off); Buffer.BlockCopy(b, off, buf, fill, t); fill += t; off += t;
                    if (fill < fs) continue;
                    fill = 0; double t1 = cut.Start + idx++ / rate; if (cut.Map(t1) < 0) continue;
                    long[][] hs; int sh = Shot(shots, t1); if (!per.TryGetValue(sh, out hs)) per[sh] = hs = new[] { new long[256], new long[256], new long[256] };
                    for (int i = 0; i < fs; i += 3) for (int c = 0; c < 3; c++) { h[c][buf[i + c]]++; hs[c][buf[i + c]]++; }
                }
            });
            long tot = 0; foreach (long v in h[1]) tot += v; if (tot < 20000) return false;
            double mid; Cube(h, st, s, Path.Combine(work, "grade.cube"), out mid);
            Shots(cut, shots, h, per, st, s, work, mid);
            Log.W(string.Format(CultureInfo.InvariantCulture, "  цвет: средний тон исходника {0:0}, в референсе {1:0} - подгоняю на {2:0}%", mid, Luma(new[] { Style.Arr(st.R), Style.Arr(st.G), Style.Arr(st.B) }, 4), s.GradeStrength * 100));
            return true;
        }

        static int Shot(List<double> shots, double t) { int i = 0; while (i < shots.Count && shots[i] <= t + 0.02) i++; return i; }

        /// <summary>Дневной план посреди ночной сцены (и наоборот) получает свою кривую, иначе он остаётся слишком светлым.</summary>
        static void Shots(Cut cut, List<double> shots, long[][] all, Dictionary<int, long[][]> per, Style st, Settings s, string work, double mid)
        {
            var sb = new StringBuilder(); int frame = 0, now = -1, n = 0; var files = new Dictionary<int, string>(); double T = 0; foreach (long v in all[1]) T += v; string cur = "grade.cube";
            foreach (int f in cut.Frames(s.Fps))
            {
                int sh = Shot(shots, cut.Start + f / (double)s.Fps); if (sh == now) { frame++; continue; } now = sh; string file; long[][] q;
                if (!files.TryGetValue(sh, out file))
                {
                    file = "grade.cube";
                    if (per.TryGetValue(sh, out q))
                    {
                        double k = 0; foreach (long v in q[1]) k += v; var mix = new long[3][]; for (int c = 0; c < 3; c++) { mix[c] = new long[256]; for (int i = 0; i < 256; i++) mix[c][i] = (long)(1e6 * (0.7 * q[c][i] / k + 0.3 * all[c][i] / T)); }
                        double m; string p = "grade" + (n + 1) + ".cube"; Cube(mix, st, s, Path.Combine(work, p), out m); if (Math.Abs(m - mid) > 7) { file = p; n++; }
                    }
                    files[sh] = file;
                }
                if (file != cur) { sb.Append(Tools.F(frame / (double)s.Fps) + " lut1d@gr file " + file + ";\n"); cur = file; }
                frame++;
            }
            File.WriteAllText(Path.Combine(work, "grade.cmd"), sb.ToString()); if (n > 0) Log.W("  планов со своей кривой света: " + n);
        }

        static void Cube(long[][] h, Style st, Settings s, string file, out double mid)
        {
            double[][] src = new double[3][], dst = { Style.Arr(st.R), Style.Arr(st.G), Style.Arr(st.B) };
            for (int c = 0; c < 3; c++) src[c] = Style.Arr(RefAnalyzer.Quant(h[c]));
            int K = Style.Grid.Length; var sl = new double[K]; var dl = new double[K];
            for (int k = 0; k < K; k++) { sl[k] = Luma(src, k); dl[k] = Luma(dst, k); }
            var sb = new StringBuilder("TITLE \"Filmorez\"\nLUT_1D_SIZE 256\n"); var prev = new double[3];
            for (int x = 0; x < 256; x++)
            {
                var line = new string[3];
                for (int c = 0; c < 3; c++)
                {
                    double m = Match(x, sl, dl);                             // общий свет: насколько темнее и контрастнее
                    double tint = Match(x, src[c], dst[c]) - m;              // оттенок канала: берём осторожно, он зависит и от сцены
                    double y = x + (m - x) * s.GradeStrength + Math.Max(-9, Math.Min(9, tint * 0.3)) * s.GradeStrength;
                    y = Math.Min(y, x * 1.12 + 2);                           // тени не вытягиваем: полезет шум
                    y = Math.Max(y, x * (0.38 + 0.44 * Math.Pow(x / 255.0, 1.5)));   // не проваливаем лица, белое остаётся белым
                    y = Math.Max(prev[c], Math.Min(255, y)); if (x > 0) y = Math.Min(y, prev[c] + 2.2); prev[c] = y;
                    line[c] = (y / 255).ToString("0.######", CultureInfo.InvariantCulture);
                }
                sb.Append(string.Join(" ", line)).Append('\n');
            }
            File.WriteAllText(file, sb.ToString()); mid = sl[4];
        }

        static double Luma(double[][] q, int k) { return 0.2126 * q[0][k] + 0.7152 * q[1][k] + 0.0722 * q[2][k]; }

        static double Match(double x, double[] s, double[] d)
        {
            for (int k = 1; k < s.Length; k++) if (x <= s[k]) { double w = s[k] - s[k - 1]; return w < 0.5 ? d[k] : d[k - 1] + (d[k] - d[k - 1]) * (x - s[k - 1]) / w; }
            return x;
        }
    }

    /// <summary>Звук ролика: куски перетекают один в другой: хвост прежнего затихает, пока новый нарастает.</summary>
    public static class Sound
    {
        public static void Cut(string film, Cut cut, string wav)
        {
            const int SR = 48000, BA = 4; double t0 = cut.Start; string raw = wav + ".raw";
            try
            {
                using (var f = new FileStream(raw, FileMode.Create))
                    Tools.Stream(new[] { "-v", "error", "-nostdin", "-ss", Tools.F(t0), "-t", Tools.F(cut.End - t0 + 0.2), "-i", film, "-map", "0:a:0", "-vn", "-af", "aresample=async=1:first_pts=0", "-ac", "2", "-ar", "48000", "-f", "s16le", "-" }, delegate(byte[] b, int n) { f.Write(b, 0, n); });
                long total = 0; foreach (Seg g in cut.Segs) total += (long)Math.Round(g.Len * SR) * BA;
                using (var i = File.OpenRead(raw)) using (var o = new BinaryWriter(File.Create(wav)))
                {
                    o.Write(Encoding.ASCII.GetBytes("RIFF")); o.Write((int)(36 + total)); o.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); o.Write(16); o.Write((short)1); o.Write((short)2); o.Write(SR); o.Write(SR * BA); o.Write((short)BA); o.Write((short)16); o.Write(Encoding.ASCII.GetBytes("data")); o.Write((int)total);
                    Func<double, int, byte[]> take = delegate(double t, int n) { var b = new byte[n * BA]; long at = (long)Math.Round((t - t0) * SR) * BA; if (at >= 0 && at < i.Length) { i.Position = at; int got = 0, k; while (got < b.Length && (k = i.Read(b, got, b.Length - got)) > 0) got += k; } return b; };
                    for (int q = 0; q < cut.Segs.Count; q++)
                    {
                        Seg g = cut.Segs[q]; int n = (int)Math.Round(g.Len * SR); byte[] b = take(g.A, n);
                        // окно перетекания x секунд по обе стороны стыка, мощность постоянна: sin/cos
                        if (q > 0) { int x = Half(cut, q - 1, SR); byte[] tail = take(cut.Segs[q - 1].B, x); for (int k = 0; k < Math.Min(x, n); k++) { double a = Math.PI / 4 * (1 + (k + .5) / x); Mix(b, k * BA, Math.Sin(a), tail, k * BA, Math.Cos(a)); } }
                        else Ramp(b, n, SR * 12 / 1000, true);
                        if (q + 1 < cut.Segs.Count) { int x = Half(cut, q, SR); byte[] head = take(cut.Segs[q + 1].A - x / (double)SR, x); for (int k = 0; k < Math.Min(x, n); k++) { double a = Math.PI / 4 * (k + .5) / x; Mix(b, (n - x + k) * BA, Math.Cos(a), head, k * BA, Math.Sin(a)); } }
                        else Ramp(b, n, SR * (cut.Joints.Count > 0 && cut.Joints[0].Audio > 0.03 ? 300 : 12) / 1000, false);
                        o.Write(b);
                    }
                }
            }
            finally { try { File.Delete(raw); } catch (Exception) { } }
        }
        static int Half(Cut c, int joint, int sr) { double x = joint < c.Joints.Count ? c.Joints[joint].Audio : 0.008; return Math.Max(sr / 250, (int)(x * sr)); }
        static void Ramp(byte[] b, int n, int len, bool up) { len = Math.Min(len, n / 2); for (int k = 0; k < len; k++) Mul(b, (up ? k : n - 1 - k) * 4, k / (double)len); }
        static void Mix(byte[] b, int o, double g, byte[] a, int p, double h) { if (o < 0) return; for (int c = 0; c < 4; c += 2) { double v = (short)(b[o + c] | (b[o + c + 1] << 8)) * g + (short)(a[p + c] | (a[p + c + 1] << 8)) * h; short s = (short)Math.Max(-32768, Math.Min(32767, Math.Round(v))); b[o + c] = (byte)s; b[o + c + 1] = (byte)(s >> 8); } }
        static void Mul(byte[] b, int o, double v) { for (int c = 0; c < 4; c += 2) { short s = (short)(b[o + c] | (b[o + c + 1] << 8)); s = (short)(s * v); b[o + c] = (byte)s; b[o + c + 1] = (byte)(s >> 8); } }
    }
}
