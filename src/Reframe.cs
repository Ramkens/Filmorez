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

        static double Clamp(double v, double a, double b) { return v < a ? a : v > b ? b : v; }

        /// <summary>null - кадр уже нужной пропорции, достаточно масштабировать.</summary>
        public static Result Analyze(string src, MediaInfo mi, double start, double len, Settings s, string cmdFile)
        {
            int outW = s.Width, outH = s.Height, fps = s.Fps;
            double ar = (double)outW / outH, sw = mi.Width, sh = mi.Height;
            double maxH = sw / sh >= ar ? sh : sw / ar, maxW = maxH * ar;
            if (maxW >= sw - 2 && maxH >= sh - 2) return null;
            var res = new Result { CmdFile = cmdFile };
            Action<double, double, double> setInit = delegate(double cx, double cy, double z) { int a, b; Rect(cx, cy, z, sw, sh, maxW, maxH, out res.CropW, out res.CropH, out res.ScaleW, out res.ScaleH, out res.InitX, out res.InitY); a = b = 0; };
            if (!s.Track)
            {
                setInit(0.5, 0.5, 1); File.WriteAllText(cmdFile, ""); return res;
            }
            double rate = 3;
            List<Seen> seen = Vision.Analyze(src, mi, start, len, rate);
            int N = seen.Count;
            if (N == 0) { setInit(0.5, 0.5, 1); File.WriteAllText(cmdFile, ""); return res; }

            var cuts = new List<double> { 0 };
            var cl = Scenes.Cuts(src, start, len, 0.15);
            foreach (Seen q in seen)            // темные планы ffmpeg пропускает - добираем по резкой смене картинки
            {
                if (q.Diff < 32) continue;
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
                int nf = 0; foreach (int j in idx) if (seen[j].Faces.Count > 0) nf++;
                Log.W(string.Format(CultureInfo.InvariantCulture, "    план {0:0.0}-{1:0.0}с (лиц в {3} из {4} кадров): {2}", t0, Math.Min(t1, len), mode == "face" ? "говорящий/лицо" : mode == "screen" ? "экран/переписка" : "общий план", nf, idx.Count));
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
            var sb = new StringBuilder(); int lw = 0, lh = 0, lx = -9999, ly = -9999;
            for (int f = 0; f < F; f++)
            {
                int cw, ch, zw, zh, x, y; Rect(X[f], Y[f], Math.Max(1, Z[f]), sw, sh, maxW, maxH, out cw, out ch, out zw, out zh, out x, out y);
                if (f == 0) { res.CropW = cw; res.CropH = ch; res.ScaleW = zw; res.ScaleH = zh; res.InitX = x; res.InitY = y; lw = zw; lh = zh; lx = x; ly = y; continue; }
                var cmd = new List<string>();
                if (zw != lw || zh != lh) { cmd.Add("scale w " + zw); cmd.Add("scale h " + zh); }
                if (x != lx) cmd.Add("crop x " + x);
                if (y != ly) cmd.Add("crop y " + y);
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
            else if (nFace >= 0.25 * n) mode = "face";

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
