using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LanWebcam.VirtualCamera
{
    /// <summary>Asks Windows to draw the title bar in dark mode.</summary>
    internal static class DarkTitleBar
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void Apply(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            try
            {
                int enabled = 1;
                // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Windows 10 2004+), 19 = older builds.
                if (DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(handle, 19, ref enabled, sizeof(int));
                }
            }
            catch
            {
                // Older Windows versions do not support this attribute.
            }
        }
    }

    /// <summary>Colors, fonts and drawing helpers that match the Android app theme.</summary>
    internal static class Ui
    {
        public static readonly Color BackgroundTop = Color.FromArgb(0x13, 0x22, 0x32);
        public static readonly Color BackgroundBottom = Color.FromArgb(0x08, 0x0C, 0x12);
        public static readonly Color Background = Color.FromArgb(0x0A, 0x0F, 0x17);
        public static readonly Color Surface = Color.FromArgb(0x12, 0x1A, 0x26);
        public static readonly Color SurfaceVariant = Color.FromArgb(0x18, 0x23, 0x33);
        public static readonly Color Stroke = Color.FromArgb(0x26, 0x32, 0x44);
        public static readonly Color TextPrimary = Color.FromArgb(0xF3, 0xF7, 0xFB);
        public static readonly Color TextSecondary = Color.FromArgb(0xBB, 0xC7, 0xD6);
        public static readonly Color TextMuted = Color.FromArgb(0x84, 0x93, 0xA8);
        public static readonly Color Accent = Color.FromArgb(0x3D, 0xDC, 0x97);
        public static readonly Color AccentHover = Color.FromArgb(0x55, 0xE6, 0xA8);
        public static readonly Color OnAccent = Color.FromArgb(0x05, 0x26, 0x1A);
        public static readonly Color LiveText = Color.FromArgb(0x63, 0xE2, 0xAC);
        public static readonly Color LiveBg = Color.FromArgb(0x16, 0x3B, 0x2F);
        public static readonly Color DangerText = Color.FromArgb(0xFF, 0x9A, 0x9A);
        public static readonly Color DangerBg = Color.FromArgb(0x3B, 0x1E, 0x24);
        public static readonly Color StartText = Color.FromArgb(0xFF, 0xD2, 0x7A);
        public static readonly Color StartBg = Color.FromArgb(0x3A, 0x30, 0x1A);
        public static readonly Color IdleText = Color.FromArgb(0xB3, 0xC0, 0xD0);
        public static readonly Color IdleBg = Color.FromArgb(0x22, 0x2D, 0x3D);
        public static readonly Color StopBg = Color.FromArgb(0x2C, 0x1B, 0x23);
        public static readonly Color StopHover = Color.FromArgb(0x3A, 0x24, 0x30);
        public static readonly Color StopText = Color.FromArgb(0xFF, 0x9A, 0x9A);
        public static readonly Color LogoBg = Color.FromArgb(0x17, 0x31, 0x28);
        public static readonly Color LogoStroke = Color.FromArgb(0x2A, 0x56, 0x48);
        public static readonly Color PreviewBackground = Color.FromArgb(0x03, 0x06, 0x09);

        public static readonly Font TitleFont = new Font("Segoe UI", 18F, FontStyle.Bold);
        public static readonly Font SubtitleFont = new Font("Segoe UI", 9.5F);
        public static readonly Font SectionFont = new Font("Segoe UI", 8F, FontStyle.Bold);
        public static readonly Font BodyFont = new Font("Segoe UI", 9.5F);
        public static readonly Font SmallFont = new Font("Segoe UI", 8.5F);
        public static readonly Font ButtonFont = new Font("Segoe UI", 9.75F, FontStyle.Bold);
        public static readonly Font StreamFont = new Font("Segoe UI", 10.5F, FontStyle.Bold);
        public static readonly Font MonoFont = new Font("Consolas", 10F, FontStyle.Bold);
        public static readonly Font TabFont = new Font("Segoe UI", 10F, FontStyle.Bold);

        public static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            GraphicsPath path = new GraphicsPath();
            if (d <= 1)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRounded(Graphics g, Rectangle r, int radius, Color fill, Color border)
        {
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = RoundedRect(r, radius))
            {
                using (SolidBrush brush = new SolidBrush(fill))
                {
                    g.FillPath(brush, path);
                }
                if (border != Color.Empty)
                {
                    using (Pen pen = new Pen(border, 1f))
                    {
                        g.DrawPath(pen, path);
                    }
                }
            }
            g.SmoothingMode = old;
        }

        public static Color WithAlpha(Color color, int alpha)
        {
            return Color.FromArgb(alpha, color);
        }
    }

    /// <summary>Rounded card with a dark surface, like the Android cards.</summary>
    internal class CardPanel : Panel
    {
        private int _radius = 20;
        private Color _fillColor = Ui.Surface;
        private Color _borderColor = Ui.Stroke;

        public int Radius
        {
            get { return _radius; }
            set { _radius = value; Invalidate(); }
        }

        public Color FillColor
        {
            get { return _fillColor; }
            set { _fillColor = value; Invalidate(); }
        }

        public Color BorderColor
        {
            get { return _borderColor; }
            set { _borderColor = value; Invalidate(); }
        }

        public CardPanel()
        {
            SetStyle(ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width > 0 && Height > 0)
            {
                Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
                Ui.FillRounded(e.Graphics, r, _radius, _fillColor, _borderColor);
            }
            base.OnPaint(e);
        }
    }

    /// <summary>Transparent container that lets the form gradient show through.</summary>
    internal class TransparentPanel : Panel
    {
        public TransparentPanel()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }
    }

    /// <summary>Rounded button with flat fill, hover state and optional border.</summary>
    internal class PillButton : Button
    {
        private Color _fillColor = Ui.Accent;
        private Color _hoverColor = Ui.AccentHover;
        private Color _borderColor = Color.Empty;
        private Color _textColor = Ui.OnAccent;
        private int _radius = 15;
        private bool _hover;

        public Color FillColor
        {
            get { return _fillColor; }
            set { _fillColor = value; Invalidate(); }
        }

        public Color HoverColor
        {
            get { return _hoverColor; }
            set { _hoverColor = value; Invalidate(); }
        }

        public Color BorderColor
        {
            get { return _borderColor; }
            set { _borderColor = value; Invalidate(); }
        }

        public Color TextColor
        {
            get { return _textColor; }
            set { _textColor = value; Invalidate(); }
        }

        public int Radius
        {
            get { return _radius; }
            set { _radius = value; Invalidate(); }
        }

        public PillButton()
        {
            SetStyle(ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Font = Ui.ButtonFont;
            Cursor = Cursors.Hand;
            TabStop = false;
            UseVisualStyleBackColor = false;
            BackColor = Color.Transparent;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Color fill = (_hover && Enabled) ? _hoverColor : _fillColor;
            Color text = _textColor;
            Color border = _borderColor;
            if (!Enabled)
            {
                fill = Color.FromArgb(50, _fillColor);
                text = Color.FromArgb(110, _textColor);
                if (border != Color.Empty) border = Color.FromArgb(90, border);
            }
            if (Width > 0 && Height > 0)
            {
                Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
                Ui.FillRounded(g, r, _radius, fill, border);
            }
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                new Rectangle(8, 0, Math.Max(0, Width - 16), Height),
                text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Rounded input field with a dark inner TextBox.</summary>
    internal class InputBox : Panel
    {
        private readonly TextBox _box;

        public TextBox Box
        {
            get { return _box; }
        }

        public InputBox()
        {
            SetStyle(ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Padding = new Padding(14, 0, 14, 0);
            _box = new TextBox();
            _box.BorderStyle = BorderStyle.None;
            _box.BackColor = Ui.SurfaceVariant;
            _box.ForeColor = Ui.TextPrimary;
            _box.Font = new Font("Segoe UI", 10.5F);
            Controls.Add(_box);
            _box.Location = new Point(14, 12);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width > 0 && Height > 0)
            {
                Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
                Ui.FillRounded(e.Graphics, r, 13, Ui.SurfaceVariant, Ui.Stroke);
            }
            base.OnPaint(e);
        }

        protected override void OnResize(EventArgs eventargs)
        {
            base.OnResize(eventargs);
            int boxHeight = _box.PreferredHeight;
            int top = Math.Max(0, (Height - boxHeight) / 2);
            _box.Location = new Point(14, top);
            _box.Width = Math.Max(10, Width - 28);
        }
    }

    /// <summary>Tab strip like the Material TabLayout at the top of the Android app.</summary>
    internal class TabStrip : Control
    {
        private readonly string[] _titles;
        private int _selected;
        private int _hover = -1;

        public event EventHandler SelectedIndexChanged;

        public TabStrip(string[] titles)
        {
            _titles = titles ?? new string[0];
            SetStyle(ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Ui.TabFont;
            Height = 42;
            Cursor = Cursors.Hand;
        }

        public int SelectedIndex
        {
            get { return _selected; }
            set
            {
                if (value == _selected || value < 0 || value >= _titles.Length) return;
                _selected = value;
                Invalidate();
                EventHandler handler = SelectedIndexChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        private int TabWidth
        {
            get { return _titles.Length == 0 ? 1 : Math.Max(1, Width / _titles.Length); }
        }

        private int IndexAt(int x)
        {
            int index = x / TabWidth;
            if (index < 0) return 0;
            if (index >= _titles.Length) return _titles.Length - 1;
            return index;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int index = _titles.Length == 0 ? -1 : IndexAt(e.X);
            if (index != _hover)
            {
                _hover = index;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hover = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (_titles.Length > 0)
            {
                SelectedIndex = IndexAt(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            int width = TabWidth;
            for (int i = 0; i < _titles.Length; i++)
            {
                Rectangle area = new Rectangle(i * width, 0, width, Height);
                Color textColor = Ui.TextMuted;
                if (i == _selected) textColor = Ui.TextPrimary;
                else if (i == _hover) textColor = Ui.TextSecondary;

                TextRenderer.DrawText(
                    g,
                    _titles[i],
                    Font,
                    area,
                    textColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                if (i == _selected)
                {
                    int barWidth = 44;
                    Rectangle bar = new Rectangle(area.X + (area.Width - barWidth) / 2, Height - 4, barWidth, 3);
                    Ui.FillRounded(g, bar, 1, Ui.Accent, Color.Empty);
                }
            }
            using (Pen line = new Pen(Ui.Stroke, 1f))
            {
                g.DrawLine(line, 0, Height - 1, Width, Height - 1);
            }
        }
    }

    /// <summary>Rounded status pill with a dot, like the Android status pill.</summary>
    internal class PillLabel : Control
    {
        private Color _fillColor = Ui.IdleBg;
        private Color _textColor = Ui.IdleText;
        private Color _dotColor = Ui.IdleText;

        public PillLabel()
        {
            SetStyle(ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = new Font("Segoe UI", 8.5F, FontStyle.Bold);
            Size = new Size(136, 32);
        }

        public void SetState(Color fill, Color text, Color dot)
        {
            _fillColor = fill;
            _textColor = text;
            _dotColor = dot;
            Invalidate();
        }

        protected override void OnTextChanged(EventArgs e)
        {
            Invalidate();
            base.OnTextChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Ui.FillRounded(g, r, Height / 2, _fillColor, Color.Empty);
            using (SolidBrush dot = new SolidBrush(_dotColor))
            {
                g.FillEllipse(dot, 13, (Height - 8) / 2, 8, 8);
            }
            TextRenderer.DrawText(
                g,
                Text,
                Font,
                new Rectangle(28, 0, Math.Max(0, Width - 36), Height),
                _textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Logo tile with a camera glyph, like the Android header icon.</summary>
    internal class LogoTile : Control
    {
        public LogoTile()
        {
            SetStyle(ControlStyles.UserPaint
                | ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw
                | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(48, 48);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);
            Ui.FillRounded(g, r, 14, Ui.LogoBg, Ui.LogoStroke);

            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush brush = new SolidBrush(Ui.Accent))
            {
                Rectangle body = new Rectangle(12, 17, 17, 13);
                using (GraphicsPath bodyPath = Ui.RoundedRect(body, 3))
                {
                    g.FillPath(brush, bodyPath);
                }
                Point[] lens = new Point[]
                {
                    new Point(30, 22),
                    new Point(36, 18),
                    new Point(36, 29),
                    new Point(30, 25)
                };
                g.FillPolygon(brush, lens);
            }
            g.SmoothingMode = old;
        }
    }

    /// <summary>ListView with dark owner-drawn rows and header.</summary>
    internal class DarkListView : ListView
    {
        public DarkListView()
        {
            OwnerDraw = true;
            View = View.Details;
            FullRowSelect = true;
            MultiSelect = false;
            HideSelection = false;
            BorderStyle = BorderStyle.None;
            BackColor = Ui.Surface;
            ForeColor = Ui.TextPrimary;
            Font = Ui.BodyFont;
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            bool selected = (e.State & ListViewItemStates.Selected) != 0;
            Color fill = selected ? Ui.LiveBg : Ui.Surface;
            using (SolidBrush brush = new SolidBrush(fill))
            {
                e.Graphics.FillRectangle(brush, e.Bounds);
            }
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            if (e.SubItem == null) return;
            bool selected = (e.ItemState & ListViewItemStates.Selected) != 0;
            Color color = e.ColumnIndex == 0
                ? (selected ? Ui.LiveText : Ui.TextPrimary)
                : Ui.TextMuted;
            Rectangle r = e.Bounds;
            r.Inflate(-8, 0);
            TextRenderer.DrawText(
                e.Graphics,
                e.SubItem.Text,
                Font,
                r,
                color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (SolidBrush brush = new SolidBrush(Ui.SurfaceVariant))
            {
                e.Graphics.FillRectangle(brush, e.Bounds);
            }
            Rectangle r = e.Bounds;
            r.Inflate(-8, 0);
            TextRenderer.DrawText(
                e.Graphics,
                e.Header.Text,
                Ui.SmallFont,
                r,
                Ui.TextMuted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
