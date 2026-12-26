using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Filmorez
{
    /// <summary>Окно программы (WPF). Разметка - ui.xaml внутри exe.</summary>
    public class Ui
    {
        readonly Window W; readonly Settings S; readonly List<string> _films = new List<string>(); Thread _work; string _lastOut;
        double _dur; List<PlannedClip> _plan; List<double[]> _songs, _under;
        static readonly string[][] Stages = { new[] { "tools", "Подготовка" }, new[] { "style", "Стиль" }, new[] { "scan", "Просмотр" }, new[] { "listen", "Речь" }, new[] { "pick", "Моменты" }, new[] { "render", "Сборка" } };
        readonly Dictionary<string, ProgressBar> _bars = new Dictionary<string, ProgressBar>(); readonly Dictionary<string, TextBlock> _notes = new Dictionary<string, TextBlock>();
        static readonly Brush Dim = B("#9BA0AB"), Acc = B("#F2B544"), Good = B("#6FCF97"), Line2 = B("#2B2E36");

        static Brush B(string c) { var b = (Brush)new BrushConverter().ConvertFromString(c); b.Freeze(); return b; }
        T F<T>(string n) where T : class { return W.FindName(n) as T; }
        void Do(Action a) { W.Dispatcher.BeginInvoke(a); }

        public static int Show(Settings s, List<string> files, string shot)
        {
            var app = new Application(); var u = new Ui(s, files);
            app.DispatcherUnhandledException += delegate(object o, DispatcherUnhandledExceptionEventArgs e) { Log.W("ОШИБКА окна: " + e.Exception.Message); e.Handled = true; if (shot != null) { Console.Error.WriteLine(e.Exception); Environment.Exit(3); } };
            if (shot != null) u.Shot(shot);
            app.Run(u.W); return 0;
        }

        Ui(Settings s, List<string> files)
        {
            S = s;
            using (Stream x = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui.xaml")) W = (Window)XamlReader.Load(x);
            foreach (string[] st in Stages)
            {
                var p = new StackPanel { Margin = new Thickness(5, 0, 5, 0) }; var b = new ProgressBar(); var t = new TextBlock { Text = " ", Foreground = Dim, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis };
                p.Children.Add(new TextBlock { Text = st[1], FontSize = 13, Margin = new Thickness(0, 0, 0, 6) }); p.Children.Add(b); p.Children.Add(t); F<System.Windows.Controls.Primitives.UniformGrid>("Steps").Children.Add(p); _bars[st[0]] = b; _notes[st[0]] = t;
            }
            Zone(F<Border>("FilmZone"), AddFilms, delegate { string[] f = Pick(true); if (f != null) AddFilms(f); });
            Zone(F<Border>("RefZone"), delegate(string[] f) { foreach (string x in f) if (Program.IsVideo(x)) { SetRef(x); break; } }, delegate { string[] f = Pick(false); if (f != null) SetRef(f[0]); });
            W.DragOver += delegate(object o, DragEventArgs e) { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
            W.Drop += delegate(object o, DragEventArgs e) { string[] f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) AddFilms(f); };
            F<Button>("RefClear").Click += delegate(object o, RoutedEventArgs e) { SetRef(""); e.Handled = true; };
            F<Button>("Go").Click += delegate { Start(); }; F<Button>("Stop").Click += delegate { F<TextBlock>("Status").Text = "Останавливаю..."; Tools.KillAll(); };
            F<Button>("OpenOut").Click += delegate { Open(_lastOut ?? OutOf(_films.Count > 0 ? _films[0] : null)); };
            F<Button>("BannerDir").Click += delegate { string d = Path.Combine(Tools.AppDir, "banners"); Directory.CreateDirectory(d); Open(d); };
            F<Button>("WordsB").Click += delegate { try { if (!File.Exists(Fixes.File)) File.WriteAllText(Fixes.File, Fixes.Sample, new System.Text.UTF8Encoding(true)); Open(Fixes.File); } catch (Exception e) { Log.W("Словарь: " + e.Message); } };
            F<Button>("CacheB").Click += delegate { if (Busy) return; if (MessageBox.Show(W, "Удалить сохранённый разбор фильмов и референса? Ролики не тронет.", "Кэш", MessageBoxButton.OKCancel) == MessageBoxResult.OK) { Cache.Clear(); CacheSize(); } };
            F<Grid>("LineBox").SizeChanged += delegate { DrawLine(); };
            Load();
            SetRef(File.Exists(S.Reference) ? S.Reference : ""); AddFilms(files.ToArray()); ShowStyle(new Filmorez.Style(), null); CacheSize();
            Log.Sink = delegate(string l) { Do(delegate { var b = F<TextBox>("LogBox"); if (b.Text.Length > 60000) b.Text = b.Text.Substring(20000); b.AppendText(l + "\r\n"); b.ScrollToEnd(); }); };
            Events.Stage = delegate(string id, double v, string t) { Do(delegate { Stage(id, v, t); }); };
            Events.StyleReady = delegate(Filmorez.Style st, string sh) { Do(delegate { ShowStyle(st, sh); }); };
            Events.Planned = delegate(string f, double d, List<PlannedClip> p) { Do(delegate { _dur = d; _plan = p; DrawLine(); }); };
            Events.Music = delegate(List<double[]> a, List<double[]> b) { Do(delegate { _songs = a; _under = b; }); };
            Events.Clip = delegate(DoneClip c) { Do(delegate { AddClip(c); }); };
            Events.Load = delegate(LoadInfo l) { Do(delegate { Meters(l); }); };
            var tm = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            tm.Tick += delegate { if (!Busy) ThreadPool.QueueUserWorkItem(delegate { LoadInfo l = Guard.Now(); Do(delegate { Meters(l); }); }); Watch(); }; tm.Start();
            W.Closing += delegate { Save(); Tools.KillAll(); };
        }

        bool Busy { get { return _work != null && _work.IsAlive; } }

        // ---------- выбор файлов ----------
        void Zone(Border z, Action<string[]> drop, Action click)
        {
            z.DragEnter += delegate { z.BorderBrush = Acc; }; z.DragLeave += delegate { z.BorderBrush = Line2; };
            z.Drop += delegate(object o, DragEventArgs e) { z.BorderBrush = Line2; string[] f = e.Data.GetData(DataFormats.FileDrop) as string[]; if (f != null) drop(f); e.Handled = true; };
            z.MouseLeftButtonUp += delegate(object o, MouseButtonEventArgs e) { if (!e.Handled) click(); };
        }
        static string[] Pick(bool many) { var d = new Microsoft.Win32.OpenFileDialog { Multiselect = many, Filter = "Видео|*.mp4;*.mkv;*.avi;*.mov;*.webm;*.m4v;*.ts;*.wmv;*.flv|Все файлы|*.*" }; return d.ShowDialog() == true ? d.FileNames : null; }

        void AddFilms(string[] files)
        {
            foreach (string f in files)
            {
                if (Directory.Exists(f)) { string[] q = Directory.GetFiles(f); Array.Sort(q, StringComparer.OrdinalIgnoreCase); foreach (string x in q) if (Program.IsVideo(x) && !_films.Contains(x)) _films.Add(x); }
                else if (File.Exists(f) && !_films.Contains(f)) _films.Add(f);
            }
            ListFilms();
        }
        void ListFilms()
        {
            var p = F<StackPanel>("FilmList"); p.Children.Clear(); F<TextBlock>("FilmHint").Visibility = _films.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            foreach (string f in _films)
            {
                string film = f; var d = new DockPanel { Margin = new Thickness(0, 3, 0, 3) }; var x = new Button { Content = "Убрать", Padding = new Thickness(7, 2, 7, 2), FontSize = 12 }; DockPanel.SetDock(x, Dock.Right);
                x.Click += delegate(object o, RoutedEventArgs e) { if (!Busy) { _films.Remove(film); ListFilms(); } e.Handled = true; };
                d.Children.Add(x); d.Children.Add(new TextBlock { Text = Path.GetFileName(f), ToolTip = f, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }); p.Children.Add(d);
            }
        }
        void SetRef(string f)
        {
            S.Reference = f; bool on = f.Length > 0;
            F<TextBlock>("RefName").Text = on ? Path.GetFileName(f) : "Встроенный стиль уже настроен. Перетащите другой ролик, чтобы повторить его."; F<Button>("RefClear").Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------- настройки ----------
        void Load()
        {
            F<RadioButton>(S.Clips == 3 ? "N3" : S.Clips == 5 ? "N5" : S.Clips == 8 ? "N8" : S.Clips == 12 ? "N12" : "N0").IsChecked = true;
            F<RadioButton>(S.LoadLevel == "soft" ? "L0" : S.LoadLevel == "fast" ? "L2" : "L1").IsChecked = true;
            F<CheckBox>("OCap").IsChecked = S.Captions; F<CheckBox>("OMask").IsChecked = S.MaskSwear; F<CheckBox>("OTitle").IsChecked = S.SmartTitle; F<CheckBox>("OCheck").IsChecked = S.SelfCheck; F<CheckBox>("OBanner").IsChecked = S.BannerPath != "off";
            F<TextBox>("OPrefix").Text = S.TitlePrefix; F<TextBox>("OLang").Text = S.Language; F<TextBox>("OOut").Text = S.OutputDir; F<CheckBox>("OWatch").IsChecked = S.Watch; F<CheckBox>("OSmooth").IsChecked = S.SmoothCuts; F<CheckBox>("OMusic").IsChecked = S.HearMusic;
            F<CheckBox>("BAds").IsChecked = S.BlurAds; F<CheckBox>("BDrugs").IsChecked = S.BlurDrugs; F<CheckBox>("BSmoke").IsChecked = S.BlurSmoking; F<CheckBox>("BGuns").IsChecked = S.BlurWeapons; F<CheckBox>("BNude").IsChecked = S.BlurNude; F<CheckBox>("BAlco").IsChecked = S.BlurAlcohol; F<TextBox>("OWatchDir").Text = S.WatchDir;
        }
        bool On(string n) { return F<CheckBox>(n).IsChecked == true; }
        void Save()
        {
            S.Clips = F<RadioButton>("N3").IsChecked == true ? 3 : F<RadioButton>("N5").IsChecked == true ? 5 : F<RadioButton>("N8").IsChecked == true ? 8 : F<RadioButton>("N12").IsChecked == true ? 12 : 0;
            S.LoadLevel = F<RadioButton>("L0").IsChecked == true ? "soft" : F<RadioButton>("L2").IsChecked == true ? "fast" : "normal";
            S.Captions = On("OCap"); S.MaskSwear = On("OMask"); S.SmartTitle = On("OTitle"); S.SelfCheck = On("OCheck"); S.SmoothCuts = On("OSmooth"); S.HearMusic = On("OMusic"); S.Watch = On("OWatch");
            S.BlurAds = On("BAds"); S.BlurDrugs = On("BDrugs"); S.BlurSmoking = On("BSmoke"); S.BlurWeapons = On("BGuns"); S.BlurNude = On("BNude"); S.BlurAlcohol = On("BAlco");
            if (!On("OBanner")) S.BannerPath = "off"; else if (S.BannerPath == "off") S.BannerPath = "";
            S.TitlePrefix = F<TextBox>("OPrefix").Text.Trim(); if (S.TitlePrefix.Length == 0) S.TitlePrefix = "none"; S.Language = F<TextBox>("OLang").Text.Trim().ToLowerInvariant(); if (S.Language.Length == 0) S.Language = "auto";
            S.OutputDir = F<TextBox>("OOut").Text.Trim(); S.WatchDir = F<TextBox>("OWatchDir").Text.Trim();
            try { S.Save(Program.IniPath); } catch (Exception) { }
        }

        // ---------- работа ----------
        void Start()
        {
            if (Busy) return;
            if (_films.Count == 0) { F<TextBlock>("Status").Text = "Сначала добавьте фильм или серию"; string[] f = Pick(true); if (f == null) return; AddFilms(f); }
            Save(); Run(new List<string>(_films), null);
        }

        void Run(List<string> films, Action<bool, bool> after)
        {
            Settings s = S.Clone(); foreach (ProgressBar b in _bars.Values) b.Value = 0; foreach (TextBlock t in _notes.Values) t.Text = " ";
            F<TextBox>("LogBox").Clear(); F<StackPanel>("Clips").Children.Clear(); F<TextBlock>("Empty").Visibility = Visibility.Visible; _plan = null; _songs = _under = null; DrawLine();
            F<Button>("Go").Visibility = Visibility.Collapsed; F<Button>("Stop").Visibility = Visibility.Visible;
            _lastOut = OutOf(films[0]);
            _work = new Thread(delegate()
            {
                string end; bool ok = false, stopped = false;
                try
                {
                    List<string> r = Pipeline.Run(films, s, delegate(double v) { Do(delegate { F<TextBlock>("Pct").Text = (int)(v * 100) + "%"; }); }, delegate(string t) { Do(delegate { F<TextBlock>("Status").Text = t; }); });
                    end = "Готово, роликов: " + r.Count; ok = true;
                }
                catch (OperationCanceledException) { stopped = true; end = "Остановлено. Разбор сохранён, в следующий раз продолжу с этого места"; }
                catch (Exception e) { Log.W("ОШИБКА: " + e.Message); end = "Не получилось: " + e.Message.Split('\n')[0]; }
                Do(delegate { _work = null; F<TextBlock>("Status").Text = end; F<TextBlock>("Pct").Text = ""; F<Button>("Go").Visibility = Visibility.Visible; F<Button>("Stop").Visibility = Visibility.Collapsed; CacheSize(); if (after != null) after(ok, stopped); });
            });
            _work.IsBackground = true; _work.Start();
        }

        // ---------- конвейер: папка, из которой новые серии режутся сами ----------
        Conveyor _conv;
        void Watch()
        {
            string dir = F<TextBox>("OWatchDir").Text.Trim(); if (Busy || !On("OWatch") || !Directory.Exists(dir)) return;
            try
            {
                if (_conv == null || !string.Equals(_conv.Dir, Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase)) _conv = new Conveyor(dir);
                Conveyor c = _conv; string film = c.Next(); if (film == null) return; Save();
                // «Остановить» выключает и конвейер: иначе он через две секунды начнёт ту же серию снова
                Run(new List<string> { film }, delegate(bool ok, bool stopped) { c.Finish(film, ok, stopped); if (stopped) F<CheckBox>("OWatch").IsChecked = false; });
            }
            catch (Exception e) { Log.W("Папка конвейера: " + e.Message); }
        }

        string OutOf(string film) { string d = F<TextBox>("OOut").Text.Trim(); return d.Length > 0 ? d : film == null ? null : Path.Combine(Path.GetDirectoryName(film), "Filmorez"); }
        static void Open(string p) { try { if (!string.IsNullOrEmpty(p) && (Directory.Exists(p) || File.Exists(p))) Process.Start(p); } catch (Exception e) { Log.W("Не открылось: " + e.Message); } }

        // ---------- показ ----------
        void Stage(string id, double v, string t) { ProgressBar b; if (!_bars.TryGetValue(id, out b)) return; b.Value = 100 * v; _notes[id].Text = string.IsNullOrEmpty(t) ? (v >= 1 ? "готово" : " ") : t; _notes[id].ToolTip = t; }

        void ShowStyle(Filmorez.Style st, string sheet)
        {
            var p = F<StackPanel>("StyleRows"); p.Children.Clear(); CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            foreach (string[] r in new[] { new[] { "Кадр", st.Width + "×" + st.Height + ", " + st.Fps + " к/с" }, new[] { "Склеек в минуту", st.CutsPerMin.ToString("0", ru) }, new[] { "Пауза не длиннее", st.MaxGap.ToString("0.0#", ru) + " с" }, new[] { "Слов в плашке", st.Captions ? "около " + st.WordsPerCaption.ToString("0.#", ru) : "без субтитров" }, new[] { "Громкость", st.Lufs.ToString("0.0", ru) + " LUFS" }, new[] { "Длина", (int)st.Seconds + " с" } })
            { var d = new DockPanel { Margin = new Thickness(0, 3, 0, 3) }; var v = new TextBlock { Text = r[1], FontSize = 13 }; DockPanel.SetDock(v, Dock.Right); d.Children.Add(v); d.Children.Add(new TextBlock { Text = r[0], Foreground = Dim, FontSize = 13 }); p.Children.Add(d); }
            var im = F<Image>("Sheet"); im.Source = Img(sheet); im.Visibility = im.Source == null ? Visibility.Collapsed : Visibility.Visible;
        }
        static ImageSource Img(string f) { if (f == null || !File.Exists(f)) return null; try { var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = BitmapCreateOptions.IgnoreImageCache; b.UriSource = new Uri(f); b.EndInit(); b.Freeze(); return b; } catch (Exception) { return null; } }

        void DrawLine()
        {
            var c = F<Canvas>("Line"); c.Children.Clear(); bool on = _plan != null && _dur > 0; F<Grid>("LineBox").Visibility = on ? Visibility.Visible : Visibility.Collapsed; F<TextBlock>("LineText").Visibility = on ? Visibility.Visible : Visibility.Collapsed; if (!on) return;
            double w = Math.Max(10, F<Grid>("LineBox").ActualWidth); int n = 1;
            for (int k = 0; k < 2; k++) { List<double[]> v = k == 0 ? _under : _songs; if (v != null) foreach (double[] q in v) { var m = new Border { Background = B(k == 0 ? "#3A5A7A" : "#5AA9F2"), Height = 3, Width = Math.Max(2, w * (q[1] - q[0]) / _dur) }; Canvas.SetLeft(m, w * q[0] / _dur); Canvas.SetTop(m, 31); c.Children.Add(m); } }
            foreach (PlannedClip p in _plan)
            {
                var r = new Border { Background = Acc, CornerRadius = new CornerRadius(4), Height = 26, Width = Math.Max(5, w * (p.End - p.Start) / _dur - 2), ToolTip = Pipeline.Hms(p.Start) + " - " + Pipeline.Hms(p.End) + "\n" + p.Why, Child = new TextBlock { Text = n.ToString(), Foreground = B("#17140B"), FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                Canvas.SetLeft(r, w * p.Start / _dur + 1); Canvas.SetTop(r, 4); c.Children.Add(r); n++;
            }
            F<TextBlock>("LineText").Text = "Найдено моментов: " + _plan.Count + " на " + Pipeline.Hms(_dur) + ". Наведите, чтобы увидеть, почему выбран." + (_songs == null ? "" : " Снизу синим - музыка: яркая без речи, тусклая под речью.");
        }

        void AddClip(DoneClip d)
        {
            F<TextBlock>("Empty").Visibility = Visibility.Collapsed; string file = d.File; var g = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            var pic = new Border { Width = 66, Height = 88, CornerRadius = new CornerRadius(6), Background = Line2, Margin = new Thickness(0, 0, 14, 0) }; ImageSource i = Img(d.Thumb); if (i != null) pic.Background = new ImageBrush(i) { Stretch = Stretch.UniformToFill };
            g.Children.Add(pic); var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; p.Children.Add(new TextBlock { Text = d.Title, TextWrapping = TextWrapping.Wrap, MaxHeight = 40, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = d.Title });
            var info = new TextBlock { Foreground = Dim, FontSize = 12.5, Margin = new Thickness(0, 3, 0, 6) }; info.Inlines.Add((int)d.Len / 60 + ":" + ((int)d.Len % 60).ToString("00")); if (d.Match >= 0) { info.Inlines.Add("   Как референс: "); info.Inlines.Add(new System.Windows.Documents.Run((int)d.Match + " из 100") { Foreground = d.Match >= 75 ? Good : Acc }); } if (d.Hidden > 0) info.Inlines.Add("   Размыто мест: " + d.Hidden); p.Children.Add(info);
            var row = new StackPanel { Orientation = Orientation.Horizontal }; var play = new Button { Content = "Смотреть", Padding = new Thickness(10, 3, 10, 3), FontSize = 12.5 }; play.Click += delegate { Open(file); };
            var show = new Button { Content = "Показать файл", Padding = new Thickness(10, 3, 10, 3), FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0) }; show.Click += delegate { try { Process.Start("explorer.exe", "/select,\"" + file + "\""); } catch (Exception) { } };
            row.Children.Add(play); row.Children.Add(show); p.Children.Add(row); g.Children.Add(p); F<StackPanel>("Clips").Children.Add(g);
        }

        void Meters(LoadInfo l)
        {
            CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
            F<TextBlock>("CpuT").Text = "Процессор " + (int)l.Cpu + "%"; F<ProgressBar>("CpuB").Value = l.Cpu;
            F<TextBlock>("RamT").Text = "Память " + l.RamUsed.ToString("0.0", ru) + " из " + l.RamTotal.ToString("0", ru) + " ГБ"; F<ProgressBar>("RamB").Value = l.RamTotal > 0 ? 100 * l.RamUsed / l.RamTotal : 0;
            F<TextBlock>("GpuT").Text = l.VramTotal > 0 ? "Видео " + l.VramUsed.ToString("0.0", ru) + " из " + l.VramTotal.ToString("0", ru) + " ГБ" : "Видеопамять: нет данных"; F<ProgressBar>("GpuB").Value = l.VramTotal > 0 ? 100 * l.VramUsed / l.VramTotal : 0;
        }
        void CacheSize() { F<Button>("CacheB").Content = "Очистить кэш (" + (Cache.Size() / 1048576) + " МБ)"; }

        // ---------- снимок окна для проверки вёрстки ----------
        void Shot(string png)
        {
            W.ContentRendered += delegate
            {
                RenderPng(png.Replace(".png", "-empty.png"));
                _films.Clear(); _films.Add("C:\\Фильмы\\Сериал S01E03 1080p.mkv"); _films.Add("C:\\Фильмы\\Сериал S01E04 1080p с очень длинным названием файла.mkv"); ListFilms();
                foreach (string k in new[] { "tools", "style", "scan", "listen", "pick" }) Stage(k, 1, ""); Stage("render", 0.55, "ролик 2 из 3"); F<TextBlock>("Status").Text = "Ролик 2 из 3: собираю видео"; F<TextBlock>("Pct").Text = "71%";
                _dur = 934; _plan = new List<PlannedClip> { new PlannedClip { Start = 64, End = 190 }, new PlannedClip { Start = 372, End = 480 }, new PlannedClip { Start = 550, End = 690 } }; _songs = new List<double[]> { new double[] { 0, 58 }, new double[] { 880, 934 } }; _under = new List<double[]> { new double[] { 350, 470 } }; DrawLine();
                AddClip(new DoneClip { File = "x", Title = "(Тест видео) Решили открыть собственный банк, чтобы кинуть всех 😈 🏦 #криминал #фильм #кино", Len = 172, Match = 88, Hidden = 2 }); AddClip(new DoneClip { File = "x", Title = "Пришёл требовать долг и пожалел об этом 😅 💸 #комедия #фильм #кино", Len = 96, Match = 71 });
                Meters(new LoadInfo { Cpu = 46, RamTotal = 16, RamUsed = 9.3, VramTotal = 4, VramUsed = 1.1 }); F<TextBox>("LogBox").Text = "Нагрузка: до 10 из 16 потоков, приоритет ниже обычного\r\n  речь разобрана: слов 846, 58 с на 16 мин звука\r\n  сверка с референсом: 88 из 100";
                W.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate { RenderPng(png); Environment.Exit(0); }));
            };
        }
        void RenderPng(string f)
        {
            W.UpdateLayout(); var root = (FrameworkElement)W.Content; int w = (int)root.ActualWidth + 40, h = (int)root.ActualHeight + 40; var v = new DrawingVisual(); using (DrawingContext d = v.RenderOpen()) { d.DrawRectangle(W.Background, null, new Rect(0, 0, w, h)); d.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None }, null, new Rect(20, 20, w - 40, h - 40)); }
            var b = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); b.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using (FileStream s = File.Create(f)) e.Save(s);
        }
    }
}
