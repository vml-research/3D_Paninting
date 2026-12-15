using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace PaintWorld.Launcher
{
    static class LibraryTheme
    {
        public static Color Hex(int rgb) => Color.FromArgb(255, Color.FromArgb(rgb));
        public static readonly Color Background = Hex(0x111b2b), Rail = Hex(0x0e1624), Header = Hex(0x0a111d),
            Surface = Hex(0x1b2b41), Selected = Hex(0x244466), Ink = Hex(0xf4f9ff), Soft = Hex(0xafc1d8),
            Blue = Hex(0x70ccff), Green = Hex(0x79e5a5), Amber = Hex(0xffcf82);
        static Font Face(int px, bool bold = true) =>
            new Font("맑은 고딕", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
        public static readonly Font Small = Face(13), Body = Face(15, false), Strong = Face(16),
            Brand = new Font("Segoe UI", 22, FontStyle.Bold, GraphicsUnit.Pixel), Button = Face(18),
            Title = Face(38), Compact = Face(28);
        public static Bitmap LoadCover(string id)
        {
            using (var stream = typeof(LibraryTheme).Assembly.GetManifestResourceStream("cover." + id + ".jpg"))
            {
                if (stream == null) return null;
                using (var image = Image.FromStream(stream)) return new Bitmap(image);
            }
        }

        public static void DrawBrand(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var dot = new SolidBrush(LibraryTheme.Blue))
            {
                g.FillEllipse(dot, 22, 17, 25, 25);
                dot.Color = LibraryTheme.Green;
                g.FillEllipse(dot, 34, 30, 15, 15);
                dot.Color = LibraryTheme.Header;
                g.FillEllipse(dot, 30, 23, 8, 8);
            }
            LibraryTheme.Line(g, "PaintWorld", LibraryTheme.Brand, LibraryTheme.Ink, 58, 0, 140, 62);
        }

        public static void Line(Graphics g, string text, Font font, Color color, int x, int y, int w, int h,
            TextFormatFlags align = TextFormatFlags.Left) =>
            TextRenderer.DrawText(g, text, font, new Rectangle(x, y, w, h), color,
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding | align);
    }

    sealed class LibraryButton : Button
    {
        public Image Cover;
        public string Status;
        public bool Selected, Primary, CancelAction;
        bool _hover;

        public LibraryButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            DoubleBuffered = true;
            UseMnemonic = false;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            bool play = Primary && Enabled && !CancelAction;
            Color fill = play ? LibraryTheme.Green : Selected ? LibraryTheme.Selected :
                Status != null ? LibraryTheme.Rail : CancelAction ? LibraryTheme.Selected :
                Primary ? LibraryTheme.Background : LibraryTheme.Surface;
            if (_hover && Enabled) fill = ControlPaint.Light(fill, .15f);
            g.Clear(fill);
            if (Status != null)
            {
                if (Selected) using (var b = new SolidBrush(LibraryTheme.Blue)) g.FillRectangle(b, 0, 0, 4, Height);
                int left = Width < 200 ? 10 : 16;
                if (Cover != null && Width >= 184)
                {
                    int side = Cover.Height;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(Cover, new Rectangle(left, (Height - 46) / 2, 46, 46),
                        (int)(Cover.Width * .7) - side / 2, 0, side, side, GraphicsUnit.Pixel);
                    left += Width < 200 ? 52 : 58;
                }
                LibraryTheme.Line(g, Text, LibraryTheme.Strong, LibraryTheme.Ink, left, 12, Width - left - 6, 25);
                LibraryTheme.Line(g, Status, LibraryTheme.Small, Selected ? LibraryTheme.Blue : LibraryTheme.Soft,
                    left, 39, Width - left - 6, 20);
            }
            else
            {
                var ink = play ? LibraryTheme.Header : Enabled ? LibraryTheme.Ink : LibraryTheme.Soft;
                LibraryTheme.Line(g, play ? "▶  " + Text : Text, Primary ? LibraryTheme.Button : LibraryTheme.Small,
                    ink, 0, 0, Width, Height, TextFormatFlags.HorizontalCenter);
            }
            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -3, -3), Color.White, fill);
        }
    }

    sealed class MainForm : Form
    {
        readonly LauncherCore _core;
        readonly LibraryButton _action = new LibraryButton { Primary = true, TabIndex = 1 };
        readonly LibraryButton _settings = new LibraryButton { Text = "관리자 설정", TabIndex = 2 };
        readonly Panel _list = new Panel { BackColor = LibraryTheme.Rail, AutoScroll = true, TabIndex = 0 };
        readonly Dictionary<string, LibraryButton> _items = new Dictionary<string, LibraryButton>();
        readonly Dictionary<string, Image> _art = new Dictionary<string, Image>();
        readonly HashSet<string> _starting = new HashSet<string>();
        readonly Timer _refresh = new Timer { Interval = 250 };
        string _selected, _phase, _notice, _layoutKey;
        LibraryState _current;
        volatile bool _dirty = true;
        bool _confirmShown;
        public event Action ExitRequested;

        public MainForm(LauncherCore core)
        {
            _core = core;
            Text = "PaintWorld  ·  라이브러리";
            Icon = Ui.AppIcon();
            BackColor = LibraryTheme.Background;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = SizeFromClientSize(new Size(660, 430));
            ClientSize = new Size(1000, 610);
            foreach (var id in new[] { "paint", "game" })
                _art[id] = LibraryTheme.LoadCover(id);
            _settings.Click += (s, e) => OpenAdmin();
            _action.Click += async (s, e) => await ActivateApp();
            Controls.AddRange(new Control[] { _list, _action, _settings });
            Resize += (s, e) => Arrange();
            core.Changed += MarkDirty;
            _refresh.Tick += (s, e) => { if (_dirty && Visible) Render(); };
            _refresh.Start();
            Shown += (s, e) => { Render(); CheckSetup(); };
            VisibleChanged += (s, e) => { if (Visible) Render(); };
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if ((keyData == Keys.Up || keyData == Keys.Down) && _items.Count > 1 && _selected != null)
            {
                int next = _items[_selected].TabIndex + (keyData == Keys.Down ? 1 : -1);
                var button = (LibraryButton)_list.Controls[(next + _items.Count) % _items.Count];
                button.Focus();
                button.PerformClick();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void MarkDirty() => _dirty = true;

        void CheckSetup()
        {
            if (_core.NeedsSetup)
            {
                MessageBox.Show(this, "선생님이 서버 주소와 PC 번호를 확인해야 해요.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                OpenAdmin();
                return;
            }
            if (_core.NeedsConfirm && !_confirmShown)
            {
                _confirmShown = true;
                using (var f = new ConfirmForm(_core))
                    if (f.ShowDialog(this) == DialogResult.OK) _core.FirstRunSetup();
            }
            else if (!_core.NeedsConfirm && (!_core.Config.ShortcutsCreated || !_core.Config.BackupsImported) && _core.Accepted != null)
                _core.FirstRunSetup();
            MarkDirty();
        }

        void OpenAdmin()
        {
            if (!Ui.AskAdminCode(this, _core)) return;
            using (var f = new AdminForm(_core))
            {
                f.ShowDialog(this);
                if (f.ExitLauncher) { ExitRequested?.Invoke(); return; }
            }
            _confirmShown = false;
            if (!_core.NeedsSetup) CheckSetup();
            MarkDirty();
        }

        async Task ActivateApp()
        {
            var id = _selected;
            if (id == null || _current == null || !_current.Enabled) return;
            if (_current.Cancel) { _core.CancelDownload(id); Render(); return; }
            if (!_starting.Add(id)) return;
            Render();
            try { await Task.Run(() => _core.StartApp(id)); }
            finally { _starting.Remove(id); if (!IsDisposed) Render(); }
        }

        LibraryState Describe(AppEntry app)
        {
            var installed = _core.Installed(app);
            var update = installed != null && installed.ZipSha != app.Sha256 && _core.State.App(app.Id).FailedSha != app.Sha256;
            return LibraryState.For(_core.Runtime(app.Id), _core.BlockReason(app), installed != null,
                update, _core.ServerOnline, app.Id, _starting.Contains(app.Id));
        }

        void Render()
        {
            _dirty = false;
            _notice = _core.Notice;
            if (_core.SelfUpdatePending && !_core.ManagementMode) _notice = _notice ?? "런처를 업데이트하고 있어요.";
            if (_core.ManagementMode && _core.RegistrationStatus != "approved" && _core.DeviceCode != null && !_core.State.PolicyReceived)
                _notice = $"등록 코드   {_core.DeviceCode}     선생님 화면의 코드와 같은지 확인해요.";
            var apps = _core.Accepted?.AvailableApps.ToList() ?? new List<AppEntry>();
            string key = string.Join("|", apps.Select(a => a.Id));
            if (key != _layoutKey)
            {
                _layoutKey = key;
                foreach (var b in _items.Values) b.Dispose();
                _items.Clear();
                foreach (var app in apps)
                {
                    _art.TryGetValue(app.Id, out var cover);
                    var btn = new LibraryButton { Cover = cover, TabIndex = _items.Count };
                    btn.Click += (s, e) => { _selected = app.Id; Render(); };
                    _items.Add(app.Id, btn);
                    _list.Controls.Add(btn);
                }
            }
            var phase = _core.EffectivePhase;
            if (_selected == null || !_items.ContainsKey(_selected) || phase != _phase)
                _selected = apps.FirstOrDefault(a => LauncherCore.PhaseAllows(phase, a.Id))?.Id ?? apps.FirstOrDefault()?.Id;
            _phase = phase;
            _current = null;
            foreach (var app in apps)
            {
                var view = Describe(app);
                var b = _items[app.Id];
                b.Text = app.Name;
                b.Status = view.Status;
                b.Selected = app.Id == _selected;
                b.AccessibleName = (b.Selected ? "선택됨, " : "") + app.Name + ", " + view.Status;
                b.Invalidate();
                if (b.Selected) _current = view;
            }
            _action.Visible = _current != null;
            _action.Text = _current?.Enabled == true ? _current.Action : "시작하기";
            _action.Enabled = _current?.Enabled == true;
            _action.CancelAction = _current?.Cancel == true;
            _action.AccessibleDescription = _current?.Hint;
            _action.Invalidate();
            Arrange();
        }

        const int TopBar = 62;
        int Rail => Math.Min(274, Math.Max(186, ClientSize.Width / 4));
        int TopEdge => TopBar + (string.IsNullOrEmpty(_notice) ? 0 : 44);
        int Pad => ClientSize.Width < 840 ? 16 : 30;
        int BannerHeight => Math.Max(138, Math.Min((ClientSize.Width - Rail) / 2,
            ClientSize.Height - TopEdge - (ClientSize.Height - TopEdge >= 410 ? 218 : 110)));

        void Arrange()
        {
            if (WindowState == FormWindowState.Minimized) return;
            _settings.SetBounds(ClientSize.Width - 130, 14, 108, 34);
            _list.SetBounds(0, TopEdge + 54, Rail, Math.Max(1, ClientSize.Height - TopEdge - 54));
            int width = Rail - (_items.Count * 72 > _list.Height ? SystemInformation.VerticalScrollBarWidth : 0);
            foreach (var b in _items.Values) b.SetBounds(0, b.TabIndex * 72 + _list.AutoScrollPosition.Y, width, 72);
            _action.SetBounds(Rail + Pad, TopEdge + BannerHeight + 22, ClientSize.Width < 840 ? 168 : 198, 56);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            var w = ClientSize.Width;
            var h = ClientSize.Height;
            if (w < 1 || h < 1) return;
            using (var header = new SolidBrush(LibraryTheme.Header)) g.FillRectangle(header, 0, 0, w, TopBar);
            using (var rail = new SolidBrush(LibraryTheme.Rail)) g.FillRectangle(rail, 0, TopBar, Rail, h);
            LibraryTheme.DrawBrand(g);
            var pc = _core.Config?.PcId ?? 0;
            if (_core.ManagementMode && w >= 780)
            {
                var phase = _phase == "paint" ? "색칠 시간" : _phase == "game" ? "게임 시간" :
                    _phase == "free" ? "자유 체험" : "준비 시간";
                LibraryTheme.Line(g, phase, LibraryTheme.Strong, LibraryTheme.Blue, Rail + Pad, 0, 120, TopBar);
            }
            LibraryTheme.Line(g, pc > 0 ? $"PC  {pc:D2}번" : "PC 미설정", LibraryTheme.Strong, LibraryTheme.Ink, w - 380, 0, 100, TopBar);
            LibraryTheme.Line(g, _core.ServerOnline ? "●  서버 연결됨" : "○  서버 미연결", LibraryTheme.Body,
                _core.ServerOnline ? LibraryTheme.Green : LibraryTheme.Amber, w - 280, 0, 135, TopBar);
            if (!string.IsNullOrEmpty(_notice))
                LibraryTheme.Line(g, _notice, LibraryTheme.Strong, LibraryTheme.Amber, 22, TopBar, w - 40, 44);
            LibraryTheme.Line(g, $"라이브러리   {_items.Count}", LibraryTheme.Small, LibraryTheme.Soft, 18, TopEdge, Rail - 28, 54);
            if (_current == null)
            {
                LibraryTheme.Line(g, "표시할 앱이 없어요", LibraryTheme.Compact, LibraryTheme.Ink, Rail + Pad, h / 2 - 44, w - Rail - Pad, 48);
                string help = _core.NeedsSetup ? "관리자 설정에서 서버 주소와 PC 번호를 확인해 주세요." :
                    _core.ServerOnline ? "선생님이 앱을 준비하고 있어요." : "서버에 연결되지 않으면 선생님께 알려 주세요.";
                TextRenderer.DrawText(g, help, LibraryTheme.Body, new Rectangle(Rail + Pad, h / 2 + 8, w - Rail - Pad * 2, 72),
                    LibraryTheme.Soft, TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
                return;
            }
            var rect = new Rectangle(Rail, TopEdge, w - Rail, BannerHeight);
            DrawCover(g, rect, _items[_selected]);
            DrawAction(g, rect.Bottom);
            if (h - rect.Bottom >= 218) DrawGuide(g, rect.Bottom + 100, h - rect.Bottom - 100);
        }

        void DrawCover(Graphics g, Rectangle r, LibraryButton app)
        {
            var img = app.Cover;
            if (img != null)
            {
                float scale = Math.Max((float)r.Width / img.Width, (float)r.Height / img.Height);
                float sw = r.Width / scale, sh = r.Height / scale;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, r, (img.Width - sw) * .7f, (img.Height - sh) * .44f, sw, sh, GraphicsUnit.Pixel);
            }
            using (var shade = new LinearGradientBrush(r, Color.FromArgb(235, LibraryTheme.Header), Color.Transparent, 0f))
            {
                shade.Blend = new Blend { Positions = new[] { 0f, .32f, .66f, 1f }, Factors = new[] { 0f, .24f, 1f, 1f } };
                g.FillRectangle(shade, r);
            }
            var label = _selected == "paint" ? "PAINT  STUDIO" : _selected == "game" ? "WORLD  EXPLORER" : "PAINTWORLD";
            int y = r.Bottom - Math.Min(112, r.Height - 10);
            LibraryTheme.Line(g, label, LibraryTheme.Small, LibraryTheme.Blue, r.X + Pad, y, r.Width - Pad, 24);
            LibraryTheme.Line(g, app.Text, r.Width >= 660 ? LibraryTheme.Title : LibraryTheme.Compact,
                Color.White, r.X + Pad - 2, y + 22, r.Width - 2 * Pad, 57);
        }

        void DrawAction(Graphics g, int y)
        {
            using (var brush = new SolidBrush(LibraryTheme.Surface))
                g.FillRectangle(brush, Rail, y, ClientSize.Width - Rail, 100);
            int x = _action.Right + Pad, width = ClientSize.Width - x - Pad;
            LibraryTheme.Line(g, _current.Status, LibraryTheme.Strong, _current.Enabled ? LibraryTheme.Blue : LibraryTheme.Soft,
                x, y + 12, width, 26);
            TextRenderer.DrawText(g, _current.Hint, LibraryTheme.Body, new Rectangle(x, y + 40, width, 55),
                LibraryTheme.Ink, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            if (_current.Percent is int pct)
                using (var brush = new SolidBrush(LibraryTheme.Blue))
                    g.FillRectangle(brush, Rail, y + 96, (ClientSize.Width - Rail) * pct / 100, 4);
        }

        void DrawGuide(Graphics g, int y, int height)
        {
            string[] steps = _selected == "paint" ? new[] { "색칠하기", "장식 붙이기", "캐릭터 보내기" } :
                _selected == "game" ? new[] { "캐릭터 고르기", "광장 둘러보기", "친구와 놀기" } : null;
            if (steps == null) return;
            var x = Rail + Pad;
            int width = (ClientSize.Width - x - Pad) / 3;
            y += Math.Min(38, (height - 78) / 2);
            LibraryTheme.Line(g, "체험 순서", LibraryTheme.Small, LibraryTheme.Soft, x, y, 140, 23);
            for (int i = 0; i < steps.Length; i++, x += width)
            {
                LibraryTheme.Line(g, $"0{i + 1}", LibraryTheme.Small, LibraryTheme.Blue, x, y + 33, 25, 30);
                LibraryTheme.Line(g, steps[i], width < 160 ? LibraryTheme.Body : LibraryTheme.Strong,
                    LibraryTheme.Ink, x + 28, y + 33, width - 28, 30);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _core.Changed -= MarkDirty;
                _refresh.Dispose();
                foreach (var image in _art.Values) image?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
