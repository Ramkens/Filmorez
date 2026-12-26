using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Filmorez
{
    /// <summary>Что и где размыто: прямоугольник (доли кадра) по времени исходника.</summary>
    public class Zone
    {
        public string Kind, Label; public double From, To, Score; public List<double> T = new List<double>(); public List<double[]> B = new List<double[]>();
        public double[] At(double t)
        {
            int n = T.Count; if (t <= T[0]) return B[0]; if (t >= T[n - 1]) return B[n - 1]; int i = 0; while (T[i + 1] < t) i++;
            double k = (t - T[i]) / Math.Max(1e-6, T[i + 1] - T[i]); var r = new double[4]; for (int c = 0; c < 4; c++) r[c] = B[i][c] + (B[i + 1][c] - B[i][c]) * k; return r;
        }
    }

    /// <summary>
    /// Цензор: находит чужую рекламу (по тексту на экране), наркотики, курение, оружие, алкоголь, наготу и готовит маску размытия.
    /// Маска мягкая и движется вместе с предметом.
    /// </summary>
    public static class Censor
    {
        const double Step = 0.5; public const int MW = 160, MH = 90;
        static Ort _det, _rec, _owl, _nude; static string[] _dict; static readonly object Lock = new object();
        public static string OwlFile, NudeFile;

        class Hit { public double[] B; public string Kind, Label; public double S; }
        class Track { public string Kind, Label; public double Sum; public int N; public List<double> T = new List<double>(); public List<double[]> B = new List<double[]>(); public HashSet<int> Shots = new HashSet<int>(); public double Best; }

        // ---------- скачивание тяжёлых моделей ----------
        public static void Prepare(Settings s, string tools)
        {
            OwlFile = NudeFile = null; if (!s.AnyCensor || !Ort.Ready) return;
            if (s.BlurDrugs || s.BlurSmoking || s.BlurWeapons || s.BlurAlcohol) OwlFile = Fetch(tools, "owlvit-b32-int8.onnx", "https://huggingface.co/Xenova/owlvit-base-patch32/resolve/main/onnx/model_quantized.onnx", "поиск запрещённых предметов, ~155 МБ");
            if (s.BlurNude) NudeFile = Fetch(tools, "nudenet-320n.onnx", "https://huggingface.co/deepghs/nudenet_onnx/resolve/main/320n.onnx", "поиск наготы, ~12 МБ");
        }
        static string Fetch(string tools, string name, string url, string what)
        {
            string f = Tools.FindIn(name); if (f != null) return f; Directory.CreateDirectory(tools); f = Path.Combine(tools, name);
            try { Log.W("Скачиваю " + what + " (один раз)..."); Tools.Download(url, f); return f; }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.W("  не скачалось (" + e.Message + "): эта проверка пропущена"); return null; }
        }
        static Ort Data(ref Ort o, string f, params string[] outs) { lock (Lock) { if (o == null) o = new Ort(f, Guard.ModelThreads, outs); return o; } }
        static string InData(string n) { return Path.Combine(Path.Combine(Tools.AppDir, "data"), n); }

        /// <summary>Модели занимают около 0,5 ГБ - после фильма отдаём память.</summary>
        public static void Free() { lock (Lock) { foreach (Ort o in new[] { _det, _rec, _owl, _nude }) if (o != null) o.Dispose(); _det = _rec = _owl = _nude = null; } }

        // ---------- просмотр ролика ----------
        public static List<Zone> Analyze(string film, MediaInfo mi, Cut cut, List<double> shots, Settings s, Action<double> progress)
        {
            var zones = new List<Zone>(); if (!s.AnyCensor || !Ort.Ready) return zones;
            int W = Math.Min(960, mi.Width) / 32 * 32, H = Math.Max(64, (int)Math.Round(W * (double)mi.Height / mi.Width / 32) * 32), fs = W * H * 3, tw = 160, th = Math.Max(16, tw * H / W);
            double t0 = cut.Start, span = cut.End - t0; var tracks = new List<Track>(); var thumbs = new List<KeyValuePair<double, byte[]>>();
            var buf = new byte[fs]; int fill = 0, idx = 0, done = 0; byte[] lastText = null, lastObj = null; List<Hit> textHits = new List<Hit>(), objHits = new List<Hit>(); int total = (int)Math.Max(1, cut.Len / Step);
            var a = new List<string> { "-v", "error", "-nostdin", "-threads", Guard.Threads.ToString() }; a.AddRange(Tools.Hw(s, film));
            a.AddRange(new[] { "-ss", Tools.F(t0), "-t", Tools.F(span), "-i", film, "-an", "-vf", mi.Pre + "fps=" + Tools.F(1 / Step) + ":start_time=0:round=down,scale=" + W + ":" + H + ":flags=area,format=rgb24", "-f", "rawvideo", "-" });
            Tools.Stream(a, delegate(byte[] b, int n)
            {
                int off = 0;
                while (off < n)
                {
                    int k = Math.Min(fs - fill, n - off); Buffer.BlockCopy(b, off, buf, fill, k); fill += k; off += k; if (fill < fs) continue;
                    fill = 0; double t = t0 + idx++ * Step; bool inside = false; foreach (Seg g in cut.Segs) if (t > g.A - Step && t < g.B + Step) inside = true;
                    if (!inside) continue;
                    byte[] th0 = Thumb(buf, W, H, tw, th); int shot = Shot(shots, t); done++;
                    if (s.BlurAds) { if (lastText == null || Differ(lastText, th0) > 0.8) { textHits = Text(buf, W, H, textHits, lastText, th0, tw, th); lastText = th0; } foreach (Hit h in textHits) Add(tracks, h, t, shot, shots); }
                    if (OwlFile != null || NudeFile != null)
                    {   // предметы смотрим раз в секунду и сразу после каждой склейки фильма
                        bool fresh = lastObj == null || Shot(shots, t - Step) != shot || (idx & 1) == 1;
                        if (fresh) { if (lastObj == null || Differ(lastObj, th0) > 0.8) { objHits = Objects(buf, W, H, s); lastObj = th0; } foreach (Hit h in objHits) Add(tracks, h, t, shot, shots); }
                    }
                    thumbs.Add(new KeyValuePair<double, byte[]>(t, th0)); if (progress != null) progress(Math.Min(1, done / (double)total));
                }
            });
            foreach (Track q in tracks)
            {
                double from = q.T[0], to = q.T[q.T.Count - 1]; bool ad = q.Kind == "ad", text = q.Kind == "text";
                if (text)
                {   // надпись стоит на месте, хотя планы сменились: она наклеена поверх фильма, это чужой логотип или плашка
                    if (q.Label.Length < 3 || q.Shots.Count < 2 || (q.Shots.Count < 3 && to - from < 8) || to - from < 3) continue; ad = true;
                }
                double thr = Threshold(q.Kind);
                if (!ad && q.N < 2 && q.Best < thr * 1.8) continue;           // одиночная слабая находка - скорее ошибка
                var z = new Zone { Kind = ad ? "ad" : q.Kind, Label = q.Label, Score = q.Best, T = q.T, B = q.B };
                if (ad)
                {   // реклама и логотип не зависят от планов: одна область на всё время показа
                    var u = Union(q.B); double tall = u[3] - u[1]; Grow(thumbs, from, to, tw, th, u); double px = 0.012, py = Math.Max(0.015, tall * 0.25);
                    z.B = new List<double[]> { new[] { u[0] - px, u[1] - py, u[2] + px, u[3] + py } }; z.T = new List<double> { from }; z.From = from - Step; z.To = to + Step;
                }
                else
                {
                    int sh = Shot(shots, from); z.From = from - 1.05; z.To = to + 1.05; foreach (double c in shots) { if (c <= from + 0.02) z.From = Math.Max(z.From, c); else if (c > to) { z.To = Math.Min(z.To, c); break; } }
                    for (int i = 0; i < z.B.Count; i++) { double[] r = z.B[i]; double w = r[2] - r[0], h = r[3] - r[1]; z.B[i] = new[] { r[0] - w * .12 - .006, r[1] - h * .12 - .01, r[2] + w * .12 + .006, r[3] + h * .12 + .01 }; }
                }
                zones.Add(z);
            }
            return zones;
        }

        static double Threshold(string kind) { return kind == "weapon" ? 0.17 : kind == "smoke" ? 0.13 : kind == "drugs" ? 0.14 : kind == "alcohol" ? 0.3 : kind == "nude" ? 0.35 : 0; }
        static int Shot(List<double> shots, double t) { int i = 0; while (i < shots.Count && shots[i] <= t + 0.02) i++; return i; }
        static double[] Union(List<double[]> v) { var r = (double[])v[0].Clone(); foreach (double[] b in v) { r[0] = Math.Min(r[0], b[0]); r[1] = Math.Min(r[1], b[1]); r[2] = Math.Max(r[2], b[2]); r[3] = Math.Max(r[3], b[3]); } return r; }
        static double Iou(double[] a, double[] b) { double w = Math.Min(a[2], b[2]) - Math.Max(a[0], b[0]), h = Math.Min(a[3], b[3]) - Math.Max(a[1], b[1]); if (w <= 0 || h <= 0) return 0; double i = w * h; return i / ((a[2] - a[0]) * (a[3] - a[1]) + (b[2] - b[0]) * (b[3] - b[1]) - i); }

        static void Add(List<Track> tr, Hit h, double t, int shot, List<double> shots)
        {
            Track best = null; double bi = 0; bool flat = h.Kind == "ad" || h.Kind == "text";
            foreach (Track q in tr)
            {
                double dt = t - q.T[q.T.Count - 1]; if (q.Kind != h.Kind || dt <= 0 || dt > (flat ? 3.1 : 2.1) || (!flat && !q.Shots.Contains(shot))) continue;
                double[] p = q.B[q.B.Count - 1]; double v = Iou(p, h.B);
                if (h.Kind == "text" && (v < 0.6 || !Same(q.Label, h.Label))) continue; if (h.Kind == "ad" && v < 0.15) continue;
                if (!flat && v < 0.05) { double dx = Math.Abs(p[0] + p[2] - h.B[0] - h.B[2]) / 2, dy = Math.Abs(p[1] + p[3] - h.B[1] - h.B[3]) / 2; if (dx > 0.12 || dy > 0.18) continue; v = 0.01; }
                if (v > bi) { bi = v; best = q; }
            }
            if (best == null) { best = new Track { Kind = h.Kind, Label = h.Label }; tr.Add(best); }
            best.T.Add(t); best.B.Add(h.B); best.N++; best.Sum += h.S; best.Shots.Add(shot); if (h.S > best.Best) { best.Best = h.S; best.Label = h.Label; }
        }

        /// <summary>Плашка больше своего текста: растим область, пока вокруг картинка стоит, а остальной кадр меняется.</summary>
        static void Grow(List<KeyValuePair<double, byte[]>> th, double from, double to, int w, int h, double[] u)
        {
            byte[] lo = null, hi = null; int n = 0;
            foreach (var p in th) { if (p.Key < from - 0.01 || p.Key > to + 0.01) continue; n++; if (lo == null) { lo = (byte[])p.Value.Clone(); hi = (byte[])p.Value.Clone(); continue; } for (int i = 0; i < lo.Length; i++) { if (p.Value[i] < lo[i]) lo[i] = p.Value[i]; if (p.Value[i] > hi[i]) hi[i] = p.Value[i]; } }
            if (n < 4) return; int still = 0; for (int i = 0; i < lo.Length; i++) if (hi[i] - lo[i] < 14) still++; if (still > lo.Length * 0.45) return;       // стоит весь кадр: границы плашки не видны
            int x0 = Math.Max(0, (int)(u[0] * w)), y0 = Math.Max(0, (int)(u[1] * h)), x1 = Math.Min(w - 1, (int)(u[2] * w)), y1 = Math.Min(h - 1, (int)(u[3] * h));
            Func<int, int, int, int, bool> flat = delegate(int a, int b, int c, int d) { int k = 0, m = 0; for (int y = b; y <= d; y++) for (int x = a; x <= c; x++) { m++; if (hi[y * w + x] - lo[y * w + x] < 14) k++; } return k > m * 0.8; };
            bool go = true;
            while (go && (x1 - x0) * (y1 - y0) < w * h * 0.4)
            {
                go = false;
                if (x0 > 0 && flat(x0 - 1, y0, x0 - 1, y1)) { x0--; go = true; } if (x1 < w - 1 && flat(x1 + 1, y0, x1 + 1, y1)) { x1++; go = true; }
                if (y0 > 0 && flat(x0, y0 - 1, x1, y0 - 1)) { y0--; go = true; } if (y1 < h - 1 && flat(x0, y1 + 1, x1, y1 + 1)) { y1++; go = true; }
            }
            u[0] = Math.Min(u[0], x0 / (double)w); u[1] = Math.Min(u[1], y0 / (double)h); u[2] = Math.Max(u[2], (x1 + 1) / (double)w); u[3] = Math.Max(u[3], (y1 + 1) / (double)h);
        }

        static byte[] Thumb(byte[] f, int W, int H, int w, int h) { var r = new byte[w * h]; int kx = W / w; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int s = 0, sy = Math.Min(H - 2, y * H / h), sx = x * kx; for (int i = 0; i < kx; i++) { int o = (sy * W + sx + i) * 3; s += f[o] + 2 * f[o + 1] + f[o + 2]; } r[y * w + x] = (byte)(s / (4 * kx)); } return r; }
        static double Differ(byte[] a, byte[] b) { long s = 0; for (int i = 0; i < a.Length; i++) s += Math.Abs(a[i] - b[i]); return s / (double)a.Length; }

        // ---------- текст на экране ----------
        static List<Hit> Text(byte[] f, int W, int H, List<Hit> prev, byte[] was, byte[] now, int tw, int th)
        {
            Ort det = Data(ref _det, InData("text_det.onnx"), "fetch_name_0"); int n = W * H; var x = new float[3 * n];
            for (int i = 0; i < n; i++) { x[i] = (f[i * 3 + 2] / 255f - .485f) / .229f; x[n + i] = (f[i * 3 + 1] / 255f - .456f) / .224f; x[2 * n + i] = (f[i * 3] / 255f - .406f) / .225f; }
            float[] p = det.Run(new Ort.In("x", x, 1, 3, H, W))[0].D; var seen = new bool[n]; var boxes = new List<int[]>(); var st = new Stack<int>();
            for (int i = 0; i < n; i++)
            {
                if (seen[i] || p[i] < 0.25) continue; int x0 = W, y0 = H, x1 = 0, y1 = 0, c = 0; double sum = 0; st.Push(i); seen[i] = true;
                while (st.Count > 0)
                {
                    int q = st.Pop(), qx = q % W, qy = q / W; c++; sum += p[q]; if (qx < x0) x0 = qx; if (qx > x1) x1 = qx; if (qy < y0) y0 = qy; if (qy > y1) y1 = qy;
                    if (qx > 0 && !seen[q - 1] && p[q - 1] >= .25) { seen[q - 1] = true; st.Push(q - 1); } if (qx < W - 1 && !seen[q + 1] && p[q + 1] >= .25) { seen[q + 1] = true; st.Push(q + 1); }
                    if (qy > 0 && !seen[q - W] && p[q - W] >= .25) { seen[q - W] = true; st.Push(q - W); } if (qy < H - 1 && !seen[q + W] && p[q + W] >= .25) { seen[q + W] = true; st.Push(q + W); }
                }
                int bw = x1 - x0 + 1, bh = y1 - y0 + 1; if (c < 24 || bh < 5 || bw < 8 || sum / c < 0.45) continue; int d = (int)Math.Ceiling(bw * (double)bh * 1.4 / (2 * (bw + bh)));
                boxes.Add(new[] { Math.Max(0, x0 - d), Math.Max(0, y0 - d), Math.Min(W - 1, x1 + d), Math.Min(H - 1, y1 + d) });
            }
            boxes.Sort(delegate(int[] a, int[] b) { return ((b[2] - b[0]) * (b[3] - b[1])).CompareTo((a[2] - a[0]) * (a[3] - a[1])); }); if (boxes.Count > 24) boxes.RemoveRange(24, boxes.Count - 24);
            var hits = new List<Hit>();
            foreach (int[] b in boxes)
            {
                double[] r = { b[0] / (double)W, b[1] / (double)H, (b[2] + 1) / (double)W, (b[3] + 1) / (double)H }; string t = null;
                foreach (Hit h in prev) if (Iou(h.B, r) > 0.85 && was != null && Same(was, now, r, tw, th)) { t = h.Label; break; }   // надпись та же - заново не читаем
                if (t == null) t = Read(f, W, H, b); if (t.Length < 2) continue;
                hits.Add(new Hit { B = r, Kind = IsAd(t) ? "ad" : "text", Label = t, S = 1 });
            }
            // соседние строки той же плашки - тоже реклама
            for (bool more = true; more;)
            {
                more = false;
                foreach (Hit h in hits) if (h.Kind == "text") foreach (Hit q in hits) if (q.Kind == "ad")
                { double hh = Math.Max(h.B[3] - h.B[1], q.B[3] - q.B[1]), gy = Math.Max(h.B[1], q.B[1]) - Math.Min(h.B[3], q.B[3]), gx = (Math.Max(h.B[0], q.B[0]) - Math.Min(h.B[2], q.B[2])) * W / H; if (gy < hh * 0.8 && gx < hh * 1.2) { h.Kind = "ad"; more = true; break; } }
            }
            return Merge(hits, W, H);
        }
        static List<Hit> Merge(List<Hit> v, int W, int H)
        {
            for (int i = 0; i < v.Count; i++) for (int j = i + 1; j < v.Count; j++)
            {
                if (v[i].Kind != "ad" || v[j].Kind != "ad") continue; double[] a = v[i].B, b = v[j].B; double hh = Math.Max(a[3] - a[1], b[3] - b[1]);
                if (Math.Max(a[1], b[1]) - Math.Min(a[3], b[3]) > hh || (Math.Max(a[0], b[0]) - Math.Min(a[2], b[2])) * W / H > hh * 1.3) continue;
                v[i] = new Hit { Kind = "ad", S = 1, Label = v[i].Label + " " + v[j].Label, B = Union(new List<double[]> { a, b }) }; v.RemoveAt(j); j = i;
            }
            return v;
        }
        static bool Same(byte[] a, byte[] b, double[] r, int w, int h) { int s = 0, n = 0; for (int y = (int)(r[1] * h); y < Math.Min(h, (int)Math.Ceiling(r[3] * h)); y++) for (int x = (int)(r[0] * w); x < Math.Min(w, (int)Math.Ceiling(r[2] * w)); x++) { s += Math.Abs(a[y * w + x] - b[y * w + x]); n++; } return n > 0 && s / (double)n < 5; }
        static bool Same(string a, string b)
        {
            a = Norm(a); b = Norm(b); if (a == b) return true; int n = a.Length, m = b.Length; if (n == 0 || m == 0) return false; var d = new int[n + 1, m + 1];
            for (int i = 0; i <= n; i++) d[i, 0] = i; for (int j = 0; j <= m; j++) d[0, j] = j;
            for (int i = 1; i <= n; i++) for (int j = 1; j <= m; j++) d[i, j] = Math.Min(Math.Min(d[i - 1, j], d[i, j - 1]) + 1, d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1)); return d[n, m] <= Math.Max(n, m) * 0.34;
        }

        static string Read(byte[] f, int W, int H, int[] b)
        {
            if (_dict == null) _dict = File.ReadAllText(InData("text_rec.txt"), Encoding.UTF8).Split('\n'); Ort rec = Data(ref _rec, InData("text_rec.onnx"), "fetch_name_0");
            int bw = b[2] - b[0] + 1, bh = b[3] - b[1] + 1, h = 48, w = Math.Max(48, Math.Min(960, (int)Math.Round(h * (double)bw / bh / 8) * 8)); var x = new float[3 * h * w];
            for (int y = 0; y < h; y++) for (int i = 0; i < w; i++)
            {
                double sx = b[0] + (i + .5) * bw / w - .5, sy = b[1] + (y + .5) * bh / h - .5; int ix = Math.Max(0, Math.Min(W - 2, (int)Math.Floor(sx))), iy = Math.Max(0, Math.Min(H - 2, (int)Math.Floor(sy))); double fx = Math.Max(0, Math.Min(1, sx - ix)), fy = Math.Max(0, Math.Min(1, sy - iy));
                for (int c = 0; c < 3; c++) { int o = (iy * W + ix) * 3 + 2 - c; double v = (f[o] * (1 - fx) + f[o + 3] * fx) * (1 - fy) + (f[o + W * 3] * (1 - fx) + f[o + W * 3 + 3] * fx) * fy; x[(c * h + y) * w + i] = (float)(v / 127.5 - 1); }
            }
            Tensor r = rec.Run(new Ort.In("x", x, 1, 3, h, w))[0]; int T = r.S[1], C = r.S[2], last = 0; var sb = new StringBuilder(); double conf = 0; int n = 0;
            for (int t = 0; t < T; t++) { int k = 0; for (int c = 1; c < C; c++) if (r.D[t * C + c] > r.D[t * C + k]) k = c; if (k != 0 && k != last) { sb.Append(k == C - 1 ? " " : _dict[k - 1]); conf += r.D[t * C + k]; n++; } last = k; }
            return n == 0 || conf / n < 0.55 ? "" : sb.ToString().Trim();
        }

        // Латинские и русские буквы-двойники сводим к одним, иначе «KA3ИHO» не узнать.
        static string Norm(string s)
        {
            const string from = "ABCEHKMOPTXYЁ", to = "АВСЕНКМОРТХУЕ"; var sb = new StringBuilder(); foreach (char c0 in s.ToUpperInvariant()) { int i = from.IndexOf(c0); char c = i >= 0 ? to[i] : c0; if (char.IsLetterOrDigit(c) || c == ' ') sb.Append(c); } return sb.ToString();
        }
        static readonly string[] Inside = Keys("КАЗИНО KA3ИHO CASINO БУКМЕКЕР ФРИСПИН FREESPIN ДЖЕКПОТ JACKPOT ПРОМОКОД PROMOCODE ПРОМО1 ФРИБЕТ FREEBET РОЗЫГРЫШ ВЫИГРАЙ ВЫИГРЫВАЙ ВЫИГРЫШ 1XBET XBET MELBET MOSTBET МОСТБЕТ МЕЛБЕТ FONBET ФОНБЕТ PARIMATCH ПАРИМАТЧ WINLINE ВИНЛАЙН PINUP VAVADA ВАВАДА OLIMPBET BETBOOM BETCITY MARATHONBET POKERDOM PLAYFORTUNA LEONBET JOYCASINO STAKECOM 1WIN РЕГИСТРИРУЙ РЕГИСТРАЦИ СКАЧАЙ ПОДПИШИ ПОДПИСЫВАЙ TELEGRAM ТЕЛЕГРАМ БОНУСЫ БОНУСДО РЕКЛАМА ПЕРЕХОДИПО ССЫЛКАВ СТАВКИНА ДЕЛАЙСТАВК СДЕЛАЙСТАВК ДЕПОЗИТ КЭШБЕК КЕШБЭК ЗАРАБАТЫВАЙ");
        static readonly string[] Whole = Keys("BET СТАВКИ СЛОТЫ SLOTS БОНУС BONUS ПРИЗ ПРИЗЫ АКЦИЯ СКИДКА СКИДКИ");
        static string[] Keys(string s) { return Array.ConvertAll(s.Split(' '), delegate(string x) { return Norm(x); }); }
        static readonly Regex Link = new Regex(@"(www\.|https?:|t\.me|[a-z0-9\-]{3,}\s?\.\s?(com|ru|kz|net|org|bet|casino|info|club|win|io|tv|me|su|рф)\b|@[a-z0-9_]{4,})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Money = new Regex(@"\b\d{1,3}([ .,]000){1,3}\b|\b\d{2,3}([ .,]\d{3}){2}\b|\b\d{3,}\s?[₽₸$€₴%]");

        public static bool IsAd(string t)
        {
            if (Link.IsMatch(t) || Money.IsMatch(t)) return true; string n = Norm(t), z = n.Replace(" ", "");
            foreach (string k in Inside) if (z.Contains(k)) return true; foreach (string w in n.Split(' ')) if (Array.IndexOf(Whole, w) >= 0) return true; return false;
        }

        // ---------- предметы и нагота ----------
        static readonly long[][] Ids = {
            new long[] { 3496 }, new long[] { 15354 }, new long[] { 8960 },                        // gun, rifle, knife
            new long[] { 18548 },                                                                 // cigarette
            new long[] { 974, 81, 7071 }, new long[] { 3365, 539, 1579, 9674 }, new long[] { 9864, 7232 }, new long[] { 6640 },   // syringe, bag of white powder, marijuana leaf, joint
            new long[] { 5392, 539, 9426 },                                                        // bottle of alcohol
            // на что похоже, но трогать не надо: hand, phone, pen, microphone, cup, robot, face, lamp, tool, book, camera
            new long[] { 2463 }, new long[] { 1951 }, new long[] { 5356 }, new long[] { 24643 }, new long[] { 1937 }, new long[] { 8797 }, new long[] { 1710 }, new long[] { 10725 }, new long[] { 5999 }, new long[] { 1116 }, new long[] { 3934 } };
        static readonly string[] Kinds = { "weapon", "weapon", "weapon", "smoke", "drugs", "drugs", "drugs", "smoke", "alcohol" };
        static readonly string[] Names = { "оружие", "ружьё или автомат", "нож", "сигарета", "шприц", "белый порошок", "конопля", "самокрутка", "алкоголь" };
        static readonly string[] Bare = { null, null, "ягодицы", "грудь", "гениталии", null, "нагота", null, null, null, null, null, null, null, "гениталии", null, null, null };

        static List<Hit> Objects(byte[] f, int W, int H, Settings s)
        {
            var hits = new List<Hit>();
            if (OwlFile != null)
            {
                const int L = 11, S = 768; int Q = Ids.Length; var ids = new long[Q * L]; var am = new long[Q * L];
                for (int i = 0; i < Q; i++) { var e = new List<long> { 49406, 320, 1125, 539, 320 }; e.AddRange(Ids[i]); e.Add(49407); for (int k = 0; k < e.Count; k++) { ids[i * L + k] = e[k]; am[i * L + k] = 1; } }
                float[] x = Chw(f, W, H, S, S, S, S, new[] { .48145466f, .4578275f, .40821073f }, new[] { .26862954f, .26130258f, .27577711f });
                Tensor[] r = Data(ref _owl, OwlFile, "logits", "pred_boxes").Run(new Ort.In("input_ids", ids, Q, L), new Ort.In("attention_mask", am, Q, L), new Ort.In("pixel_values", x, 1, 3, S, S));
                for (int i = 0; i < r[0].S[1]; i++)
                {
                    int k = 0; for (int q = 1; q < Q; q++) if (r[0].D[i * Q + q] > r[0].D[i * Q + k]) k = q; if (k >= Kinds.Length) continue;
                    double p = 1 / (1 + Math.Exp(-r[0].D[i * Q + k])); string kind = Kinds[k]; if (p < Threshold(kind) || !On(s, kind)) continue;
                    double cx = r[1].D[i * 4], cy = r[1].D[i * 4 + 1], w = r[1].D[i * 4 + 2], h = r[1].D[i * 4 + 3]; if (w * h > 0.35 || w < 0.008) continue;       // «оружие» на треть кадра - ошибка
                    hits.Add(new Hit { Kind = kind, Label = Names[k], S = p, B = new[] { cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2 } });
                }
            }
            if (NudeFile != null)
            {
                const int S = 320; double k = S / (double)Math.Max(W, H); int w = (int)(W * k), h = (int)(H * k); float[] x = Chw(f, W, H, S, S, w, h, new float[3], new[] { 1f, 1f, 1f });
                Tensor r = Data(ref _nude, NudeFile, "output0").Run(new Ort.In("images", x, 1, 3, S, S))[0]; int n = r.S[2];
                for (int c = 0; c < Bare.Length; c++) if (Bare[c] != null) for (int i = 0; i < n; i++)
                { double p = r.D[(4 + c) * n + i]; if (p < Threshold("nude")) continue; double cx = r.D[i] / w, cy = r.D[n + i] / h, bw = r.D[2 * n + i] / w, bh = r.D[3 * n + i] / h; hits.Add(new Hit { Kind = "nude", Label = Bare[c], S = p, B = new[] { cx - bw / 2, cy - bh / 2, cx + bw / 2, cy + bh / 2 } }); }
            }
            hits.Sort(delegate(Hit a, Hit b) { return b.S.CompareTo(a.S); }); var keep = new List<Hit>();
            foreach (Hit h in hits) { bool dup = false; foreach (Hit q in keep) if (q.Kind == h.Kind && Iou(q.B, h.B) > 0.3) dup = true; if (!dup) keep.Add(h); }
            return keep;
        }
        public static bool On(Settings s, string kind) { return kind == "weapon" ? s.BlurWeapons : kind == "smoke" ? s.BlurSmoking : kind == "drugs" ? s.BlurDrugs : kind == "alcohol" ? s.BlurAlcohol : kind == "nude" ? s.BlurNude : s.BlurAds; }

        // Кадр rgb -> тензор 1x3xSHxSW; картинка занимает w x h слева сверху.
        static float[] Chw(byte[] f, int W, int H, int SW, int SH, int w, int h, float[] mean, float[] std)
        {
            var x = new float[3 * SW * SH]; int pl = SW * SH;
            Parallel.For(0, h, new ParallelOptions { MaxDegreeOfParallelism = Guard.Threads }, delegate(int y)
            {
                double sy = Math.Max(0, (y + .5) * H / h - .5); int iy = Math.Min(H - 2, (int)sy); float fy = (float)Math.Min(1, sy - iy);
                for (int i = 0; i < w; i++) { double sx = Math.Max(0, (i + .5) * W / w - .5); int ix = Math.Min(W - 2, (int)sx); float fx = (float)Math.Min(1, sx - ix); int o = (iy * W + ix) * 3; for (int c = 0; c < 3; c++) { float v = (f[o + c] * (1 - fx) + f[o + 3 + c] * fx) * (1 - fy) + (f[o + W * 3 + c] * (1 - fx) + f[o + W * 3 + 3 + c] * fx) * fy; x[c * pl + y * SW + i] = (v / 255f - mean[c]) / std[c]; } }
            });
            return x;
        }

        // ---------- маска ----------
        /// <summary>Пишет маску размытия (yuv420p, MW x MH, кадр на кадр ролика). false - размывать нечего.</summary>
        public static bool Mask(List<Zone> zones, Cut cut, int fps, string file)
        {
            bool any = false; if (zones.Count == 0) return false; var full = new byte[MW * MH]; var fr = new byte[MW * MH * 3 / 2]; bool clean = true;
            using (FileStream o = File.Create(file))
                foreach (int n in cut.Frames(fps))
                {
                    double t = cut.Start + n / (double)fps; if (!clean) { Array.Clear(full, 0, full.Length); Array.Clear(fr, 0, fr.Length); clean = true; }
                    foreach (Zone z in zones)
                    {
                        if (t < z.From || t > z.To) continue; any = true; clean = false; double[] b = z.At(t); int x0 = (int)Math.Floor(b[0] * MW), y0 = (int)Math.Floor(b[1] * MH), x1 = (int)Math.Ceiling(b[2] * MW), y1 = (int)Math.Ceiling(b[3] * MH);
                        for (int y = Math.Max(0, y0); y < Math.Min(MH, y1); y++) for (int x = Math.Max(0, x0); x < Math.Min(MW, x1); x++) full[y * MW + x] = 255;
                    }
                    if (!clean)
                    {
                        Buffer.BlockCopy(full, 0, fr, 0, full.Length); int q = MW * MH, cw = MW / 2, ch = MH / 2;
                        for (int y = 0; y < ch; y++) for (int x = 0; x < cw; x++) { byte v = Math.Max(Math.Max(full[2 * y * MW + 2 * x], full[2 * y * MW + 2 * x + 1]), Math.Max(full[(2 * y + 1) * MW + 2 * x], full[(2 * y + 1) * MW + 2 * x + 1])); fr[q + y * cw + x] = v; fr[q + cw * ch + y * cw + x] = v; }
                    }
                    o.Write(fr, 0, fr.Length);
                }
            return any;
        }

        public static string Title(string kind) { return kind == "ad" ? "реклама и чужие надписи" : kind == "weapon" ? "оружие" : kind == "smoke" ? "курение" : kind == "drugs" ? "наркотики" : kind == "alcohol" ? "алкоголь" : "нагота"; }
        /// <summary>Строки для журнала и .txt: что размыто и на какой секунде ролика.</summary>
        public static List<string> Report(List<Zone> zones, Cut cut)
        {
            var r = new List<string>(); zones.Sort(delegate(Zone a, Zone b) { return a.From.CompareTo(b.From); });
            foreach (Zone z in zones) { double a = -1, b = -1; for (double t = z.From; t <= z.To; t += 0.1) { double m = cut.Map(t); if (m >= 0) { if (a < 0) a = m; b = m; } } if (a < 0) continue; r.Add(string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}-{2}:{3:00} {4}: {5}", (int)a / 60, (int)a % 60, (int)b / 60, (int)b % 60, Title(z.Kind), z.Label)); }
            return r;
        }
    }
}
