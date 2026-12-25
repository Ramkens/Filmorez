using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Filmorez
{
    public class Score { public double Total; public List<string[]> Rows = new List<string[]>(); }

    /// <summary>
    /// Самопроверка: готовый ролик измеряется тем же покадровым разбором, что и референс, и сравнивается с ним по пунктам.
    /// Громкость, если ушла, сразу исправляется без пересборки картинки.
    /// </summary>
    public static class Check
    {
        public static Score Run(string file, Style st, Settings s, string work)
        {
            Style m = RefAnalyzer.Measure(file, s, false, Path.Combine(work, "check"));
            if (s.NormalizeAudio && Math.Abs(m.Lufs - st.Lufs) > 0.7 && m.Lufs > -40)
            {
                string t = Path.Combine(work, "fixed.mp4"), err; double gain = Math.Max(-12, Math.Min(12, st.Lufs - m.Lufs));
                int c = Tools.Run(Tools.Ffmpeg, new[] { "-v", "error", "-nostdin", "-y", "-i", file, "-c:v", "copy", "-af", "volume=" + Tools.F(gain) + "dB,alimiter=limit=0.89:level=0,aresample=48000", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", t }, null, out err, null);
                if (c == 0 && File.Exists(t)) { File.Delete(file); File.Move(t, file); double was = m.Lufs; RefAnalyzer.Loudness(file, m); Log.W(string.Format(CultureInfo.InvariantCulture, "  громкость поправлена: было {0:0.0}, стало {1:0.0} LUFS", was, m.Lufs)); }
            }
            var r = new Score(); double sum = 0, w = 0;
            Action<string, double, string, string, double> add = delegate(string n, double v, string a, string b, double k) { v = Math.Max(0, Math.Min(100, v)); r.Rows.Add(new[] { n, a, b, ((int)Math.Round(v)).ToString() }); sum += v * k; w += k; };
            add("Темп монтажа, склеек в минуту", Near(m.CutsPerMin, st.CutsPerMin, 1.0), N(st.CutsPerMin), N(m.CutsPerMin), 2);
            double[] a1 = Mix(st), b1 = Mix(m); double d = 0; for (int i = 3; i < 9; i++) d += Math.Abs(a1[i] - b1[i]) / 6;
            add("Свет и контраст, средний тон", 100 - d * 1.6, N(a1[4]), N(b1[4]), 2);
            if (st.Captions)
            {
                add("Субтитры: место, % высоты", m.Captions ? 100 - 12 * Math.Abs(m.CaptionY - st.CaptionY) : 0, N(st.CaptionY), m.Captions ? N(m.CaptionY) : "нет", 1);
                add("Субтитры: высота букв, %", m.Captions ? Near(m.CapHeight, st.CapHeight, 1.5) : 0, N(st.CapHeight), m.Captions ? N(m.CapHeight) : "нет", 1);
                add("Субтитры: время плашки, с", m.Captions ? Near(m.CaptionSeconds, st.CaptionSeconds, 1) : 0, N(st.CaptionSeconds), m.Captions ? N(m.CaptionSeconds) : "нет", 1);
            }
            add("Громкость, LUFS", 100 - 15 * Math.Abs(m.Lufs - st.Lufs), N(st.Lufs), N(m.Lufs), 1);
            add("Перепады громкости, LU", 100 - 9 * Math.Abs(m.Lra - st.Lra), N(st.Lra), N(m.Lra), 0.7);
            add("Кадр и частота", m.Width == st.Width && m.Height == st.Height && m.Fps == st.Fps ? 100 : 50, st.Width + "x" + st.Height, m.Width + "x" + m.Height, 0.8);
            r.Total = Math.Round(sum / w);
            return r;
        }

        static double Near(double a, double b, double k) { return a <= 0 || b <= 0 ? 0 : 100 - 100 * k * Math.Abs(Math.Log(a / b)); }
        static double[] Mix(Style s) { double[] r = Style.Arr(s.R), g = Style.Arr(s.G), b = Style.Arr(s.B), o = new double[r.Length]; for (int i = 0; i < o.Length; i++) o[i] = 0.2126 * r[i] + 0.7152 * g[i] + 0.0722 * b[i]; return o; }
        static string N(double v) { return v.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")); }

        public static string Text(Score c)
        {
            var sb = new StringBuilder("Сверка с референсом: " + c.Total + " из 100\r\n");
            foreach (string[] r in c.Rows) sb.Append("  " + r[0] + ": референс " + r[1] + ", ролик " + r[2] + " (" + r[3] + ")\r\n");
            return sb.ToString();
        }
    }
}
