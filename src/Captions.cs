using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Filmorez
{
    public class Cue { public double S, E; public string Text; }

    /// <summary>Как в образце: плашки по 1-3 слова, ЗАГЛАВНЫМИ, по центру кадра, жирный шрифт с чёрной обводкой.</summary>
    public static class Captions
    {
        public static List<Cue> Chunk(List<Word> words, Settings s)
        {
            // whisper растягивает конец слова до начала следующего (в паузах текст "висел" на экране) - ограничиваем реальной скоростью речи
            foreach (Word w in words)
            {
                int n = Regex.Replace(w.T, @"[^\p{L}\p{N}]", "").Length;
                double cap = 0.15 + 0.075 * n;
                if (!w.Exact && w.E - w.S > cap) w.E = w.S + cap;
            }
            var cues = new List<Cue>();
            var cur = new List<Word>(); var txt = new List<string>();
            Action flush = delegate()
            {
                if (cur.Count == 0) return;
                cues.Add(new Cue { S = cur[0].S, E = cur[cur.Count - 1].E, Text = string.Join(" ", txt.ToArray()) });
                cur.Clear(); txt.Clear();
            };
            Word prev = null;
            foreach (Word w in words)
            {
                string t = Regex.Replace(w.T, @"(?<!\d)[.,](?!\d)|(?<=\d)[.,](?!\d)|(?<!\d)[.,](?=\d)|[^\p{L}\p{N}%\-.,]", "").ToUpper(CultureInfo.InvariantCulture).Trim('-');
                t = Yo(t); if (s.MaskSwear) t = Mask(t);
                if (t.Length == 0) continue;
                int chars = 0; foreach (string x in txt) chars += x.Length + 1;
                bool brk = cur.Count > 0 && (cur.Count >= s.MaxWords + (chars + t.Length <= 9 ? 1 : 0) || chars + t.Length > s.MaxChars || Width(string.Join(" ", txt.ToArray()) + " " + t, s) > s.CaptionMaxWidth || w.S - prev.E > 0.45 || prev.EndsSentence);
                if (brk) flush();
                cur.Add(w); txt.Add(t); prev = w;
            }
            flush();
            for (int i = 0; i < cues.Count; i++)
            {
                double next = i + 1 < cues.Count ? cues[i + 1].S : double.MaxValue;
                double e = cues[i].E + 0.08;
                if (next - cues[i].E < 0.25) e = next;          // фраза идёт подряд - без мигания
                cues[i].E = Math.Min(e, next);
                if (cues[i].E < cues[i].S + 0.25) cues[i].E = Math.Min(next, cues[i].S + 0.25);
            }
            return cues;
        }

        // Ширина строки в % кадра: средняя заглавная Montserrat ExtraBold ~0.80 em с учётом растяжения и разрядки.
        static double Width(string t, Settings s) { return t.Length * 0.70 * s.CaptionSize * 0.92 * s.Height / s.Width; }

        static readonly Dictionary<string, string> YoMap = MakeYo();
        static Dictionary<string, string> MakeYo()
        {
            var d = new Dictionary<string, string>();
            foreach (string w in "ЕЩЁ ЕЁ НЕЁ МОЁ ТВОЁ СВОЁ НАШЁЛ ПОШЁЛ ПРИШЁЛ УШЁЛ ВОШЁЛ ВЫШЁЛ ЗАШЁЛ ПОДОШЁЛ ШЁЛ ИДЁТ ИДЁМ ИДЁШЬ ПОЙДЁМ ПОЙДЁТ ПОЙДЁШЬ ПРИДЁТ ПРИДЁМ ПРИДЁШЬ НАЙДЁМ НАЙДЁТ НАЙДЁШЬ УЙДЁТ УЙДЁМ ПРОЙДЁТ ЖИВЁТ ЖИВЁМ ЖИВЁШЬ ДАЁТ ДАЁМ ДАЁШЬ ВРЁШЬ ВРЁТ ЖДЁТ ЖДЁМ ЖДЁШЬ БЕРЁМ БЕРЁТ БЕРЁШЬ ВЕРНЁТ ВЕРНЁМ ВЕРНЁТСЯ НАЧНЁМ НАЧНЁТ УЗНАЁТ СЕРЬЁЗНО СЕРЬЁЗНЫЙ СЕРЬЁЗНАЯ ЧЁРНЫЙ ЧЁРНАЯ РЕБЁНОК САМОЛЁТ ПРИЁМ ВПЕРЁД ТЯЖЁЛЫЙ НАДЁЖНЫЙ ЛЁГКИЙ ТРЁХ ЧЕТЫРЁХ ОТЧЁТ СЧЁТ РАСЧЁТ ЧЁРТ".Split(' ')) d[w.Replace('Ё', 'Е')] = w;
            return d;
        }
        static readonly Regex Swear = new Regex(@"^(ХУ[ЙЕЁЯИ]|НАХУ|ПОХУ|ОХУ|НИХУ|ДОХУ|ПИЗД|БЛЯ|ЕБ[АУЛЕИ]|ЁБ|ЕБЛ|ВЫЕБ|ЗАЕБ|ОТЪЕБ|УЕБ|НАЕБ|ПОЕБ|СУКА|СУКИ|СУЧ|МУДА|ГАНДОН|FUCK|SHIT|BITCH)");
        static string Mask(string t) { return Swear.IsMatch(t) && t.Length > 2 ? t.Substring(0, 1) + "*" + t.Substring(2) : t; }
        static string Yo(string t) { string r; return YoMap.TryGetValue(t, out r) ? r : t; }

        static string T(double t)
        {
            if (t < 0) t = 0;
            int cs = (int)Math.Round(t * 100);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}.{3:00}", cs / 360000, cs / 6000 % 60, cs / 100 % 60, cs % 100);
        }

        public static string Ass(List<Cue> cues, int W, int H, Settings s)
        {
            // libass: размер шрифта в ASS ~ высота строки; капитель Montserrat ~0.70 em -> подбираем коэффициент
            int size = (int)Math.Round(H * s.CaptionSize / 100.0 * 0.92);
            double outline = Math.Max(1, H * s.CaptionOutline / 100.0);
            var sb = new StringBuilder();
            sb.Append("[Script Info]\nScriptType: v4.00+\nPlayResX: " + W + "\nPlayResY: " + H + "\nWrapStyle: 2\nScaledBorderAndShadow: yes\n\n");
            sb.Append("[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n");
            sb.Append(string.Format(CultureInfo.InvariantCulture,
                "Style: Main,{0},{1},&H00FFFFFF,&H000000FF,&H00000000,&H80000000,0,0,0,0,112,100,{2},0,1,{3:0.##},{4:0.##},5,{5},{5},0,1\n\n",
                s.CaptionFont, size, Math.Round(size * 0.04, 1), outline, outline * 0.6, (int)(W * 0.12)));
            sb.Append("[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");
            int y = (int)Math.Round(H * s.CaptionY / 100.0);
            foreach (Cue c in cues)
            {
                string anim = "";
                if (s.CaptionAnim)
                {
                    int n = 0; foreach (string line in c.Text.Split(new[] { "\\N" }, StringSplitOptions.None)) n = Math.Max(n, line.Length);
                    double sp1 = Math.Round(size * 0.04, 1), w1 = n * 0.65 * size;
                    double sp0 = n > 1 ? sp1 - s.AnimShrink * w1 / (n - 1) / 1.12 : sp1;
                    int ms = (int)(s.AnimSeconds * 1000);
                    anim = string.Format(CultureInfo.InvariantCulture, "\\fsp{0:0.##}\\t(0,{1},0.45,\\fsp{2:0.##})", sp0, ms, sp1);
                }
                sb.Append("Dialogue: 0," + T(c.S) + "," + T(c.E) + ",Main,,0,0,0,,{\\an5\\pos(" + (W / 2) + "," + y + ")" + anim + "}" + c.Text + "\n");
            }
            return sb.ToString();
        }
    }
}
