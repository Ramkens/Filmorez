using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Filmorez
{
    public class Word { public double S, E; public string T; public bool EndsSentence, Exact; }

    public static class Parakeet
    {
        public static bool Supports(string lang) { return lang == "auto" || lang == "ru" || lang == "en" || lang == "uk" || lang == "es" || lang == "de"; }

        public static List<Word> Run(string wav, string tmp, double len)
        {
            int th = Guard.ModelThreads;
            string err; var sw = System.Diagnostics.Stopwatch.StartNew();
            string d = Tools.ParakeetDir;
            var args = new List<string> { "--tokens=" + "tokens.txt", "--encoder=" + "encoder.int8.onnx",
                "--decoder=" + "decoder.int8.onnx", "--joiner=" + "joiner.int8.onnx",
                "--model-type=nemo_transducer", "--num-threads=" + th, "--provider=cpu", wav };
            // рабочая папка = папка модели: веса encoder.int8.weights ищутся относительно неё
            string outp = ""; var so = new System.Text.StringBuilder();
            int code = Tools.Run(Tools.Sherpa, args, d, out err, null, null, delegate(string c) { so.Append(c); });
            outp = so.ToString() + "\n" + err;
            var words = Parse(outp);
            if (code != 0 && words.Count == 0 || (words.Count == 0 && outp.IndexOf("\"tokens\"", StringComparison.Ordinal) < 0)) { Log.W("  Parakeet не сработал: " + Tail(err)); return null; }
            words.RemoveAll(delegate(Word w) { return w.T.Contains("<unk>") || w.T.Trim('.', ',', '-', '?', '!', ' ').Length == 0; });
            foreach (Word w in words) { w.Exact = true; int n = Regex.Replace(w.T, @"[^\p{L}\p{N}]", "").Length; w.E = Math.Min(w.E, w.S + 0.35 + 0.11 * n); }
            return words;
        }

        static string Tail(string s) { s = (s ?? "").Trim(); return s.Length > 300 ? s.Substring(s.Length - 300) : s; }

        static List<string> Arr(string text, string key, bool quoted)
        {
            var res = new List<string>();
            Match m = Regex.Match(text, "\"" + key + "\"\\s*:\\s*\\[");
            if (!m.Success) return res;
            int a = m.Index + m.Length;
            if (!quoted) { int b = text.IndexOf(']', a); foreach (string x in text.Substring(a, b - a).Split(',')) if (x.Trim().Length > 0) res.Add(x.Trim()); return res; }
            // токены в кавычках; внутри может быть " без экранирования - режем по '", "' и последний '"]'
            int end = text.IndexOf("\"]", a, StringComparison.Ordinal);
            if (end < 0 || text.Substring(a).TrimStart().StartsWith("]")) return res;       // тишина: пустой список
            string body = text.Substring(a, end - a);
            if (body.StartsWith("\"")) body = body.Substring(1);
            foreach (string x in Regex.Split(body, "\",\\s?\"")) res.Add(x);
            return res;
        }

        public static List<Word> Parse(string text)
        {
            var words = new List<Word>();
            var ts = Arr(text, "timestamps", false); var du = Arr(text, "durations", false); var tk = Arr(text, "tokens", true);
            int n = Math.Min(ts.Count, tk.Count);
            if (n == 0) return words;
            Word cur = null; double lastEnd = 0;
            for (int i = 0; i < n; i++)
            {
                double s = double.Parse(ts[i], CultureInfo.InvariantCulture);
                double e = s + (i < du.Count ? double.Parse(du[i], CultureInfo.InvariantCulture) : 0.08);
                string t = tk[i];
                bool startsNew = t.StartsWith(" ") || cur == null;
                if (t.Trim().Length == 0) { cur = null; continue; }
                if (startsNew) { cur = new Word { S = s, E = e, T = t.Trim() }; words.Add(cur); }
                else { cur.T += t; if (Regex.IsMatch(t, @"[\p{L}\p{N}]")) cur.E = Math.Max(cur.E, e); }
                lastEnd = e;
            }
            foreach (Word w in words) w.EndsSentence = Regex.IsMatch(w.T, "[.!?…]$");
            return words;
        }
    }

    /// <summary>Слова с таймингом: готовый .srt рядом с фильмом, иначе whisper.cpp.</summary>
    public static class Asr
    {
        public static bool Ready { get { return Tools.Sherpa != null || (Tools.Whisper != null && Tools.Model != null); } }
        /// <summary>Длина куска для распознавания: чем короче, тем меньше памяти.</summary>
        public const double ChunkSeconds = 75;

        public static List<Word> Transcribe(string src, double start, double len, Settings s, string tmp)
        {
            if (Tools.Sherpa == null && (Tools.Whisper == null || Tools.Model == null))
            {
                Log.W("  распознавание речи недоступно - ролик будет без субтитров");
                return new List<Word>();
            }
            string wav = Path.Combine(tmp, "speech.wav");
            string err0;
            Tools.Run(Tools.Ffmpeg, new[] { "-hide_banner", "-nostdin", "-y", "-v", "error", "-ss", Tools.F(start), "-t", Tools.F(len), "-i", src,
                "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", wav }, null, out err0, null);
            if (Tools.Sherpa != null)
            {
                var pw = Parakeet.Run(wav, tmp, len);
                if (pw != null) return pw;
                if (Tools.Whisper == null || Tools.Model == null) return new List<Word>();
                Log.W("  пробую whisper");
            }
            string prefix = Path.Combine(tmp, "words");
            string threads = Guard.ModelThreads.ToString();
            Func<bool, List<string>> mk = delegate(bool fast)
            {
                var a = new List<string> { "-m", Tools.Model, "-f", wav, "-ml", "1", "-sow", "-oj", "-of", prefix, "-t", threads, "-l", s.Language };
                if (fast) a.AddRange(new[] { "-pp", "-bs", "1", "-nf" });      // жадный разбор вместо beam=5 и без повторов при сомнении: в разы быстрее
                return a;
            };
            var tries = new List<KeyValuePair<string, List<string>>>();
            if (Tools.WhisperGpu != null) tries.Add(new KeyValuePair<string, List<string>>(Tools.WhisperGpu, mk(true)));
            tries.Add(new KeyValuePair<string, List<string>>(Tools.Whisper, mk(true)));
            tries.Add(new KeyValuePair<string, List<string>>(Tools.Whisper, mk(false)));
            string err = "";
            foreach (var tr in tries)
            {
                try { if (File.Exists(prefix + ".json")) File.Delete(prefix + ".json"); } catch (Exception) { }
                Log.W("  распознаю речь (" + s.WhisperModel + (tr.Key == Tools.WhisperGpu ? ", видеокарта" : ", процессор") + ")...");
                int lastPct = -10; var sw = System.Diagnostics.Stopwatch.StartNew();
                int code = Tools.Run(tr.Key, tr.Value, Path.GetDirectoryName(tr.Key), out err, null, delegate(string chunk)
                {
                    foreach (Match pm in Regex.Matches(chunk, @"progress\s*=\s*(\d+)%"))
                    {
                        int pct = int.Parse(pm.Groups[1].Value);
                        if (pct >= lastPct + 10) { lastPct = pct; Log.W("  речь: " + pct + "% (прошло " + (int)sw.Elapsed.TotalSeconds + " с)"); }
                    }
                });
                if (code == 0 && File.Exists(prefix + ".json")) { Log.W("  речь готова за " + (int)sw.Elapsed.TotalSeconds + " с"); break; }
                Log.W("  не получилось: " + Tail(err));
                if (tr.Key == Tools.WhisperGpu) Log.W("  пробую на процессоре");
            }
            if (!File.Exists(prefix + ".json")) return new List<Word>();
            return FromWhisperJson(File.ReadAllText(prefix + ".json", Encoding.UTF8));
        }

        static string Tail(string s) { s = (s ?? "").Trim(); return s.Length > 300 ? s.Substring(s.Length - 300) : s; }

        public static List<Word> FromWhisperJson(string json)
        {
            var words = new List<Word>();
            var re = new Regex("\"offsets\"\\s*:\\s*\\{\\s*\"from\"\\s*:\\s*(-?\\d+)\\s*,\\s*\"to\"\\s*:\\s*(-?\\d+)\\s*\\}\\s*,\\s*\"text\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            foreach (Match m in re.Matches(json))
            {
                string t = Unescape(m.Groups[3].Value);
                if (t.Trim().Length == 0) continue;
                if (Regex.IsMatch(t.Trim(), @"^[\[\(\*♪].*[\]\)\*♪]$") || t.Contains("[_")) continue;   // [MUSIC], (смех)
                double s = int.Parse(m.Groups[1].Value) / 1000.0, e = int.Parse(m.Groups[2].Value) / 1000.0;
                bool startsNew = char.IsWhiteSpace(t[0]) || words.Count == 0;
                bool punctOnly = Regex.IsMatch(t.Trim(), @"^[\p{P}\p{S}]+$");
                if (!startsNew && words.Count > 0 || punctOnly && words.Count > 0)
                {
                    Word w = words[words.Count - 1];
                    w.T += t.Trim(); w.E = Math.Max(w.E, e);
                }
                else words.Add(new Word { S = s, E = Math.Max(e, s + 0.05), T = t.Trim() });
            }
            foreach (Word w in words) w.EndsSentence = Regex.IsMatch(w.T, @"[.!?…]$");
            return words;
        }

        static string Unescape(string s)
        {
            return Regex.Replace(s, @"\\(u([0-9a-fA-F]{4})|.)", delegate(Match m)
            {
                if (m.Groups[2].Success) return ((char)Convert.ToInt32(m.Groups[2].Value, 16)).ToString();
                switch (m.Groups[1].Value) { case "n": return " "; case "t": return " "; default: return m.Groups[1].Value; }
            });
        }

        static double Ts(string t)
        {
            Match m = Regex.Match(t, @"(\d+):(\d+):(\d+)[,.](\d+)");
            return int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + int.Parse(m.Groups[3].Value) + double.Parse("0." + m.Groups[4].Value, CultureInfo.InvariantCulture);
        }

        /// <summary>Обычный .srt: время реплики делим между словами пропорционально длине.</summary>
        public static List<Word> FromSrt(string text, double start, double len)
        {
            var words = new List<Word>();
            foreach (string block in Regex.Split(text.Replace("\r", ""), @"\n\s*\n"))
            {
                Match m = Regex.Match(block, @"(\d+:\d+:\d+[,.]\d+)\s*-->\s*(\d+:\d+:\d+[,.]\d+)");
                if (!m.Success) continue;
                double a = Ts(m.Groups[1].Value), b = Ts(m.Groups[2].Value);
                if (b < start || a > start + len) continue;
                string body = block.Substring(m.Index + m.Length);
                body = Regex.Replace(body, @"<[^>]+>|\{[^}]*\}", "").Replace('\n', ' ');
                var parts = new List<string>();
                foreach (string p in body.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) parts.Add(p.TrimStart('-', '–', '—'));
                parts.RemoveAll(delegate(string p) { return p.Length == 0; });
                int total = 0; foreach (string p in parts) total += p.Length + 1;
                double t = a;
                foreach (string p in parts)
                {
                    double d = (b - a) * (p.Length + 1) / total;
                    var w = new Word { S = t - start, E = t + d - start, T = p, Exact = true };
                    w.EndsSentence = Regex.IsMatch(p, @"[.!?…]$");
                    if (w.E > 0 && w.S < len) words.Add(w);
                    t += d;
                }
            }
            return words;
        }
    }
}
