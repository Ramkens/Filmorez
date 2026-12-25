using System;
using System.Collections.Generic;
using System.IO;

namespace Filmorez
{
    public struct Box
    {
        public double X, Y, W, H;       // доли исходного кадра 0..1
        public double Mouth;            // движение в зоне рта (признак говорящего)
        public double Gaze;             // куда повёрнута голова: -1 влево .. +1 вправо (в кадре)
        public double CX { get { return X + W / 2; } }
        public double CY { get { return Y + H / 2; } }
    }

    public class Seen
    {
        public double T, Diff;
        public List<Box> Faces = new List<Box>();
        public bool HasScreen; public Box Screen;
        public double SalX = 0.5, SalY = 0.5;       // запасной центр интереса: движение + детали
    }

    /// <summary>Что в кадре: лица (YuNet, точки лица -> взгляд и рот), экраны/переписки, запасной центр интереса.</summary>
    public static class Vision
    {
        static OnnxLite _net;

        public static void LoadModels()
        {
            _net = OnnxLite.Load(Path.Combine(Path.Combine(Tools.AppDir, "data"), "face_detection_yunet_2023mar.onnx"));
        }

        public static List<Seen> Analyze(string src, MediaInfo mi, double start, double len, double rate, Func<double, bool> need, string[] hw)
        {
            if (_net == null) LoadModels();
            int aw = 320, ah = Math.Max(96, (int)Math.Round(aw * (double)mi.Height / mi.Width / 32.0) * 32), fs = aw * ah * 3;
            var frames = new List<byte[]>();
            byte[] cur = new byte[fs]; int fill = 0;
            var args = new List<string> { "-v", "error", "-nostdin", "-threads", Guard.Threads.ToString() }; args.AddRange(hw);
            args.AddRange(new[] { "-ss", Tools.F(start), "-t", Tools.F(len), "-i", src, "-an", "-vf", mi.Pre + "fps=" + Tools.F(rate) + ",scale=" + aw + ":" + ah + ":flags=area,format=bgr24", "-f", "rawvideo", "-pix_fmt", "bgr24", "-" });
            int seenN = 0;
            Tools.Stream(args,
                delegate(byte[] b, int n)
                {
                    int off = 0;
                    while (off < n)
                    {
                        int take = Math.Min(fs - fill, n - off);
                        Buffer.BlockCopy(b, off, cur, fill, take); fill += take; off += take;
                        if (fill == fs) { frames.Add(need == null || need(seenN / rate) ? (byte[])cur.Clone() : null); seenN++; fill = 0; }
                    }
                });
            var gray = new byte[frames.Count][];
            for (int i = 0; i < frames.Count; i++) gray[i] = frames[i] == null ? null : Gray(frames[i], aw * ah);
            var res = new Seen[frames.Count];
            System.Threading.Tasks.Parallel.For(0, frames.Count, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Guard.Threads },
                delegate(int i)
                {
                    if (frames[i] == null) return;
                    res[i] = One(frames[i], gray[i], i > 0 ? gray[i - 1] : null, aw, ah, i / rate);
                    frames[i] = null; if (Tools.Cancel.Requested) throw new OperationCanceledException();
                });
            var outp = new List<Seen>(); foreach (Seen q in res) if (q != null) outp.Add(q);
            return outp;
        }

        static byte[] Gray(byte[] bgr, int n) { var g = new byte[n]; for (int i = 0; i < n; i++) g[i] = (byte)((bgr[i * 3] * 29 + bgr[i * 3 + 1] * 150 + bgr[i * 3 + 2] * 77) >> 8); return g; }

