using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Filmorez
{
    public static class Pipeline
    {
        /// <summary>Фильмы -> готовые ролики. progress: 0..1 по всей работе, status: что делаем сейчас.</summary>
        public static List<string> Run(IList<string> films, Settings s0, Action<double> progress, Action<string> status)
        {
            Settings s = s0.Clone(); s.Sanitize();
            Tools.Cancel.Requested = false; Tools.ResetHw(); Guard.Level = s.LoadLevel; Guard.Watch(true);
            Action<string> say = delegate(string t) { if (status != null) status(t); };
            Action<double> prog = delegate(double v) { if (progress != null) progress(Math.Max(0, Math.Min(1, v))); };
            var outputs = new List<string>(); var total = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                say("Проверяю инструменты"); Events.S("tools", 0, "");
                Tools.Prepare(s, s.Captions || s.Mode == "auto"); Events.S("tools", 1, "готово");
                Log.W("Нагрузка: до " + Guard.Threads + " из " + Environment.ProcessorCount + " потоков, приоритет ниже обычного");

                say("Разбираю стиль референса"); string sheet = null; Style st = new Style();
                if (!string.IsNullOrEmpty(s.Reference))
                {
                    if (File.Exists(s.Reference)) st = RefAnalyzer.Analyze(s.Reference, s, out sheet);
                    else Log.W("Референс не найден, беру встроенный профиль: " + s.Reference);
                }
                st.Apply(s); s.Sanitize();
                if (Events.StyleReady != null) Events.StyleReady(st, sheet);
                Events.S("style", 1, st.Source);

                for (int fi = 0; fi < films.Count; fi++)
                {
                    double f0 = 0.04 + 0.96 * fi / films.Count, f1 = 0.04 + 0.96 * (fi + 1) / films.Count;
                    Film(Path.GetFullPath(films[fi]), s, st, outputs, delegate(double v) { prog(f0 + (f1 - f0) * v); }, say);
                }
                prog(1);
                Log.W(string.Format(CultureInfo.InvariantCulture, "Всего {0:0.0} мин. Процессор в среднем {1:0}%, память программы до {2:0.0} ГБ{3}", total.Elapsed.TotalMinutes, Guard.CpuAvg, Guard.PeakRam, Guard.PeakVram >= 0 ? string.Format(CultureInfo.InvariantCulture, ", видеопамять до {0:0.0} ГБ", Guard.PeakVram) : ""));
            }
            finally { Guard.Watch(false); }
            return outputs;
        }

        static void Film(string film, Settings s, Style st, List<string> outputs, Action<double> fp, Action<string> say)
        {
            Log.W("== " + Path.GetFileName(film));
            MediaInfo mi = Tools.Probe(film);
            if (!mi.HasVideo || mi.Duration < 5) throw new Exception("Не похоже на видео: " + film);
            string outDir = string.IsNullOrEmpty(s.OutputDir) ? Path.Combine(Path.GetDirectoryName(film), "Filmorez") : s.OutputDir;
            Directory.CreateDirectory(outDir);

            say("Просматриваю фильм"); Events.S("scan", 0, "");
            Scan scan = Scan.Run(film, mi); Tools.UseCrop(mi, scan); Events.S("scan", 1, ""); fp(0.05);
            if (mi.Pre.Contains("crop=")) Log.W("  чёрная рамка убрана: осталось " + mi.Width + "x" + mi.Height);
            if (scan.LogoX0 >= 0) Log.W("  в углу логотип: камера держит его за кадром, где это возможно");

            List<Word> words = null; Loud loud = null;
            if (mi.HasAudio)
            {
                say("Слушаю фильм"); Events.S("listen", 0, "");
                loud = Loud.Analyze(film, null, mi.Duration);
                bool whole = s.RangeStart < 0 && s.Mode == "auto";
                if (whole && Asr.Ready && Guard.WaitRam(2.5, "распознавание речи")) words = Story.Listen(film, mi, s, delegate(double v) { Events.S("listen", v, ""); fp(0.05 + 0.45 * v); });
                words = Fixes.Apply(words);
                Events.S("listen", 1, "");
            }
            Sense ear = null;
            if (mi.HasAudio && s.HearMusic)
            {
                say("Ищу музыку"); ear = Sense.Analyze(film, mi.Duration, null);
                if (ear != null) Log.W(string.Format(CultureInfo.InvariantCulture, "  музыка или песня без речи: {0:0} с, речь под музыку: {1:0} с", Sense.Total(ear.Songs), Sense.Total(ear.Under)));
                if (ear != null && Events.Music != null) Events.Music(ear.Songs, ear.Under);
            }
            fp(0.5); say("Выбираю моменты"); Events.S("pick", 0, "");
            List<Cut> cuts = new List<Cut>();
            if (words != null) cuts = Story.Plan(words, loud, scan, s, mi.Duration, ear);
            if (cuts.Count == 0) cuts = Plain(film, mi, s, loud, words);
            if (cuts.Count == 0) throw new Exception("Не нашёл подходящих кусков");
            var plan = new List<PlannedClip>();
            foreach (Cut c in cuts) { plan.Add(new PlannedClip { Start = c.Start, End = c.End, OutLen = c.Len, Why = c.Why }); Log.W(string.Format(CultureInfo.InvariantCulture, "  момент {0} - {1}: ролик {2:0} с из {3:0} с, кусков {4}. {5}", Hms(c.Start), Hms(c.End), c.Len, c.End - c.Start, c.Segs.Count, c.Why)); }
            if (Events.Planned != null) Events.Planned(film, mi.Duration, plan);
            Events.S("pick", 1, "роликов: " + cuts.Count);

            var rnd = new Random();
            try {
            for (int ci = 0; ci < cuts.Count; ci++)
            {
                double c0 = 0.5 + 0.5 * ci / cuts.Count, c1 = 0.5 + 0.5 * (ci + 1) / cuts.Count;
                string tag = (ci + 1) + " из " + cuts.Count; int n = ci;
                One(film, mi, cuts[ci], ci + 1, s, st, ear, outDir, rnd, outputs, delegate(double v) { fp(c0 + (c1 - c0) * v); Events.S("render", (n + v) / cuts.Count, "ролик " + tag); }, delegate(string t) { say("Ролик " + tag + ": " + t); });
            }
            } finally { Censor.Free(); }
        }

        /// <summary>Без понимания речи: ручной отрезок, весь фильм подряд, самые громкие места.</summary>
        static List<Cut> Plain(string film, MediaInfo mi, Settings s, Loud loud, List<Word> words)
        {
            var clips = new List<Clip>(); double dl = s.ClipSeconds > 0 ? s.ClipSeconds : s.TargetSeconds;
            if (s.RangeStart >= 0) clips.Add(new Clip { Start = s.RangeStart, End = Math.Min(mi.Duration, s.RangeEnd > s.RangeStart ? s.RangeEnd : s.RangeStart + dl), Why = "вручную" });
            else if (loud != null) clips = loud.Plan(s);
            else { double t = Math.Min(s.SkipStart, mi.Duration * 0.05); int want = s.Clips > 0 ? s.Clips : 3; for (int i = 0; i < want && t + 10 < mi.Duration; i++, t += dl) clips.Add(new Clip { Start = t, End = Math.Min(mi.Duration, t + dl), Why = "без звука" }); }
            var r = new List<Cut>();
            foreach (Clip c in clips)
            {
                if (s.SnapToScenes && s.RangeStart < 0) { c.Start = Scenes.Snap(film, c.Start, 1.5); c.End = Math.Max(c.Start + 5, Scenes.Snap(film, c.End, 1.5)); }
                var q = new Cut { Why = c.Why }; q.Segs.Add(new Seg { A = Math.Round(c.Start * 30) / 30, B = Math.Round(Math.Min(c.End, mi.Duration) * 30) / 30 }); r.Add(q);
                if (words != null) foreach (Word w in words) if (w.S >= q.Start && w.E <= q.End) q.Src.Add(w);
                q.Remap();
            }
            return r;
        }

        static void One(string film, MediaInfo mi, Cut cut, int number, Settings s, Style st, Sense ear, string outDir, Random rnd, List<string> outputs, Action<double> cp, Action<string> say)
        {
            string work = Path.Combine(Path.GetTempPath(), "filmorez_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(work); var sw = System.Diagnostics.Stopwatch.StartNew(); double len = cut.Len;
            try
            {
                if (cut.Words.Count == 0 && mi.HasAudio && Asr.Ready && s.Captions && Guard.WaitRam(2.5, "распознавание речи"))
                {
                    say("распознаю речь"); for (double t = 0; t < len; t += Asr.ChunkSeconds) foreach (Word w in Asr.Transcribe(film, cut.Start + t, Math.Min(Asr.ChunkSeconds, len - t), s, work)) { w.S += t + cut.Start; w.E += t + cut.Start; cut.Src.Add(w); }
                    cut.Src = Fixes.Apply(cut.Src);
                }
                List<double> shots = Scenes.Cuts(film, cut.Start, cut.End - cut.Start + 0.5, 0.15, mi.Pre, Tools.Hw(s, film)).ConvertAll(delegate(double c) { return c + cut.Start; });
                Smooth.Polish(cut, shots, ear, s); len = cut.Len; int soft = 0; foreach (Joint j in cut.Joints) if (j.Frames > 0) soft++;
                string joints = "стыков " + cut.Joints.Count + ", из них с растворением " + soft + "; пауз оставлено: под музыку " + cut.KeptMusic + ", на смех, крик или удар " + cut.KeptReact; Log.W("  монтаж: " + joints);
                bool hasAss = false; var cues = new List<Cue>();
                if (s.Captions && st.Captions && cut.Words.Count > 0)
                {
                    var ws = new List<Word>(); foreach (Word w in cut.Words) ws.Add(new Word { S = w.S, E = w.E, T = w.T, EndsSentence = w.EndsSentence, Exact = w.Exact });
                    cues = Captions.Chunk(ws, s); hasAss = cues.Count > 0;
                    if (hasAss)
                    {
                        File.WriteAllText(Path.Combine(work, "captions.ass"), Captions.Ass(cues, s.Width, s.Height, s), new UTF8Encoding(false));
                        string fd = Path.Combine(work, "fonts"); Directory.CreateDirectory(fd);
                        if (Tools.FontsDir != null) foreach (string f in Directory.GetFiles(Tools.FontsDir, "*.ttf")) File.Copy(f, Path.Combine(fd, Path.GetFileName(f)), true);
                    }
                }
                say("придумываю название"); string title = Namer.Make(cut, film, st, s, work, number);
                Log.W("Ролик " + number + ": " + title); cp(0.12);
                say("кадрирую");
                Reframe.Result rf = Reframe.Analyze(film, mi, cut.Start, cut.End - cut.Start, s, Path.Combine(work, "crop.cmd"), cut, shots);
                if (rf != null) Log.W("  планов " + rf.Shots + ", камера на герое в " + rf.Faces + ", экраны " + rf.Screens + "; плашек " + cues.Count);
                cp(0.2); var hidden = new List<string>(); bool mask = false;
                if (s.AnyCensor)
                {
                    say("ищу рекламу и запрещённое"); List<Zone> zones = Censor.Analyze(film, mi, cut, shots, s, delegate(double v) { cp(0.2 + 0.1 * v); });
                    mask = Censor.Mask(zones, cut, s.Fps, Path.Combine(work, "mask.yuv")); if (mask) hidden = Censor.Report(zones, cut); foreach (string h in hidden) Log.W("  размыто " + h); if (hidden.Count == 0) Log.W("  рекламы и запрещённого не нашёл");
                }
                cp(0.3); say("подгоняю цвет");
                bool lut = Grade.Build(film, mi, cut, st, s, work, shots);
                if (mi.HasAudio) Sound.Cut(film, cut, Path.Combine(work, "sound.wav"));
                cp(0.35);
                BannerAsset banner = Render.PickBanner(s, rnd); double at = 0;
                if (banner != null) { at = Render.BannerTime(cut, cues, len * s.BannerAt / 100); Log.W("  баннер " + Path.GetFileName(banner.Path) + " на " + Hms(at)); }
                say("собираю видео");
                string tmp = Path.Combine(work, "out.mp4"), dst = Unique(outDir, title);
                Render.Clip(film, mi, cut, s, work, rf, hasAss, lut, mask, banner, at, tmp, delegate(double v) { cp(0.35 + 0.65 * v); });
                Score sc = null;
                if (s.SelfCheck) { say("сверяю с референсом"); sc = Check.Run(tmp, st, s, work); Log.W("  сверка с референсом: " + sc.Total + " из 100"); }
                File.Move(tmp, dst); outputs.Add(dst);
                var sb = new StringBuilder();
                sb.AppendLine(title); sb.AppendLine(); sb.AppendLine("Источник: " + Path.GetFileName(film)); sb.AppendLine("Фрагмент: " + Hms(cut.Start) + " - " + Hms(cut.End) + ", в ролике " + (int)len + " с"); sb.AppendLine("Почему выбран: " + cut.Why); sb.AppendLine("Монтаж: " + joints); if (hidden.Count > 0) sb.AppendLine("Размыто (проверьте перед публикацией):\r\n  " + string.Join("\r\n  ", hidden.ToArray())); sb.AppendLine(); if (sc != null) sb.AppendLine(Check.Text(sc)); sb.AppendLine(cut.Text);
                File.WriteAllText(Path.ChangeExtension(dst, ".txt"), sb.ToString(), new UTF8Encoding(true));
                string thumb = Path.Combine(Cache.For(film), "thumb_" + (int)cut.Start + ".jpg"), err;
                Tools.Run(Tools.Ffmpeg, new[] { "-v", "error", "-nostdin", "-y", "-ss", Tools.F(Math.Min(2, len / 2)), "-i", dst, "-frames:v", "1", "-vf", "scale=240:-2", thumb }, null, out err, null);
                if (Events.Clip != null) Events.Clip(new DoneClip { File = dst, Thumb = File.Exists(thumb) ? thumb : null, Title = title, Len = len, Hidden = hidden.Count, Match = sc == null ? -1 : sc.Total });
                Log.W("  готово за " + (int)sw.Elapsed.TotalSeconds + " с");
            }
            finally { if (Environment.GetEnvironmentVariable("FILMOREZ_KEEP") != null) Log.W("work " + work); else try { Directory.Delete(work, true); } catch (Exception) { } }
        }

        static string Unique(string dir, string title)
        {
            string p = Path.Combine(dir, title + ".mp4"); for (int i = 2; File.Exists(p); i++) p = Path.Combine(dir, title + " (" + i + ").mp4"); return p;
        }

        public static string Hms(double t)
        {
            int s = (int)t;
            return string.Format("{0}:{1:00}:{2:00}", s / 3600, s / 60 % 60, s % 60);
        }
    }
}
