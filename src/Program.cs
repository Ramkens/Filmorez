using System;
using System.Collections.Generic;
using System.IO;

namespace Filmorez
{
    static class Program
    {
        public static readonly string IniPath = Path.Combine(Tools.AppDir, "filmorez.ini");

        [STAThread]
        static int Main(string[] args)
        {
            try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (Exception) { }
            // вывод в файл или другую программу: у оконного exe нет консоли, кодировку задаём сами
            try { var u = new System.Text.UTF8Encoding(false); Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), u) { AutoFlush = true }); Console.SetError(new StreamWriter(Console.OpenStandardError(), u) { AutoFlush = true }); } catch (Exception) { }
            var files = new List<string>();
            Settings s = Settings.Load(IniPath);
            bool gui = args.Length == 0; string shot = null, watch = null; bool once = false;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "-h" || a == "--help" || a == "/?") { Help(); return 0; }
                if (a == "--uishot" && i + 1 < args.Length) { gui = true; shot = args[++i]; continue; }
                if (a == "--watch" && i + 1 < args.Length) { watch = args[++i]; continue; }
                if (a == "--once") { once = true; continue; }
                if (a == "--nocensor") { s.BlurAds = s.BlurDrugs = s.BlurSmoking = s.BlurWeapons = s.BlurAlcohol = s.BlurNude = false; continue; }
                if (a == "--gui") { gui = true; continue; }
                if (a == "--nocaptions") { s.Captions = false; continue; }
                if (a == "--notrack") { s.Track = false; continue; }
                if (a == "--nobanner") { s.BannerPath = "off"; continue; }
                if (a.StartsWith("--") && i + 1 < args.Length)
                {
                    if (!s.Set(a.Substring(2), args[++i])) { Console.Error.WriteLine("Неизвестная или неверная настройка: " + a); return 2; }
                    continue;
                }
                if (File.Exists(a)) files.Add(a);
                else if (Directory.Exists(a)) foreach (string f in Directory.GetFiles(a)) { if (IsVideo(f)) files.Add(f); }
                else { Console.Error.WriteLine("Файл не найден: " + a); return 2; }
            }
#if !NOUI
            if (gui && Tools.Windows) return Ui.Show(s, files, shot);
#endif
            if (watch != null) return Watch(watch, s, once);
            if (files.Count == 0 && File.Exists(s.Reference))      // только разбор референса
            {
                string sheet; Guard.Level = s.LoadLevel; Tools.Prepare(s, true); Style st = RefAnalyzer.Analyze(s.Reference, s, out sheet);
                Console.WriteLine(Cache.For(s.Reference)); return st == null ? 1 : 0;
            }
            if (files.Count == 0) { Help(); return 1; }
            try
            {
                int last = -1;
                var outs = Pipeline.Run(files, s, delegate(double v) { int p = (int)(v * 100); if (p != last && p % 5 == 0) { last = p; Console.WriteLine("  [" + p + "%]"); } }, null);
                Console.WriteLine("Готово, роликов: " + outs.Count);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine("ОШИБКА: " + e.Message); if (Environment.GetEnvironmentVariable("FILMOREZ_DEBUG") != null) Console.Error.WriteLine(e.ToString()); return 1; }
        }

        /// <summary>Конвейер без окна. once - разобрать то, что уже лежит, и выйти.</summary>
        static int Watch(string dir, Settings s, bool once)
        {
            if (!Directory.Exists(dir)) { Console.Error.WriteLine("Нет папки: " + dir); return 2; }
            var c = new Conveyor(dir); int idle = 0, bad = 0; Console.WriteLine("Слежу за папкой: " + c.Dir);
            while (true)
            {
                string f = c.Next();
                if (f == null) { if (once && ++idle > 2) return bad == 0 ? 0 : 1; System.Threading.Thread.Sleep(2000); continue; }
                idle = 0; bool ok = false;
                try { Console.WriteLine("Готово, роликов: " + Pipeline.Run(new[] { f }, s, null, null).Count); ok = true; }
                catch (Exception e) { bad++; Console.Error.WriteLine("ОШИБКА: " + Path.GetFileName(f) + ": " + e.Message); }
                c.Finish(f, ok, false);
            }
        }

        public static bool IsVideo(string f)
        {
            string e = Path.GetExtension(f).ToLowerInvariant();
            return e == ".mp4" || e == ".mkv" || e == ".avi" || e == ".mov" || e == ".webm" || e == ".m4v" || e == ".ts" || e == ".wmv" || e == ".flv";
        }

        static void Help()
        {
            Console.WriteLine(@"Filmorez - вертикальные ролики из фильмов в стиле референса: сам находит моменты, режет паузы, ставит субтитры, цвет и название.

  Filmorez.exe                       окно программы (Windows)
  Filmorez.exe фильм.mkv             всё автоматически
  Filmorez.exe фильм.mkv --Reference образец.mp4 --Clips 5 --LoadLevel soft

Настройки (--Имя значение): Reference, LoadLevel soft|normal|fast, GradeStrength 0..1, SmartTitle 0|1, TitlePrefix, Mode auto|dialog|loud|all, Clips, ClipSeconds, RangeStart, RangeEnd,
  Language, WhisperModel tiny|base|small|medium, Width, Height, Fps, Crf, Encoder auto|nvenc|qsv|amf|cpu,
  BannerPath, BannerAt, BannerDim, OutputDir ...
  SmoothCuts 0|1, HearMusic 0|1, BlurAds, BlurDrugs, BlurSmoking, BlurWeapons, BlurAlcohol, BlurNude 0|1
Флаги: --nocaptions  --notrack  --nobanner  --nocensor
Конвейер без окна: --watch папка  (с --once: разобрать, что лежит, и выйти)
Субтитры: если рядом с фильмом лежит файл с тем же именем и .srt - берутся из него, иначе распознаются речью.");
        }
    }
}
