using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace Filmorez
{
    /// <summary>Все настройки. Хранятся в filmorez.ini простыми строками "ключ=значение".</summary>
    public class Settings
    {
        public int Version = 3;                // версия настроек (старые ini со слабой моделью/языком auto сбрасываются)

        // Что нарезать
        public string OutputDir = "";          // пусто = рядом с фильмом, папка "Filmorez"
        public string Mode = "auto";           // auto | dialog | loud | all
        public int Clips = 3;                  // сколько роликов вырезать (режим all игнорирует)
        public double ClipSeconds = 0;         // 0 = длину выбирает программа (1-3 мин, по смыслу сцены); число - принудительно
        public double RangeStart = -1;         // ручной диапазон (сек); -1 = подбирать автоматически
        public double RangeEnd = -1;
        public double SkipStart = 90;          // не брать начало фильма (заставка), сек
        public double SkipEnd = 240;           // и титры в конце, сек
        public bool SnapToPauses = true;       // границы ролика - в паузах речи
        public bool SnapToScenes = true;       // и по возможности на склейке кадра

        // Речь и субтитры
        public bool Captions = true;
        public string Language = "ru";       // ru, en, kk ... или auto
        public string WhisperModel = "large-v3-turbo-q5_0";  // tiny | base | small | medium | large-v3-turbo-q5_0 (лучший по точности/скорости)
        public int MaxWords = 3;               // слов в одной плашке
        public int MaxChars = 18;              // символов в одной плашке
        public int WrapChars = 14;             // длиннее - переносим на 2 строки
        public double CaptionY = 50;           // центр плашки по высоте, %
        public double CaptionSize = 5.8;       // размер шрифта, % высоты кадра
        public double CaptionOutline = 0.30;   // толщина обводки, % высоты
        public string CaptionFont = "Montserrat ExtraBold";
        public bool CaptionAnim = true;        // как в образце: буквы плавно "раздвигаются" при появлении плашки
        public double AnimSeconds = 0.55;      // длительность анимации
        public double AnimShrink = 0.21;       // насколько плашка уже в первый кадр (0.21 = на 21%)
        public bool Atmosphere = false;        // кино-атмосфера: виньетка, зерно, чуть контраста

        // Кадр
        public int Width = 720;                // как в образце: 3:4
        public int Height = 960;
        public int Fps = 30;
        public bool Track = true;              // умная камера: говорящий, переписки/экраны, плавный зум
        public double ZoomMax = 1.9;           // максимальный наезд
        public double FaceSize = 0.26;         // какую часть высоты кадра занимает лицо при наезде
        public double PunchIn = 0.06;          // медленный наезд внутри плана ("живость")
        public bool Sharpen = false;
        public bool NormalizeAudio = true;

        // Баннер (кадр замирает, баннер идёт по центру)
        public string BannerPath = "";         // файл или папка; пусто = папка "banners" рядом с программой
        public double BannerAt = 50;           // место в ролике, %
        public double BannerJitter = 5;
        public double BannerImageSeconds = 4;
        public double BannerWidth = 90;
        public double BannerY = 50;
        public double BannerDim = 35;
        public bool BannerSound = true;
        public double BannerVolume = 100;
        public string BannerKey = "auto";      // auto | off | 00FF00
        public double ChromaStrength = 14;

        // Кодирование
        public string Encoder = "auto";        // auto | nvenc | qsv | amf | cpu
        public int Crf = 20;

        const char Nl = '\u00B6';

        public Settings Clone() { return (Settings)MemberwiseClone(); }

        public void Save(string path)
        {
            var sb = new StringBuilder();
            foreach (FieldInfo f in typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance))
                sb.AppendLine(f.Name + "=" + Convert.ToString(f.GetValue(this), CultureInfo.InvariantCulture).Replace("\r", "").Replace('\n', Nl));
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public static Settings Load(string path)
        {
            var s = new Settings();
            if (!File.Exists(path)) return s;
            s.Version = 0;
            var fields = new Dictionary<string, FieldInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (FieldInfo f in typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance)) fields[f.Name] = f;
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int i = line.IndexOf('=');
                if (i <= 0 || line.StartsWith("#")) continue;
                FieldInfo f;
                if (!fields.TryGetValue(line.Substring(0, i).Trim(), out f)) continue;
                try { f.SetValue(s, Convert.ChangeType(line.Substring(i + 1).Trim().Replace(Nl, '\n'), f.FieldType, CultureInfo.InvariantCulture)); }
                catch (Exception) { }
            }
            if (s.Version < 3) { var d = new Settings(); if (s.Version < 2) { s.Language = d.Language; s.WhisperModel = d.WhisperModel; s.Track = true; } s.ClipSeconds = 0; s.Version = 3; }
            s.Sanitize();
            return s;
        }

        /// <summary>Применяет "--ключ значение" из командной строки к полям.</summary>
        public bool Set(string key, string value)
        {
            foreach (FieldInfo f in typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!string.Equals(f.Name, key, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    object v = f.FieldType == typeof(bool) ? (object)(value == "1" || value.ToLowerInvariant() == "true" || value == "on")
                        : Convert.ChangeType(value, f.FieldType, CultureInfo.InvariantCulture);
                    f.SetValue(this, v);
                    return true;
                }
                catch (Exception) { return false; }
            }
            return false;
        }

        public void Sanitize()
        {
            Width = Even(Clamp(Width, 240, 2160)); Height = Even(Clamp(Height, 240, 3840));
            Fps = Clamp(Fps, 15, 60); Clips = Clamp(Clips, 1, 100); Crf = Clamp(Crf, 10, 35);
            ClipSeconds = ClipSeconds <= 0 ? 0 : Clamp(ClipSeconds, 10, 900); ZoomMax = Clamp(ZoomMax, 1, 3); FaceSize = Clamp(FaceSize, 0.12, 0.6); PunchIn = Clamp(PunchIn, 0, 0.3);
            MaxWords = Clamp(MaxWords, 1, 6); MaxChars = Clamp(MaxChars, 6, 40); WrapChars = Clamp(WrapChars, 6, 40);
            CaptionY = Clamp(CaptionY, 5, 95); CaptionSize = Clamp(CaptionSize, 1.5, 9); CaptionOutline = Clamp(CaptionOutline, 0, 1.5);
            BannerAt = Clamp(BannerAt, 0, 100); BannerJitter = Clamp(BannerJitter, 0, 50); BannerWidth = Clamp(BannerWidth, 10, 100);
            BannerY = Clamp(BannerY, 0, 100); BannerDim = Clamp(BannerDim, 0, 90); BannerVolume = Clamp(BannerVolume, 0, 300);
            BannerImageSeconds = Clamp(BannerImageSeconds, 0.5, 60); ChromaStrength = Clamp(ChromaStrength, 3, 45);
            if (Mode != "dialog" && Mode != "loud" && Mode != "all") Mode = "auto";
        }

        static int Even(int v) { return v - (v % 2); }
        static int Clamp(int v, int lo, int hi) { return Math.Max(lo, Math.Min(hi, v)); }
        static double Clamp(double v, double lo, double hi) { return double.IsNaN(v) ? lo : Math.Max(lo, Math.Min(hi, v)); }
    }
}
