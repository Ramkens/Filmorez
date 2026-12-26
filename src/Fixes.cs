using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Filmorez
{
    /// <summary>
    /// Словарь поправок: файл «словарь.txt» рядом с программой, по строке «как услышано = как надо».
    /// Имена и сленг, на которых распознавание ошибается, исправляются в субтитрах и названиях. Пусто справа - слово убирается.
    /// </summary>
    public static class Fixes
    {
        public static string File { get { return Path.Combine(Tools.AppDir, "словарь.txt"); } }
        public const string Sample = "# Поправки к распознаванию речи. По одной на строку:\r\n# как услышано = как надо\r\n# Пример (уберите решётку, чтобы заработало):\r\n# кадилак = Кадиллак\r\n# сайф ула = Сайфулла\r\n";

        public static List<Word> Apply(List<Word> words)
        {
            if (words == null || !System.IO.File.Exists(File)) return words; var rules = new List<KeyValuePair<string[], string>>();
            foreach (string l in System.IO.File.ReadAllLines(File, Encoding.UTF8))
            { int i = l.IndexOf('='); if (i <= 0 || l.TrimStart('\uFEFF', ' ').StartsWith("#")) continue; string[] k = Array.FindAll(Key(l.Substring(0, i)).Split(' '), delegate(string x) { return x.Length > 0; }); if (k.Length > 0) rules.Add(new KeyValuePair<string[], string>(k, l.Substring(i + 1).Trim())); }
            if (rules.Count == 0) return words; rules.Sort(delegate(KeyValuePair<string[], string> a, KeyValuePair<string[], string> b) { return b.Key.Length.CompareTo(a.Key.Length); });
            var r = new List<Word>(); int fixedN = 0;
            for (int i = 0; i < words.Count; i++)
            {
                bool hit = false;
                foreach (var q in rules)
                {
                    int n = q.Key.Length; if (i + n > words.Count) continue; bool ok = true; for (int k = 0; k < n; k++) if (Key(words[i + k].T).Trim() != q.Key[k]) { ok = false; break; } if (!ok) continue;
                    Word a = words[i], b = words[i + n - 1]; int e = b.T.Length; while (e > 0 && char.IsPunctuation(b.T[e - 1])) e--; string[] to = q.Value.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries); int len = 0; foreach (string t in to) len += t.Length; double at = a.S;
                    for (int k = 0; k < to.Length; k++) { double d = (b.E - a.S) * to[k].Length / len; bool last = k == to.Length - 1; r.Add(new Word { S = at, E = at + d, T = to[k] + (last ? b.T.Substring(e) : ""), EndsSentence = last && b.EndsSentence, Exact = a.Exact }); at += d; }
                    i += n - 1; hit = true; fixedN++; break;
                }
                if (!hit) r.Add(words[i]);
            }
            if (fixedN > 0) Log.W("  поправок по словарю: " + fixedN); return r;
        }
        static string Key(string s) { var b = new StringBuilder(); foreach (char c in s.ToLowerInvariant()) b.Append(c == 'ё' ? 'е' : char.IsLetterOrDigit(c) || c == '-' ? c : ' '); return b.ToString(); }
    }
}
