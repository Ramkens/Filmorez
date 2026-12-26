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
        public int Version = 4;                // версия настроек (старые ini со слабой моделью/языком auto сбрасываются)

        // Что нарезать
        public string OutputDir = "";          // пусто = рядом с фильмом, папка "Filmorez"
        public string Mode = "auto";           // auto | dialog | loud | all
        public int Clips = 0;                  // сколько роликов вырезать; 0 = программа решает сама (примерно 1 на 4,5 минуты)
        public double ClipSeconds = 0;         // 0 = длину выбирает программа (1-3 мин, по смыслу сцены); число - принудительно
        public double TargetSeconds = 172;     // желаемая длина, берётся из референса
        public bool DensePace = true;          // вырезать паузы, как в референсе
        public double MaxGap = 0.48;           // самая длинная оставленная пауза, с
        public double RangeStart = -1;         // ручной диапазон (сек); -1 = подбирать автоматически
        public double RangeEnd = -1;
        public double SkipStart = 90;          // не брать начало фильма (заставка), сек
        public double SkipEnd = 240;           // и титры в конце, сек
        public bool SnapToPauses = true;       // границы ролика - в паузах речи
        public bool SnapToScenes = true;       // и по возможности на склейке кадра

        // Стиль и нагрузка
        public string Reference = "";          // видео-образец; пусто = встроенный профиль
        public bool KeepFormat = true;         // размер кадра и fps как в референсе
        public double GradeStrength = 0.85;    // цвет как в референсе: 0 - не трогать, 1 - полностью
        public string LoadLevel = "normal";    // soft | normal | fast
        public bool HwDecode = true;           // декодировать на видеокарте, если умеет

        public bool SelfCheck = true;          // измерить готовый ролик и сравнить с референсом

        // Монтаж и звук
        public bool SmoothCuts = true;         // мягкие стыки: растворение прыжков, перетекание звука, границы по склейкам фильма
        public bool HearMusic = true;          // слышать музыку, смех, выстрелы и не резать там, где нельзя

        // Что размывать
        public bool BlurAds = true;            // чужие баннеры, ссылки, логотипы поверх фильма
        public bool BlurDrugs = true;          // шприцы, порошок, конопля
        public bool BlurSmoking = true;        // сигареты
        public bool BlurWeapons = true;        // пистолеты, ружья, ножи
        public bool BlurAlcohol = false;       // бутылки спиртного
        public bool BlurNude = true;           // нагота
        public bool AnyCensor { get { return BlurAds || BlurDrugs || BlurSmoking || BlurWeapons || BlurAlcohol || BlurNude; } }

        public bool Watch = false;             // конвейер включён
        public string WatchDir = "";           // конвейер: новые серии из этой папки режутся сами

        // Название
        public bool SmartTitle = true;         // локальная языковая модель придумывает название
        public string TitlePrefix = "auto";    // метка в скобках: auto | none | свой текст

        // Речь и субтитры
        public bool Captions = true;
        public string Language = "ru";       // ru, en, kk ... или auto
        public string WhisperModel = "large-v3-turbo-q5_0";  // tiny | base | small | medium | large-v3-turbo-q5_0 (лучший по точности/скорости)
        public int MaxWords = 2;               // слов в одной плашке
        public int MaxChars = 18;              // символов в одной плашке
        public int WrapChars = 14;             // длиннее - переносим на 2 строки
        public double CaptionMaxWidth = 85;    // самая широкая плашка, % ширины кадра
        public double CaptionY = 50;           // центр плашки по высоте, %
        public double CaptionSize = 5.6;       // размер шрифта, % высоты кадра
        public double CaptionOutline = 0.30;   // толщина обводки, % высоты
        public string CaptionFont = "Montserrat ExtraBold";
        public bool MaskSwear = true;          // мат в субтитрах со звёздочкой: площадки режут за него показы
        public bool CaptionAnim = true;        // как в образце: буквы плавно "раздвигаются" при появлении плашки
        public double AnimSeconds = 0.8;       // длительность анимации
        public double AnimShrink = 0.21;       // насколько плашка уже в первый кадр (0.21 = на 21%)
        public bool Atmosphere = false;        // кино-атмосфера: виньетка, зерно, чуть контраста

        // Кадр
        public int Width = 720;                // как в образце: 3:4
        public int Height = 960;
        public int Fps = 30;
        public bool Track = true;              // умная камера: говорящий, переписки/экраны, плавный зум
        public double ZoomMax = 1.25;          // максимальный наезд
        public double FaceSize = 0.26;         // какую часть высоты кадра занимает лицо при наезде
        public double PunchIn = 0;             // медленный наезд внутри плана ("живость")
        public double SharpenAmount = 0.5;     // лёгкая резкость, как в референсе
        public bool NormalizeAudio = true;
        public double Lufs = -14.7, Lra = 5.3;

        // Баннер (кадр замирает, баннер идёт по центру)
        public string BannerPath = "";         // файл или папка; пусто = папка "banners" рядом с программой
        public double BannerAt = 50;           // место в ролике, %
        public double BannerJitter = 5;
        public double BannerImageSeconds = 4;
        public double BannerWidth = 90;
        public double BannerY = 70;            // ниже центра: не закрывает лицо и субтитры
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
            if (s.Version < 4) { string o = s.OutputDir, b = s.BannerPath, l = s.Language; s = new Settings { OutputDir = o, BannerPath = b, Language = l }; }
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
            Fps = Clamp(Fps, 15, 60); Clips = Clamp(Clips, 0, 100); Crf = Clamp(Crf, 10, 35);
            ClipSeconds = ClipSeconds <= 0 ? 0 : Clamp(ClipSeconds, 10, 900); ZoomMax = Clamp(ZoomMax, 1, 3); FaceSize = Clamp(FaceSize, 0.12, 0.6); PunchIn = Clamp(PunchIn, 0, 0.3);
            TargetSeconds = Clamp(TargetSeconds, 20, 300); MaxGap = Clamp(MaxGap, 0.2, 5); GradeStrength = Clamp(GradeStrength, 0, 1); SharpenAmount = Clamp(SharpenAmount, 0, 1.5); CaptionMaxWidth = Clamp(CaptionMaxWidth, 40, 96); Lufs = Clamp(Lufs, -30, -8); Lra = Clamp(Lra, 1, 20);
            if (LoadLevel != "soft" && LoadLevel != "fast") LoadLevel = "normal";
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
