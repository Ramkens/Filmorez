using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Filmorez
{
    /// <summary>
    /// Слух: что звучит в каждую секунду фильма - речь, музыка, пение, выстрел или удар, смех, плач и крик.
    /// По этому решаем, где паузу можно вырезать, а где резать нельзя. Модель CED-tiny, 527 видов звуков.
    /// </summary>
    public class Sense
    {
        public const double Hop = 1, Win = 2;
        const int SR = 16000, N = 512, Step = 160, Mel = 64;
        public float[] Speech, Music, Sing, React;         // 0..1 на каждую секунду
        public List<double[]> Songs = new List<double[]>();     // только музыка или песня, без речи
        public List<double[]> Under = new List<double[]>();     // речь поверх музыки

        static readonly int[] KSpeech = { 0, 1, 2, 3, 4 }, KMusic = { 137 }, KSing = { 27, 28, 30, 32, 33, 34, 36 }, KReact = { 8, 11, 14, 16, 20, 21, 22, 66, 67, 426, 427, 428, 436, 466, 467, 469 };

        public static Sense Analyze(string film, double dur, Action<double> progress)
        {
            string cache = Path.Combine(Cache.For(film), "sound1.tsv"); var q = new Sense();
            if (File.Exists(cache)) try { q.Read(cache); q.Spans(); return q; } catch (Exception) { }
            if (!Ort.Ready) return null;
            var sp = new List<float>(); var mu = new List<float>(); var si = new List<float>(); var re = new List<float>();
            int win = (int)(Win * SR), hop = (int)(Hop * SR); var x = new float[win]; int fill = 0; byte lo = 0; bool half = false; var sw = System.Diagnostics.Stopwatch.StartNew();
            using (var net = new Ort(Path.Combine(Path.Combine(Tools.AppDir, "data"), "audio_tags.onnx"), Math.Min(4, Guard.Threads), "prob"))
            {
                Action tag = delegate()
                {
                    double e = 0; foreach (float f in x) e += f * f;
                    if (e / win < 1e-7) { sp.Add(0); mu.Add(0); si.Add(0); re.Add(0); }
                    else { int T; float[] m = Feat(x, out T); float[] p = net.Run(new Ort.In("feats", m, 1, Mel, T))[0].D; sp.Add(Max(p, KSpeech)); mu.Add(Max(p, KMusic)); si.Add(Max(p, KSing)); re.Add(Max(p, KReact)); }
                    if (progress != null && sp.Count % 30 == 0) progress(Math.Min(1, sp.Count * Hop / Math.Max(1, dur)));
                };
                Tools.Stream(new[] { "-v", "error", "-nostdin", "-i", film, "-map", "0:a:0", "-vn", "-ac", "1", "-ar", SR.ToString(), "-f", "s16le", "-" }, delegate(byte[] b, int n)
                {
                    for (int i = 0; i < n; i++)
                    {
                        if (!half) { lo = b[i]; half = true; continue; }
                        half = false; x[fill++] = (short)(lo | (b[i] << 8)) / 32768f;
                        if (fill == win) { tag(); Array.Copy(x, hop, x, 0, win - hop); fill = win - hop; }
                    }
                });
                if (fill > SR / 2) { Array.Clear(x, fill, win - fill); tag(); }
            }
            q.Speech = sp.ToArray(); q.Music = mu.ToArray(); q.Sing = si.ToArray(); q.React = re.ToArray(); q.Write(cache); q.Spans();
            Log.W(string.Format(CultureInfo.InvariantCulture, "  звук разобран за {0:0} с", sw.Elapsed.TotalSeconds));
            return q;
        }

        static float Max(float[] p, int[] k) { float m = 0; foreach (int i in k) m = Math.Max(m, p[i]); return m; }

        // ---------- мел-спектр, как при обучении модели ----------
        static float[,] _mel; static double[] _hann, _cos, _sin;
        static void Init()
        {
            if (_mel != null) return; int B = N / 2 + 1; var m = new float[Mel, B]; var p = new double[Mel + 2];
            for (int i = 0; i < p.Length; i++) p[i] = 700 * (Math.Pow(10, 2595 * Math.Log10(1 + SR / 2.0 / 700) * i / (Mel + 1) / 2595) - 1);
            for (int i = 0; i < Mel; i++) for (int k = 0; k < B; k++) { double f = k * (double)SR / N; m[i, k] = (float)Math.Max(0, Math.Min((f - p[i]) / (p[i + 1] - p[i]), (p[i + 2] - f) / (p[i + 2] - p[i + 1]))); }
            _hann = new double[N]; _cos = new double[N / 2]; _sin = new double[N / 2];
            for (int i = 0; i < N; i++) _hann[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N); for (int i = 0; i < N / 2; i++) { _cos[i] = Math.Cos(2 * Math.PI * i / N); _sin[i] = -Math.Sin(2 * Math.PI * i / N); }
            _mel = m;
        }
        public static float[] Feat(float[] x, out int T)
        {
            Init(); int L = x.Length; T = L / Step + 1; var o = new float[Mel * T]; var re = new double[N]; var im = new double[N]; var pw = new double[N / 2 + 1]; double top = -1e9;
            for (int t = 0; t < T; t++)
            {
                for (int i = 0; i < N; i++) { int k = t * Step - N / 2 + i; if (k < 0) k = -k; if (k >= L) k = 2 * L - 2 - k; int r = 0; for (int b = 1, v = i; b < N; b <<= 1, v >>= 1) r = (r << 1) | (v & 1); re[r] = x[k] * _hann[i]; im[r] = 0; }
                for (int s = 2; s <= N; s <<= 1) { int h = s / 2, d = N / s; for (int a = 0; a < N; a += s) for (int j = 0; j < h; j++) { double c = _cos[j * d], w = _sin[j * d], ur = re[a + j + h] * c - im[a + j + h] * w, ui = re[a + j + h] * w + im[a + j + h] * c; re[a + j + h] = re[a + j] - ur; im[a + j + h] = im[a + j] - ui; re[a + j] += ur; im[a + j] += ui; } }
                for (int k = 0; k <= N / 2; k++) pw[k] = re[k] * re[k] + im[k] * im[k];
                for (int m = 0; m < Mel; m++) { double e = 0; for (int k = 0; k <= N / 2; k++) if (_mel[m, k] > 0) e += pw[k] * _mel[m, k]; e = 10 * Math.Log10(Math.Max(1e-10, e)); if (e > top) top = e; o[m * T + t] = (float)e; }
            }
            for (int i = 0; i < o.Length; i++) if (o[i] < top - 120) o[i] = (float)(top - 120);
            return o;
        }

        // ---------- решения ----------
        static float Avg(float[] v, double a, double b)
        {   // окно i слышит [i*Hop, i*Hop+Win], его середина - (i+1)*Hop
            int i0 = (int)Math.Floor(a / Hop - 0.5), i1 = (int)Math.Ceiling(b / Hop - 1.5); double s = 0; int n = 0;
            for (int i = Math.Max(0, i0); i <= Math.Min(v.Length - 1, Math.Max(i0, i1)); i++) { s += v[i]; n++; }
            return n == 0 ? 0 : (float)(s / n);
        }
        public double MusicAt(double a, double b) { return Avg(Music, a - 1, b + 1); }
        public double SpeechAt(double a, double b) { return Avg(Speech, a, b); }
        public bool Song(double a, double b) { return Avg(Sing, a - 1, b + 1) > 0.3 || (Avg(Music, a - 1, b + 1) > 0.5 && Avg(Speech, a, b) < 0.22); }
        public double ReactAt(double a, double b) { double m = 0; for (int i = Math.Max(0, (int)Math.Floor(a / Hop - 0.5)); i <= Math.Min(React.Length - 1, (int)Math.Ceiling(b / Hop - 1.5)); i++) m = Math.Max(m, React[i]); return m; }

        /// <summary>Самая длинная пауза, которую здесь надо оставить. why: почему не режем короче.</summary>
        public double KeepGap(double a, double b, double maxGap, out string why)
        {
            why = null;
            if (ReactAt(a, b) > 0.3) { why = "react"; return Math.Max(maxGap, 2.4); }                         // смех, крик, выстрел: пауза - часть сцены
            if (MusicAt(a, b) > 0.4) { why = "music"; return Math.Max(maxGap, 1.1); }                          // под музыкой частые склейки слышны
            return maxGap;
        }

        void Spans()
        {
            Songs.Clear(); Under.Clear(); int n = Music.Length;
            for (int k = 0; k < 2; k++)
            {
                int s = -1; List<double[]> r = k == 0 ? Songs : Under;
                for (int i = 0; i <= n; i++)
                {
                    double t = (i + 0.5) * Hop; bool on = false;
                    if (i < n) { bool song = Song(t, t + 1); on = k == 0 ? song : !song && MusicAt(t, t + 1) > 0.4; }
                    if (on && s < 0) s = i; if (!on && s >= 0) { double a = (s + 0.5) * Hop, b = (i + 0.5) * Hop; if (r.Count > 0 && a - r[r.Count - 1][1] < 2.1) r[r.Count - 1][1] = b; else r.Add(new[] { a, b }); s = -1; }
                }
                r.RemoveAll(delegate(double[] q) { return q[1] - q[0] < 3; });
            }
        }
        public static double Total(List<double[]> v) { double s = 0; foreach (double[] q in v) s += q[1] - q[0]; return s; }

        void Write(string p) { var sb = new StringBuilder(); for (int i = 0; i < Speech.Length; i++) sb.Append(Tools.F(Math.Round(Speech[i], 3)) + "\t" + Tools.F(Math.Round(Music[i], 3)) + "\t" + Tools.F(Math.Round(Sing[i], 3)) + "\t" + Tools.F(Math.Round(React[i], 3)) + "\n"); File.WriteAllText(p, sb.ToString()); }
        void Read(string p)
        {
            string[] l = File.ReadAllLines(p); int n = l.Length; if (n == 0) throw new Exception(); Speech = new float[n]; Music = new float[n]; Sing = new float[n]; React = new float[n];
            for (int i = 0; i < n; i++) { string[] a = l[i].Split('\t'); Speech[i] = float.Parse(a[0], CultureInfo.InvariantCulture); Music[i] = float.Parse(a[1], CultureInfo.InvariantCulture); Sing[i] = float.Parse(a[2], CultureInfo.InvariantCulture); React[i] = float.Parse(a[3], CultureInfo.InvariantCulture); }
        }
    }
}
