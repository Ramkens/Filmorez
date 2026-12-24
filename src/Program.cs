using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace Filmorez
{
    static class Program
    {
        public static readonly string IniPath = Path.Combine(Tools.AppDir, "filmorez.ini");

        [STAThread]
        static int Main(string[] args)
        {
            try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (Exception) { }
            var files = new List<string>();
            Settings s = Settings.Load(IniPath);
            bool gui = args.Length == 0;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "-h" || a == "--help" || a == "/?") { Help(); return 0; }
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
            if (gui && Tools.Windows)
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(s, files));
                return 0;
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

        public static bool IsVideo(string f)
        {
            string e = Path.GetExtension(f).ToLowerInvariant();
            return e == ".mp4" || e == ".mkv" || e == ".avi" || e == ".mov" || e == ".webm" || e == ".m4v" || e == ".ts" || e == ".wmv" || e == ".flv";
        }

        static void Help()
        {
            Console.WriteLine(@"Filmorez - вертикальные ролики из фильмов: нарезка по звуку, субтитры, слежение, баннер.

  Filmorez.exe                       окно программы (Windows)
  Filmorez.exe фильм.mkv             всё автоматически
  Filmorez.exe фильм.mkv --Clips 5 --ClipSeconds 120 --Mode dialog --Language ru

Настройки (--Имя значение): Mode auto|dialog|loud|all, Clips, ClipSeconds, RangeStart, RangeEnd,
  Language, WhisperModel tiny|base|small|medium, Width, Height, Fps, Crf, Encoder auto|nvenc|qsv|amf|cpu,
  BannerPath, BannerAt, BannerDim, OutputDir ...
Флаги: --nocaptions  --notrack  --nobanner
Субтитры: если рядом с фильмом лежит файл с тем же именем и .srt - берутся из него, иначе распознаются речью.");
        }
    }
}
