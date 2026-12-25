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
        /// <summary>Записывает grade.cube в папку work. false - цвет не меняем.</summary>
        public static bool Build(string film, MediaInfo mi, Cut cut, Style st, Settings s, string work)
        {
            if (s.GradeStrength <= 0.01) return false;
            var h = new long[3][]; for (int i = 0; i < 3; i++) h[i] = new long[256];
            int fs = 96 * 72 * 3, fill = 0, idx = 0; var buf = new byte[fs]; const double rate = 0.8;
            var a = new List<string> { "-v", "error", "-nostdin", "-threads", Guard.Threads.ToString(), "-skip_frame", "nokey", "-ss", Tools.F(cut.Start), "-t", Tools.F(cut.End - cut.Start), "-i", film, "-an",
                "-vf", mi.Pre + "crop=min(iw\\,ih*0.9):ih,fps=" + Tools.F(rate) + ",scale=96:72:flags=area,format=rgb24", "-f", "rawvideo", "-" };
            Tools.Stream(a, delegate(byte[] b, int n)
            {
                int off = 0;
                while (off < n)
                {
                    int t = Math.Min(fs - fill, n - off); Buffer.BlockCopy(b, off, buf, fill, t); fill += t; off += t;
                    if (fill < fs) continue;
                    fill = 0; if (cut.Map(cut.Start + idx++ / rate) < 0) continue;
                    for (int i = 0; i < fs; i += 3) { h[0][buf[i]]++; h[1][buf[i + 1]]++; h[2][buf[i + 2]]++; }
                }
            });
            long tot = 0; foreach (long v in h[1]) tot += v; if (tot < 20000) return false;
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
                    y = Math.Max(y, x * (0.45 + 0.42 * Math.Pow(x / 255.0, 1.5)));   // не проваливаем лица, белое остаётся белым
                    y = Math.Max(prev[c], Math.Min(255, y)); if (x > 0) y = Math.Min(y, prev[c] + 2.2); prev[c] = y;
                    line[c] = (y / 255).ToString("0.######", CultureInfo.InvariantCulture);
                }
                sb.Append(string.Join(" ", line)).Append('\n');
            }
            File.WriteAllText(Path.Combine(work, "grade.cube"), sb.ToString());
            Log.W(string.Format(CultureInfo.InvariantCulture, "  цвет: средний тон исходника {0:0}, в референсе {1:0} - подгоняю на {2:0}%", sl[4], dl[4], s.GradeStrength * 100));
            return true;
        }

        static double Luma(double[][] q, int k) { return 0.2126 * q[0][k] + 0.7152 * q[1][k] + 0.0722 * q[2][k]; }

        static double Match(double x, double[] s, double[] d)
        {
            for (int k = 1; k < s.Length; k++) if (x <= s[k]) { double w = s[k] - s[k - 1]; return w < 0.5 ? d[k] : d[k - 1] + (d[k] - d[k - 1]) * (x - s[k - 1]) / w; }
            return x;
        }
    }

    /// <summary>Звук ролика: куски из фильма встык с короткой склейкой 8 мс, без щелчков.</summary>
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
                    int fade = SR * 8 / 1000;
                    foreach (Seg g in cut.Segs)
                    {
                        int n = (int)Math.Round(g.Len * SR); var b = new byte[n * BA]; long at = (long)Math.Round((g.A - t0) * SR) * BA;
                        if (at < i.Length) { i.Position = at; int got = 0, k; while (got < b.Length && (k = i.Read(b, got, b.Length - got)) > 0) got += k; }
                        for (int k = 0; k < Math.Min(fade, n / 2); k++) { double v = k / (double)fade; Mul(b, k * BA, v); Mul(b, (n - 1 - k) * BA, v); }
                        o.Write(b);
                    }
                }
            }
            finally { try { File.Delete(raw); } catch (Exception) { } }
        }
        static void Mul(byte[] b, int o, double v) { for (int c = 0; c < 4; c += 2) { short s = (short)(b[o + c] | (b[o + c + 1] << 8)); s = (short)(s * v); b[o + c] = (byte)s; b[o + c + 1] = (byte)(s >> 8); } }
    }
}
