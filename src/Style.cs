using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Filmorez
{
    /// <summary>Профиль стиля. Значения по умолчанию - замеры эталонного ролика (172 с, все 5155 кадров).</summary>
    public class Style
    {
        public string Source = "встроенный эталон";
        public int Width = 720, Height = 960, Fps = 30;
        public double Seconds = 172;            // длина ролика
        // монтаж
        public double CutsPerMin = 24.4, ShotMedian = 2.17;
        public double MaxGap = 0.48;            // самая длинная пауза между словами, с
        // цвет: уровни R/G/B (0-255) на перцентилях Grid
        public static readonly double[] Grid = { 0, 5, 10, 25, 50, 75, 90, 95, 99, 100 };
        public string R = "0,0,0,0,20,60,112,142,204,255", G = "0,0,0,1,16,56,105,136,201,255", B = "0,0,0,0,12,46,91,122,197,255";
        public double Sharpness = 0.5;
        // субтитры
        public bool Captions = true;
        public double CaptionY = 50, CapHeight = 2.7, CaptionMaxWidth = 85;   // % высоты / % ширины кадра
        public double CaptionSeconds = 0.57, WordsPerCaption = 1.7;
        public double AnimShrink = 0.21, AnimSeconds = 0.8;
        // камера и звук
        public double ZoomPerSec = 0.0007;
        public double Lufs = -14.7, Lra = 5.3;
        public string TitleSample = "Решили открыть собственный банк, чтобы кинуть всех 😈 🏦 #криминал #фильм #кино";

        public static double[] Arr(string s) { var r = new List<double>(); foreach (string x in s.Split(',')) r.Add(double.Parse(x, CultureInfo.InvariantCulture)); return r.ToArray(); }

        public void Save(string path)
        {
            var sb = new StringBuilder();
            foreach (FieldInfo f in typeof(Style).GetFields(BindingFlags.Public | BindingFlags.Instance))
                sb.AppendLine(f.Name + "=" + Convert.ToString(f.GetValue(this), CultureInfo.InvariantCulture));
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public static Style Load(string path)
        {
            var s = new Style();
            foreach (string l in File.ReadAllLines(path, Encoding.UTF8))
            {
                int i = l.IndexOf('='); if (i < 1) continue;
                FieldInfo f = typeof(Style).GetField(l.Substring(0, i), BindingFlags.Public | BindingFlags.Instance); if (f == null) continue;
                try { f.SetValue(s, Convert.ChangeType(l.Substring(i + 1), f.FieldType, CultureInfo.InvariantCulture)); } catch (Exception) { }
            }
            return s;
        }

        /// <summary>Переносит замеры в настройки сборки ролика.</summary>
        public void Apply(Settings s)
        {
            if (s.KeepFormat) { s.Width = Width; s.Height = Height; s.Fps = Fps; }
            s.CaptionY = CaptionY; s.CaptionSize = CapHeight / 0.574 / 0.92 * 1.10; s.CaptionMaxWidth = CaptionMaxWidth;
            s.AnimShrink = AnimShrink; s.AnimSeconds = AnimSeconds; s.CaptionAnim = AnimShrink > 0.03;
            s.MaxWords = WordsPerCaption < 1.25 ? 1 : WordsPerCaption < 2 ? 2 : WordsPerCaption < 2.7 ? 3 : 4;
            s.PunchIn = Math.Max(0, Math.Min(0.15, ZoomPerSec < 0.004 ? 0 : ZoomPerSec * 6));
            s.SharpenAmount = Sharpness; s.Lufs = Lufs; s.Lra = Lra; s.MaxGap = MaxGap;
            if (s.ClipSeconds <= 0) s.TargetSeconds = Math.Max(25, Math.Min(240, Seconds));
        }
    }

    /// <summary>Покадровый разбор референса: каждый кадр 360 px шириной, без пропусков и без хранения видео в памяти.</summary>
    public static class RefAnalyzer
    {
        class Fr { public double Luma, Diff, Iou; public int Px, X0, X1, Y0, Y1; public bool On { get { return Px > 25; } } }

        public static Style Analyze(string file, Settings s, out string sheet)
        {
            string dir = Cache.For(file), prof = Path.Combine(dir, "style3.ini"); sheet = Path.Combine(dir, "sheet.jpg");
            if (File.Exists(prof)) { Log.W("Референс уже разобран - беру профиль из кэша"); return Style.Load(prof); }
            Log.W("Разбираю референс покадрово: " + Path.GetFileName(file));
            Style r = Measure(file, s, true, dir); r.Save(prof); return r;
        }

        /// <summary>Замеры любого ролика: референса или готовой нарезки. Полный отчёт - в папке dir.</summary>
        public static Style Measure(string file, Settings s, bool speech, string dir)
        {
            Directory.CreateDirectory(dir); string sheet = Path.Combine(dir, "sheet.jpg");
            MediaInfo mi = Tools.Probe(file);
            if (!mi.HasVideo) throw new Exception("Не похоже на видео: " + file);
            var st = new Style { Source = Path.GetFileName(file), Fps = (int)Math.Round(Math.Max(24, Math.Min(60, mi.Fps))), Seconds = mi.Duration };
            st.Width = mi.Width / 2 * 2; st.Height = mi.Height / 2 * 2;
            if (st.Width > 1080) { st.Height = (int)(st.Height * 1080.0 / st.Width) / 2 * 2; st.Width = 1080; }
            st.TitleSample = Regex.Replace(Path.GetFileNameWithoutExtension(file), @"^\s*(\([^)]*\)|\[[^\]]*\])\s*", "");

            int W = 360, H = (int)Math.Round(360.0 * mi.Height / mi.Width / 2) * 2, fs = W * H * 3;
            var fr = new List<Fr>(); var hist = new long[3][]; for (int i = 0; i < 3; i++) hist[i] = new long[256];
            var buf = new byte[fs]; int fill = 0; byte[] small = null, ps = null; bool[] pm = null;
            var zoom = new List<double>(); var gray = new Queue<byte[]>();
            Action frame = delegate()
            {
                var f = new Fr(); int sw = W / 6, sh = H / 6; small = new byte[sw * sh]; double sum = 0;
                for (int y = 0; y < sh; y++) for (int x = 0; x < sw; x++)
                    {
                        int o = ((y * 6 + 3) * W + x * 6 + 3) * 3; int r = buf[o], g = buf[o + 1], b = buf[o + 2];
                        hist[0][r]++; hist[1][g]++; hist[2][b]++;
                        int l = (r * 54 + g * 183 + b * 19) >> 8; small[y * sw + x] = (byte)l; sum += l;
                    }
                f.Luma = sum / small.Length;
                if (ps != null) { long d = 0; for (int i = 0; i < small.Length; i++) d += Math.Abs(small[i] - ps[i]); f.Diff = d / (double)small.Length; }
                Text(buf, W, H, f, ref pm);
                fr.Add(f); ps = small;
                // медленный зум: сравниваем кадры через секунду
                if (fr.Count % 10 == 0) { gray.Enqueue(small); if (gray.Count > st.Fps / 10 + 1) { byte[] a = gray.Dequeue(); double z; if (Zoom(a, small, sw, sh, out z)) zoom.Add(z); } }
                if (speech && fr.Count % 150 == 0) Events.S("style", Math.Min(0.8, 0.8 * fr.Count / st.Fps / mi.Duration), "кадр " + fr.Count);
            };
            Tools.Stream(new[] { "-v", "error", "-nostdin", "-threads", Guard.Threads.ToString(), "-i", file, "-an", "-vf", "fps=" + st.Fps + ",scale=" + W + ":" + H + ":flags=area,format=rgb24", "-f", "rawvideo", "-" },
                delegate(byte[] b, int n) { int off = 0; while (off < n) { int t = Math.Min(fs - fill, n - off); Buffer.BlockCopy(b, off, buf, fill, t); fill += t; off += t; if (fill == fs) { frame(); fill = 0; } } });
            if (fr.Count < 50) throw new Exception("Референс слишком короткий");
            double fps = st.Fps;

            // цвет
            st.R = Quant(hist[0]); st.G = Quant(hist[1]); st.B = Quant(hist[2]);
            // склейки: всплеск разницы над соседями
            var cuts = new List<int> { 0 };
            for (int i = 1; i < fr.Count; i++)
            {
                if (fr[i].Diff < 12) continue;
                var near = new List<double>(); for (int j = Math.Max(1, i - 6); j < Math.Min(fr.Count, i + 7); j++) near.Add(fr[j].Diff);
                if (fr[i].Diff > 3 * Pct(near, 50) && i - cuts[cuts.Count - 1] > 5) cuts.Add(i);
            }
            var shots = new List<double>(); for (int i = 0; i < cuts.Count; i++) shots.Add(((i + 1 < cuts.Count ? cuts[i + 1] : fr.Count) - cuts[i]) / fps);
            st.CutsPerMin = shots.Count * 60.0 / (fr.Count / fps); st.ShotMedian = Pct(shots, 50);
            // субтитры
            var ev = new List<int[]>(); int s0 = -1;
            for (int i = 0; i <= fr.Count; i++)
            {
                bool on = i < fr.Count && fr[i].On;
                if (s0 >= 0 && (!on || fr[i].Iou < 0.45)) { if (i - s0 >= 3) ev.Add(new[] { s0, i }); s0 = -1; }
                if (on && s0 < 0) s0 = i;
            }
            int onN = 0; foreach (Fr f in fr) if (f.On) onN++;
            st.Captions = onN > fr.Count * 0.25 && ev.Count > 5;
            if (st.Captions)
            {
                var cy = new List<double>(); var ch = new List<double>(); var cw = new List<double>(); var cd = new List<double>(); var a0 = new List<double>(); var tail = new List<double>[31];
                for (int k = 0; k <= 30; k++) tail[k] = new List<double>();
                foreach (int[] e in ev)
                {
                    var yy = new List<double>(); var hh = new List<double>(); double wm = 0, wl = 0;
                    for (int i = e[0]; i < e[1]; i++) { yy.Add((fr[i].Y0 + fr[i].Y1) / 2.0); hh.Add(fr[i].Y1 - fr[i].Y0 + 1); wm = Math.Max(wm, fr[i].X1 - fr[i].X0 + 1); }
                    wl = fr[e[1] - 1].X1 - fr[e[1] - 1].X0 + 1;
                    cy.Add(Pct(yy, 50) / H); ch.Add(Pct(hh, 50) / H); cw.Add(wm / W); cd.Add((e[1] - e[0]) / fps);
                    if (e[1] - e[0] >= fps * 0.8 && wl > 20) for (int k = 0; k <= 30 && e[0] + k < e[1]; k++) tail[k].Add((fr[e[0] + k].X1 - fr[e[0] + k].X0 + 1) / wl);
                }
                st.CaptionY = Math.Round(100 * Pct(cy, 50), 1); st.CapHeight = Math.Round(100 * Pct(ch, 50) * 1.03, 2);
                st.CaptionMaxWidth = Math.Round(Math.Min(94, 100 * Pct(cw, 99)), 1); st.CaptionSeconds = Pct(cd, 50);
                if (tail[0].Count >= 5)
                {
                    st.AnimShrink = Math.Round(Math.Max(0, 1 - Pct(tail[0], 50)), 3);
                    for (int k = 0; k <= 30; k++) if (tail[k].Count > 0 && Pct(tail[k], 50) > 0.99) { st.AnimSeconds = Math.Round((k + 1) / fps, 2); break; }
                }
            }
            if (zoom.Count > 5) st.ZoomPerSec = Pct(zoom, 50);
            if (speech) Events.S("style", 0.85, "звук");
            // звук
            string err; Loudness(file, st);
            if (speech && mi.HasAudio && Asr.Ready)
            {
                List<Word> w = Story.Listen(file, mi, s, delegate(double v) { Events.S("style", 0.85 + 0.12 * v, "темп речи"); });
                var gaps = new List<double>(); for (int i = 1; i < w.Count; i++) gaps.Add(w[i].S - w[i - 1].E);
                if (w.Count > 30)
                {
                    st.MaxGap = Math.Round(Math.Max(0.25, Math.Min(4, Pct(gaps, 99))), 2);
                    if (ev.Count > 5) st.WordsPerCaption = Math.Round(w.Count / (double)ev.Count, 2);
                }
            }
            Tools.Run(Tools.Ffmpeg, new[] { "-v", "error", "-nostdin", "-y", "-i", file, "-vf", "fps=" + Tools.F(8 / mi.Duration) + ",scale=200:-2,tile=8x1", "-frames:v", "1", sheet }, null, out err, null);
            // отчёт: по строке на кадр
            var sb = new StringBuilder("кадр;секунда;яркость;разница;склейка;субтитр;x0;x1;y0;y1\r\n"); var cs = new HashSet<int>(cuts);
            for (int i = 0; i < fr.Count; i++) sb.Append(i + ";" + Tools.F(Math.Round(i / fps, 3)) + ";" + Tools.F(Math.Round(fr[i].Luma, 1)) + ";" + Tools.F(Math.Round(fr[i].Diff, 1)) + ";" + (i > 0 && cs.Contains(i) ? 1 : 0) + ";" + (fr[i].On ? 1 : 0) + ";" + fr[i].X0 + ";" + fr[i].X1 + ";" + fr[i].Y0 + ";" + fr[i].Y1 + "\r\n");
            File.WriteAllText(Path.Combine(dir, "frames.csv"), sb.ToString(), new UTF8Encoding(true));
            if (speech) Log.W(string.Format(CultureInfo.InvariantCulture, "  кадров {0}, склеек в минуту {1:0.0}, пауза не длиннее {2:0.00} с, плашек {3}, громкость {4:0.0} LUFS", fr.Count, st.CutsPerMin, st.MaxGap, ev.Count, st.Lufs));
            return st;
        }

        public static void Loudness(string file, Style st)
        {
            string err; Tools.Run(Tools.Ffmpeg, new[] { "-hide_banner", "-nostats", "-nostdin", "-i", file, "-vn", "-af", "ebur128", "-f", "null", "-" }, null, out err, null);
            int sm = err.LastIndexOf("Summary", StringComparison.Ordinal); if (sm < 0) return;
            Match a = Regex.Match(err.Substring(sm), @"I:\s*(-?[\d.]+) LUFS"), b = Regex.Match(err.Substring(sm), @"LRA:\s*([\d.]+) LU");
            if (a.Success) st.Lufs = Math.Max(-60, Math.Min(-5, double.Parse(a.Groups[1].Value, CultureInfo.InvariantCulture)));
            if (b.Success) st.Lra = Math.Max(1, Math.Min(30, double.Parse(b.Groups[1].Value, CultureInfo.InvariantCulture)));
        }

        // Белые буквы с тёмной обводкой в средней/нижней части кадра.
        static void Text(byte[] b, int W, int H, Fr f, ref bool[] prev)
        {
            int ya = H * 30 / 100, yb = H * 92 / 100; var m = new bool[W * H]; var rows = new int[H];
            for (int y = ya; y < yb; y++)
            {
                int run = 0;
                for (int x = 0; x < W; x++)
                {
                    int o = (y * W + x) * 3; bool w = b[o] > 215 && b[o + 1] > 215 && b[o + 2] > 215;
                    if (w) { run++; continue; }
                    if (run > 0 && run <= 24)      // штрих буквы: узкий и с тёмными краями
                    {
                        int l = x - run - 2, r = x + 1;
                        if (l >= 0 && r < W && Dark(b, (y * W + l) * 3) && Dark(b, (y * W + r) * 3)) { for (int k = x - run; k < x; k++) m[y * W + k] = true; rows[y] += run; }
                    }
                    run = 0;
                }
            }
            // самая «текстовая» полоса
            int best = -1, bs = 0; int win = Math.Max(6, H * 3 / 100);
            for (int y = ya; y + win < yb; y++) { int c = 0; for (int k = 0; k < win; k++) c += rows[y + k]; if (c > bs) { bs = c; best = y; } }
            f.X0 = f.Y0 = -1; f.X1 = f.Y1 = -1; f.Px = 0;
            if (best >= 0 && bs > 25)
            {
                int x0 = W, x1 = -1, y0 = H, y1 = -1; for (int y = Math.Max(ya, best - 2); y < Math.Min(yb, best + win + 2); y++) { if (rows[y] < 3) continue; for (int x = 0; x < W; x++) if (m[y * W + x]) { f.Px++; x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); } }
                if (Math.Abs((x0 + x1) / 2.0 - W / 2.0) < W * 0.06) { f.X0 = x0; f.X1 = x1; f.Y0 = y0; f.Y1 = y1; } else f.Px = 0;
            }
            if (prev != null) { int a = 0, u = 0; for (int i = ya * W; i < yb * W; i++) { if (m[i] && prev[i]) a++; if (m[i] || prev[i]) u++; } f.Iou = u == 0 ? 0 : a / (double)u; }
            prev = m;
        }
        static bool Dark(byte[] b, int o) { return b[o] + b[o + 1] + b[o + 2] < 390; }

        // Масштаб между двумя кадрами: перебор, минимум средней разницы. false - кадры разные.
        static bool Zoom(byte[] a, byte[] b, int w, int h, out double z)
        {
            z = 0; double best = 1e9, zero = 0;
            for (int k = -5; k <= 5; k++)
            {
                double s = 1 + k * 0.01; long d = 0; int n = 0;
                for (int y = 4; y < h - 4; y += 2) for (int x = 4; x < w - 4; x += 2)
                    {
                        if (y > h * 0.45 && y < h * 0.55) continue;
                        double sx = (x - w / 2.0) / s + w / 2.0, sy = (y - h / 2.0) / s + h / 2.0; int ix = (int)sx, iy = (int)sy; if (ix < 0 || iy < 0 || ix >= w - 1 || iy >= h - 1) continue;
                        double fx = sx - ix, fy = sy - iy; double v = a[iy * w + ix] * (1 - fx) * (1 - fy) + a[iy * w + ix + 1] * fx * (1 - fy) + a[(iy + 1) * w + ix] * (1 - fx) * fy + a[(iy + 1) * w + ix + 1] * fx * fy;
                        d += (long)(Math.Abs(v - b[y * w + x]) * 16); n++;
                    }
                double e = d / 16.0 / Math.Max(1, n); if (k == 0) zero = e; if (e < best - 0.02) { best = e; z = s - 1; }
            }
            if (zero - best < 0.15) z = 0;
            return best < 8;
        }

        public static string Quant(long[] h)
        {
            long n = 0; foreach (long v in h) n += v; var r = new List<string>();
            foreach (double p in Style.Grid) { long t = (long)(n * p / 100), c = 0; int i = 0; for (; i < 255; i++) { c += h[i]; if (c > t) break; } r.Add((p >= 100 ? 255 : p <= 0 ? 0 : i).ToString()); }
            return string.Join(",", r.ToArray());
        }

        public static double Pct(List<double> v, double p) { if (v.Count == 0) return 0; var a = v.ToArray(); Array.Sort(a); return a[(int)Math.Min(a.Length - 1, Math.Max(0, Math.Round((a.Length - 1) * p / 100)))]; }
    }
}
