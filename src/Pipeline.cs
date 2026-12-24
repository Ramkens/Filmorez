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
        /// <summary>Фильм -> несколько вертикальных роликов. progress: 0..1 по всей работе, status: что делаем сейчас.</summary>
        public static List<string> Run(IList<string> films, Settings s, Action<double> progress, Action<string> status)
        {
            s.Sanitize();
            Tools.Cancel.Requested = false;
            Tools.Prepare(s, s.Captions);
            var outputs = new List<string>();
            var rnd = new Random();
            for (int fi = 0; fi < films.Count; fi++)
            {
                string film = Path.GetFullPath(films[fi]);
                double f0 = fi / (double)films.Count, f1 = (fi + 1) / (double)films.Count;
                Action<double> fp = delegate(double v) { if (progress != null) progress(f0 + (f1 - f0) * v); };
                Log.W("== " + Path.GetFileName(film));
                MediaInfo mi = Tools.Probe(film);
                if (!mi.HasVideo || mi.Duration < 5) throw new Exception("Не похоже на видео: " + film);
                string outDir = string.IsNullOrEmpty(s.OutputDir) ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(film)), "Filmorez") : s.OutputDir;
                Directory.CreateDirectory(outDir);
                string baseName = Regex.Replace(Path.GetFileNameWithoutExtension(film), @"[^\p{L}\p{N} ._\-]", "").Trim();
                if (baseName.Length > 60) baseName = baseName.Substring(0, 60).Trim();
                if (baseName.Length == 0) baseName = "film";

                List<Clip> clips = new List<Clip>();
                if (s.RangeStart >= 0)
                    clips.Add(new Clip { Start = s.RangeStart, End = Math.Min(mi.Duration, s.RangeEnd > s.RangeStart ? s.RangeEnd : s.RangeStart + (s.ClipSeconds > 0 ? s.ClipSeconds : 120)), Why = "вручную" });
                else if (mi.HasAudio)
                {
                    if (status != null) status("Слушаю фильм, ищу лучшие моменты...");
                    Log.W("Анализ звука (режим: " + s.Mode + ")...");
                    Loud l = Loud.Analyze(film, delegate(double v) { fp(0.15 * v); }, mi.Duration);
                    clips = l.Plan(s);
                }
                else
                {
                    double t = Math.Min(s.SkipStart, mi.Duration * 0.05);
                    double cl = s.ClipSeconds > 0 ? s.ClipSeconds : 120;
                    for (int i = 0; i < s.Clips && t + 10 < mi.Duration; i++, t += cl) clips.Add(new Clip { Start = t, End = Math.Min(mi.Duration, t + cl), Why = "без звука" });
                }
                if (clips.Count == 0) throw new Exception("Не нашёл подходящих кусков");
                Log.W("Найдено роликов: " + clips.Count);

                for (int ci = 0; ci < clips.Count; ci++)
                {
                    Clip c = clips[ci];
                    double c0 = 0.15 + 0.85 * ci / clips.Count, c1 = 0.15 + 0.85 * (ci + 1) / clips.Count;
                    Action<double> cp = delegate(double v) { fp(c0 + (c1 - c0) * v); };
                    string tag = (ci + 1).ToString("00");
                    if (status != null) status("Ролик " + tag + " из " + clips.Count);
                    if (s.SnapToScenes && s.RangeStart < 0)
                    {
                        c.Start = Scenes.Snap(film, c.Start, 1.5);
                        c.End = Math.Max(c.Start + 5, Scenes.Snap(film, c.End, 1.5));
                    }
                    c.End = Math.Min(c.End, mi.Duration);
                    double len = c.End - c.Start;
                    Log.W(string.Format(CultureInfo.InvariantCulture, "Ролик {0}: {1} - {2} ({3:0}с) {4}", tag, Hms(c.Start), Hms(c.End), len, c.Why));

                    string work = Path.Combine(Path.GetTempPath(), "filmorez_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(work);
                    try
                    {
                        bool hasAss = false; var cues = new List<Cue>();
                        if (s.Captions)
                        {
                            if (status != null) status("Ролик " + tag + ": распознаю речь");
                            List<Word> words = Asr.Transcribe(film, c.Start, len, s, work, null);
                            cues = Captions.Chunk(words, s);
                            Log.W("  плашек субтитров: " + cues.Count);
                            if (cues.Count > 0)
                            {
                                File.WriteAllText(Path.Combine(work, "captions.ass"), Captions.Ass(cues, s.Width, s.Height, s), new UTF8Encoding(false));
                                hasAss = true;
                                if (Tools.FontsDir != null)
                                {
                                    string fd = Path.Combine(work, "fonts"); Directory.CreateDirectory(fd);
                                    foreach (string f in Directory.GetFiles(Tools.FontsDir, "*.ttf")) File.Copy(f, Path.Combine(fd, Path.GetFileName(f)), true);
                                }
                            }
                        }
                        cp(0.1);
                        if (status != null) status("Ролик " + tag + ": кадрирую");
                        Reframe.Result rf = Reframe.Analyze(film, mi, c.Start, len, s, Path.Combine(work, "crop.cmd"));
                        if (rf != null) Log.W("  кадр " + s.Width + "x" + s.Height + ": планов " + rf.Shots + (s.Track ? ", умная камера: лицо " + rf.Faces + ", экран " + rf.Screens + " планов" : ", по центру"));
                        cp(0.2);
                        BannerAsset banner = Render.PickBanner(s, rnd);
                        double at = 0;
                        if (banner != null)
                        {
                            at = len * Math.Max(0.05, Math.Min(0.95, (s.BannerAt + (rnd.NextDouble() * 2 - 1) * s.BannerJitter) / 100.0));
                            Log.W("  баннер: " + Path.GetFileName(banner.Path) + " на " + Hms(at));
                        }
                        string outFile = Path.Combine(outDir, baseName + " - clip " + tag + ".mp4");
                        if (status != null) status("Ролик " + tag + ": собираю видео");
                        Render.Clip(film, mi, c.Start, len, s, work, rf, hasAss, banner, at, outFile, delegate(double v) { cp(0.2 + 0.8 * v); });
                        outputs.Add(outFile);
                        var sb = new StringBuilder();
                        sb.AppendLine("Источник: " + Path.GetFileName(film));
                        sb.AppendLine("Фрагмент: " + Hms(c.Start) + " - " + Hms(c.End));
                        sb.AppendLine("Почему выбран: " + c.Why);
                        sb.AppendLine();
                        foreach (Cue q in cues) sb.AppendLine(q.Text.Replace("\\N", " "));
                        File.WriteAllText(Path.ChangeExtension(outFile, ".txt"), sb.ToString(), new UTF8Encoding(true));
                        Log.W("  готово: " + outFile);
                    }
                    finally { try { Directory.Delete(work, true); } catch (Exception) { } }
                }
            }
            if (progress != null) progress(1);
            return outputs;
        }

        public static string Hms(double t)
        {
            int s = (int)t;
            return string.Format("{0}:{1:00}:{2:00}", s / 3600, s / 60 % 60, s % 60);
        }
    }
}
