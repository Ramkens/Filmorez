using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Filmorez
{
    public class LoadInfo { public double Cpu, RamUsed, RamTotal, VramUsed = -1, VramTotal = -1, OwnRam; }

    /// <summary>Следит за нагрузкой: сколько ядер можно занять, хватает ли памяти, что сейчас с CPU/RAM/VRAM.</summary>
    public static class Guard
    {
        [StructLayout(LayoutKind.Sequential)]
        class MemStat { public uint Len = 64, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirt, AvailVirt, Ext; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MemStat m);
        [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        /// <summary>soft - можно работать и играть, normal - по умолчанию, fast - почти весь процессор.</summary>
        public static string Level = "normal";
        public static double PeakRam, PeakVram = -1;     // ГБ: процессы программы / вся видеопамять

        public static int Threads
        {
            get
            {
                int n = Environment.ProcessorCount;
                int t = Level == "soft" ? n * 3 / 8 : Level == "fast" ? n - 2 : n * 5 / 8;
                return Math.Max(n >= 4 ? 2 : 1, Math.Min(n, t));
            }
        }
        /// <summary>Моделям больше 6 потоков почти ничего не даёт.</summary>
        public static int ModelThreads { get { return Math.Min(6, Threads); } }

        /// <summary>Дочерний процесс: низкий приоритет и только разрешённые ядра (ядра 0-1 остаются системе).</summary>
        public static void Tame(Process p)
        {
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { }
            if (!Tools.Windows) return;
            try
            {
                int n = Environment.ProcessorCount; if (n > 62) return;
                long mask = 0; for (int i = 0; i < Threads; i++) mask |= 1L << (n - 1 - i);
                p.ProcessorAffinity = new IntPtr(mask);
            }
            catch (Exception) { }
        }

        static void Mem(out double total, out double free)
        {
            total = free = 0;
            try
            {
                if (Tools.Windows) { var m = new MemStat(); if (GlobalMemoryStatusEx(m)) { total = m.Total / 1e9; free = m.Avail / 1e9; } return; }
                foreach (string l in File.ReadAllLines("/proc/meminfo"))
                {
                    if (!l.StartsWith("MemTotal") && !l.StartsWith("MemAvailable")) continue;
                    double v = double.Parse(l.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)[1], CultureInfo.InvariantCulture) * 1024 / 1e9;
                    if (l.StartsWith("MemTotal")) total = v; else free = v;
                }
            }
            catch (Exception) { }
        }

        public static double FreeRam { get { double t, f; Mem(out t, out f); return f; } }

        /// <summary>Перед тяжёлой моделью: ждём, пока освободится память. false - не дождались, модель лучше не запускать.</summary>
        public static bool WaitRam(double needGb, string what)
        {
            for (int i = 0; i < 30; i++)
            {
                double f = FreeRam;
                if (f <= 0 || f > needGb + 1.0) return true;
                if (i == 0) Log.W(string.Format(CultureInfo.InvariantCulture, "  свободно {0:0.0} ГБ памяти, для «{1}» нужно {2:0.0} ГБ - жду", f, what, needGb + 1));
                for (int k = 0; k < 10; k++) { if (Tools.Cancel.Requested) throw new OperationCanceledException(); Thread.Sleep(200); }
            }
            Log.W("  памяти так и не хватило: пропускаю «" + what + "»");
            return false;
        }

        static long _idle, _all; static double _cpu; static DateTime _gpuAt = DateTime.MinValue; static double _vu = -1, _vt = -1; static bool _noGpu;

        static void Cpu()
        {
            long idle = 0, all = 0;
            try
            {
                if (Tools.Windows) { long k, u; if (!GetSystemTimes(out idle, out k, out u)) return; all = k + u; }
                else
                {
                    string[] p = File.ReadAllLines("/proc/stat")[0].Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    for (int i = 1; i < p.Length; i++) { long v = long.Parse(p[i]); all += v; if (i == 4 || i == 5) idle += v; }
                }
            }
            catch (Exception) { return; }
            if (_all > 0 && all > _all) _cpu = 100.0 * (1 - (idle - _idle) / (double)(all - _all));
            _idle = idle; _all = all;
        }

        static void Gpu()
        {
            if (_noGpu || (DateTime.Now - _gpuAt).TotalSeconds < 3) return;
            _gpuAt = DateTime.Now;
            try
            {
                var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=memory.used,memory.total --format=csv,noheader,nounits") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                using (Process p = Process.Start(psi))
                {
                    string[] v = p.StandardOutput.ReadLine().Split(',');
                    _vu = double.Parse(v[0], CultureInfo.InvariantCulture) / 1024; _vt = double.Parse(v[1], CultureInfo.InvariantCulture) / 1024;
                    p.WaitForExit(2000);
                }
            }
            catch (Exception) { _noGpu = true; }
        }

        public static LoadInfo Now()
        {
            Cpu(); Gpu();
            double t, f; Mem(out t, out f);
            double own = Tools.RunningRam() / 1e9;
            if (own > PeakRam) PeakRam = own;
            if (_vu > PeakVram) PeakVram = _vu;
            return new LoadInfo { Cpu = Math.Max(0, Math.Min(100, _cpu)), RamTotal = t, RamUsed = t - f, VramUsed = _vu, VramTotal = _vt, OwnRam = own };
        }

        static Timer _timer; public static double CpuAvg; static int _n;
        public static void Watch(bool on)
        {
            if (_timer != null) { _timer.Dispose(); _timer = null; }
            if (!on) return;
            PeakRam = 0; PeakVram = -1; CpuAvg = 0; _n = 0;
            _timer = new Timer(delegate { try { LoadInfo l = Now(); if (++_n > 1) CpuAvg += (l.Cpu - CpuAvg) / (_n - 1); if (Events.Load != null) Events.Load(l); } catch (Exception) { } }, null, 0, 1000);
        }
    }

    /// <summary>Кэш разбора: тот же фильм второй раз не слушаем и не смотрим заново.</summary>
    public static class Cache
    {
        public static string Root
        {
            get
            {
                string d = Environment.GetEnvironmentVariable("FILMOREZ_CACHE");
                return !string.IsNullOrEmpty(d) ? d : Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Filmorez"), "cache");
            }
        }

        /// <summary>Папка фильма: ключ - размер файла и первые/последние 256 КБ, поэтому переименование кэш не сбивает.</summary>
        public static string For(string file)
        {
            using (var md = MD5.Create())
            using (FileStream f = File.OpenRead(file))
            {
                var b = new byte[1 << 19]; int n = f.Read(b, 0, 1 << 18);
                f.Seek(Math.Max(0, f.Length - (1 << 18)), SeekOrigin.Begin); n += f.Read(b, n, 1 << 18);
                byte[] len = BitConverter.GetBytes(f.Length); Buffer.BlockCopy(len, 0, b, Math.Min(n, b.Length - 8), 8);
                string h = BitConverter.ToString(md.ComputeHash(b)).Replace("-", "").Substring(0, 16).ToLowerInvariant();
                string d = Path.Combine(Root, h); Directory.CreateDirectory(d); return d;
            }
        }

        public static long Size()
        {
            long s = 0;
            try { foreach (string f in Directory.GetFiles(Root, "*", SearchOption.AllDirectories)) s += new FileInfo(f).Length; } catch (Exception) { }
            return s;
        }

        /// <summary>Удаляет только папки, которые создала программа (имя - 16 шестнадцатеричных знаков).</summary>
        public static void Clear()
        {
            if (!Directory.Exists(Root)) return;
            foreach (string d in Directory.GetDirectories(Root))
                if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(d), "^[0-9a-f]{16}$")) try { Directory.Delete(d, true); } catch (Exception) { }
        }
    }

    public class PlannedClip { public double Start, End, OutLen; public string Why; }
    public class DoneClip { public string File, Thumb, Title; public double Len, Match = -1; public int Hidden; }

    /// <summary>События для окна: этапы, найденные моменты, готовые ролики, нагрузка.</summary>
    public static class Events
    {
        public static Action<string, double, string> Stage;          // id: tools|style|listen|scan|pick|render, доля 0..1, пояснение
        public static Action<string, double, List<PlannedClip>> Planned;   // фильм, длительность, моменты
        public static Action<List<double[]>, List<double[]>> Music;   // музыка без речи, речь под музыку
        public static Action<Style, string> StyleReady;              // профиль, лист кадров референса (jpg) или null
        public static Action<DoneClip> Clip;
        public static Action<LoadInfo> Load;
        public static void S(string id, double v, string text) { if (Stage != null) Stage(id, v, text); }
    }
}
