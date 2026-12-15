using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using static PaintWorld.Launcher.LibraryTheme;

namespace PaintWorld.Launcher
{
    // 설치와 관리에 사용하는 공통 입력, 동작, 안내 영역. 기본 WinForms 탭 이동과 단축키 유지.
    static class DialogUi
    {
        public static readonly Font Mono = new Font("Consolas", 14, FontStyle.Regular, GraphicsUnit.Pixel);

        public static T Place<T>(this Control parent, T control, int x, int y, int w, int h) where T : Control
        {
            control.SetBounds(x, y, w, h);
            control.TabIndex = parent.Controls.Count;
            parent.Controls.Add(control);
            return control;
        }

        public static Label Caption(this Control p, string text, int x, int y, int w, int h = 26,
            Font font = null, Color? color = null) =>
            p.Place(new Label { Text = text, ForeColor = color ?? Ink, Font = font ?? Body, UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true }, x, y, w, h);

        sealed class DialogButton : Button
        {
            public DialogButton() { DoubleBuffered = true; }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Enabled) { base.OnPaint(e); return; }
                e.Graphics.Clear(Hex(0x22334a));
                Line(e.Graphics, Text, Font, Soft, 0, 0, Width, Height, TextFormatFlags.HorizontalCenter);
            }
        }

        public static Button Command(this Control p, string text, int x, int y, int w,
            EventHandler click, bool primary = false, int height = 40)
        {
            var b = p.Place(new DialogButton { Text = text, Font = primary ? Strong : Small,
                UseVisualStyleBackColor = false, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                UseMnemonic = false }, x, y, w, height);
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = primary ? Green : Hex(0x29425f);
            b.ForeColor = primary ? Header : Ink;
            b.FlatAppearance.MouseOverBackColor = primary ? Hex(0xa0f4bc) : Hex(0x365876);
            b.FlatAppearance.MouseDownBackColor = primary ? Hex(0x59c88a) : Selected;
            if (click != null) b.Click += click;
            return b;
        }

        public static TextBox Field(this Control p, string name, string value, int x, int y, int w,
            bool readOnly = false, bool secret = false, bool mono = false)
        {
            var frame = p.Place(new Panel { BackColor = readOnly ? Surface : Header }, x, y, w, 38);
            var field = frame.Place(new TextBox { AccessibleName = name, Text = value ?? "",
                UseSystemPasswordChar = secret, ReadOnly = readOnly, BackColor = frame.BackColor,
                ForeColor = Ink, BorderStyle = BorderStyle.None, Font = mono ? Mono : Body }, 12, 9, w - 24, 24);
            frame.Paint += (s, e) => ControlPaint.DrawBorder(e.Graphics, frame.ClientRectangle,
                field.Focused ? Blue : Hex(0x405673), ButtonBorderStyle.Solid);
            field.Enter += (s, e) => frame.Invalidate();
            field.Leave += (s, e) => frame.Invalidate();
            frame.Click += (s, e) => field.Focus();
            return field;
        }

        public static NumericUpDown PcNumber(this Control p, int pc, int x, int y)
        {
            var frame = p.Place(new Panel { BackColor = Header }, x, y, 106, 38);
            var number = frame.Place(new NumericUpDown { AccessibleName = "PC 번호", Minimum = 1, Maximum = 99,
                Value = pc >= 1 && pc <= 99 ? pc : 1, BackColor = Header, ForeColor = Ink, Font = Strong,
                BorderStyle = BorderStyle.None }, 12, 8, 86, 24);
            frame.Paint += (s, e) => ControlPaint.DrawBorder(e.Graphics, frame.ClientRectangle,
                number.ContainsFocus ? Blue : Hex(0x405673), ButtonBorderStyle.Solid);
            number.Enter += (s, e) => frame.Invalidate();
            number.Leave += (s, e) => frame.Invalidate();
            return number;
        }

        public static CheckBox Option(this Control p, string text, bool on, int x, int y, int w) =>
            p.Place(new CheckBox { Text = "  " + text, Checked = on, Font = Body, ForeColor = Ink,
                UseMnemonic = false, Cursor = Cursors.Hand }, x, y, w, 30);

        public static void Identity(this Control p, string code, string sha, int x, int y, int width)
        {
            var box = p.Place(new Panel { BackColor = Surface }, x, y, width, 100);
            box.Caption("설치 확인 코드", 18, 10, 118, 34, Strong, Soft);
            box.Caption(code, 146, 8, width - 160, 38, Brand, Green);
            box.Caption("SHA-256", 18, 50, 82, 34, Small, Soft);
            box.Place(new TextBox { Text = sha, AccessibleName = "런처 SHA-256", Font = Mono,
                ReadOnly = true, BorderStyle = BorderStyle.None, ForeColor = Ink, BackColor = Surface },
                102, 59, width - 114, 24);
        }

        public static void Feedback(this Label label, string text, bool? success = null)
        {
            label.ForeColor = success == true ? Green : success == false ? Amber : Soft;
            label.Text = text;
            label.AccessibleName = text;
        }

        public static void Details(Form owner, string title, string text)
        {
            using (var f = new Form { Text = title, Font = Body, ForeColor = Ink, BackColor = Background,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(686, 370) })
            {
                f.Caption(title, 24, 18, 638, 38, Brand);
                f.Place(new TextBox { ReadOnly = true, BorderStyle = BorderStyle.None, Font = Mono,
                    Multiline = true, ScrollBars = ScrollBars.Vertical, BackColor = Surface, ForeColor = Ink,
                    Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n") }, 24, 70, 638, 210);
                var close = f.Command("닫기", 534, 306, 128, null);
                close.DialogResult = DialogResult.Cancel;
                f.CancelButton = close;
                f.ActiveControl = close;
                f.ShowDialog(owner);
            }
        }

        public static bool Confirm(Form owner, string title, string description, string verb)
        {
            using (var f = new Form { Text = title, Font = Body, ForeColor = Ink, BackColor = Background,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, ClientSize = new Size(510, 236) })
            {
                f.Caption(title, 24, 18, 462, 38, Brand, Amber);
                f.Place(new TextBox { ReadOnly = true, BorderStyle = BorderStyle.None,
                    Multiline = true, ScrollBars = ScrollBars.Vertical, BackColor = Background, ForeColor = Ink,
                    Text = description.Replace("\r\n", "\n").Replace("\n", "\r\n"), TabStop = false }, 26, 68, 458, 94);
                var no = f.Command("취소", 224, 174, 112, null);
                no.DialogResult = DialogResult.Cancel;
                f.CancelButton = no;
                f.Command(verb, 348, 174, 138, null, true).DialogResult = DialogResult.OK;
                f.ActiveControl = no;
                return f.ShowDialog(owner) == DialogResult.OK;
            }
        }
    }

    // 고정된 두 열과 하단 작업 영역. 작은 작업 영역에서는 전체 내용을 스크롤한다.
    abstract class LauncherDialog : Form
    {
        protected const int RailWidth = 220, PageWidth = 640;
        protected readonly Panel RailPanel, Content;
        protected readonly Label ContextLabel;
        protected LauncherDialog(string title, bool install = false)
        {
            Text = "PaintWorld  ·  " + title;
            Icon = Ui.AppIcon();
            Font = Body;
            ForeColor = Ink;
            BackColor = Background;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = install;
            StartPosition = install ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
            AutoScroll = true;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            ClientSize = new Size(Math.Min(920, area.Width - 24), Math.Min(592, area.Height - 56));
            var head = this.Place(new Panel { BackColor = Header }, 0, 0, 920, 62);
            head.Paint += (s, e) => LibraryTheme.DrawBrand(e.Graphics);
            head.Caption(title, 250, 0, 240, 62, Strong);
            ContextLabel = head.Caption("", 496, 0, 394, 62, Body, Blue);
            ContextLabel.TextAlign = ContentAlignment.MiddleRight;
            RailPanel = this.Place(new Panel { BackColor = Rail }, 0, 62, RailWidth, 530);
            Content = this.Place(new Panel(), 250, 62, PageWidth, 530);
        }

        protected Panel Page(string title, string hint)
        {
            var page = Content.Place(new Panel { Visible = false }, 0, 0, PageWidth, 444);
            page.Caption(title, 0, 18, PageWidth, 44, Compact);
            if (!string.IsNullOrEmpty(hint)) page.Caption(hint, 0, 65, PageWidth, 30, Body, Soft);
            return page;
        }

        protected void AddIllustration(string id, int top)
        {
            using (var img = LoadCover(id))
            {
                if (img == null) return;
                var rect = new Rectangle(0, top, RailWidth, RailPanel.Height - top);
                var bitmap = new Bitmap(rect.Width, rect.Height);
                using (var g = Graphics.FromImage(bitmap))
                using (var fade = new LinearGradientBrush(new Rectangle(0, 0, rect.Width, rect.Height / 2),
                    LibraryTheme.Rail, Color.Transparent, 90))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    float scale = Math.Max((float)rect.Width / img.Width, (float)rect.Height / img.Height);
                    g.DrawImage(img, (rect.Width - img.Width * scale) * .7f, 0f, img.Width * scale, img.Height * scale);
                    g.FillRectangle(fade, 0, 0, rect.Width, rect.Height / 2);
                }
                RailPanel.Paint += (s, e) => e.Graphics.DrawImageUnscaled(bitmap, rect.Location);
                RailPanel.Disposed += (s, e) => bitmap.Dispose();
            }
        }
    }
}
