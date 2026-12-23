using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Filmorez
{
    /// <summary>Горизонтальный кадр -> вертикальный: окно обрезки следует за самым "живым" местом кадра внутри каждого плана.</summary>
    public static class Reframe
    {
        public class Result { public int CropW, InitX; public string CmdFile; public int Shots; }

        /// <summary>Возвращает null, если обрезка по ширине не нужна (исходник уже достаточно узкий).</summary>
        public static Result Analyze(string src, MediaInfo mi, double start, double len, int outW, int outH, string cmdFile, bool track)
        {
            double cropWpx = (double)outW / outH * mi.Height;
            if (cropWpx >= mi.Width - 2) return null;
            int cw = (int)Math.Round(cropWpx / 2) * 2;
            var res = new Result { CropW = cw, CmdFile = cmdFile };
            double maxX = mi.Width - cw;
            if (!track) { res.InitX = (int)(maxX / 2) / 2 * 2; File.WriteAllText(cmdFile, ""); return res; }

            const int TW = 128, FPS = 10;
            int th = Math.Max(16, (int)Math.Round(TW * (double)mi.Height / mi.Width) / 2 * 2);
            int fs = TW * th, win = Math.Max(4, (int)Math.Round(cropWpx / mi.Width * TW));
            var centers = new List<double>(); var cuts = new List<bool>();
            byte[] prev = null, cur = new byte[fs]; int fill = 0;
            Tools.Stream(new[] { "-v", "error", "-nostdin", "-ss", Tools.F(start), "-t", Tools.F(len), "-i", src, "-an",
                "-vf", "fps=" + FPS + ",scale=" + TW + ":" + th + ":flags=area,format=gray", "-f", "rawvideo", "-pix_fmt", "gray", "-" },
                delegate(byte[] b, int n)
                {
                    int off = 0;
                    while (off < n)
                    {
                        int take = Math.Min(fs - fill, n - off);
                        Buffer.BlockCopy(b, off, cur, fill, take); fill += take; off += take;
                        if (fill < fs) continue;
                        fill = 0;
                        bool cut; centers.Add(Best(cur, prev, TW, th, win, out cut)); cuts.Add(cut);
                        if (prev == null) prev = new byte[fs];
                        Buffer.BlockCopy(cur, 0, prev, 0, fs);
                    }
                });
            int N = centers.Count;
            if (N == 0) { res.InitX = (int)(maxX / 2) / 2 * 2; File.WriteAllText(cmdFile, ""); return res; }
            var xs = new double[N];
            int a = 0; res.Shots = 0;
            for (int i = 1; i <= N; i++)
            {
                if (i < N && !cuts[i]) continue;
                Shot(centers, xs, a, i, cw, mi.Width, maxX);
                res.Shots++; a = i;
            }
            var sb = new StringBuilder(); int last = -1000;
            for (int i = 0; i < N; i++)
            {
                int x = (int)Math.Round(xs[i] / 2) * 2;
                if (i == 0) { res.InitX = x; last = x; continue; }
                if (Math.Abs(x - last) >= 2 || cuts[i]) { if (x != last) sb.Append(Tools.F(i / (double)FPS) + " crop x " + x + ";\n"); last = x; }
            }
            File.WriteAllText(cmdFile, sb.ToString());
            return res;
        }

        // Лучшее окно по "энергии" деталей и движения; cut = резкая смена кадра.
        static double Best(byte[] I, byte[] P, int w, int h, int win, out bool cut)
        {
            var e = new double[w]; double diffSum = 0;
            for (int y = 1; y < h - 1; y++)
            {
                int r = y * w;
                for (int x = 1; x < w - 1; x++)
                {
                    double g = Math.Abs(I[r + x + 1] - I[r + x - 1]) + Math.Abs(I[r + w + x] - I[r - w + x]);
                    if (P != null) { int d = Math.Abs(I[r + x] - P[r + x]); g += 2 * d; diffSum += d; }
                    e[x] += g;
                }
            }
            cut = P != null && diffSum / (w * h) > 26;
            for (int x = 0; x < w; x++) e[x] *= 1 - 0.25 * Math.Abs(x - w / 2.0) / (w / 2.0);
            double sum = 0; for (int x = 0; x < win; x++) sum += e[x];
            double best = sum; int bi = 0;
            for (int x = 1; x + win <= w; x++) { sum += e[x + win - 1] - e[x - 1]; if (sum > best) { best = sum; bi = x; } }
            return (bi + win / 2.0) / w;
        }

        // Один план [a,b): медиана -> скользящее среднее; почти неподвижный - фиксируем.
        static void Shot(List<double> c, double[] xs, int a, int b, int cw, int srcW, double maxX)
        {
            int n = b - a;
            var m = new double[n];
            for (int i = 0; i < n; i++)
            {
                var win = new List<double>();
                for (int k = -4; k <= 4; k++) { int j = i + k; if (j >= 0 && j < n) win.Add(c[a + j]); }
                win.Sort(); m[i] = win[win.Count / 2];
            }
            double mn = 1, mx = 0; foreach (double v in m) { mn = Math.Min(mn, v); mx = Math.Max(mx, v); }
            var sorted = (double[])m.Clone(); Array.Sort(sorted);
            for (int i = 0; i < n; i++)
            {
                double v;
                if (mx - mn < 0.06) v = sorted[n / 2];
                else
                {
                    double s = 0; int cnt = 0;
                    for (int k = -6; k <= 6; k++) { int j = i + k; if (j >= 0 && j < n) { s += m[j]; cnt++; } }
                    v = s / cnt;
                }
                xs[a + i] = Math.Max(0, Math.Min(maxX, v * srcW - cw / 2.0));
            }
        }
    }
}
