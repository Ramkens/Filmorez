using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Filmorez
{
    /// <summary>
    /// "Оператор": для каждого плана выбирает, на что смотреть (говорящий, переписка/экран, иначе - где что-то происходит),
    /// плавно наезжает/отъезжает и двигает кадр с нулевыми рывками. На склейках камера сбрасывается.
    /// </summary>
    public static class Reframe
    {
        public class Result { public int CropW, CropH, InitX, InitY, ScaleW, ScaleH, Shots, Faces, Screens; public string CmdFile; }

        static readonly bool Debug = Environment.GetEnvironmentVariable("FILMOREZ_DEBUG") != null;
        static double Clamp(double v, double a, double b) { return v < a ? a : v > b ? b : v; }

        /// <summary>null - кадр уже нужной пропорции, достаточно масштабировать.</summary>
        public static Result Analyze(string src, MediaInfo mi, double start, double len, Settings s, string cmdFile, List<Seg> segs)
        {
            int outW = s.Width, outH = s.Height, fps = s.Fps;
            double ar = (double)outW / outH, sw = mi.Width, sh = mi.Height;
            double maxH = sw / sh >= ar ? sh : sw / ar, maxW = maxH * ar;
            if (maxW >= sw - 2 && maxH >= sh - 2) return null;
            var res = new Result { CmdFile = cmdFile };
            Action<double, double, double> setInit = delegate(double cx, double cy, double z) { Rect(cx, cy, z, sw, sh, maxW, maxH, out res.CropW, out res.CropH, out res.ScaleW, out res.ScaleH, out res.InitX, out res.InitY); };
            if (!s.Track)
            {
                setInit(0.5, 0.5, 1); File.WriteAllText(cmdFile, ""); return res;
            }
            double rate = 2.5;
            string[] hw = Tools.Hw(s, src);
            Func<double, bool> need = null;
            if (segs != null) need = delegate(double t) { foreach (Seg g in segs) if (t + start > g.A - 0.45 && t + start < g.B + 0.45) return true; return false; };
            List<Seen> seen = Vision.Analyze(src, mi, start, len, rate, need, hw);
            int N = seen.Count;
            if (N == 0) { setInit(0.5, 0.5, 1); File.WriteAllText(cmdFile, ""); return res; }

            var cuts = new List<double> { 0 };
            var cl = Scenes.Cuts(src, start, len, 0.15, mi.Pre, hw);
            foreach (Seen q in seen)            // темные планы ffmpeg пропускает - добираем по резкой смене картинки
            {
                if (q.Diff < 40) continue;
                bool near = false; foreach (double c in cl) if (Math.Abs(c - (q.T - 0.1)) < 0.5) near = true;
                if (!near) cl.Add(Math.Max(0, q.T - 0.1));
            }
            cl.Sort();
            foreach (double c in cl) if (c - cuts[cuts.Count - 1] > 0.5 && c < len - 0.3) cuts.Add(c);
            cuts.Add(len + 1);
            res.Shots = cuts.Count - 1;

            int F = (int)Math.Floor(len * fps);
            var X = new double[F]; var Y = new double[F]; var Z = new double[F];
            for (int k = 0; k + 1 < cuts.Count; k++)
            {
                double t0 = cuts[k], t1 = cuts[k + 1];
                var idx = new List<int>();
                for (int j = 0; j < N; j++) if (seen[j].T >= t0 - 1e-6 && seen[j].T < t1) idx.Add(j);
                int f0 = (int)Math.Ceiling(t0 * fps - 1e-6), f1 = Math.Min(F, (int)Math.Ceiling(t1 * fps - 1e-6));
                if (f1 <= f0) continue;
                double[] tx, ty, tz, tt; string mode;
                Targets(seen, idx, t0, s, sw, sh, maxW, maxH, ar, out tt, out tx, out ty, out tz, out mode);
                if (mode == "screen") res.Screens++; else if (mode == "face") res.Faces++;
                Steady(tx, ty, tz, mode);
                Avoid(tx, tz, mi, sw, maxW);
                if (Debug) Log.W(string.Format(CultureInfo.InvariantCulture, "    план {0:0.0}-{1:0.0} {2} лиц {3}/{4} x={5:0.00} z={6:0.00}", start + t0, start + Math.Min(t1, len), mode, idx.FindAll(delegate(int q) { return seen[q].Faces.Count > 0; }).Count, idx.Count, tx[0], tz[0]));
                // дискретные цели -> каждый кадр: линейная интерполяция, мёртвая зона, два каскадных сглаживания
                double holdX = 0, holdY = 0, holdZ = 1, ax = 0, ay = 0, az = 1, bx = 0, by = 0, bz = 1;
                for (int f = f0; f < f1; f++)
                {
                    double t = f / (double)fps, ix, iy, iz;
                    Interp(tt, tx, ty, tz, t, out ix, out iy, out iz);
                    if (f == f0) { holdX = ax = bx = ix; holdY = ay = by = iy; holdZ = az = bz = iz; }
                    if (Math.Abs(ix - holdX) > 0.012) holdX = ix;
                    if (Math.Abs(iy - holdY) > 0.012) holdY = iy;
                    if (Math.Abs(iz - holdZ) > 0.04) holdZ = iz;
                    double kp = 1 - Math.Exp(-1.0 / (fps * 0.45)), kz = 1 - Math.Exp(-1.0 / (fps * 0.8));
                    ax += (holdX - ax) * kp; bx += (ax - bx) * kp;
                    ay += (holdY - ay) * kp; by += (ay - by) * kp;
                    az += (holdZ - az) * kz; bz += (az - bz) * kz;
                    X[f] = bx; Y[f] = by; Z[f] = bz;
                }
            }
            if (segs != null)       // кадры ролика: только оставленные куски, время - по ролику
            {
                var keep = new List<int>();
                foreach (Seg g in segs) { int a = (int)Math.Round((g.A - start) * fps), b = (int)Math.Round((g.B - start) * fps); for (int f = a; f < b; f++) keep.Add(Math.Max(0, Math.Min(F - 1, f))); }
                var X2 = new double[keep.Count]; var Y2 = new double[keep.Count]; var Z2 = new double[keep.Count];
                for (int i = 0; i < keep.Count; i++) { X2[i] = X[keep[i]]; Y2[i] = Y[keep[i]]; Z2[i] = Z[keep[i]]; }
                X = X2; Y = Y2; Z = Z2; F = keep.Count;
            }
            var sb = new StringBuilder(); int lw = 0, lh = 0, lx = -9999, ly = -9999;
            for (int f = 0; f < F; f++)
            {
                int cw, ch, zw, zh, x, y; Rect(X[f], Y[f], Math.Max(1, Z[f]), sw, sh, maxW, maxH, out cw, out ch, out zw, out zh, out x, out y);
                if (f == 0) { res.CropW = cw; res.CropH = ch; res.ScaleW = zw; res.ScaleH = zh; res.InitX = x; res.InitY = y; lw = zw; lh = zh; lx = x; ly = y; continue; }
                var cmd = new List<string>();
                if (zw != lw || zh != lh) { cmd.Add("scale@cam w " + zw); cmd.Add("scale@cam h " + zh); }
                if (x != lx) cmd.Add("crop@cam x " + x);
                if (y != ly) cmd.Add("crop@cam y " + y);
                if (cmd.Count > 0) sb.Append(Tools.F(f / (double)fps) + " " + string.Join(", ", cmd.ToArray()) + ";\n");
                lw = zw; lh = zh; lx = x; ly = y;
            }
            File.WriteAllText(cmdFile, sb.ToString());
            return res;
        }

        // Зум = увеличиваем весь кадр в z раз и вырезаем окно фиксированного размера (maxW x maxH).
        static void Rect(double cx, double cy, double z, double sw, double sh, double maxW, double maxH, out int cw, out int ch, out int zw, out int zh, out int x, out int y)
        {
            z = Clamp(z, 1, 4);
            zw = (int)Math.Round(sw * z / 2) * 2; zh = (int)Math.Round(sh * z / 2) * 2;
            cw = Math.Min(zw, (int)Math.Round(maxW / 2) * 2); ch = Math.Min(zh, (int)Math.Round(maxH / 2) * 2);
            x = (int)Math.Round(Clamp(cx * zw - cw / 2.0, 0, zw - cw)); y = (int)Math.Round(Clamp(cy * zh - ch / 2.0, 0, zh - ch));
        }

        // Как в референсе: внутри плана камера стоит. Двигаем её, только если герой действительно уходит из кадра.
        static void Steady(double[] tx, double[] ty, double[] tz, string mode)
        {
            double sx = Med(tx, .9) - Med(tx, .1), mx = Med(tx, .5), my = Med(ty, .5), mz = Med(tz, .5);
            bool hold = sx < 0.13 || mode == "wide";
            for (int i = 0; i < tx.Length; i++) { ty[i] = my; tz[i] = mz; if (hold) tx[i] = mode == "wide" ? 0.5 + (mx - 0.5) * 0.7 : mx; }
        }
        static double Med(double[] v, double p) { var a = (double[])v.Clone(); Array.Sort(a); return a[(int)Math.Round((a.Length - 1) * p)]; }

        // Логотип канала в углу держим за кадром, пока это возможно без потери героя.
        static void Avoid(double[] tx, double[] tz, MediaInfo mi, double sw, double maxW)
        {
            if (mi.LogoX0 < 0) return;
            for (int i = 0; i < tx.Length; i++)
            {
                double half = maxW / sw / Math.Max(1, tz[i]) / 2;
                if (mi.LogoX0 > 0.5) { double lim = mi.LogoX0 - half; if (tx[i] > lim && tx[i] - lim < half * 0.3) tx[i] = lim; }
                else { double lim = mi.LogoX1 + half; if (tx[i] < lim && lim - tx[i] < half * 0.3) tx[i] = lim; }
            }
        }

        static void Interp(double[] tt, double[] tx, double[] ty, double[] tz, double t, out double x, out double y, out double z)
        {
            int n = tt.Length;
            if (t <= tt[0]) { x = tx[0]; y = ty[0]; z = tz[0]; return; }
            if (t >= tt[n - 1]) { x = tx[n - 1]; y = ty[n - 1]; z = tz[n - 1]; return; }
            int i = 0; while (i + 2 < n && tt[i + 1] < t) i++;
            double a = (t - tt[i]) / Math.Max(1e-6, tt[i + 1] - tt[i]);
            x = tx[i] + (tx[i + 1] - tx[i]) * a; y = ty[i] + (ty[i + 1] - ty[i]) * a; z = tz[i] + (tz[i + 1] - tz[i]) * a;
        }

        // Цель камеры (центр, зум) на каждый кадр анализа внутри плана.
        static void Targets(List<Seen> seen, List<int> idx, double t0, Settings s, double sw, double sh, double maxW, double maxH, double ar,
            out double[] tt, out double[] tx, out double[] ty, out double[] tz, out string mode)
        {
            int n = idx.Count;
            if (n == 0) { tt = new[] { t0 }; tx = new[] { 0.5 }; ty = new[] { 0.5 }; tz = new[] { 1.0 }; mode = "wide"; return; }
            tt = new double[n]; tx = new double[n]; ty = new double[n]; tz = new double[n];
            int nScreen = 0, nFace = 0;
            foreach (int j in idx) { if (seen[j].HasScreen) nScreen++; if (seen[j].Faces.Count > 0) nFace++; }
            double maxZ = s.ZoomMax;
            mode = "wide";
            if (nScreen >= 0.5 * n && nScreen >= nFace * 0.8) mode = "screen";
            else if (nFace >= 1 && nFace >= 0.12 * n) mode = "face";

            for (int i = 0; i < n; i++) tt[i] = seen[idx[i]].T;
            var ok = new bool[n];
            if (mode == "screen")
            {
                for (int i = 0; i < n; i++)
                {
                    Seen q = seen[idx[i]]; if (!q.HasScreen) continue;
                    Box b = q.Screen;
                    double needH = b.H * sh * 1.35, needW = b.W * sw * 1.25;
                    tz[i] = Clamp(Math.Min(maxH / needH, maxW / needW), 1, Math.Max(maxZ, 2.2));
                    tx[i] = b.CX; ty[i] = b.CY; ok[i] = true;
                }
            }
            else if (mode == "face")
            {
                int bins = 10, cur = -1;
                for (int i = 0; i < n; i++)
                {
                    var score = new double[bins];
                    for (int j = Math.Max(0, i - 3); j <= Math.Min(n - 1, i + 3); j++)
                        foreach (Box b in seen[idx[j]].Faces) score[Math.Min(bins - 1, (int)(b.CX * bins))] += b.Mouth + 8 * b.H;
                    int best = 0; for (int k = 1; k < bins; k++) if (score[k] > score[best]) best = k;
                    if (cur < 0 || score[best] > score[cur] * 1.35 + 0.01) cur = best;
                    Box? pick = null; double bd = 9;
                    foreach (Box b in seen[idx[i]].Faces)
                    {
                        double d = Math.Abs(b.CX - (cur + 0.5) / bins);
                        if (Math.Min(bins - 1, (int)(b.CX * bins)) == cur && d < bd) { bd = d; pick = b; }
                    }
                    if (pick == null) continue;
                    Box f = pick.Value;
                    double chNeed = f.H * sh / Math.Max(0.12, s.FaceSize);
                    double z = Clamp(maxH / chNeed, 1, maxZ);
                    double cwF = maxW / z / sw, chF = maxH / z / sh, u = Clamp(Clamp(f.CX, 0.38, 0.62) - 0.12 * f.Gaze, 0.28, 0.72);   // воздух по ходу взгляда: лицо смещено против направления взгляда
                    tx[i] = f.CX + (0.5 - u) * cwF; ty[i] = f.CY + 0.10 * chF; tz[i] = z; ok[i] = true;
                }
            }
            if (mode != "wide") { int cnt = 0; foreach (bool b in ok) if (b) cnt++; if (cnt == 0) mode = "wide"; }
            if (mode == "wide")
                for (int i = 0; i < n; i++) { tx[i] = seen[idx[i]].SalX; ty[i] = seen[idx[i]].SalY; tz[i] = 1.0; ok[i] = true; }
            else
            {   // дыры (лицо не нашли в отдельных кадрах) заполняем соседями
                int first = -1; for (int i = 0; i < n; i++) if (ok[i]) { first = i; break; }
                int lastOk = first;
                for (int i = 0; i < n; i++)
                {
                    if (ok[i]) { lastOk = i; continue; }
                    int nxt = -1; for (int j = i + 1; j < n; j++) if (ok[j]) { nxt = j; break; }
                    int p = lastOk >= 0 && ok[lastOk] && lastOk < i ? lastOk : -1;
                    int srcI = p >= 0 && (nxt < 0 || i - p <= nxt - i) ? p : nxt >= 0 ? nxt : first;
                    tx[i] = tx[srcI]; ty[i] = ty[srcI]; tz[i] = tz[srcI];
                }
            }
            // "живость": медленный наезд внутри плана
            for (int i = 0; i < n; i++)
                if (mode != "screen") tz[i] = Clamp(tz[i] * (1 + s.PunchIn * Math.Min(1, (tt[i] - t0) / 6.0)), 1, maxZ * 1.1);
        }
    }
}
