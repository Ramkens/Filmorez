using System;
using System.Collections.Generic;
using System.IO;

namespace Filmorez
{
    /// <summary>Папка-конвейер: выбирает следующую новую серию, которая уже докопировалась. Один и тот же код у окна и у командной строки.</summary>
    public class Conveyor
    {
        readonly string _dir, _list; readonly HashSet<string> _done; readonly Dictionary<string, long> _size = new Dictionary<string, long>(); readonly Dictionary<string, int> _fails = new Dictionary<string, int>();
        public string Dir { get { return _dir; } }

        public Conveyor(string dir)
        {
            _dir = Path.GetFullPath(dir); _list = Path.Combine(Tools.AppDir, "watched.txt");
            _done = new HashSet<string>(File.Exists(_list) ? File.ReadAllLines(_list) : new string[0], StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>null - пока нечего резать. Вызывать раз в пару секунд: размер файла должен дважды совпасть.</summary>
        public string Next()
        {
            string[] fs = Directory.GetFiles(_dir); Array.Sort(fs, StringComparer.OrdinalIgnoreCase);
            foreach (string f in fs)
            {
                if (!Program.IsVideo(f) || _done.Contains(Key(f))) continue;
                long n = new FileInfo(f).Length, was; bool same = _size.TryGetValue(f, out was) && was == n; _size[f] = n; if (!same || n == 0) continue;
                try { using (File.Open(f, FileMode.Open, FileAccess.Read, FileShare.Read)) { } } catch (IOException) { continue; }
                return f;
            }
            return null;
        }

        /// <summary>Готовую серию больше не берём. Сбой пробуем ещё раз, после второго пропускаем, чтобы не стояла очередь. Остановка кнопкой - не сбой.</summary>
        public void Finish(string f, bool ok, bool stopped)
        {
            if (stopped) return; int n; _fails.TryGetValue(f, out n); _fails[f] = ++n; if (!ok && n < 2) return;
            if (!ok) Log.W("Конвейер: пропускаю после двух сбоев: " + Path.GetFileName(f)); if (_done.Add(Key(f))) File.AppendAllText(_list, Key(f) + "\r\n");
        }

        // Размер в ключе: если серию заменили новой версией, она режется заново.
        static string Key(string f) { return f + "|" + new FileInfo(f).Length; }
    }
}