        static Seen One(byte[] bgr, byte[] g, byte[] prev, int w, int h, double t)
        {
            var s = new Seen { T = t };
            if (prev != null) { long d = 0; int n = 0; for (int i = 0; i < g.Length; i += 7) { d += Math.Abs(g[i] - prev[i]); n++; } s.Diff = (double)d / n; }
            // CHW float 0..255 (BGR), как ждёт YuNet
            var inp = new Tensor(new[] { 1, 3, h, w });
            int plane = w * h;
            for (int i = 0; i < plane; i++) { inp.D[i] = bgr[i * 3]; inp.D[plane + i] = bgr[i * 3 + 1]; inp.D[2 * plane + i] = bgr[i * 3 + 2]; }
            Dictionary<string, Tensor> o = _net.Run(inp);
            var dets = new List<double[]>();
            foreach (int stride in new[] { 8, 16, 32 })
            {
                Tensor cls = o["cls_" + stride], obj = o["obj_" + stride], bb = o["bbox_" + stride], kp = o["kps_" + stride];
                int cols = w / stride, rows = h / stride;
                for (int r = 0; r < rows; r++)
                    for (int c = 0; c < cols; c++)
                    {
                        int idx = r * cols + c;
                        double cs = Math.Max(0, Math.Min(1, cls.D[idx])), os = Math.Max(0, Math.Min(1, obj.D[idx])), sc = Math.Sqrt(cs * os);
                        if (sc < 0.6) continue;
                        double cx = (c + bb.D[idx * 4]) * stride, cy = (r + bb.D[idx * 4 + 1]) * stride, bw = Math.Exp(bb.D[idx * 4 + 2]) * stride, bh = Math.Exp(bb.D[idx * 4 + 3]) * stride;
                        var d = new double[15]; d[0] = cx - bw / 2; d[1] = cy - bh / 2; d[2] = bw; d[3] = bh; d[4] = sc;
                        for (int k = 0; k < 5; k++) { d[5 + k * 2] = (kp.D[idx * 10 + k * 2] + c) * stride; d[6 + k * 2] = (kp.D[idx * 10 + k * 2 + 1] + r) * stride; }
                        dets.Add(d);
                    }
            }
            dets.Sort(delegate(double[] a, double[] b) { return b[4].CompareTo(a[4]); });
            var keep = new List<double[]>();
            foreach (double[] d in dets)
            {
                bool dup = false;
                foreach (double[] k in keep)
                {
                    double ix = Math.Max(0, Math.Min(d[0] + d[2], k[0] + k[2]) - Math.Max(d[0], k[0])), iy = Math.Max(0, Math.Min(d[1] + d[3], k[1] + k[3]) - Math.Max(d[1], k[1]));
                    double inter = ix * iy; if (inter / (d[2] * d[3] + k[2] * k[3] - inter) > 0.3) { dup = true; break; }
                }
                if (!dup) keep.Add(d);
            }
            foreach (double[] d in keep)
            {
                if (d[2] < 14 || d[3] < 14) continue;
                double eyeL = d[5], eyeR = d[7], eyeMid = (eyeL + eyeR) / 2, eyeDist = Math.Max(1, Math.Abs(eyeR - eyeL));
                double gaze = Math.Max(-1, Math.Min(1, (d[9] - eyeMid) / eyeDist * 2.2));      // нос смещён относительно глаз -> поворот головы
                double mouth = 0;
                if (prev != null)
                {
                    int mx0 = (int)Math.Min(d[11], d[13]) - 2, mx1 = (int)Math.Max(d[11], d[13]) + 2, my = (int)((d[12] + d[14]) / 2), mh = Math.Max(3, (int)(d[3] * 0.14));
                    long a = 0; int n = 0;
                    for (int y = Math.Max(0, my - mh); y < Math.Min(h, my + mh); y++) for (int x = Math.Max(0, mx0); x < Math.Min(w, mx1); x++) { a += Math.Abs(g[y * w + x] - prev[y * w + x]); n++; }
                    if (n > 0) mouth = (double)a / n;
                }
                s.Faces.Add(new Box { X = Math.Max(0, d[0] / w), Y = Math.Max(0, d[1] / h), W = Math.Min(1, d[2] / w), H = Math.Min(1, d[3] / h), Mouth = mouth, Gaze = gaze });
            }
            Salient(g, prev, w, h, s);
            return s;
        }

        // Экраны (телефон/ноутбук/окно переписки): яркая компактная область с плотными мелкими деталями (текст). Плюс центр движения/деталей.
        static void Salient(byte[] g, byte[] prev, int w, int h, Seen s)
        {
            const int C = 8; int cw = w / C, ch = h / C;
            var bright = new bool[cw * ch]; double sx = 0, sy = 0, sw = 0;
            for (int cy = 0; cy < ch; cy++)
                for (int cx = 0; cx < cw; cx++)
                {
                    long sum = 0, grad = 0, dif = 0;
                    for (int y = cy * C; y < cy * C + C - 1; y++)
                        for (int x = cx * C; x < cx * C + C - 1; x++)
                        {
                            int p = y * w + x; sum += g[p];
                            grad += Math.Abs(g[p + 1] - g[p]) + Math.Abs(g[p + w] - g[p]);
                            if (prev != null) dif += Math.Abs(g[p] - prev[p]);
                        }
                    double mean = sum / (double)(C * C), gr = grad / (double)(C * C), df = dif / (double)(C * C);
                    bright[cy * cw + cx] = mean > 150 && gr > 9 && gr < 60;
                    double wgt = gr * 0.5 + df * 3; sx += (cx + 0.5) * wgt; sy += (cy + 0.5) * wgt; sw += wgt;
                }
            if (sw > 0) { s.SalX = sx / sw / cw; s.SalY = sy / sw / ch; }
            var seen = new bool[cw * ch]; int bestN = 0; int bx0 = 0, by0 = 0, bx1 = 0, by1 = 0;
            for (int i = 0; i < bright.Length; i++)
            {
                if (!bright[i] || seen[i]) continue;
                var q = new Stack<int>(); q.Push(i); seen[i] = true; int n = 0, x0 = cw, y0 = ch, x1 = 0, y1 = 0;
                while (q.Count > 0)
                {
                    int p = q.Pop(); int px = p % cw, py = p / cw; n++;
                    x0 = Math.Min(x0, px); x1 = Math.Max(x1, px); y0 = Math.Min(y0, py); y1 = Math.Max(y1, py);
                    foreach (int d in new[] { -1, 1, -cw, cw })
                    {
                        int np = p + d; if (np < 0 || np >= bright.Length) continue;
                        if ((d == -1 && px == 0) || (d == 1 && px == cw - 1)) continue;
                        if (bright[np] && !seen[np]) { seen[np] = true; q.Push(np); }
                    }
                }
                double area = n / (double)(cw * ch), fillr = n / (double)((x1 - x0 + 1) * (y1 - y0 + 1));
                if (area > 0.025 && area < 0.35 && fillr > 0.55 && n > bestN) { bestN = n; bx0 = x0; by0 = y0; bx1 = x1 + 1; by1 = y1 + 1; }
            }
            if (bestN > 0) { s.HasScreen = true; s.Screen = new Box { X = bx0 / (double)cw, Y = by0 / (double)ch, W = (bx1 - bx0) / (double)cw, H = (by1 - by0) / (double)ch }; }
        }
    }
}
