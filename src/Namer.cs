using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Filmorez
{
    /// <summary>Название ролика: короткая суть, 1-2 эмодзи, хэштеги. Придумывает маленькая локальная модель, без неё - по правилам.</summary>
    public static class Namer
    {
        const string ModelFile = "gemma-3-4b-it-Q4_K_M.gguf", ModelUrl = "https://huggingface.co/ggml-org/gemma-3-4b-it-GGUF/resolve/main/gemma-3-4b-it-Q4_K_M.gguf";
        const string Build = "b6500";

        public static void Prepare(string tools)
        {
            try
            {
                string exe = Tools.Windows ? "llama-cli.exe" : "llama-cli";
                Tools.Llama = Tools.FindIn(exe);
                string dir = Path.Combine(tools, "llama");
                if (Tools.Llama == null && Directory.Exists(dir)) { string[] f = Directory.GetFiles(dir, exe, SearchOption.AllDirectories); if (f.Length > 0) Tools.Llama = f[0]; }
                if (Tools.Llama == null && Tools.Windows)
                {
                    Log.W("Скачиваю движок для названий (один раз, ~30 МБ)...");
                    Directory.CreateDirectory(tools); string zip = Path.Combine(tools, "llama.zip");
                    bool vk = File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"));
                    Tools.Download("https://github.com/ggml-org/llama.cpp/releases/download/" + Build + "/llama-" + Build + "-bin-win-" + (vk ? "vulkan" : "cpu") + "-x64.zip", zip);
                    Directory.CreateDirectory(dir); System.IO.Compression.ZipFile.ExtractToDirectory(zip, dir); File.Delete(zip);
                    string[] f = Directory.GetFiles(dir, exe, SearchOption.AllDirectories); if (f.Length > 0) Tools.Llama = f[0];
                }
                Tools.LlmModel = Tools.FindIn(ModelFile);
                if (Tools.LlmModel == null && Tools.Llama != null && Tools.Windows)
                {
                    Log.W("Скачиваю модель для названий (один раз, ~2,5 ГБ)...");
                    string dst = Path.Combine(tools, ModelFile); Tools.Download(ModelUrl, dst); Tools.LlmModel = dst;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.W("Модель для названий недоступна (" + e.Message + ") - названия будут по правилам"); Tools.LlmModel = null; }
        }

        public static string Make(Cut cut, string film, Style st, Settings s, string work, int number)
        {
            string core = null;
            if (s.SmartTitle && Tools.Llama != null && Tools.LlmModel != null && Guard.WaitRam(3.0, "названия")) core = Ask(cut, st, work);
            if (core == null) core = Rules(cut);
            return Safe(Prefix(film, s) + core);
        }

        static string Prefix(string film, Settings s)
        {
            if (s.TitlePrefix == "none" || s.TitlePrefix.Trim().Length == 0) return "";
            if (s.TitlePrefix != "auto") return "(" + s.TitlePrefix.Trim('(', ')', ' ') + ") ";
            string n = Path.GetFileNameWithoutExtension(film);
            if (Regex.IsMatch(n, @"^\W*тест", RegexOptions.IgnoreCase)) return "(Тест видео) ";
            n = Regex.Replace(n, @"[\._]+", " ");
            n = Regex.Replace(n, @"(?i)\b(s\d{1,2}\s?ep?\d{1,3}|\d{3,4}p|x26[45]|h26[45]|hevc|web-?dl|web-?rip|bdrip|bluray|hdrip|dub|avc|aac|10bit|hdr)\b.*$", "");
            n = Regex.Replace(n, @"[\(\)\[\]]|\b(19|20)\d\d\b", " "); n = Regex.Replace(n, @"\s+", " ").Trim(' ', '-');
            return n.Length < 2 || n.Length > 40 ? "" : "(" + n + ") ";
        }

        static string Ask(Cut cut, Style st, string work)
        {
            string text = cut.Text; if (text.Length > 3200) text = text.Substring(0, 1900) + " ... " + text.Substring(text.Length - 1200);
            string sample = Regex.Replace(Emo.Replace(st.TitleSample, ""), @"#\S+", "").Trim(); if (sample.Split(' ').Length < 4 || sample.Length > 90) sample = "Решили открыть собственный банк, чтобы кинуть всех";
            string p = "<start_of_turn>user\nТы называешь ролики с нарезками из фильмов. По расшифровке сцены пишешь суть, а из сути делаешь название: что герой сделал и ради чего или чем это обернулось. Глагол в прошедшем времени, 5-10 слов, живой разговорный русский, без имён, мата, кавычек, двоеточий и точки. Ничего не выдумывай: если сцена простая, название тоже простое.\n\n" +
                "Образец тона из эталонного ролика: " + sample + "\n\nОбразцы формы:\n" +
                "СУТЬ: Отец приходит к директору школы и узнаёт, что сын месяц прогуливал уроки.\nНАЗВАНИЕ: Пришёл в школу похвастаться сыном и узнал правду\nЭМОДЗИ: 😳 🏫\nТЕГИ: драма, семья\n\n" +
                "СУТЬ: Друзья сидят в кафе и спорят, кто заплатит за ужин.\nНАЗВАНИЕ: Пошли поужинать и поругались из-за счёта\nЭМОДЗИ: 😅 🍽️\nТЕГИ: комедия, друзья\n\n" +
                "Новая сцена. Расшифровка сделана автоматически, в ней много ошибок, непонятное пропускай:\n«" + text + "»\n\nОтветь в том же виде, четыре строки: СУТЬ, НАЗВАНИЕ, ЭМОДЗИ, ТЕГИ.<end_of_turn>\n<start_of_turn>model\n";
            string f = Path.Combine(work, "title.txt"); File.WriteAllText(f, p, new UTF8Encoding(false));
            var outp = new StringBuilder(); string err; var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int pass = 0; pass < 2; pass++)
            {
                outp.Length = 0;
                // первая попытка - на видеокарте (сколько слоёв влезет), вторая - только процессор
                var a = new List<string> { "-m", Tools.LlmModel, "-f", f, "-n", "120", "-c", "3072", "-t", Guard.ModelThreads.ToString(), "--temp", "0.2", "--seed", "7", "-no-cnv", "--no-display-prompt", "--no-repack", "-ngl", pass == 0 && Tools.Windows ? Layers().ToString() : "0" };
                int code = Tools.Run(Tools.Llama, a, Path.GetDirectoryName(Tools.Llama), out err, null, null, delegate(string c) { outp.Append(c); });
                if (code == 0 && outp.Length > 10) break;
                if (!Tools.Windows) { Log.W("  модель названий не ответила: " + (err.Length > 200 ? err.Substring(err.Length - 200) : err)); break; }
            }
            string t = Parse(Regex.Replace(outp.ToString(), @"\[end of text\]|<\|.*?\|>|<think>|</think>", ""));
            Log.W(t == null ? "  модель названий ответила не по форме - беру название по правилам" : "  название придумано за " + (int)sw.Elapsed.TotalSeconds + " с");
            return t;
        }

        static int Layers()
        {
            LoadInfo l = Guard.Now(); if (l.VramTotal < 0) return 99;
            double free = l.VramTotal - l.VramUsed - 0.7;      // запас, чтобы не вытеснять рабочий стол
            return (int)Math.Max(0, Math.Min(99, free / 0.075));   // ~75 МБ на слой
        }

        static readonly Regex Emo = new Regex(@"(?:(?![\u2640\u2642])[\u2600-\u27BF\u2B00-\u2BFF]|\uD83C[\uDC00-\uDFFA]|\uD83D[\uDC00-\uDFFF]|\uD83E[\uDC00-\uDFFF])\uFE0F?");

        public static string Parse(string o)
        {
            Match n = Regex.Match(o, @"НАЗВАНИЕ:\s*(.+)"), e = Regex.Match(o, @"ЭМОДЗИ:\s*(.+)"), g = Regex.Match(o, @"ТЕГИ:\s*(.+)");
            if (!n.Success) return null;
            string t = Emo.Replace(n.Groups[1].Value, ""); t = Regex.Replace(t, @"#\S+|[""«»*_\u200D\uFE0F\u2640\u2642]|\uD83C[\uDFFB-\uDFFF]", ""); t = Regex.Replace(t, @"\s+", " ").Trim(' ', '.', '-', ',');
            int w = t.Split(' ').Length; if (w < 3 || w > 14 || t.Length > 95 || !Regex.IsMatch(t, @"\p{L}{3}")) return null;
            if (Rude.IsMatch(t)) return null;
            t = char.ToUpper(t[0]) + t.Substring(1);
            var em = new List<string>(); foreach (Match m in Emo.Matches(e.Success ? e.Groups[1].Value : "")) if (em.Count < 2 && !em.Contains(m.Value)) em.Add(m.Value);
            if (em.Count == 0) em.Add("🎬");
            var tags = new List<string>(); foreach (string x in (g.Success ? g.Groups[1].Value : "").Split(',')) { string q = Regex.Replace(x.ToLowerInvariant(), @"[^\p{L}\p{N}]", ""); if (q.Length > 2 && q.Length < 20 && !tags.Contains(q) && !Rude.IsMatch(q)) tags.Add(q); }
            return Compose(t, em, tags);
        }
        static readonly Regex Rude = new Regex(@"(?i)\b(сук|бля|хуй|хуё|хуе|пизд|еба|ёба|нахуй|похуй|мудак|гандон)");

        static string Compose(string t, List<string> em, List<string> tags)
        {
            tags.Remove("фильм"); tags.Remove("кино"); if (tags.Count == 0) tags.Add("моменты"); if (tags.Count > 2) tags.RemoveRange(2, tags.Count - 2); tags.Add("фильм"); tags.Add("кино");
            return t + " " + string.Join(" ", em.ToArray()) + " #" + string.Join(" #", tags.ToArray());
        }

        // Запасной путь: самая яркая законченная фраза + тема по словам.
        static readonly string[][] Themes = {
            new[] { "деньг|денег|банк|миллион|миллиард|кредит|касс|долг", "💰", "🏦", "криминал" }, new[] { "полици|мент|тюрьм|арест|следств|суд$|адвокат", "🚔", "😨", "криминал" },
            new[] { "убь|убил|смерт|кров|труп|пистолет|ствол|стрел", "🔫", "😱", "триллер" }, new[] { "люб|свадьб|жена|муж|невест|целу|измен", "❤️", "💔", "любовь" },
            new[] { "страх|темно|призрак|кошмар|боюсь", "😨", "🌑", "ужасы" }, new[] { "смеш|шут|прикол|клоун", "😂", "🎬", "комедия" } };

        static string Rules(Cut c)
        {
            string all = c.Text.ToLowerInvariant(); string[] th = null; int best = 0;
            foreach (string[] t in Themes) { int n = Regex.Matches(all, @"\b(?:" + t[0] + ")").Count; if (n > best) { best = n; th = t; } }
            string pick = null; double bs = -9;
            foreach (Match m in Regex.Matches(c.Text, @"[^.!?…]+[.!?…]"))
            {
                string q = m.Value.Trim(); int w = q.Split(' ').Length; if (w < 4 || w > 11 || q.Length > 80 || Rude.IsMatch(q)) continue;
                double sc = 1 - Math.Abs(w - 7) * 0.12 + (q.EndsWith("?") ? 0.5 : 0) + (th != null && Regex.IsMatch(q.ToLowerInvariant(), @"\b(?:" + th[0] + ")") ? 0.6 : 0); if (sc > bs) { bs = sc; pick = q; }
            }
            if (pick == null) pick = "Момент, который стоит увидеть";
            pick = pick.TrimEnd('.', '!', ' ', '…'); pick = char.ToUpper(pick[0]) + pick.Substring(1);
            return Compose(pick, th == null ? new List<string> { "🎬", "🔥" } : new List<string> { th[1], th[2] }, new List<string> { th == null ? "моменты" : th[3] });
        }

        /// <summary>Имя, которое примет Windows: без запрещённых знаков, не длиннее 150 символов.</summary>
        public static string Safe(string t)
        {
            t = t.Replace("?", "").Replace(":", " -"); t = Regex.Replace(t, "[<>\"/\\\\|*\\x00-\\x1f]", ""); t = Regex.Replace(t, @"\s+", " ").Trim(' ', '.');
            if (t.Length > 150) { t = t.Substring(0, 150); if (char.IsHighSurrogate(t[t.Length - 1])) t = t.Substring(0, t.Length - 1); int k = t.LastIndexOf(' '); if (k > 80) t = t.Substring(0, k); }
            return t.Length == 0 ? "Ролик" : t;
        }
    }
}
