using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Filmorez
{
    public class MainForm : Form
    {
        readonly Settings _s;
        ListBox _files; TextBox _out, _log; ComboBox _fmt, _mode, _lang, _model;
        NumericUpDown _clips, _len; CheckBox _cap, _track, _banner, _anim, _atm; TextBox _bannerPath;
        Button _go, _stop; ProgressBar _bar; Label _status;
        Thread _worker;

        static readonly string[] Formats = { "3:4  720×960 (как в образце)", "3:4  1080×1440 (HD)", "9:16  1080×1920 (Shorts/Reels/TikTok)", "9:16  720×1280" };
        static readonly int[][] Sizes = { new[] { 720, 960 }, new[] { 1080, 1440 }, new[] { 1080, 1920 }, new[] { 720, 1280 } };
        static readonly string[] Modes = { "Авто: речь + громкость", "Диалоги (больше всего речи)", "Самое громкое/экшен", "Весь фильм подряд" };
        static readonly string[] ModeKeys = { "auto", "dialog", "loud", "all" };
        static readonly string[] Models = { "Быстро (base)", "Баланс (small)", "Максимум (large-v3-turbo)" };
        static readonly string[] ModelKeys = { "base", "small", "large-v3-turbo-q5_0" };
        static readonly string[] Langs = { "Определить сам", "Русский", "English", "Қазақша", "Українська", "Español", "Deutsch" };
        static readonly string[] LangKeys = { "auto", "ru", "en", "kk", "uk", "es", "de" };

        public MainForm(Settings s, List<string> files)
        {
            _s = s;
            Text = "Filmorez - ролики из фильмов";
            ClientSize = new Size(640, 680); MinimumSize = new Size(560, 640);
            Font = new Font("Segoe UI", 9.5f); StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true; DragEnter += OnDragEnter; DragDrop += OnDrop;

            var top = new Label { Text = "Перетащи сюда фильм (или несколько) - и жми СТАРТ. Остальное программа сделает сама.", Left = 12, Top = 10, Width = 616, Height = 36, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
            _files = new ListBox { Left = 12, Top = 48, Width = 520, Height = 70, AllowDrop = true, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, HorizontalScrollbar = true };
            _files.DragEnter += OnDragEnter; _files.DragDrop += OnDrop;
            var add = new Button { Text = "Добавить...", Left = 540, Top = 48, Width = 88, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            var clr = new Button { Text = "Очистить", Left = 540, Top = 82, Width = 88, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            add.Click += delegate { using (var d = new OpenFileDialog { Multiselect = true, Filter = "Видео|*.mp4;*.mkv;*.avi;*.mov;*.webm;*.m4v;*.ts;*.wmv|Все файлы|*.*" }) if (d.ShowDialog() == DialogResult.OK) foreach (string f in d.FileNames) AddFile(f); };
            clr.Click += delegate { _files.Items.Clear(); };

            int y = 128;
            Controls.Add(Lbl("Формат:", 12, y + 3)); _fmt = Combo(Formats, 110, y, 300);
            _fmt.SelectedIndex = 0; for (int i = 0; i < Sizes.Length; i++) if (Sizes[i][0] == _s.Width && Sizes[i][1] == _s.Height) _fmt.SelectedIndex = i;
            y += 32;
            Controls.Add(Lbl("Что вырезать:", 12, y + 3)); _mode = Combo(Modes, 110, y, 300);
            _mode.SelectedIndex = Math.Max(0, Array.IndexOf(ModeKeys, _s.Mode));
            y += 32;
            Controls.Add(Lbl("Роликов:", 12, y + 3)); _clips = new NumericUpDown { Left = 110, Top = y, Width = 60, Minimum = 1, Maximum = 50, Value = _s.Clips };
            Controls.Add(Lbl("длина, сек:", 190, y + 3)); _len = new NumericUpDown { Left = 270, Top = y, Width = 70, Minimum = 15, Maximum = 600, Value = (decimal)Math.Max(15, Math.Min(600, _s.ClipSeconds)) };
            Controls.Add(_clips); Controls.Add(_len);
            y += 32;
            Controls.Add(Lbl("Язык речи:", 12, y + 3)); _lang = Combo(Langs, 110, y, 170);
            Controls.Add(Lbl("Точность речи:", 295, y + 3)); _model = Combo(Models, 400, y, 200); _model.SelectedIndex = Math.Max(0, Array.IndexOf(ModelKeys, _s.WhisperModel));
            _lang.SelectedIndex = Math.Max(0, Array.IndexOf(LangKeys, _s.Language));
            y += 34;
            _cap = new CheckBox { Text = "Субтитры (по 1-3 слова, по центру)", Left = 12, Top = y, Width = 300, Checked = _s.Captions };
            _track = new CheckBox { Text = "Следить за героем в кадре", Left = 330, Top = y, Width = 290, Checked = _s.Track };
            y += 28;
            _anim = new CheckBox { Text = "Анимация текста (как в образце)", Left = 12, Top = y, Width = 300, Checked = _s.CaptionAnim };
            _atm = new CheckBox { Text = "Кино-атмосфера: виньетка, зерно", Left = 330, Top = y, Width = 290, Checked = _s.Atmosphere };
            y += 28;
            _banner = new CheckBox { Text = "Баннер посреди ролика, папка:", Left = 12, Top = y, Width = 230, Checked = _s.BannerPath != "off" };
            _bannerPath = new TextBox { Left = 245, Top = y, Width = 285, Text = _s.BannerPath == "off" ? "" : _s.BannerPath, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
            var bb = new Button { Text = "...", Left = 540, Top = y - 1, Width = 40, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            bb.Click += delegate { using (var d = new FolderBrowserDialog()) if (d.ShowDialog() == DialogResult.OK) _bannerPath.Text = d.SelectedPath; };
            y += 30;
            Controls.Add(Lbl("Куда сохранять:", 12, y + 3)); _out = new TextBox { Left = 110, Top = y, Width = 420, Text = _s.OutputDir, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
            var ob = new Button { Text = "...", Left = 540, Top = y - 1, Width = 40, Anchor = AnchorStyles.Right | AnchorStyles.Top };
            ob.Click += delegate { using (var d = new FolderBrowserDialog()) if (d.ShowDialog() == DialogResult.OK) _out.Text = d.SelectedPath; };
            var hint = new Label { Text = "(пусто - в папку Filmorez рядом с фильмом)", Left = 110, Top = y + 26, Width = 420, ForeColor = Color.Gray };
            y += 52;
            _go = new Button { Text = "СТАРТ", Left = 12, Top = y, Width = 150, Height = 40, Font = new Font(Font, FontStyle.Bold) };
            _stop = new Button { Text = "Стоп", Left = 172, Top = y, Width = 80, Height = 40, Enabled = false };
            var open = new Button { Text = "Открыть папку", Left = 262, Top = y, Width = 120, Height = 40 };
            _go.Click += delegate { Start(); }; _stop.Click += delegate { Tools.KillAll(); };
            open.Click += delegate { OpenOut(); };
            y += 48;
            _bar = new ProgressBar { Left = 12, Top = y, Width = 616, Height = 20, Maximum = 1000, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
            _status = new Label { Left = 12, Top = y + 24, Width = 616, Text = "Готов", Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
            _log = new TextBox { Left = 12, Top = y + 48, Width = 616, Height = ClientSize.Height - y - 60, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom };
            Controls.AddRange(new Control[] { top, _files, add, clr, _fmt, _mode, _lang, _model, _cap, _track, _anim, _atm, _banner, _bannerPath, bb, _out, ob, hint, _go, _stop, open, _bar, _status, _log });
            foreach (string f in files) AddFile(f);
            Log.Sink = delegate(string line) { Ui(delegate { _log.AppendText(line + "\r\n"); }); };
        }

        Label Lbl(string t, int x, int y) { return new Label { Text = t, Left = x, Top = y, AutoSize = true }; }
        ComboBox Combo(string[] items, int x, int y, int w) { var c = new ComboBox { Left = x, Top = y, Width = w, DropDownStyle = ComboBoxStyle.DropDownList }; c.Items.AddRange(items); Controls.Add(c); return c; }
        void Ui(Action a) { try { if (InvokeRequired) BeginInvoke(a); else a(); } catch (Exception) { } }

        void AddFile(string f) { if (File.Exists(f) && !_files.Items.Contains(f)) _files.Items.Add(f); }
        void OnDragEnter(object o, DragEventArgs e) { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; }
        void OnDrop(object o, DragEventArgs e)
        {
            foreach (string f in (string[])e.Data.GetData(DataFormats.FileDrop))
            {
                if (Directory.Exists(f)) { foreach (string x in Directory.GetFiles(f)) if (Program.IsVideo(x)) AddFile(x); }
                else AddFile(f);
            }
        }

        void OpenOut()
        {
            string d = _out.Text;
            if (string.IsNullOrEmpty(d) && _files.Items.Count > 0) d = Path.Combine(Path.GetDirectoryName(Path.GetFullPath((string)_files.Items[0])), "Filmorez");
            if (!string.IsNullOrEmpty(d) && Directory.Exists(d)) Process.Start(d);
        }

        void Start()
        {
            if (_files.Items.Count == 0) { MessageBox.Show("Сначала перетащи фильм в окно."); return; }
            var s = _s.Clone();
            s.Width = Sizes[_fmt.SelectedIndex][0]; s.Height = Sizes[_fmt.SelectedIndex][1];
            s.Mode = ModeKeys[_mode.SelectedIndex]; s.Clips = (int)_clips.Value; s.ClipSeconds = (double)_len.Value;
            s.Language = LangKeys[_lang.SelectedIndex]; s.WhisperModel = ModelKeys[_model.SelectedIndex]; s.Captions = _cap.Checked; s.Track = _track.Checked; s.CaptionAnim = _anim.Checked; s.Atmosphere = _atm.Checked;
            s.OutputDir = _out.Text.Trim(); s.BannerPath = _banner.Checked ? _bannerPath.Text.Trim() : "off";
            try { s.Save(Program.IniPath); } catch (Exception) { }
            var films = new List<string>(); foreach (object o in _files.Items) films.Add((string)o);
            _go.Enabled = false; _stop.Enabled = true; _bar.Value = 0; _log.Clear();
            _worker = new Thread(delegate()
            {
                try
                {
                    var outs = Pipeline.Run(films, s, delegate(double v) { Ui(delegate { _bar.Value = Math.Max(0, Math.Min(1000, (int)(v * 1000))); }); },
                        delegate(string st) { Ui(delegate { _status.Text = st; }); });
                    Ui(delegate { _status.Text = "Готово! Роликов: " + outs.Count; OpenOut(); });
                }
                catch (OperationCanceledException) { Ui(delegate { _status.Text = "Остановлено"; }); }
                catch (Exception e) { Log.W("ОШИБКА: " + e.Message); Ui(delegate { _status.Text = "Ошибка - смотри журнал ниже"; }); }
                Ui(delegate { _go.Enabled = true; _stop.Enabled = false; });
            });
            _worker.IsBackground = true; _worker.Start();
        }
    }
}
