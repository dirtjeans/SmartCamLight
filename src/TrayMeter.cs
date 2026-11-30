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

    // The larger microphone meter a right-click on the tray icon opens: the input level with the
    // band to aim for, the loudest recent peak in dB, and which microphone it is. It only repaints
    // while it's open, and only when something moved.
    class MicMeter : Control
    {
        const float Floor = -60, GoodLo = -18, GoodHi = -6, HotDb = -3;
        const float Fall = 1.2f;            // dB per 33 ms tick, as on the Microphone page
        const int HoldTicks = 30;           // the peak mark and the red stay for 1 s

        float s = 1f;
        Font font, small;
        float db = Floor, hold = Floor;
        int holdFor, hotFor;
        bool live;
        string caption = "";

        public MicMeter()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            AccessibleName = "Microphone level";
            AccessibleRole = AccessibleRole.ProgressBar;
        }

        public void SetMetrics(float scale, Font textFont, Font smallFont)
        {
            s = scale; font = textFont; small = smallFont;
            Invalidate();
        }

        int Px(float v) { return (int)Math.Round(v * s); }

        public override Size GetPreferredSize(Size proposed) { return new Size(Px(300), Px(84)); }

        // A fresh start each time the meter opens. micName is null while Voice effects are off.
        public void Reset(string micName)
        {
            db = hold = Floor;
            holdFor = hotFor = 0;
            live = micName != null;
            caption = live ? micName : "Turn on Voice effects to see your level.";
            AccessibleDescription = live ? "" : caption;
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

        static string Minus(float v) { int r = (int)Math.Round(v); return r < 0 ? "−" + (-r) : r.ToString(); }

        float X(float d, float x0, float x1) { return x0 + (Math.Max(Floor, Math.Min(0, d)) - Floor) / -Floor * (x1 - x0); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(Ui.Menu);
            if (font == null) return;

            const TextFormatFlags one = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            int pad = Px(12);
            var line = new Rectangle(pad, Px(6), Width - 2 * pad, Px(24));
            string value = !live ? "Off" : hold <= Floor ? "–" : "Peak " + Minus(hold) + " dB";
            TextRenderer.DrawText(g, "Microphone", font, line, Ui.Text, one);
            TextRenderer.DrawText(g, value, font, line, live && hotFor > 0 ? Ui.Red : Ui.Text2, one | TextFormatFlags.Right);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float th = Px(8), y = Px(38), x0 = pad, x1 = Width - pad;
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

            TextRenderer.DrawText(g, caption, small ?? font, new Rectangle(pad, Px(54), Width - 2 * pad, Px(24)), Ui.Text2,
                one | TextFormatFlags.EndEllipsis);
        }
    }

    // Hosts the larger meter in its own small menu, so it opens by the taskbar and closes when you
    // click somewhere else, like the tray menu.
    class MicMeterItem : ToolStripControlHost, IMenuRow
    {
        public MicMeterItem(MicMeter meter) : base(meter)
        {
            AutoSize = false;
            Margin = Padding.Empty;
            Padding = Padding.Empty;
        }

        public MicMeter Meter { get { return (MicMeter)Control; } }

        public void Restyle(float scale, Font font)
        {
            Meter.SetMetrics(scale, font, Ui.FontAt(Ui.SmallFamily, 12 * scale));
            Size = Meter.GetPreferredSize(Size.Empty);
        }
    }
}
