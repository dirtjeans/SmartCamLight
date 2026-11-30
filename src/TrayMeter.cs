using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Illogic
{
    // The tray icon as a microphone level meter. While Voice effects run and someone talks, the
    // icon shows a microphone and a bar of how loud it is. After a few quiet seconds it turns back
    // into the lamp. The 100 ms level timer feeds it. It draws only when the bar moves a pixel or
    // changes colour, so silence costs nothing, and it reuses one small bitmap. Each icon handle is
    // freed as soon as the tray has the next one.
    sealed class TrayMeter : IDisposable
    {
        public const float Floor = -60, GoodDb = -18, HotDb = -3;
        const float ShowDb = -45;           // a peak above this counts as sound
        const float FallPerTick = 3.6f;     // how far the bar falls every 100 ms, in dB
        const int QuietTicks = 30;          // 3 s of quiet gives the icon back to the lamp
        const int HotTicks = 10;            // a peak that's too loud keeps the bar red for 1 s

        readonly Action<Icon> show;         // shows an icon in the tray; null means the lamp
        Bitmap bmp;
        Graphics g;
        int size;
        bool light;                         // the taskbar is light, so the drawing is dark
        IntPtr handle;
        Icon icon;
        float db = Floor;
        int quiet = QuietTicks, hot, drawn = -1;

        public TrayMeter(Action<Icon> show) { this.show = show; }

        public bool Showing { get { return icon != null; } }

        // peakDb: the input's loudest moment since the last call, in dBFS. clipped: it hit full scale.
        public void Push(float peakDb, bool clipped)
        {
            db = Math.Max(Math.Max(Floor, peakDb), db - FallPerTick);
            if (clipped || peakDb >= HotDb) hot = HotTicks; else if (hot > 0) hot--;
            if (peakDb > ShowDb) quiet = 0; else if (quiet < QuietTicks) quiet++;
            if (!Showing && quiet > 0) return;          // the meter appears with sound only
            if (Showing && quiet >= QuietTicks) { Hide(); return; }

            if (!Showing) light = TaskbarIsLight();
            int sz = Math.Max(16, SystemInformation.SmallIconSize.Width);
            int zone = hot > 0 ? 2 : db >= GoodDb ? 1 : 0;
            int px = BarPixels(sz);
            int key = (sz << 12) | (px << 3) | (zone << 1) | (light ? 1 : 0);
            if (key == drawn) return;
            drawn = key;

            Render(sz, px, zone);
            IntPtr h = bmp.GetHicon();
            IntPtr old = handle;
            handle = h;
            icon = Icon.FromHandle(h);
            show(icon);
            if (old != IntPtr.Zero) DestroyIcon(old);
        }

        // Back to the lamp, at once.
        public void Hide()
        {
            if (!Showing) return;
            show(null);
            DestroyIcon(handle);
            handle = IntPtr.Zero;
            icon = null;
            drawn = -1;
            db = Floor;
            hot = 0;
            quiet = QuietTicks;
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) DestroyIcon(handle);
            handle = IntPtr.Zero;
            icon = null;
            if (g != null) g.Dispose();
            if (bmp != null) bmp.Dispose();
            g = null; bmp = null;
        }

        static void Layout(int sz, out int bx, out int by, out int bw, out int bh)
        {
            float s = sz / 16f;
            bw = Math.Max(4, (int)Math.Round(5 * s));
            int edge = Math.Max(1, (int)Math.Round(s));
            bx = sz - bw - edge;
            by = edge;
            bh = sz - 2 * edge;
        }

        int BarPixels(int sz)
        {
            int bx, by, bw, bh;
            Layout(sz, out bx, out by, out bw, out bh);
            return (int)Math.Round((db - Floor) / -Floor * bh);
        }

        // Exposed for the screenshot harness.
        public static void Draw(Graphics g, int sz, int px, int zone, bool light)
        {
            float s = sz / 16f;
            Color fg = light ? Color.FromArgb(28, 28, 28) : Color.White;
            g.Clear(Color.Transparent);

            // A microphone in the taskbar's text colour: capsule, holder and stand.
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var b = new SolidBrush(fg))
            using (var path = Ui.Round(new RectangleF(2.75f * s, 1 * s, 4 * s, 8 * s), 2 * s))
                g.FillPath(b, path);
            using (var p = new Pen(fg, 1.25f * s))
            {
                g.DrawArc(p, 1.25f * s, 3.5f * s, 7 * s, 7.5f * s, 0, 180);
                g.DrawLine(p, 4.75f * s, 11.25f * s, 4.75f * s, 14.25f * s);
                g.DrawLine(p, 2.5f * s, 14.5f * s, 7f * s, 14.5f * s);
            }

            // The level bar: a faint track, filled from the bottom. Grey while quiet, green in the
            // range to aim for, red when it's too loud.
            int bx, by, bw, bh;
            Layout(sz, out bx, out by, out bw, out bh);
            g.SmoothingMode = SmoothingMode.None;
            g.PixelOffsetMode = PixelOffsetMode.None;
            using (var b = new SolidBrush(Color.FromArgb(light ? 45 : 60, fg))) g.FillRectangle(b, bx, by, bw, bh);
            if (px <= 0) return;
            Color c = zone == 2 ? (light ? Color.FromArgb(0xC4, 0x2B, 0x1C) : Color.FromArgb(0xFF, 0x6B, 0x6B))
                    : zone == 1 ? (light ? Color.FromArgb(0x0F, 0x7B, 0x0F) : Color.FromArgb(0x6C, 0xCB, 0x5F))
                    : (light ? Color.FromArgb(90, 90, 90) : Color.FromArgb(200, 200, 200));
            px = Math.Min(px, bh);
            using (var b = new SolidBrush(c)) g.FillRectangle(b, bx, by + bh - px, bw, px);
        }

        void Render(int sz, int px, int zone)
        {
            if (bmp == null || size != sz)
            {
                if (g != null) g.Dispose();
                if (bmp != null) bmp.Dispose();
                bmp = new Bitmap(sz, sz, PixelFormat.Format32bppArgb);
                g = Graphics.FromImage(bmp);
                size = sz;
            }
            Draw(g, sz, px, zone, light);
        }

        static bool TaskbarIsLight()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("SystemUsesLightTheme");
                    return v is int && (int)v != 0;
                }
            }
            catch { return false; }
        }

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    }

    // The larger microphone meter: the input level with the band to aim for, the loudest recent
    // peak in dB and which microphone it is, with pin and close buttons. It only repaints when
    // something moved.
    class MicMeter : Control
    {
        const float Floor = -60, GoodLo = -18, GoodHi = -6, HotDb = -3;
        const float Fall = 1.2f;            // dB per 33 ms tick, as on the Microphone page
        const int HoldTicks = 30;           // the peak mark and the red stay for 1 s

        float s = 1f;
        Font font, small, icons;
        float db = Floor, hold = Floor;
        int holdFor, hotFor;
        bool live, pinned;
        string caption = "", micName;
        int hover = -1, press = -1;         // the button under the mouse: 0 pin, 1 close
        readonly ToolTip tip = new ToolTip();

        public event EventHandler PinClicked, CloseClicked, DragStarted;

        public MicMeter()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            AccessibleName = "Microphone level";
            AccessibleRole = AccessibleRole.ProgressBar;
            SetMic(null);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }

        public bool Pinned
        {
            get { return pinned; }
            set { if (pinned == value) return; pinned = value; UpdateTip(); Invalidate(); }
        }

        public void SetMetrics(float scale)
        {
            s = scale;
            font = Ui.FontAt(Ui.TextFamily, 14 * scale);
            small = Ui.FontAt(Ui.SmallFamily, 12 * scale);
            icons = Ui.FontAt(Ui.IconFamily, 12 * scale);
            Invalidate();
        }

        int Px(float v) { return (int)Math.Round(v * s); }

        public override Size GetPreferredSize(Size proposed) { return new Size(Px(320), Px(90)); }

        // Levels start from nothing.
        public void Reset()
        {
            db = hold = Floor;
            holdFor = hotFor = 0;
            Invalidate();
        }

        // The microphone the effects use, or null while they're off.
        public void SetMic(string name)
        {
            bool l = name != null;
            if (l == live && name == micName && caption.Length > 0) return;
            live = l;
            micName = name;
            caption = live ? name : "Turn on Voice effects to see your level.";
            AccessibleDescription = live ? "" : caption;
            if (!live) Reset();
            Invalidate();
        }

        // About 30 times a second while it's open. peakDb: the input's loudest moment since the last call.
        public void Push(float peakDb)
        {
            float d = Math.Max(Math.Max(Floor, peakDb), db - Fall), h = hold;
            int hf = holdFor, hot = hotFor;
            if (peakDb >= h) { h = Math.Max(Floor, peakDb); hf = HoldTicks; }
            else if (hf > 0) hf--;
            else h = Math.Max(Floor, h - Fall);
            if (peakDb >= HotDb) hot = HoldTicks; else if (hot > 0) hot--;
            bool changed = d != db || h != hold || (hot > 0) != (hotFor > 0);
            db = d; hold = h; holdFor = hf; hotFor = hot;
            if (changed) Invalidate();
        }

        // ---- the pin and close buttons ----

        public Rectangle Button(int i)
        {
            int b = Px(28), right = Width - Px(6);
            return new Rectangle(i == 1 ? right - b : right - 2 * b - Px(2), Px(6), b, b);
        }

        int HitButton(Point p)
        {
            for (int i = 0; i < 2; i++) if (Button(i).Contains(p)) return i;
            return -1;
        }

        void UpdateTip()
        {
            string t = hover == 0 ? (pinned ? "Unpin" : "Pin: keep it open and on top") : hover == 1 ? "Close" : null;
            tip.SetToolTip(this, t);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = HitButton(e.Location);
            if (h == hover) return;
            hover = h;
            UpdateTip();
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hover == -1) return;
            hover = -1;
            UpdateTip();
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            press = HitButton(e.Location);
            if (press >= 0) { Invalidate(); return; }
            if (DragStarted != null) DragStarted(this, EventArgs.Empty);    // anywhere else moves it
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int p = press;
            press = -1;
            Invalidate();
            if (p < 0 || e.Button != MouseButtons.Left || HitButton(e.Location) != p) return;
            EventHandler h = p == 0 ? PinClicked : CloseClicked;
            if (h != null) h(this, EventArgs.Empty);
        }

        // ---- drawing ----

        static string Minus(float v) { int r = (int)Math.Round(v); return r < 0 ? "−" + (-r) : r.ToString(); }

        float X(float d, float x0, float x1) { return x0 + (Math.Max(Floor, Math.Min(0, d)) - Floor) / -Floor * (x1 - x0); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Ui.Menu);
            if (font == null) return;

            const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            int pad = Px(12);
            Rectangle pin = Button(0);
            var line = new Rectangle(pad, pin.Top, pin.Left - Px(8) - pad, pin.Height);
            string value = !live ? "Off" : hold <= Floor ? "–" : "Peak " + Minus(hold) + " dB";
            TextRenderer.DrawText(g, "Microphone", font, line, Ui.Text, one);
            TextRenderer.DrawText(g, value, font, line, live && hotFor > 0 ? Ui.Red : Ui.Text2, one | TextFormatFlags.Right);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            for (int i = 0; i < 2; i++)
            {
                Rectangle r = Button(i);
                if (hover == i || press == i) Ui.FillRound(g, Ui.MenuHover, r, Px(4));
                string glyph = i == 1 ? "" : pinned ? "" : "";
                TextRenderer.DrawText(g, glyph, icons, r, i == 0 && pinned ? Ui.Accent : Ui.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            }

            float th = Px(8), y = Px(46), x0 = pad, x1 = Width - pad;
            Ui.FillRound(g, Ui.Rail, new RectangleF(x0, y, x1 - x0, th), th / 2);
            // The range to aim for: peaks between -18 and -6 dBFS, as on the Microphone page.
            float a = X(GoodLo, x0, x1), b = X(GoodHi, x0, x1);
            Ui.FillRound(g, Color.FromArgb(90, Ui.Green), new RectangleF(a, y, b - a, th), th / 2);
            if (live && db > Floor)
                Ui.FillRound(g, hotFor > 0 || db > HotDb ? Ui.Red : Ui.Accent, new RectangleF(x0, y, Math.Max(th, X(db, x0, x1) - x0), th), th / 2);
            if (live && hold > Floor)
            {
                float hx = X(hold, x0, x1), w = Math.Max(2f, Px(2));
                using (var br = new SolidBrush(Ui.Text)) g.FillRectangle(br, Math.Min(x1 - w, hx - w / 2), y - Px(3), w, th + Px(6));
            }

            TextRenderer.DrawText(g, caption, small ?? font, new Rectangle(pad, Px(62), Width - 2 * pad, Px(22)), Ui.Text2,
                one | TextFormatFlags.EndEllipsis);
        }
    }

    // The larger meter in a small window of its own. Unpinned, it opens by the tray icon and closes
    // when you click somewhere else, like a menu. Pinned, it stays open on top of other windows,
    // where you put it. Dragging it pins it.
    class MeterWindow : Form
    {
        public readonly MicMeter Meter = new MicMeter();
        bool pinned;
        float scale = 1f;
        bool quiet;                         // show without taking the focus (when it comes back at start-up)
        IntPtr otherFocus;                  // what had the focus when it couldn't take it, or zero
        Point moveFrom;                     // where a move with the mouse started

        public event EventHandler PinChanged, Dragged;

        public MeterWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            ControlBox = false;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            KeyPreview = true;
            Text = "Microphone level";
            Meter.Dock = DockStyle.Fill;
            Controls.Add(Meter);
            Meter.PinClicked += delegate { SetPinned(!pinned); };
            Meter.CloseClicked += delegate { Dismiss(); };
            Meter.DragStarted += delegate { Drag(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80;         // WS_EX_TOOLWINDOW: not in Alt+Tab
                cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return quiet; } }

        public bool Pinned { get { return pinned; } }

        public void SetPinned(bool on)
        {
            if (pinned == on) return;
            pinned = on;
            Meter.Pinned = on;
            if (PinChanged != null) PinChanged(this, EventArgs.Empty);
        }

        // The X and Esc: it closes and stays closed, so it's no longer pinned either.
        public void Dismiss()
        {
            SetPinned(false);
            Hide();
        }

        // New colours after the theme changed, at the same size.
        public void Retheme() { Restyle(scale); }

        // Sizes and colours for a monitor's scale and the current theme.
        public void Restyle(float s)
        {
            scale = s;
            Meter.SetMetrics(s);
            BackColor = Ui.Menu;
            ClientSize = Meter.GetPreferredSize(Size.Empty);
            if (IsHandleCreated) Ui.RoundPopup(Handle);
            Meter.Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Ui.RoundPopup(Handle);
        }

        // By the tray icon under the cursor, inside that screen's work area, on the taskbar's side.
        public void PlaceNear(Point cursor)
        {
            Restyle(Ui.ScaleAt(cursor));
            Rectangle wa = Screen.FromPoint(cursor).WorkingArea;
            int m = (int)Math.Round(12 * scale);
            int x = cursor.X - Width / 2, y = cursor.Y - Height - m;
            if (cursor.Y >= wa.Bottom) y = wa.Bottom - Height - m;
            else if (cursor.Y < wa.Top) y = wa.Top + m;
            if (cursor.X >= wa.Right) x = wa.Right - Width - m;
            else if (cursor.X < wa.Left) x = wa.Left + m;
            x = Math.Max(wa.Left + m, Math.Min(wa.Right - Width - m, x));
            y = Math.Max(wa.Top + m, Math.Min(wa.Bottom - Height - m, y));
            Location = new Point(x, y);
        }

        // A saved spot, as long as most of the window would still be on a screen.
        public bool PlaceAt(Point p)
        {
            Restyle(Ui.ScaleAt(new Point(p.X + 8, p.Y + 8)));
            var r = new Rectangle(p, Size);
            foreach (Screen sc in Screen.AllScreens)
            {
                Rectangle i = Rectangle.Intersect(sc.WorkingArea, r);
                if (i.Width >= Width / 2 && i.Height >= Height / 2) { Location = p; return true; }
            }
            return false;
        }

        // Shows it; quietly means without taking the focus from what you're doing.
        public void Open(bool quietly)
        {
            otherFocus = IntPtr.Zero;
            quiet = quietly;
            if (!Visible) Show();
            quiet = false;
            if (quietly) return;
            Activate();
            SetForegroundWindow(Handle);
            IntPtr fg = GetForegroundWindow();
            if (fg != Handle) otherFocus = fg;
        }

        // In case Windows didn't let it take the focus, so it can't tell a click elsewhere by losing
        // it: an unpinned meter closes once something else gets the focus. The meter's timer calls this.
        public void CheckFocus()
        {
            if (pinned || !Visible || otherFocus == IntPtr.Zero) return;
            IntPtr fg = GetForegroundWindow();
            if (fg == Handle) otherFocus = IntPtr.Zero;     // it has it now, and closes when it loses it
            else if (fg != otherFocus) Hide();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            if (!Visible) otherFocus = IntPtr.Zero;
            base.OnVisibleChanged(e);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!pinned && Visible) Hide();
        }

        // Alt+F4 closes it like the X. Signing out or shutting down closes it for real, and it
        // stays pinned for next time.
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Dismiss(); return; }
            base.OnFormClosing(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Escape) Dismiss();
        }

        // Windows' own move loop, so it moves smoothly and across monitors.
        void Drag()
        {
            ReleaseCapture();
            SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0231) moveFrom = Location;      // WM_ENTERSIZEMOVE
            if (m.Msg == 0x0232 && Location != moveFrom)   // WM_EXITSIZEMOVE: it was moved, so it stays
            {
                SetPinned(true);
                if (Dragged != null) Dragged(this, EventArgs.Empty);
            }
            if (m.Msg == 0x02E0)   // WM_DPICHANGED: it's now on a monitor with another scale
            {
                float s = ((int)m.WParam.ToInt64() & 0xFFFF) / 96f;
                if (Math.Abs(s - scale) > 0.01f)
                {
                    var r = (RECT)Marshal.PtrToStructure(m.LParam, typeof(RECT));
                    Restyle(s);
                    Location = new Point(r.Left, r.Top);
                }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    }
}
