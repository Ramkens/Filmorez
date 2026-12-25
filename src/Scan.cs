using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Filmorez
{
    /// <summary>Быстрый просмотр всего фильма только по ключевым кадрам: рамка, логотип канала, титры и заставки.</summary>
    public class Scan
    {
        public int CropX, CropY, CropW, CropH;             // полезная часть кадра без чёрных полей, пиксели исходника
        public double LogoX0 = -1, LogoX1 = -1;            // логотип в верхнем/нижнем углу, доли полезной ширины
        public List<double[]> Dead = new List<double[]>(); // титры, заставки, чёрный экран [от, до]

        public bool IsDead(double a, double b) { foreach (double[] d in Dead) if (d[0] < b && d[1] > a) return true; return false; }

        const int W = 480; const double Every = 2;

        public static Scan Run(string film, MediaInfo mi)
        {
            string cache = Path.Combine(Cache.For(film), "scan2.txt");
            if (File.Exists(cache)) try { return Load(cache); } catch (Exception) { }
            int H = Math.Max(120, (int)Math.Round((double)W * mi.Height / mi.Width / 2) * 2), n = W * H;
            var buf = new byte[n]; int fill = 0, frames = 0, live = 0;
            var rowS = new double[H]; var colS = new double[W]; var bright = new int[n]; var dead = new List<bool>(); var hist = new int[256];
            Action frame = delegate()
            {
                Array.Clear(hist, 0, 256); for (int i = 0; i < n; i += 3) hist[buf[i]]++;
                int tot = 0; foreach (int v in hist) tot += v;
                int c = 0, p50 = 0, p85 = 0, p99 = 0; for (int i = 0; i < 256; i++) { c += hist[i]; if (c < tot * .5) p50 = i + 1; if (c < tot * .85) p85 = i + 1; if (c < tot * .993) p99 = i + 1; }
                bool d = p99 < 22 || (p50 < 14 && p85 < 24 && p99 > 110 && Edges(buf, W, H) > 0.012);   // чёрный экран или светлый текст на чёрном
                dead.Add(d); frames++;
                if (!d && p85 > 40)
                {
                    live++;
                    for (int y = 0; y < H; y++) { long s = 0; for (int x = 0; x < W; x++) { int v = buf[y * W + x]; s += v; colS[x] += v / (double)H; if (v > 165) bright[y * W + x]++; } rowS[y] += s / (double)W; }
                }
                if (frames % 20 == 0) Events.S("scan", Math.Min(1, frames * Every / mi.Duration), "");
            };
            Action<string[]> go = delegate(string[] skip)
            {
                var a = new List<string> { "-v", "error", "-nostdin", "-threads", Guard.Threads.ToString() }; a.AddRange(skip);
                a.AddRange(new[] { "-i", film, "-an", "-sn", "-vf", "fps=" + Tools.F(1 / Every) + ",scale=" + W + ":" + H + ":flags=area,format=gray", "-f", "rawvideo", "-" });
                Tools.Stream(a, delegate(byte[] b, int k) { int off = 0; while (off < k) { int t = Math.Min(n - fill, k - off); Buffer.BlockCopy(b, off, buf, fill, t); fill += t; off += t; if (fill == n) { frame(); fill = 0; } } });
            };
            go(new[] { "-skip_frame", "nokey" });
            if (frames < 3) { fill = 0; go(new string[0]); }

            var r = new Scan { CropW = mi.Width / 2 * 2, CropH = mi.Height / 2 * 2 };
            if (live > 4)
            {
                int y0 = 0, y1 = H - 1, x0 = 0, x1 = W - 1; double thr = 9 * live;
                while (y0 < H * 0.3 && rowS[y0] < thr) y0++; while (y1 > H * 0.7 && rowS[y1] < thr) y1--;
                while (x0 < W * 0.3 && colS[x0] < thr) x0++; while (x1 > W * 0.7 && colS[x1] < thr) x1--;
                if (y0 + (H - 1 - y1) + x0 + (W - 1 - x1) > 2)
                {   // небольшой запас: у «киноплёночных» рамок размытый край и скруглённые углы
                    int pad = Math.Max(1, H / 90); if (y0 > 0) y0 += pad; if (y1 < H - 1) y1 -= pad; if (x0 > 0) x0 += pad; if (x1 < W - 1) x1 -= pad;
                    double kx = mi.Width / (double)W, ky = mi.Height / (double)H;
                    r.CropX = (int)Math.Ceiling(x0 * kx) / 2 * 2; r.CropY = (int)Math.Ceiling(y0 * ky) / 2 * 2;
                    r.CropW = (int)((x1 + 1) * kx - r.CropX) / 2 * 2; r.CropH = (int)((y1 + 1) * ky - r.CropY) / 2 * 2;
                }
                // логотип: пиксели в углах, светлые почти всегда, тогда как вокруг картинка меняется
                double lx0 = 9, lx1 = -1; int cnt = 0;
                for (int y = y0; y <= y1; y++)
                {
                    if (y > y0 + H * 0.18 && y < y1 - H * 0.18) continue;
                    for (int x = x0; x <= x1; x++)
                    {
                        if (x > x0 + W * 0.22 && x < x1 - W * 0.22) continue;
                        if (bright[y * W + x] < live * 0.72) continue;
                        double fx = (x - x0) / (double)(x1 - x0 + 1); cnt++; lx0 = Math.Min(lx0, fx); lx1 = Math.Max(lx1, fx);
                    }
                }
                if (cnt >= 6 && live > 15 && lx1 - lx0 < 0.2) { r.LogoX0 = Math.Max(0, lx0 - 0.008); r.LogoX1 = Math.Min(1, lx1 + 0.008); }
            }
            double st = -1;
            for (int i = 0; i <= dead.Count; i++)
            {
                bool d = i < dead.Count && dead[i];
                if (d && st < 0) st = i * Every; if (!d && st >= 0) { r.Dead.Add(new[] { Math.Max(0, st - 1), i * Every + 0.5 }); st = -1; }
            }
            r.Save(cache);
            return r;
        }

        static double Edges(byte[] b, int W, int H) { int c = 0, n = 0; for (int y = 0; y < H; y += 3) for (int x = 1; x < W; x++) { n++; if (Math.Abs(b[y * W + x] - b[y * W + x - 1]) > 60) c++; } return c / (double)n; }

        void Save(string p)
        {
            var sb = new StringBuilder(); sb.Append(CropX + " " + CropY + " " + CropW + " " + CropH + " " + Tools.F(LogoX0) + " " + Tools.F(LogoX1) + "\n");
            foreach (double[] d in Dead) sb.Append(Tools.F(d[0]) + " " + Tools.F(d[1]) + "\n"); File.WriteAllText(p, sb.ToString());
        }
        static double D(string s) { return double.Parse(s, CultureInfo.InvariantCulture); }
        static Scan Load(string p)
        {
            string[] l = File.ReadAllLines(p), a = l[0].Split(' ');
            var r = new Scan { CropX = int.Parse(a[0]), CropY = int.Parse(a[1]), CropW = int.Parse(a[2]), CropH = int.Parse(a[3]), LogoX0 = D(a[4]), LogoX1 = D(a[5]) };
            for (int i = 1; i < l.Length; i++) { string[] q = l[i].Split(' '); if (q.Length == 2) r.Dead.Add(new[] { D(q[0]), D(q[1]) }); }
            return r;
        }
    }
}
