using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Filmorez
{
    public static class Log
    {
        public static Action<string> Sink = delegate(string s) { Console.WriteLine(s); };
        public static void W(string s) { Sink(s); }
    }

    public class MediaInfo
    {
        public double Duration;
        public int Width, Height;
        public double Fps = 25;
        public bool HasAudio, HasVideo;
        public string Pre = "";                 // crop=... если у исходника чёрная рамка; Width/Height тогда - уже без рамки
        public double LogoX0 = -1, LogoX1 = -1; // логотип канала, доли ширины
        public string VideoCodec = "";
    }

    public class Cancel { public volatile bool Requested; }

    /// <summary>Поиск и автоскачивание ffmpeg, whisper и модели; запуск процессов.</summary>
    public static class Tools
    {
        public static readonly string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        public static string Llama, LlmModel; public static string Ffmpeg, Whisper, WhisperGpu, Model, FontsDir, Sherpa, ParakeetDir;
        public static Cancel Cancel = new Cancel();
        static readonly List<Process> Running = new List<Process>();

        public static bool Windows { get { return Path.DirectorySeparatorChar == '\\'; } }
        public static string F(double v) { return v.ToString("0.######", CultureInfo.InvariantCulture); }

        static string Find(string name)
        {
            foreach (string d in new[] { AppDir, Path.Combine(AppDir, "tools"), Path.Combine(Path.Combine(AppDir, "tools"), "whisper") })
            { string c = Path.Combine(d, name); if (File.Exists(c)) return c; }
            foreach (string d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try { if (d.Trim().Length == 0) continue; string c = Path.Combine(d.Trim(), name); if (File.Exists(c)) return c; }
                catch (ArgumentException) { }
            }
            return null;
        }

        /// <summary>Находит инструменты; недостающее на Windows скачивает само.</summary>
        public static void Prepare(Settings s, bool needAsr)
        {
            try { ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)768; } catch (Exception) { }
            string tools = Path.Combine(AppDir, "tools");
            string env = Environment.GetEnvironmentVariable("FILMOREZ_FFMPEG");
            Ffmpeg = !string.IsNullOrEmpty(env) && File.Exists(env) ? env : Find(Windows ? "ffmpeg.exe" : "ffmpeg");
            if (Ffmpeg == null)
            {
                if (!Windows) throw new Exception("ffmpeg не найден. Установи его: sudo apt install ffmpeg");
                Directory.CreateDirectory(tools);
                Log.W("Скачиваю ffmpeg (один раз, ~80 МБ)...");
                string zip = Path.Combine(tools, "ffmpeg.zip");
                Download("https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip", zip);
                string tmp = Path.Combine(tools, "ff_tmp");
                if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                ZipFile.ExtractToDirectory(zip, tmp);
                foreach (string f in Directory.GetFiles(tmp, "ffmpeg.exe", SearchOption.AllDirectories)) { File.Copy(f, Path.Combine(tools, "ffmpeg.exe"), true); break; }
                Directory.Delete(tmp, true); File.Delete(zip);
                Ffmpeg = Path.Combine(tools, "ffmpeg.exe");
            }
            FontsDir = Path.Combine(AppDir, "fonts");
            if (!Directory.Exists(FontsDir)) FontsDir = null;
            if (s.SmartTitle) Namer.Prepare(tools);
            Censor.Prepare(s, tools);
            if (!needAsr) return;
            Sherpa = null; ParakeetDir = null;
            if (Parakeet.Supports(s.Language)) PrepareParakeet(tools);
            if (Sherpa != null && ParakeetDir != null) return;     // лёгкая модель готова - whisper не нужен
            Whisper = Find(Windows ? "whisper-cli.exe" : "whisper-cli") ?? Find(Windows ? "main.exe" : "whisper-cpp");
            if (Whisper == null && Windows) Whisper = DownloadWhisper(tools);
            WhisperGpu = Windows ? PrepareGpu(tools) : null;
            string mname = "ggml-" + s.WhisperModel + ".bin";
            Model = Find(mname);
            if (Model == null && Whisper != null)
            {
                Directory.CreateDirectory(tools);
                Log.W("Скачиваю модель распознавания речи " + s.WhisperModel + " (один раз)...");
                string dst = Path.Combine(tools, mname);
                try { Download("https://huggingface.co/ggerganov/whisper.cpp/resolve/main/" + mname, dst); Model = dst; }
                catch (Exception e) { Log.W("Модель не скачалась: " + e.Message); }
            }
        }

        /// <summary>Whisper на видеокарте (Vulkan: AMD/NVIDIA/Intel). Сборка лежит в релизе tools; не вышло - работаем на процессоре.</summary>
        static string PrepareGpu(string tools)
        {
            try
            {
                string dir = Path.Combine(tools, "whisper-gpu"), exe = Path.Combine(dir, "whisper-cli.exe"), none = Path.Combine(tools, "whisper-gpu.none");
                if (File.Exists(exe)) return exe;
                if (File.Exists(none) && (DateTime.Now - File.GetLastWriteTime(none)).TotalDays < 3) return null;
                if (!File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll"))) return null;
                Directory.CreateDirectory(tools);
                Log.W("Скачиваю ускорение речи на видеокарте (один раз)...");
                string zip = Path.Combine(tools, "whisper-gpu.zip"), tmp = Path.Combine(tools, "wg_tmp");
                try
                {
                    Download("https://github.com/Ramkens/Filmorez/releases/download/tools/whisper-vulkan-x64.zip", zip);
                    if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                    ZipFile.ExtractToDirectory(zip, tmp);
                    string[] f = Directory.GetFiles(tmp, "whisper-cli.exe", SearchOption.AllDirectories);
                    if (f.Length == 0) throw new Exception("нет whisper-cli.exe");
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    Directory.CreateDirectory(dir);
                    foreach (string x in Directory.GetFiles(Path.GetDirectoryName(f[0]))) File.Copy(x, Path.Combine(dir, Path.GetFileName(x)), true);
                    return exe;
                }
                finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); if (File.Exists(zip)) File.Delete(zip); } catch (Exception) { } }
            }
            catch (Exception e)
            {
                Log.W("Ускорение на видеокарте недоступно (" + e.Message + ") - работаю на процессоре");
                try { File.WriteAllText(Path.Combine(tools, "whisper-gpu.none"), "x"); } catch (Exception) { }
                return null;
            }
        }


        /// <summary>Parakeet TDT 0.6b v3 (int8) через sherpa-onnx: русский/английский и др., в разы легче whisper large.</summary>
        static void PrepareParakeet(string tools)
        {
            try
            {
                string exeName = Windows ? "sherpa-onnx-offline.exe" : "sherpa-onnx-offline";
                string exe = Find(exeName);
                string dir = Path.Combine(tools, "sherpa");
                if (exe == null && Windows)
                {
                    string[] vers = { "v2.0.4", "v2.0.3", "v2.0.1", "v2.0.0", "v1.12.30" };
                    foreach (string v in vers)
                    {
                        try
                        {
                            Directory.CreateDirectory(tools);
                            Log.W("Скачиваю лёгкое распознавание речи (sherpa-onnx " + v + ", один раз, ~30 МБ)...");
                            string a = Path.Combine(tools, "sherpa.tar.bz2");
                            Download("https://github.com/k2-fsa/sherpa-onnx/releases/download/" + v + "/sherpa-onnx-" + v + "-win-x64-shared-MD-Release.tar.bz2", a);
                            if (Directory.Exists(dir)) Directory.Delete(dir, true);
                            Directory.CreateDirectory(dir);
                            Untar(a, dir); File.Delete(a);
                            string[] f = Directory.GetFiles(dir, exeName, SearchOption.AllDirectories);
                            if (f.Length > 0) { exe = f[0]; break; }
                        }
                        catch (Exception e) { Log.W("  не вышло (" + e.Message + "), пробую другую версию"); }
                    }
                }
                if (exe == null) return;
                string model = FindDir("sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8");
                if (model == null && Windows)
                {
                    Directory.CreateDirectory(tools);
                    Log.W("Скачиваю модель Parakeet (один раз, ~490 МБ)...");
                    string a = Path.Combine(tools, "parakeet.tar.bz2");
                    Download("https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8.tar.bz2", a);
                    Untar(a, tools); File.Delete(a);
                    model = FindDir("sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8");
                }
                if (model == null || !File.Exists(Path.Combine(model, "tokens.txt"))) return;
                Sherpa = exe; ParakeetDir = model;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e) { Log.W("Parakeet недоступен (" + e.Message + ") - будет whisper"); Sherpa = null; ParakeetDir = null; }
        }

        public static string FindIn(string name) { return Find(name); }
        static string FindDir(string name)
        {
            foreach (string b in new[] { Path.Combine(AppDir, "tools"), AppDir, Environment.CurrentDirectory, Path.Combine(Environment.CurrentDirectory, "tools") })
            { string d = Path.Combine(b, name); if (Directory.Exists(d)) return d; }
            return null;
        }

        /// <summary>.tar.bz2 распаковывает встроенный в Windows 10+ tar.exe.</summary>
        public static void Untar(string archive, string dest)
        {
            string err;
            int c = Run("tar", new[] { "-xjf", archive, "-C", dest }, null, out err, null);
            if (c != 0) throw new Exception("tar: " + Tail(err));
        }
        static string Tail(string s) { s = (s ?? "").Trim(); return s.Length > 200 ? s.Substring(s.Length - 200) : s; }

        static string DownloadWhisper(string tools)
        {
            Directory.CreateDirectory(tools);
            string dir = Path.Combine(tools, "whisper");
            string[] urls = {
                "https://github.com/ggml-org/whisper.cpp/releases/latest/download/whisper-bin-x64.zip",
                "https://github.com/ggml-org/whisper.cpp/releases/download/v1.8.2/whisper-bin-x64.zip",
                "https://github.com/ggml-org/whisper.cpp/releases/download/v1.7.6/whisper-bin-x64.zip" };
            foreach (string u in urls)
            {
                try
                {
                    Log.W("Скачиваю распознавание речи (whisper.cpp)...");
                    string zip = Path.Combine(tools, "whisper.zip");
                    Download(u, zip);
                    string tmp = Path.Combine(tools, "wh_tmp");
                    if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
                    ZipFile.ExtractToDirectory(zip, tmp);
                    string exe = null;
                    foreach (string n in new[] { "whisper-cli.exe", "main.exe" })
                    { string[] f = Directory.GetFiles(tmp, n, SearchOption.AllDirectories); if (f.Length > 0) { exe = f[0]; break; } }
                    if (exe == null) throw new Exception("в архиве нет whisper-cli.exe");
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    Directory.CreateDirectory(dir);
                    foreach (string f in Directory.GetFiles(Path.GetDirectoryName(exe))) File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), true);
                    Directory.Delete(tmp, true); File.Delete(zip);
                    return Path.Combine(dir, Path.GetFileName(exe));
                }
                catch (Exception e) { Log.W("Не вышло (" + e.Message + "), пробую другой адрес"); }
            }
            return null;
        }

        public static void Download(string url, string dst)
        {
            string part = dst + ".part";
            using (var wc = new WebClient())
            {
                wc.Headers[HttpRequestHeader.UserAgent] = "Filmorez";
                long got = 0; Exception fail = null; string name = Path.GetFileName(dst); int lastPct = -1;
                using (var ev = new System.Threading.ManualResetEvent(false))
                {
                    wc.DownloadProgressChanged += delegate(object o, DownloadProgressChangedEventArgs e) { got = e.BytesReceived; if (e.ProgressPercentage != lastPct) { lastPct = e.ProgressPercentage; Events.S("tools", lastPct / 100.0, name + " " + lastPct + "%"); } };
                    wc.DownloadFileCompleted += delegate(object o, System.ComponentModel.AsyncCompletedEventArgs e) { fail = e.Error; ev.Set(); };
                    wc.DownloadFileAsync(new Uri(url), part);
                    while (!ev.WaitOne(300)) if (Cancel.Requested) wc.CancelAsync();
                }
                if (Cancel.Requested) { try { File.Delete(part); } catch (Exception) { } throw new OperationCanceledException(); }
                if (fail != null) throw fail;
            }
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(part, dst);
        }

        // ---------- запуск процессов ----------

        public static string Q(string a)
        {
            if (a.Length > 0 && Regex.IsMatch(a, @"^[A-Za-z0-9._:/\\=+\-]+$")) return a;
            return "\"" + a.Replace("\"", "\\\"") + "\"";
        }

        static Process Start(string exe, IEnumerable<string> args, string cwd, bool redirectOut)
        {
            var sb = new StringBuilder();
            foreach (string a in args) { if (sb.Length > 0) sb.Append(' '); sb.Append(Q(a)); }
            var psi = new ProcessStartInfo(exe, sb.ToString());
            psi.UseShellExecute = false; psi.CreateNoWindow = true;
            psi.RedirectStandardError = true; psi.RedirectStandardOutput = redirectOut;
            if (!string.IsNullOrEmpty(cwd)) psi.WorkingDirectory = cwd;
            var p = Process.Start(psi);
            Guard.Tame(p);   // компьютер остаётся отзывчивым
            lock (Running) Running.Add(p);
            return p;
        }

        static void Done(Process p) { lock (Running) Running.Remove(p); }

        /// <summary>Сколько памяти сейчас занимают программа и её процессы, байт.</summary>
        public static double RunningRam()
        {
            double s = 0; try { using (Process me = Process.GetCurrentProcess()) s = me.WorkingSet64; } catch (Exception) { }
            lock (Running) foreach (Process p in Running) { try { p.Refresh(); s += p.WorkingSet64; } catch (Exception) { } }
            return s;
        }

        static bool? _hw;
        /// <summary>Аргументы декодирования на видеокарте, если она с этим файлом справляется.</summary>
        public static string[] Hw(Settings s, string film)
        {
            if (!s.HwDecode || !Windows) return new string[0];
            if (_hw == null)
            {
                string err; int c = Run(Ffmpeg, new[] { "-hide_banner", "-nostdin", "-v", "error", "-hwaccel", "auto", "-i", film, "-an", "-frames:v", "3", "-f", "null", "-" }, null, out err, null);
                _hw = c == 0; Log.W(_hw.Value ? "Декодирование: видеокарта, если умеет этот формат" : "Декодирование: процессор");
            }
            return _hw.Value ? new[] { "-hwaccel", "auto" } : new string[0];
        }
        /// <summary>Дальше работаем с картинкой без чёрной рамки.</summary>
        public static void UseCrop(MediaInfo mi, Scan sc)
        {
            mi.LogoX0 = sc.LogoX0; mi.LogoX1 = sc.LogoX1;
            if (sc.CropW < 64 || sc.CropH < 64 || (sc.CropW >= mi.Width - 2 && sc.CropH >= mi.Height - 2)) return;
            mi.Pre += "crop=" + sc.CropW + ":" + sc.CropH + ":" + sc.CropX + ":" + sc.CropY + ","; mi.Width = sc.CropW; mi.Height = sc.CropH;
        }
        public static void ResetHw() { _hw = null; }

        public static void KillAll()
        {
            Cancel.Requested = true;
            lock (Running) foreach (Process p in Running) { try { p.Kill(); } catch (Exception) { } }
        }

        static readonly Regex TimeRe = new Regex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);

        /// <summary>Запуск с чтением stderr целиком. onProgress получает секунды из строки time=.</summary>
        public static int Run(string exe, IEnumerable<string> args, string cwd, out string err, Action<double> onProgress, Action<string> onText = null, Action<string> onOut = null)
        {
            if (Cancel.Requested) throw new OperationCanceledException();
            Process p = Start(exe, args, cwd, onOut != null);
            System.Threading.Thread ot = null;
            if (onOut != null)
            {
                ot = new System.Threading.Thread(delegate() { try { using (var r = new StreamReader(p.StandardOutput.BaseStream, Encoding.UTF8)) onOut(r.ReadToEnd()); } catch (Exception) { } });
                ot.IsBackground = true; ot.Start();
            }
            var sb = new StringBuilder();
            var buf = new char[4096];
            var rd = p.StandardError;
            var line = new StringBuilder();
            int n;
            while ((n = rd.Read(buf, 0, buf.Length)) > 0)
            {
                sb.Append(buf, 0, n);
                if (onText != null) onText(new string(buf, 0, n));
                if (onProgress != null)
                {
                    line.Append(buf, 0, n);
                    string cur = line.ToString();
                    Match m = null;
                    foreach (Match mm in TimeRe.Matches(cur)) m = mm;
                    if (m != null)
                    {
                        onProgress(int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture));
                        line.Length = 0;
                    }
                    else if (line.Length > 2000) line.Remove(0, 1000);
                }
            }
            p.WaitForExit(); if (ot != null) ot.Join(5000);
            Done(p);
            if (Cancel.Requested) throw new OperationCanceledException();
            err = sb.ToString();
            return p.ExitCode;
        }

        /// <summary>Запуск ffmpeg с чтением бинарного stdout кусками (звук, кадры для анализа).</summary>
        public static void Stream(IEnumerable<string> args, Action<byte[], int> onData)
        {
            Process p = Start(Ffmpeg, args, null, true);
            p.ErrorDataReceived += delegate { };
            var errTask = new System.Threading.Thread(delegate() { try { p.StandardError.ReadToEnd(); } catch (Exception) { } });
            errTask.IsBackground = true; errTask.Start();
            var buf = new byte[1 << 16];
            var s = p.StandardOutput.BaseStream;
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                if (Cancel.Requested) { try { p.Kill(); } catch (Exception) { } break; }
                onData(buf, n);
            }
            p.WaitForExit(); Done(p);
            if (Cancel.Requested) throw new OperationCanceledException();
        }

        public static MediaInfo Probe(string file)
        {
            string err;
            Run(Ffmpeg, new[] { "-hide_banner", "-nostdin", "-i", file }, null, out err, null);
            var mi = new MediaInfo();
            Match m = Regex.Match(err, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (m.Success) mi.Duration = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            foreach (string l in err.Split('\n'))
            {
                if (l.Contains("Audio:") && l.Contains("Stream #")) mi.HasAudio = true;
                if (l.Contains("Video:") && l.Contains("Stream #") && !mi.HasVideo && !l.Contains("attached pic"))
                {
                    mi.HasVideo = true;
                    Match v = Regex.Match(l, @"Video:\s*([\w]+)");
                    if (v.Success) mi.VideoCodec = v.Groups[1].Value;
                    Match d = Regex.Match(l, @"[ ,](\d{2,5})x(\d{2,5})");
                    if (d.Success) { mi.Width = int.Parse(d.Groups[1].Value); mi.Height = int.Parse(d.Groups[2].Value); }
                    Match sar = Regex.Match(l, @"SAR (\d+):(\d+)");
                    if (sar.Success) { double a = double.Parse(sar.Groups[1].Value), b = double.Parse(sar.Groups[2].Value); if (a > 0 && b > 0 && Math.Abs(a / b - 1) > 0.01) { mi.Width = (int)Math.Round(mi.Width * a / b / 2) * 2; mi.Pre = "scale=" + mi.Width + ":" + mi.Height + ",setsar=1,"; } }
                    Match fps = Regex.Match(l, @"([\d.]+) fps");
                    if (fps.Success) mi.Fps = double.Parse(fps.Groups[1].Value, CultureInfo.InvariantCulture);
                }
            }
            return mi;
        }
    }
}
