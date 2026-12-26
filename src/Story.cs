using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Filmorez
{
    /// <summary>Кусок исходника, который попадает в ролик.</summary>
    public class Seg { public double A, B; public double Len { get { return B - A; } } }

    /// <summary>Ролик как список кусков: паузы между репликами вырезаны.</summary>
    public class Cut
    {
        public List<Seg> Segs = new List<Seg>();
        public List<Word> Words = new List<Word>();        // время уже по ролику
        public List<Word> Src = new List<Word>();          // те же слова, время исходника
        public List<Joint> Joints = new List<Joint>();     // стыки между кусками
        public int KeptMusic, KeptReact;                   // сколько пауз оставлено: музыка, смех/крик/удар
        public double Score; public string Why = "";
        public double Start { get { return Segs[0].A; } }
        public double End { get { return Segs[Segs.Count - 1].B; } }
        public double Len { get { double s = 0; foreach (Seg q in Segs) s += q.Len; return s; } }
        /// <summary>Время исходника -> время ролика; -1, если кусок вырезан.</summary>
        public double Map(double t) { double o = 0; foreach (Seg q in Segs) { if (t < q.A) return -1; if (t <= q.B) return o + t - q.A; o += q.Len; } return -1; }
        /// <summary>Пересчитать слова после сдвига границ.</summary>
        public void Remap()
        {
            if (Src.Count == 0) return; Words.Clear();
            foreach (Word q in Src) { double m = Map(q.S); if (m < 0) m = Map(q.S + 0.04); if (m < 0) m = Map((q.S + q.E) / 2); if (m >= 0) Words.Add(new Word { S = m, E = m + Math.Max(0.05, q.E - q.S), T = q.T, EndsSentence = q.EndsSentence, Exact = q.Exact }); }
        }
        /// <summary>Кадры исходника (от начала ролика) по порядку: куски и после каждого - хвост, который растворится в следующем.</summary>
        public List<int> Frames(int fps)
        {
            var r = new List<int>(); for (int i = 0; i < Segs.Count; i++) { int a = (int)Math.Round((Segs[i].A - Start) * fps), b = (int)Math.Round((Segs[i].B - Start) * fps) + (i < Joints.Count ? Joints[i].Frames : 0); for (int f = a; f < b; f++) r.Add(f); }
            return r;
        }
        public string Text { get { var sb = new StringBuilder(); foreach (Word w in Words) sb.Append(w.T).Append(' '); return sb.ToString().Trim(); } }
    }

    /// <summary>Понимает фильм по речи: слушает целиком, находит законченные сильные куски, убирает паузы.</summary>
    public static class Story
    {
        // ---------- речь всего фильма, частями и с кэшем ----------

        public static List<Word> Listen(string film, MediaInfo mi, Settings s, Action<double> progress)
        {
            string srt = Path.ChangeExtension(film, ".srt");
            if (File.Exists(srt)) { Log.W("  речь: беру готовые субтитры " + Path.GetFileName(srt)); return Asr.FromSrt(File.ReadAllText(srt, Encoding.UTF8), 0, mi.Duration); }
            string cache = Path.Combine(Cache.For(film), "words_" + s.Language + ".tsv"), partial = cache + ".part";
            if (File.Exists(cache)) { double x; return Read(cache, out x); }
            double done = 0; var words = new List<Word>();
            if (File.Exists(partial)) { words = Read(partial, out done); if (done > 0) Log.W("  продолжаю с " + Pipeline.Hms(done)); }
            string tmp = Path.Combine(Path.GetTempPath(), "filmorez_" + Guid.NewGuid().ToString("N").Substring(0, 8)); Directory.CreateDirectory(tmp);
            var sw = System.Diagnostics.Stopwatch.StartNew(); double from = done;
            try
            {
                while (done < mi.Duration - 0.5)
                {
                    double len = Math.Min(Asr.ChunkSeconds, mi.Duration - done);
                    bool last = done + len >= mi.Duration - 0.5;
                    List<Word> w = Asr.Transcribe(film, done, len, s, tmp);
                    double next = done + len;
                    if (!last && w.Count > 3)
                    {   // режем часть по самой длинной паузе в последних 12 секундах, чтобы не разрубить слово
                        double bg = -1; int bi = -1;
                        for (int i = w.Count - 1; i > 0 && w[i].S > len - 12; i--) { double g = w[i].S - w[i - 1].E; if (g > bg) { bg = g; bi = i; } }
                        if (bi > 0 && w[bi].S > 5) { next = done + (bg > 0.6 ? w[bi].S - 0.3 : (w[bi].S + w[bi - 1].E) / 2); w.RemoveRange(bi, w.Count - bi); }
                    }
                    foreach (Word q in w) { q.S += done; q.E += done; words.Add(q); }
                    done = next;
                    Write(partial, words, done);
                    if (progress != null) progress(Math.Min(1, done / mi.Duration));
                }
            }
            finally { try { Directory.Delete(tmp, true); } catch (Exception) { } }
            if (File.Exists(cache)) File.Delete(cache); File.Move(partial, cache);
            Log.W(string.Format(CultureInfo.InvariantCulture, "  речь разобрана: слов {0}, {1:0} с на {2:0} мин звука", words.Count, sw.Elapsed.TotalSeconds, (mi.Duration - from) / 60));
            return words;
        }

        static void Write(string p, List<Word> ws, double done)
        {
            var sb = new StringBuilder(Tools.F(done) + "\n"); foreach (Word w in ws) sb.Append(Tools.F(Math.Round(w.S, 3)) + "\t" + Tools.F(Math.Round(w.E, 3)) + "\t" + (w.EndsSentence ? 1 : 0) + "\t" + w.T.Replace('\t', ' ') + "\n");
            File.WriteAllText(p, sb.ToString(), new UTF8Encoding(false));
        }
        static List<Word> Read(string p, out double done)
        {
            string[] l = File.ReadAllLines(p, Encoding.UTF8); done = double.Parse(l[0], CultureInfo.InvariantCulture); var r = new List<Word>();
            for (int i = 1; i < l.Length; i++) { string[] a = l[i].Split('\t'); if (a.Length == 4) r.Add(new Word { S = double.Parse(a[0], CultureInfo.InvariantCulture), E = double.Parse(a[1], CultureInfo.InvariantCulture), EndsSentence = a[2] == "1", T = a[3], Exact = true }); }
            return r;
        }

        // ---------- выбор моментов ----------

        class Phrase { public int I0, I1; public double S, E, Before, After; public double Junk, Hook; public int Hits; public bool Skip; }

        // Корни слов, вокруг которых обычно строится конфликт. Работает как подсказка, а не как фильтр.
        static readonly Regex Heat = new Regex(@"^(деньг|денег|миллион|миллиард|тысяч|долг|банк|кредит|касс|налог|убь|убил|убий|смерт|умр|умер|кров|труп|оруж|ствол|пистолет|стрел|нож|взрыв|полици|мент|тюрьм|сел[аи]?$|сяд|посад|арест|следств|суд$|суде|адвокат|побег|беги|бежа|украл|кинул|кинуть|обман|врёшь|врешь|врал|предал|предат|подстав|шантаж|угро|секрет|тайн|правд|план$|схем|сделк|услови|люб|ненави|измен|женат|свадьб|беремен|ребен|ребён|отец|отца|брат|месть|отомст|спас|помоги|опасн|бойс|страх|наркот|мафи|бандит|босс|власт|президент|money|kill|dead|murder|police|gun|love|secret|truth|lie|liar|bank|million|blood|prison)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly HashSet<string> Stop = new HashSet<string>("и в во не что он на я с со как а то все она так его но да ты к у же вы за бы по только ее мне было вот от меня еще нет о из ему теперь когда даже ну ли если уже или ни быть был него до вас нибудь уж вам ведь там потом себя ничего ей может они тут где есть надо ней для мы тебя их чем была сам чтоб без будто чего раз тоже себе под будет ж тогда кто этот того потому этого какой ним здесь этом один почти мой тем чтобы нее были куда зачем всех можно при два об другой после над больше тот через эти нас про них какая много разве эту моя свою этой перед иногда лучше чуть том такой им более всегда это давай просто сейчас короче".Split(' '));

        public static string Clean(string w) { return Regex.Replace(w, @"[^\p{L}\p{N}%\-]", "").Trim('-'); }

        public static List<Cut> Plan(List<Word> words, Loud loud, Scan scan, Settings s, double dur, Sense ear)
        {
            var res = new List<Cut>(); if (words.Count < 12) return res;
            double T0 = s.ClipSeconds > 0 ? s.ClipSeconds : s.TargetSeconds, maxGap = Math.Max(0.2, s.MaxGap);
            var ph = Phrases(words, scan, loud, ear);
            var cand = new List<Cut>();
            int want = s.Clips > 0 ? s.Clips : (int)Math.Max(1, Math.Min(24, Math.Round(dur / 270)));
            // из одной серии нужно несколько роликов: если речи мало, делаем их короче, но не короче ~минуты
            double talk = 0; foreach (Phrase p in ph) if (!p.Skip) talk += p.E - p.S + Math.Min(maxGap, p.Before);
            if (s.ClipSeconds <= 0) T0 = Math.Min(T0, Math.Max(72, talk * 0.95 / want));
            // длина - как в референсе, но если сцена короче, берём её целиком, а не тянем
            double[] lens = s.ClipSeconds > 0 || T0 < 60 ? new[] { T0 } : new[] { T0, Math.Max(72, T0 * 0.72), Math.Max(72, T0 * 0.52) };
            foreach (double T in lens)
            for (int i = 0; i < ph.Count; i++)
            {
                if (ph[i].Skip || (ph[i].Before < 0.45 && i > 0)) continue;       // начинаем с начала фразы
                double sum = 0, lastE = ph[i].S; int best = -1; double bestEnd = -1e9;
                for (int j = i; j < ph.Count; j++)
                {
                    if (j > i && scan.IsDead(ph[j - 1].E, ph[j].S + 0.01) && Overlap(scan, ph[j - 1].E, ph[j].S) > 4) break;   // через титры не перепрыгиваем
                    if (ph[j].Skip) continue;
                    if (ph[j].S - lastE > 75) break;                      // далеко друг от друга - уже другая история
                    sum += ph[j].E - ph[j].S + (j > i ? Math.Min(maxGap, ph[j].Before) + 0.15 : 0); lastE = ph[j].E;
                    if (sum > T * 1.12) break;
                    if (sum < T * 0.8 || !words[ph[j].I1].EndsSentence && ph[j].After < 0.8) continue;
                    double e = -1.2 * Math.Abs(sum - T) / T + 0.35 * Math.Min(1, ph[j].After / 2.5) + (words[ph[j].I1].EndsSentence ? 0.25 : 0);
                    if (e > bestEnd) { bestEnd = e; best = j; }
                }
                if (best < 0) continue;
                Cut c = Build(words, ph, i, best, loud, maxGap, T, dur, scan, ear);
                if (c.Len < Math.Min(T * 0.4, 40)) continue;
                Rate(c, ph, i, best, loud, bestEnd, ear); c.Score -= 0.35 * (T0 - T) / T0;
                cand.Add(c);
            }
            // ролики короче минуты берём, только если длиннее в этом фильме ничего нет
            if (s.ClipSeconds <= 0 && T0 >= 60) { var full = cand.FindAll(delegate(Cut c) { return c.Len >= 61; }); if (full.Count > 0) cand = full; }
            cand.Sort(delegate(Cut a, Cut b) { return b.Score.CompareTo(a.Score); });
            foreach (Cut c in cand)
            {
                if (res.Count >= want) break; bool ok = s.Clips > 0 || c.Score > cand[0].Score - 1.4;
                foreach (Cut p in res) { double o = Math.Min(p.End, c.End) - Math.Max(p.Start, c.Start); if (o > 0.12 * Math.Min(p.End - p.Start, c.End - c.Start)) ok = false; }
                if (ok) res.Add(c);
            }
            res.Sort(delegate(Cut a, Cut b) { return a.Start.CompareTo(b.Start); });
            return res;
        }

        static double Overlap(Scan sc, double a, double b) { double s = 0; foreach (double[] d in sc.Dead) s += Math.Max(0, Math.Min(b, d[1]) - Math.Max(a, d[0])); return s; }

        static List<Phrase> Phrases(List<Word> w, Scan scan, Loud loud, Sense ear)
        {
            var r = new List<Phrase>(); int a = 0; bool cyr = Latin(w, 0, w.Count - 1) < 0.4;
            for (int i = 0; i < w.Count; i++)
            {
                bool end = i + 1 == w.Count || w[i].EndsSentence || w[i + 1].S - w[i].E > 0.8;
                if (!end) continue;
                var p = new Phrase { I0 = a, I1 = i, S = w[a].S, E = w[i].E, Before = a == 0 ? 9 : Math.Max(0, w[a].S - w[a - 1].E), After = i + 1 == w.Count ? 9 : Math.Max(0, w[i + 1].S - w[i].E) };
                int junk = 0, n = i - a + 1;
                for (int k = a; k <= i; k++) { string t = Clean(w[k].T).ToLowerInvariant(); if (t.Length == 0) junk++; else if (Heat.IsMatch(t)) p.Hits++; if (Regex.IsMatch(w[k].T, @"\?")) p.Hook += 1; if (w[k].T.IndexOf('!') >= 0) p.Hook += 0.7; }
                p.Junk = junk / (double)n + (scan.IsDead(p.S, p.E) ? 1 : 0); p.Hook += p.Hits * 0.8;
                // пение: громкость почти не проваливается между словами; распознавание там выдаёт бессмыслицу
                if (ear != null) { if (ear.Song(p.S, p.E)) p.Skip = true; }
                else if (loud != null) { double m = (p.S + p.E) / 2, h = Math.Max(4.5, (p.E - p.S) / 2); if (loud.Music(m - h, m + h) > 0.76) p.Skip = true; }
                if (cyr && Latin(w, a, i) > 0.5) p.Skip = true;           // чужой язык посреди русского фильма - почти всегда песня
                if (p.Junk > 0.5) p.Skip = true;
                r.Add(p); a = i + 1;
            }
            return r;
        }

        static double Latin(List<Word> w, int a, int b) { int l = 0; for (int i = a; i <= b; i++) if (Regex.IsMatch(w[i].T, "[A-Za-z]{2}")) l++; return l / (double)Math.Max(1, b - a + 1); }

        static Cut Build(List<Word> w, List<Phrase> ph, int i, int j, Loud loud, double maxGap, double T, double dur, Scan scan, Sense ear)
        {
            var c = new Cut(); double pre = 0.12, post = Math.Min(0.22, maxGap / 2);
            var use = new List<Word>(); for (int p = i; p <= j; p++) if (!ph[p].Skip) for (int k = ph[p].I0; k <= ph[p].I1; k++) use.Add(w[k]);
            Seg cur = null;
            foreach (Word q in use)
            {
                double s0 = Math.Max(0, q.S - pre), e0 = Math.Min(dur, q.E + post);
                if (cur != null && ear != null && q.S - (cur.B - post) > maxGap)
                {   // здесь пауза нужна: под музыкой или когда смеются, кричат, стреляют
                    string why; double a0 = cur.B - post, keep = ear.KeepGap(a0, q.S, maxGap, out why);
                    if (q.S - a0 <= keep) { cur.B = Math.Max(cur.B, e0); if (why == "music") c.KeptMusic++; else c.KeptReact++; continue; }
                    if (why == "react" && ear.ReactAt(a0, a0 + 1.5) > 0.3) { cur.B = Math.Min(a0 + 1.4, s0 - 0.2); c.KeptReact++; }      // реакция сразу после реплики
                }
                if (cur != null && q.S - (cur.B - post) <= maxGap) { cur.B = Math.Max(cur.B, e0); continue; }
                if (cur != null && s0 <= cur.B) { cur.B = Math.Max(cur.B, e0); continue; }
                cur = new Seg { A = s0, B = e0 }; c.Segs.Add(cur);
            }
            // сильные звуковые акценты (удар, выстрел, крик) внутри длинных пауз оставляем короткими вставками
            double budget = c.Len * 0.08, p95 = loud == null ? 1e9 : loud.Pct(0.95); var add = new List<Seg>();
            for (int k = 0; k + 1 < c.Segs.Count && loud != null; k++)
            {
                double g0 = c.Segs[k].B + 0.3, g1 = c.Segs[k + 1].A - 0.3; if (g1 - g0 < 2.5) continue;
                double t = loud.Peak(g0 + 0.4, g1 - 0.8, p95); if (t >= 0 && ear != null && ear.ReactAt(t - 0.5, t + 0.9) < 0.15) continue;      // просто громкая музыка - не событие
                if (t < 0 || budget < 1.4 || scan.IsDead(t - 0.5, t + 1)) continue;
                add.Add(new Seg { A = Math.Max(g0, t - 0.5), B = Math.Min(g1, t + 0.9) }); budget -= 1.4;
            }
            c.Segs.AddRange(add); c.Segs.Sort(delegate(Seg x, Seg y) { return x.A.CompareTo(y.A); });
            Snap(c.Segs);
            c.Src = use; c.Remap();
            return c;
        }

        /// <summary>Границы кусков на сетку 1/30 с: картинка и звук режутся в одной точке и не расходятся.</summary>
        static void Snap(List<Seg> g) { for (int i = 0; i < g.Count; i++) { g[i].A = Math.Round(g[i].A * 30) / 30; g[i].B = Math.Round(g[i].B * 30) / 30; if (i > 0 && g[i].A < g[i - 1].B) g[i].A = g[i - 1].B; } g.RemoveAll(delegate(Seg q) { return q.B - q.A < 0.1; }); }

        static void Rate(Cut c, List<Phrase> ph, int i, int j, Loud loud, double end, Sense ear)
        {
            double src = c.End - c.Start, junk = 0, hits = 0, talk = 0, hook = 0, q = 0; int n = 0;
            var uniq = new HashSet<string>(); int content = 0;
            for (int k = i; k <= j; k++) { if (ph[k].Skip) continue; junk += ph[k].Junk; hits += ph[k].Hits; q += ph[k].Hook; talk += ph[k].E - ph[k].S; n++; if (ph[k].E - ph[i].S < 9) hook += ph[k].Hook; }
            foreach (Word w in c.Words) { string t = Clean(w.T).ToLowerInvariant(); if (t.Length < 3 || Stop.Contains(t)) continue; content++; uniq.Add(t); }
            double rich = content == 0 ? 0 : uniq.Count / (double)content;                 // песни и крики повторяются
            double dense = Math.Min(1, content / Math.Max(1, c.Len) / 1.3);
            double keep = Math.Min(1, c.Len / Math.Max(1, src));                             // сколько осталось после вырезания пауз
            double music = 0; if (ear != null) { foreach (Seg g in c.Segs) music += g.Len * Math.Max(0, ear.MusicAt(g.A, g.B) - ear.SpeechAt(g.A, g.B) * 0.7); music /= Math.Max(1, c.Len); }
            else if (loud != null) { foreach (Seg g in c.Segs) music += g.Len * loud.Music(g.A - 1, g.B + 1); music /= Math.Max(1, c.Len); }
            double dyn = loud == null ? 0 : loud.Dynamics(c.Start, c.End);
            double heat = Math.Min(1, hits / Math.Max(10, content) * 9), emo = Math.Min(1, q / Math.Max(1, n) * 1.2);
            c.Score = 1.0 * dense + 0.9 * rich + 0.8 * heat + 0.5 * emo + 0.35 * Math.Min(1, hook / 2) + 0.5 * keep + 0.4 * dyn + 0.6 * end - 0.9 * music - 1.5 * junk / Math.Max(1, n);
            c.Why = string.Format(CultureInfo.InvariantCulture, "оценка {0:0.00}: смысл {1:0}%, острые слова {2:0}%, эмоции {3:0}%, плотность {4:0}%, музыка громче речи {5:0}%", c.Score, rich * 100, heat * 100, emo * 100, keep * 100, music * 100);
        }
    }
}
