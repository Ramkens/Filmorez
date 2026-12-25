using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Filmorez
{
    public class Clip
    {
        public double Start, End, Score;
        public string Why = "";
        public double Length { get { return End - Start; } }
    }

    /// <summary>Громкость фильма по 0.1 с и подбор лучших кусков.</summary>
    public class Loud
    {
        public const double Step = 0.1;
        public float[] R;
        public bool[] Act;          // есть звук/речь
        public List<double[]> Quiet = new List<double[]>();   // паузы [от, до] длиннее 0.35 с
        public double Dur { get { return R.Length * Step; } }

        public static Loud Analyze(string file, Action<double> progress, double total)
        {
            var rms = new List<float>();
            double acc = 0; int cnt = 0; byte lo = 0; bool haveLo = false;
            Tools.Stream(new[] { "-v", "error", "-nostdin", "-i", file, "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "8000", "-f", "s16le", "-" },
                delegate(byte[] b, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        if (!haveLo) { lo = b[i]; haveLo = true; continue; }
                        double v = (short)(lo | (b[i] << 8)); haveLo = false;
                        acc += v * v;
                        if (++cnt == 800) { rms.Add((float)Math.Sqrt(acc / cnt)); acc = 0; cnt = 0; if (progress != null && rms.Count % 600 == 0) progress(rms.Count * Step / total); }
                    }
                });
            var l = new Loud { R = rms.ToArray() };
            if (l.R.Length < 50) throw new Exception("В файле нет звука или он слишком короткий");
            var s = (float[])l.R.Clone(); Array.Sort(s);
            double floor = s[(int)(s.Length * 0.20)], p85 = s[(int)(s.Length * 0.85)];
            double thr = floor + 0.25 * Math.Max(0, p85 - floor);
            l.Act = new bool[l.R.Length];
            for (int i = 0; i < l.R.Length; i++) l.Act[i] = l.R[i] > thr;
            // дырки до 0.2 с - не пауза
            for (int i = 1; i < l.Act.Length - 2; i++)
                if (!l.Act[i] && l.Act[i - 1] && (l.Act[i + 1] || (!l.Act[i + 1] && l.Act[i + 2]))) { l.Act[i] = true; if (!l.Act[i + 1] && l.Act[i + 2]) l.Act[i + 1] = true; }
            int run = -1;
            for (int i = 0; i <= l.Act.Length; i++)
            {
                bool quiet = i < l.Act.Length && !l.Act[i];
                if (quiet && run < 0) run = i;
                if (!quiet && run >= 0) { if ((i - run) * Step >= 0.35) l.Quiet.Add(new[] { run * Step, i * Step }); run = -1; }
            }
            return l;
        }

        /// <summary>Подбор кусков: auto/dialog/loud - лучшие окна, all - весь фильм подряд.</summary>
        public List<Clip> Plan(Settings s)
        {
            bool auto = s.ClipSeconds <= 0;
            double L = auto ? s.TargetSeconds : s.ClipSeconds, dur = Dur;
            double skipS = Math.Min(s.SkipStart, dur * 0.05), skipE = Math.Min(s.SkipEnd, dur * 0.08);
            if (dur < L + 20) { L = Math.Max(10, dur - 1); skipS = 0; skipE = 0; }
            var res = new List<Clip>();
            if (s.Mode == "all")
            {
                double t = skipS;
                while (t + L * 0.5 < dur - skipE)
                {
                    double e = Math.Min(t + L, dur - skipE);
                    res.Add(new Clip { Start = t, End = e, Why = "часть" });
                    t = e;
                }
                SnapAll(res, s);
                return res;
            }
            int w = (int)(L / Step), n = R.Length;
            var pa = new double[n + 1]; var pr = new double[n + 1]; var pq = new double[n + 1];
            var sorted = (float[])R.Clone(); Array.Sort(sorted);
            double p95 = Math.Max(1, sorted[(int)(n * 0.95)]);
            for (int i = 0; i < n; i++)
            {
                double x = Math.Min(1.0, R[i] / p95);
                pa[i + 1] = pa[i] + (Act[i] ? 1 : 0); pr[i + 1] = pr[i] + x; pq[i + 1] = pq[i] + x * x;
            }
            var cand = new List<Clip>();
            for (double t = skipS; t + L <= dur - skipE; t += 2)
            {
                int a = (int)(t / Step), b = Math.Min(n, a + w);
                double ratio = (pa[b] - pa[a]) / (b - a), mean = (pr[b] - pr[a]) / (b - a);
                double sd = Math.Sqrt(Math.Max(0, (pq[b] - pq[a]) / (b - a) - mean * mean));
                double score = s.Mode == "dialog" ? ratio : s.Mode == "loud" ? mean + sd : 0.6 * ratio + 0.3 * mean + 0.2 * sd;
                cand.Add(new Clip { Start = t, End = t + L, Score = score, Why = string.Format(CultureInfo.InvariantCulture, "речь {0:0}%, громкость {1:0.00}", ratio * 100, mean) });
            }
            cand.Sort(delegate(Clip x, Clip y) { return y.Score.CompareTo(x.Score); });
            foreach (Clip c in cand)
            {
                if (res.Count >= (s.Clips > 0 ? s.Clips : (int)Math.Max(1, Math.Min(24, Math.Round(dur / 270))))) break;
                bool ok = true;
                foreach (Clip p in res) if (Math.Abs(p.Start - c.Start) < L) ok = false;
                if (ok) res.Add(c);
            }
            res.Sort(delegate(Clip x, Clip y) { return x.Start.CompareTo(y.Start); });
            if (auto)
                for (int i = 0; i < res.Count; i++)
                {
                    double limit = i + 1 < res.Count ? res[i + 1].Start - 2 : dur - skipE;
                    res[i].End = Math.Min(BestEnd(res[i].Start), limit);
                    if (res[i].End < res[i].Start + 40) res[i].End = Math.Min(res[i].Start + 60, dur);
                }
            SnapAll(res, s);
            return res;
        }

        float[] _sorted;
        public double Pct(double p) { if (_sorted == null) { _sorted = (float[])R.Clone(); Array.Sort(_sorted); } return _sorted[(int)Math.Min(_sorted.Length - 1, p * _sorted.Length)]; }

        /// <summary>Самый громкий момент в отрезке, если он громче порога; иначе -1.</summary>
        public double Peak(double a, double b, double thr)
        {
            int best = -1; for (int i = Math.Max(0, (int)(a / Step)); i < Math.Min(R.Length, (int)(b / Step)); i++) if (R[i] > thr && (best < 0 || R[i] > R[best])) best = i;
            return best < 0 ? -1 : best * Step;
        }

        /// <summary>0 - обычная речь, 1 - сплошная музыка: в речи громкость проваливается между словами, в музыке почти нет.</summary>
        public double Music(double a, double b)
        {
            int i0 = Math.Max(0, (int)(a / Step)), i1 = Math.Min(R.Length, (int)(b / Step)), n = 0; double s = 0; var w = new float[30];
            for (int i = i0; i + 30 <= i1; i += 30) { Array.Copy(R, i, w, 0, 30); Array.Sort(w); double r = w[4] / Math.Max(1.0, w[24]); s += Math.Max(0, Math.Min(1, (r - 0.25) / 0.35)); n++; }
            return n == 0 ? 0 : s / n;
        }

        public double Dynamics(double a, double b)
        {
            int i0 = Math.Max(0, (int)(a / Step)), i1 = Math.Min(R.Length, (int)(b / Step)); double p = Math.Max(1, Pct(0.95)); int n = 0; for (int i = i0; i < i1; i++) if (R[i] > p) n++;
            return Math.Min(1, n / (double)Math.Max(1, i1 - i0) / 0.10);
        }

        double Ratio(double a, double b)
        {
            int i0 = Math.Max(0, (int)(a / Step)), i1 = Math.Min(Act.Length, (int)(b / Step)); if (i1 <= i0) return 0;
            int n = 0; for (int i = i0; i < i1; i++) if (Act[i]) n++;
            return n / (double)(i1 - i0);
        }

        /// <summary>Конец ролика по смыслу: пауза, после которой действие стихает (конец сцены), в пределах 1-3 минут от начала.</summary>
        double BestEnd(double start)
        {
            double bestE = -1, bestS = -1e9;
            foreach (double[] q in Quiet)
            {
                if (q[1] - q[0] < 0.7) continue;
                double e = q[0] + 0.3;
                if (e < start + 60 || e > start + 180) continue;
                double sc = (Ratio(e - 15, e) - Ratio(e, e + 15)) - 0.003 * Math.Abs(e - start - 120);
                if (sc > bestS) { bestS = sc; bestE = e; }
            }
            return bestE > 0 ? bestE : SnapEnd(Math.Min(Dur, start + 120), 8);
        }

        void SnapAll(List<Clip> clips, Settings s)
        {
            if (!s.SnapToPauses) return;
            foreach (Clip c in clips) { c.Start = SnapStart(c.Start, 6); c.End = Math.Max(c.Start + 5, SnapEnd(c.End, 6)); }
        }

        public double SnapStart(double t, double range)
        {
            double best = t, bd = range;
            foreach (double[] q in Quiet) { double d = Math.Abs(q[1] - t); if (d < bd) { bd = d; best = Math.Max(0, q[1] - 0.25); } }
            return best;
        }

        public double SnapEnd(double t, double range)
        {
            double best = t, bd = range;
            foreach (double[] q in Quiet) { double d = Math.Abs(q[0] - t); if (d < bd) { bd = d; best = Math.Min(Dur, q[0] + 0.3); } }
            return best;
        }
    }

    public static class Scenes
    {
        /// <summary>Склейки кадра внутри окна (секунды от начала окна).</summary>
        public static List<double> Cuts(string file, double start, double len, double thr, string pre = "", string[] hw = null)
        {
            string err;
            var a = new List<string> { "-hide_banner", "-nostdin", "-threads", Guard.Threads.ToString() }; if (hw != null) a.AddRange(hw);
            a.AddRange(new[] { "-ss", Tools.F(Math.Max(0, start)), "-t", Tools.F(len), "-i", file, "-an",
                "-vf", pre + "scale=160:-2,select='gt(scene," + Tools.F(thr) + ")',showinfo", "-f", "null", "-" });
            Tools.Run(Tools.Ffmpeg, a, null, out err, null);
            var res = new List<double>();
            foreach (Match m in Regex.Matches(err, @"pts_time:(\d+(?:\.\d+)?)")) res.Add(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            return res;
        }

        /// <summary>Сдвигает границу на ближайшую склейку в пределах range секунд.</summary>
        public static double Snap(string file, double t, double range)
        {
            double a = Math.Max(0, t - range);
            double best = t, bd = range;
            foreach (double c in Cuts(file, a, range * 2, 0.30)) { double d = Math.Abs(a + c - t); if (d < bd) { bd = d; best = a + c; } }
            return best;
        }
    }
}
