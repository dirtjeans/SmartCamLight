using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace Illogic
{
    // Shades for the mouse and keyboard drawings. They are opaque, like an illustration, so
    // overlapping parts merge into one shape.
    static class Art
    {
        public static Color Body { get { return Ui.Dark ? Ui.Hex("#323232") : Ui.Hex("#F4F4F4"); } }
        public static Color BodyEdge { get { return Ui.Dark ? Ui.Hex("#575757") : Ui.Hex("#BDBDBD"); } }
        public static Color Shade { get { return Ui.Dark ? Ui.Hex("#2A2A2A") : Ui.Hex("#E8E8E8"); } }
        public static Color Part { get { return Ui.Dark ? Ui.Hex("#474747") : Ui.Hex("#DCDCDC"); } }
        public static Color PalmRest { get { return Ui.Dark ? Ui.Hex("#2A2A2A") : Ui.Hex("#E2E2E2"); } }
        public static Color Key { get { return Ui.Dark ? Ui.Hex("#424242") : Ui.Hex("#FFFFFF"); } }
        public static Color KeyEdge { get { return Ui.Dark ? Ui.Hex("#5A5A5A") : Ui.Hex("#C6C6C6"); } }
        public static Color KeyDim { get { return Ui.Dark ? Ui.Hex("#383838") : Ui.Hex("#EBEBEB"); } }
        public static Color KeyDimEdge { get { return Ui.Dark ? Ui.Hex("#454545") : Ui.Hex("#D6D6D6"); } }
        // Laid over the shell (inside its outline only) for the openings the wheels sit in.
        public static Color Recess { get { return Color.FromArgb(Ui.Dark ? 60 : 18, 0, 0, 0); } }
        // Lines that show shape: seams between parts, contours where a surface turns away, the
        // thumb rest's grooves and a wheel's ridges, from strongest to faintest.
        public static Color Seam { get { return Color.FromArgb(Ui.Dark ? 200 : 170, BodyEdge); } }
        public static Color Contour { get { return Color.FromArgb(Ui.Dark ? 130 : 110, BodyEdge); } }
        public static Color Groove { get { return Color.FromArgb(Ui.Dark ? 95 : 80, BodyEdge); } }
        public static Color Ridge { get { return Ui.Dark ? Color.FromArgb(150, 0, 0, 0) : Color.FromArgb(120, BodyEdge); } }
    }

    // Looks like a dropdown and shows what a button or key does. Clicking it opens the action
    // menu, which the page builds.
    class ActionButton : UiControl
    {
        bool changed;

        public ActionButton()
        {
            Size = new Size(Ui.Px(240), Ui.Px(32));
            Cursor = Cursors.Hand;
            MakeFocusable();
        }

        public void SetLabel(string text, bool isChanged) { Text = text; changed = isChanged; Invalidate(); }

        protected override bool IsInputKey(Keys k) { return k == Keys.Down || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.Down) OnClick(EventArgs.Empty);
            base.OnKeyDown(e);
        }

        protected override void Draw(Graphics g)
        {
            var r = Ui.Edge(Width, Height);
            float rad = Ui.Px(4);
            Ui.FillRound(g, !Enabled ? Ui.FillDisabled : pressed ? Ui.FillPressed : hover ? Ui.FillHover : Ui.Fill, r, rad);
            Ui.Elevation(g, r, rad);
            Color fg = !Enabled ? Ui.TextDisabled : changed ? Ui.Text : Ui.Text2;
            Ui.DrawText(g, Text, Ui.Body, fg, new Rectangle(Ui.Px(12), 0, Width - Ui.Px(44), Height - Ui.Px(1)), TextFormatFlags.VerticalCenter);
            Ui.Glyph(g, G.Chevron, Ui.IconSmall, Enabled ? Ui.Text2 : Ui.TextDisabled, new Rectangle(Width - Ui.Px(32), 0, Ui.Px(20), Height));
            if (ShowFocus) Ui.FocusRing(g, new RectangleF(0, 0, Width, Height), rad);
        }
    }

    // An original drawing of an MX-style mouse seen from above, with a card for each button on
    // the left and a line from each card to its button. Clicking a card raises Picked.
    class MouseDiagram : UiControl, IAutoHeight
    {
        sealed class Spot
        {
            public int Id;
            public PointF At;
            public string Title, Detail = "";
            public bool Changed;
            public Rectangle Card;
        }

        readonly List<Spot> spots = new List<Spot>();
        int hot = -1, focus;
        float scale = 1;
        PointF origin;

        public event Action<int, Rectangle> Picked;   // control id, its card (client coordinates)

        public MouseDiagram() { MakeFocusable(); }

        // Drawing units: the mouse fits a 220 x 300 box, front at the top, thumb side on the left.
        // The outline follows the proportions of an MX Master 3 seen from above; the drawing is our own.
        static PointF Where(int id)
        {
            switch (id)
            {
                case 0x52: return new PointF(133, 55);
                case 0xC4: return new PointF(133, 117.5f);
                case LogiControls.ThumbWheel: return new PointF(63, 144);
                case 0x56: return new PointF(64, 180);
                case 0x53: return new PointF(66.5f, 195.5f);
                case 0xC3: return new PointF(32, 214);
                default: return new PointF(130, 200);
            }
        }

        static GraphicsPath PartPath(int id)
        {
            switch (id)
            {
                case 0x52: return Ui.Round(new RectangleF(124, 24, 18, 62), 6);
                case 0xC4: return Ui.Round(new RectangleF(126.5f, 108, 13, 19), 4);
                case LogiControls.ThumbWheel: return Ui.Round(new RectangleF(58.5f, 121, 9, 46), 4.5f);
                // Back and forward sit one behind the other on the wall under the thumb wheel.
                case 0x56: return Turned(Ui.Round(new RectangleF(59.5f, 173.5f, 9, 13), 4), 64, 180, 12);
                case 0x53: return Turned(Ui.Round(new RectangleF(62, 189, 9, 13), 4), 66.5f, 195.5f, 16);
                // The gesture button is under the thumb rest; this marks where the thumb presses.
                case 0xC3:
                    var p = new GraphicsPath();
                    p.AddEllipse(24, 199, 16, 30);
                    return Turned(p, 32, 214, -14);
                default: return null;
            }
        }

        static GraphicsPath Turned(GraphicsPath p, float cx, float cy, float degrees)
        {
            using (var m = new Matrix()) { m.RotateAt(degrees, new PointF(cx, cy)); p.Transform(m); }
            return p;
        }

        static bool IsWheel(int id) { return id == 0x52 || id == LogiControls.ThumbWheel; }

        static GraphicsPath BodyPath()
        {
            var p = new GraphicsPath();
            p.AddBezier(69.5f, 30, 69.5f, 12, 80, 0.5f, 93, 0);          // front left corner
            p.AddBezier(93, 0, 125, 1.5f, 160, 9, 186, 21.5f);           // the front, slanting back to the right
            p.AddBezier(186, 21.5f, 195, 26, 200, 40, 201.5f, 62);       // front right corner
            p.AddBezier(201.5f, 62, 203, 100, 209, 160, 211, 200);       // right side, widening toward the back
            p.AddBezier(211, 200, 213, 262, 178, 298, 134, 300);         // the back
            p.AddBezier(134, 300, 110, 300, 55, 268, 25, 247);           // back of the thumb rest
            p.AddBezier(25, 247, 16, 240, 9.5f, 226, 9.5f, 212);
            p.AddBezier(9.5f, 212, 9.5f, 190, 14, 160, 17.5f, 143);      // thumb rest
            p.AddBezier(17.5f, 143, 19.5f, 133, 35, 113, 57, 105);       // its front, sweeping up to the thumb wheel
            p.AddBezier(57, 105, 59.5f, 100, 60, 92, 68.5f, 86);
            p.AddLine(68.5f, 86, 69.5f, 30);                             // side of the left button
            p.CloseFigure();
            return p;
        }

        // Lines inside the outline that show the shape: where parts meet, and where the top
        // turns down into the sides.
        static GraphicsPath SeamPath()
        {
            var p = new GraphicsPath();
            p.AddLine(133, 1, 133, 12.5f);                        // between the two main buttons
            p.StartFigure();
            p.AddLine(119.5f, 86, 119.5f, 112);                          // end of the left button
            p.AddLine(119.5f, 112, 70, 112);
            p.AddLine(70, 112, 68.5f, 86);
            p.StartFigure();
            p.AddLine(146.5f, 86, 146.5f, 108);                          // end of the right button
            p.AddBezier(146.5f, 108, 168, 113, 190, 121, 206, 131);
            p.StartFigure();
            p.AddBezier(63, 171, 64, 192, 68, 210, 80, 230);       // where the thumb rest meets the palm
            p.AddBezier(80, 230, 98, 258, 122, 282, 152, 297);
            return p;
        }

        static GraphicsPath ContourPath()
        {
            var p = new GraphicsPath();
            p.AddBezier(74, 34, 74, 17, 83, 6.5f, 95, 5.5f);       // the front lip
            p.AddBezier(95, 5.5f, 126, 7, 158, 14, 183, 26.5f);
            p.StartFigure();
            p.AddBezier(196.5f, 50, 199, 95, 204.5f, 160, 205.5f, 200);   // right side and back
            p.AddBezier(205.5f, 200, 207, 252, 180, 289, 146, 294.5f);
            return p;
        }

        // The grooved texture of the thumb rest.
        static GraphicsPath GroovePath()
        {
            var p = new GraphicsPath();
            p.AddBezier(26, 125.5f, 16, 165, 18, 225, 37.5f, 256);
            p.StartFigure();
            p.AddBezier(33.5f, 120, 26, 165, 28, 226, 51, 265);
            p.StartFigure();
            p.AddBezier(42, 116.5f, 36, 165, 39, 228, 65, 273.5f);
            p.StartFigure();
            p.AddBezier(50, 112.5f, 46, 165, 51, 231, 79, 282);
            return p;
        }

        static RectangleF WheelSlot { get { return new RectangleF(119.5f, 12.5f, 27, 81); } }
        static RectangleF ThumbPocket { get { return new RectangleF(55.5f, 117, 15, 54); } }

        public void AddSpot(int id, string title)
        {
            spots.Add(new Spot { Id = id, At = Where(id), Title = title });
            spots.Sort((a, b) => a.At.Y.CompareTo(b.At.Y));
        }

        public void SetDetail(int id, string detail, bool changed)
        {
            foreach (var s in spots)
                if (s.Id == id) { s.Detail = detail; s.Changed = changed; }
            Invalidate();
        }

        public Rectangle CardOf(int id)
        {
            Fit();
            foreach (var s in spots) if (s.Id == id) return s.Card;
            return Rectangle.Empty;
        }

        static int CardH { get { return Ui.Px(52); } }
        static int Gap { get { return Ui.Px(8); } }

        public int MeasureHeight(int width) { return Math.Max(Ui.Px(320), spots.Count * (CardH + Gap) + Ui.Px(24)); }

        // Places the cards and works out where the drawing goes.
        void Fit()
        {
            int pad = Card.RowPad;
            int cardW = (int)Math.Min(Ui.Px(250), Math.Max(Ui.Px(180), (Width - 2 * pad) * 0.46f));
            int total = spots.Count * CardH + Math.Max(0, spots.Count - 1) * Gap;
            int y = (Height - total) / 2;
            foreach (var s in spots)
            {
                s.Card = new Rectangle(pad, y, cardW, CardH);
                y += CardH + Gap;
            }
            int x0 = pad + cardW + (Width > Ui.Px(560) ? Ui.Px(64) : Ui.Px(44));
            float areaW = Math.Max(Ui.Px(80), Width - pad - x0);
            scale = Math.Min((Height - Ui.Px(24)) / 300f, areaW / 220f);
            scale = Math.Min(scale, 1.4f * Ui.S);
            origin = new PointF(x0 + Math.Max(0, (areaW - 220 * scale) * 0.35f), (Height - 300 * scale) / 2);
        }

        PointF ToPx(PointF u) { return new PointF(origin.X + u.X * scale, origin.Y + u.Y * scale); }

        Matrix ToPxMatrix() { return new Matrix(scale, 0, 0, scale, origin.X, origin.Y); }

        int Hit(Point p)
        {
            Fit();
            for (int i = 0; i < spots.Count; i++) if (spots[i].Card.Contains(p)) return i;
            var u = new PointF((p.X - origin.X) / scale, (p.Y - origin.Y) / scale);
            for (int i = 0; i < spots.Count; i++)
            {
                using (var part = PartPath(spots[i].Id))
                    if (part != null && part.IsVisible(u)) return i;
                float dx = u.X - spots[i].At.X, dy = u.Y - spots[i].At.Y;
                if (dx * dx + dy * dy < 81) return i;
            }
            return -1;
        }

        void Raise(int i)
        {
            if (i < 0 || i >= spots.Count) return;
            focus = i;
            Invalidate();
            if (Picked != null) Picked(spots[i].Id, spots[i].Card);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) Raise(Hit(e.Location));
            base.OnMouseClick(e);
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (spots.Count > 0)
            {
                if (e.KeyCode == Keys.Up) { focus = Math.Max(0, focus - 1); Invalidate(); }
                else if (e.KeyCode == Keys.Down) { focus = Math.Min(spots.Count - 1, focus + 1); Invalidate(); }
                else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) Raise(focus);
            }
            base.OnKeyDown(e);
        }

        protected override void Draw(Graphics g)
        {
            Fit();
            using (var m = ToPxMatrix())
            {
                // The mouse: flat shades, with lines for its shape.
                using (var body = BodyPath())
                {
                    body.Transform(m);
                    using (var b = new SolidBrush(Art.Body)) g.FillPath(b, body);
                    var state = g.Save();
                    g.SetClip(body, CombineMode.Intersect);
                    using (var groove = new Pen(Art.Groove, Ui.Hair))
                    using (var path = GroovePath()) { path.Transform(m); g.DrawPath(groove, path); }
                    using (var recess = new SolidBrush(Art.Recess))
                    using (var seam = new Pen(Art.Seam, Ui.Hair))
                    {
                        foreach (RectangleF r in new[] { WheelSlot, ThumbPocket })
                            using (var hole = Ui.Round(r, r.Width < 20 ? 7 : 8))
                            {
                                hole.Transform(m);
                                g.FillPath(recess, hole);
                                g.DrawPath(seam, hole);
                            }
                        using (var path = SeamPath()) { path.Transform(m); g.DrawPath(seam, path); }
                    }
                    using (var contour = new Pen(Art.Contour, Ui.Hair))
                    using (var path = ContourPath()) { path.Transform(m); g.DrawPath(contour, path); }
                    g.Restore(state);
                    using (var pen = new Pen(Art.BodyEdge, Ui.Hair)) g.DrawPath(pen, body);
                }

                // Its buttons
                foreach (int id in new[] { 0x52, 0xC4, LogiControls.ThumbWheel, 0x56, 0x53, 0xC3 })
                {
                    int i = spots.FindIndex(s => s.Id == id);
                    bool lit = i >= 0 && (i == hot || (i == focus && Focused));
                    using (var part = PartPath(id))
                    {
                        part.Transform(m);
                        using (var b = new SolidBrush(lit ? Color.FromArgb(150, Ui.Accent) : Art.Part)) g.FillPath(b, part);
                        if (IsWheel(id))
                        {
                            // Ridges across the wheel
                            RectangleF r = id == 0x52 ? new RectangleF(126.5f, 28, 13, 54) : new RectangleF(60.5f, 125.5f, 5, 37);
                            using (var pen = new Pen(Art.Ridge, Ui.Hair))
                                for (float y = r.Top; y <= r.Bottom + 0.1f; y += 4.5f)
                                    g.DrawLine(pen, ToPx(new PointF(r.Left, y)), ToPx(new PointF(r.Right, y)));
                        }
                        using (var pen = new Pen(lit ? Ui.Accent : Art.BodyEdge, Ui.Hair)) g.DrawPath(pen, part);
                    }
                }
            }

            // Lines from the cards to the buttons, then the dots, then the cards on top.
            for (int i = 0; i < spots.Count; i++)
            {
                Spot s = spots[i];
                bool lit = i == hot || (i == focus && Focused);
                var a = new PointF(s.Card.Right, s.Card.Top + s.Card.Height / 2f);
                var b = new PointF(a.X + Ui.Px(18), a.Y);
                PointF c = ToPx(s.At);
                using (var pen = new Pen(lit ? Ui.Accent : Ui.Text3, lit ? Ui.Hair * 1.5f : Ui.Hair))
                    g.DrawLines(pen, new[] { a, b, c });
            }
            for (int i = 0; i < spots.Count; i++)
            {
                Spot s = spots[i];
                PointF c = ToPx(s.At);
                float r = Ui.Px(4.5f);
                using (var b = new SolidBrush(Art.Body)) g.FillEllipse(b, c.X - r - Ui.Hair, c.Y - r - Ui.Hair, 2 * (r + Ui.Hair), 2 * (r + Ui.Hair));
                using (var b = new SolidBrush(s.Changed || i == hot ? Ui.Accent : Ui.Text2)) g.FillEllipse(b, c.X - r, c.Y - r, 2 * r, 2 * r);
            }
            for (int i = 0; i < spots.Count; i++) DrawCard(g, spots[i], i == hot, i == focus && ShowFocus);
        }

        void DrawCard(Graphics g, Spot s, bool lit, bool focusRing)
        {
            Rectangle r = s.Card;
            float rad = Ui.Px(6);
            var rf = new RectangleF(r.X + Ui.Hair / 2, r.Y + Ui.Hair / 2, r.Width - Ui.Hair, r.Height - Ui.Hair);
            Ui.FillRound(g, lit ? Ui.FillHover : Ui.Fill, rf, rad);
            Ui.Elevation(g, rf, rad);
            if (s.Changed) Ui.FillRound(g, Ui.Accent, new RectangleF(r.X + Ui.Px(1), r.Y + Ui.Px(14), Ui.Px(3), r.Height - Ui.Px(28)), Ui.Px(1.5f));
            int tx = r.X + Ui.Px(14), tw = r.Width - Ui.Px(14) - Ui.Px(30);
            int th = Ui.Measure(s.Title, Ui.Body, 0, false).Height, dh = Ui.Measure(s.Detail, Ui.Small, 0, false).Height;
            int ty = r.Y + (r.Height - th - dh - Ui.Px(1)) / 2;
            Ui.DrawText(g, s.Title, Ui.Body, Ui.Text, new Rectangle(tx, ty, tw, th + 2), TextFormatFlags.Default);
            Ui.DrawText(g, s.Detail, Ui.Small, s.Changed ? Ui.Accent : Ui.Text2, new Rectangle(tx, ty + th + Ui.Px(1), tw, dh + 2), TextFormatFlags.Default);
            Ui.Glyph(g, G.Chevron, Ui.IconSmall, Ui.Text2, new Rectangle(r.Right - Ui.Px(28), r.Y, Ui.Px(20), r.Height));
            if (focusRing) Ui.FocusRing(g, rf, rad);
        }
    }

    // A keyboard map. Keys are laid out in key units; each key belongs to a group whose matrix
    // places it (the two halves of a split keyboard are turned a little). Clicking an enabled
    // key selects it and raises KeyClicked.
    class KeyboardDiagram : UiControl, IAutoHeight
    {
        sealed class KeyCap
        {
            public string Label, Glyph;
            public int Id, Group;
            public RectangleF R;
            public bool Enabled, Changed;
        }

        sealed class Shape
        {
            public RectangleF R;
            public float Radius;
            public int Group;
            public bool PalmRest;
        }

        readonly List<KeyCap> keys = new List<KeyCap>();
        readonly List<Shape> shapes = new List<Shape>();
        readonly List<Matrix> groups = new List<Matrix>();
        RectangleF bounds;
        int hot = -1, sel = -1;
        float unit = 1;
        PointF off;

        public event Action<int> SelectionChanged;       // key id
        public event Action<int, Rectangle> KeyClicked;  // key id, its bounds (client coordinates)

        KeyboardDiagram() { MakeFocusable(); }

        // ---------------- Building ----------------

        int AddGroup(Matrix m) { groups.Add(m); return groups.Count - 1; }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { foreach (var m in groups) m.Dispose(); groups.Clear(); }
            base.Dispose(disposing);
        }

        // Sizes follow the window, so they are rounded to whole pixels: each size is a font that
        // stays cached, and a quarter-pixel step would make a new one at almost every width.
        static Font Sized(string family, float pixels) { return Ui.FontAt(family, (float)Math.Round(pixels)); }

        static Matrix Turned(float pivotX, float pivotY, float degrees, float toX, float toY)
        {
            var m = new Matrix();
            m.Translate(toX, toY);
            m.Rotate(degrees);
            m.Translate(-pivotX, -pivotY);
            return m;
        }

        static float F(string s) { return float.Parse(s, CultureInfo.InvariantCulture); }

        // A row of keys from tokens "label:width:id[:height]" (hex id, "-" for a key that can't be
        // picked, "_" for a space in the label, "#XXXX" for an icon). "|w" leaves a gap, "@x" moves to x.
        void Row(int group, float y, string spec)
        {
            float x = 0;
            foreach (string t in spec.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (t[0] == '|') { x += F(t.Substring(1)); continue; }
                if (t[0] == '@') { x = F(t.Substring(1)); continue; }
                string[] p = t.Split(':');
                float w = F(p[1]), h = p.Length > 3 ? F(p[3]) : 1;
                var k = new KeyCap { Group = group, R = new RectangleF(x, y, w, h) };
                if (p[0].Length == 5 && p[0][0] == '#') k.Glyph = ((char)int.Parse(p[0].Substring(1), NumberStyles.HexNumber)).ToString();
                else k.Label = p[0].Replace('_', ' ');
                k.Id = p[2] == "-" ? -1 : int.Parse(p[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                k.Enabled = k.Id >= 0;
                keys.Add(k);
                x += w;
            }
        }

        void Add(int group, RectangleF r, float radius, bool palmRest)
        {
            shapes.Add(new Shape { Group = group, R = r, Radius = radius, PalmRest = palmRest });
        }

        // The case around one group's keys.
        void CaseAround(int group, float margin, float radius)
        {
            RectangleF r = RectangleF.Empty;
            foreach (var k in keys) if (k.Group == group) r = r.IsEmpty ? k.R : RectangleF.Union(r, k.R);
            r.Inflate(margin, margin);
            Add(group, r, radius, false);
        }

        // Works out the bounds of everything once the parts are in place.
        void Finish()
        {
            bool first = true;
            float x0 = 0, y0 = 0, x1 = 0, y1 = 0;
            Action<RectangleF, int> take = (r, group) =>
            {
                var pts = new[] { new PointF(r.Left, r.Top), new PointF(r.Right, r.Top), new PointF(r.Right, r.Bottom), new PointF(r.Left, r.Bottom) };
                groups[group].TransformPoints(pts);
                foreach (var p in pts)
                {
                    if (first) { x0 = x1 = p.X; y0 = y1 = p.Y; first = false; }
                    x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X);
                    y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y);
                }
            };
            foreach (var s in shapes) take(s.R, s.Group);
            foreach (var k in keys) take(k.R, k.Group);
            bounds = new RectangleF(x0, y0, x1 - x0, y1 - y0);
        }

        // Key ids are virtual-key codes (0x10D: the number pad's Enter; KeyNames.Copilot: the Copilot
        // key), or DeviceKey plus a control id for the special keys a Logitech keyboard hands over.
        public const int DeviceKey = 0x20000;

        // The drawings to pick from: "ergo" (offered only with a keyboard like the ERGO K860
        // connected), "standard" and "laptop".
        public static KeyboardDiagram ForLayout(string id)
        {
            switch (id)
            {
                case "ergo": return SplitErgo();
                case "laptop": return Laptop();
                default: return Standard();
            }
        }

        // A full-size US keyboard.
        public static KeyboardDiagram Standard()
        {
            var d = new KeyboardDiagram();
            int g = d.AddGroup(new Matrix());
            d.Row(g, 0, "Esc:1:1B |1 F1:1:70 F2:1:71 F3:1:72 F4:1:73 |.5 F5:1:74 F6:1:75 F7:1:76 F8:1:77 |.5 F9:1:78 F10:1:79 F11:1:7A F12:1:7B |.25 PrtSc:1:2C ScrLk:1:91 Pause:1:13");
            d.Row(g, 1.25f, "`:1:C0 1:1:31 2:1:32 3:1:33 4:1:34 5:1:35 6:1:36 7:1:37 8:1:38 9:1:39 0:1:30 -:1:BD =:1:BB Backspace:2:08 |.25 Ins:1:2D Home:1:24 PgUp:1:21 |.25 Num:1:90 /:1:6F *:1:6A -:1:6D");
            d.Row(g, 2.25f, "Tab:1.5:09 Q:1:51 W:1:57 E:1:45 R:1:52 T:1:54 Y:1:59 U:1:55 I:1:49 O:1:4F P:1:50 [:1:DB ]:1:DD \\:1.5:DC |.25 Del:1:2E End:1:23 PgDn:1:22 |.25 7:1:67 8:1:68 9:1:69 +:1:6B:2");
            d.Row(g, 3.25f, "Caps:1.75:14 A:1:41 S:1:53 D:1:44 F:1:46 G:1:47 H:1:48 J:1:4A K:1:4B L:1:4C ;:1:BA ':1:DE Enter:2.25:0D |3.5 4:1:64 5:1:65 6:1:66");
            d.Row(g, 4.25f, "Shift:2.25:A0 Z:1:5A X:1:58 C:1:43 V:1:56 B:1:42 N:1:4E M:1:4D ,:1:BC .:1:BE /:1:BF Shift:2.75:A1 |1.25 #E74A:1:26 |1.25 1:1:61 2:1:62 3:1:63 #E751:1:10D:2");
            d.Row(g, 5.25f, "Ctrl:1.25:A2 Win:1.25:5B Alt:1.25:A4 :6.25:20 Alt:1.25:A5 Win:1.25:5C Menu:1.25:5D Ctrl:1.25:A3 |.25 #E72B:1:25 #E74B:1:28 #E72A:1:27 |.25 0:2:60 .:1:6E");
            d.CaseAround(g, 0.35f, 0.45f);
            d.Finish();
            return d;
        }

        // A laptop keyboard, with a Copilot key.
        public static KeyboardDiagram Laptop()
        {
            var d = new KeyboardDiagram();
            int g = d.AddGroup(new Matrix());
            d.Row(g, 0, "Esc:1:1B:.7 F1:1:70:.7 F2:1:71:.7 F3:1:72:.7 F4:1:73:.7 F5:1:74:.7 F6:1:75:.7 F7:1:76:.7 F8:1:77:.7 F9:1:78:.7 F10:1:79:.7 F11:1:7A:.7 F12:1:7B:.7 PrtSc:1:2C:.7 Del:1:2E:.7");
            d.Row(g, 0.8f, "`:1:C0 1:1:31 2:1:32 3:1:33 4:1:34 5:1:35 6:1:36 7:1:37 8:1:38 9:1:39 0:1:30 -:1:BD =:1:BB Backspace:2:08");
            d.Row(g, 1.8f, "Tab:1.5:09 Q:1:51 W:1:57 E:1:45 R:1:52 T:1:54 Y:1:59 U:1:55 I:1:49 O:1:4F P:1:50 [:1:DB ]:1:DD \\:1.5:DC");
            d.Row(g, 2.8f, "Caps:1.75:14 A:1:41 S:1:53 D:1:44 F:1:46 G:1:47 H:1:48 J:1:4A K:1:4B L:1:4C ;:1:BA ':1:DE Enter:2.25:0D");
            d.Row(g, 3.8f, "Shift:2.25:A0 Z:1:5A X:1:58 C:1:43 V:1:56 B:1:42 N:1:4E M:1:4D ,:1:BC .:1:BE /:1:BF Shift:2.75:A1");
            d.Row(g, 4.8f, "Ctrl:1:A2 Fn:1:- Win:1:5B Alt:1:A4 :4.5:20 Alt:1:A5 Copilot:1.5:1C0 Ctrl:1:A3 @13 #E74A:1:26:.45");
            d.Row(g, 5.3f, "@12 #E72B:1:25:.5 #E74B:1:28:.5 #E72A:1:27:.5");
            d.CaseAround(g, 0.35f, 0.45f);
            d.Finish();
            return d;
        }

        // An original drawing in the style of a split ergonomic keyboard with a number pad, such as
        // the ERGO K860. F1 to F12, print screen, calculator, menu and lock are the keyboard's own
        // controls (DeviceKey + control id); the rest are ordinary keys.
        public static KeyboardDiagram SplitErgo()
        {
            var d = new KeyboardDiagram();
            // Each half turns about its top inner corner, so its rows slope down toward the middle
            // and the gap between the halves opens toward the bottom. The number pad sits level.
            const float turn = 6.5f;
            int left = d.AddGroup(Turned(7.0f, 0, turn, 7.0f, 0));
            int right = d.AddGroup(Turned(0, 0, -turn, 7.9f, 0));
            int pad = d.AddGroup(new Matrix(1, 0, 0, 1, 16.85f, -1.0f));
            int middle = d.AddGroup(new Matrix());

            // Lower rows start (left half) or end (right half) a little further in, so each half's
            // outer edge stays upright. The space bars meet in the middle.
            d.Row(left, 0, "Esc:1:1B:.85 |.25 F1:1:200C7:.85 F2:1:200C8:.85 F3:1:200E0:.85 F4:1:20100:.85 F5:1:2006E:.85 F6:1:200D4:.85");
            d.Row(left, 1.1f, "`:1:C0 1:1:31 2:1:32 3:1:33 4:1:34 5:1:35 6:1:36");
            d.Row(left, 2.1f, "@.11 Tab:1.39:09 Q:1:51 W:1:57 E:1:45 R:1:52 T:1:54");
            d.Row(left, 3.1f, "@.23 Caps:1.52:14 A:1:41 S:1:53 D:1:44 F:1:46 G:1:47");
            d.Row(left, 4.1f, "@.34 Shift:1.91:A0 Z:1:5A X:1:58 C:1:43 V:1:56 B:1:42");
            d.Row(left, 5.1f, "@.45 Ctrl:1.1:A2 Win:1.1:5B Alt:1.1:A4 :4.1:20");

            // F12 is followed by a key the keyboard keeps to itself, then print screen.
            d.Row(right, 0, "@.5 F7:1:200E4:.85 F8:1:200E5:.85 F9:1:200E6:.85 F10:1:200E7:.85 F11:1:200E8:.85 F12:1:200E9:.85 #E72E:1:-:.85 PrtSc:1:200BF:.85");
            d.Row(right, 1.1f, "@.5 7:1:37 8:1:38 9:1:39 0:1:30 -:1:BD =:1:BB Backspace:2:08");
            d.Row(right, 2.1f, "Y:1:59 U:1:55 I:1:49 O:1:4F P:1:50 [:1:DB ]:1:DD \\:1.39:DC");
            d.Row(right, 3.1f, "@.25 H:1:48 J:1:4A K:1:4B L:1:4C ;:1:BA ':1:DE Enter:2.02:0D");
            d.Row(right, 4.1f, "@.75 N:1:4E M:1:4D ,:1:BC .:1:BE /:1:BF Shift:2.41:A1");
            d.Row(right, 5.1f, "@-1 :5.6:20 Alt:1.15:A5 Fn:1.15:- Ctrl:1.15:A3");

            // Easy-Switch keys and the battery key (the keyboard keeps those), then calculator,
            // menu and lock over the number pad.
            d.Row(pad, 0, "1:1:-:.85 2:1:-:.85 3:1:-:.85 |.25 #E8EF:1:2000A:.85 #E855:1:-:.85 #E712:1:200EA:.85 #E72E:1:2006F:.85");
            d.Row(pad, 1.1f, "Ins:1:2D Home:1:24 PgUp:1:21 |.25 Num:1:90 /:1:6F *:1:6A -:1:6D");
            d.Row(pad, 2.1f, "Del:1:2E End:1:23 PgDn:1:22 |.25 7:1:67 8:1:68 9:1:69 +:1:6B:2");
            d.Row(pad, 3.1f, "@3.25 4:1:64 5:1:65 6:1:66");
            d.Row(pad, 4.1f, "@1 #E74A:1:26 |1.25 1:1:61 2:1:62 3:1:63 #E751:1:10D:2");
            d.Row(pad, 5.1f, "#E72B:1:25 #E74B:1:28 #E72A:1:27 |.25 0:2:60 .:1:6E");

            // One case with a flat top. The halves' own parts make its bottom dip in the middle.
            d.Add(middle, new RectangleF(-0.5f, -1.3f, 24.9f, 6.75f), 0.5f, false);
            d.Add(left, new RectangleF(0.15f, -0.3f, 8.3f, 6.7f), 0.5f, false);
            d.Add(right, new RectangleF(-1.3f, -0.3f, 9.65f, 6.7f), 0.5f, false);
            d.Add(middle, new RectangleF(6.6f, 4.0f, 2.0f, 2.55f), 0.4f, false);
            // One palm rest across the whole keyboard.
            d.Add(left, new RectangleF(0.4f, 6.65f, 8.0f, 1.9f), 0.6f, true);
            d.Add(right, new RectangleF(-1.4f, 6.65f, 10.0f, 1.9f), 0.6f, true);
            d.Add(pad, new RectangleF(-0.8f, 6.6f, 8.35f, 1.95f), 0.6f, true);
            d.Add(middle, new RectangleF(6.3f, 6.8f, 2.4f, 1.85f), 0.8f, true);
            d.Finish();
            return d;
        }

        // ---------------- Use ----------------

        int Index(int id)
        {
            if (id < 0) return -1;
            for (int i = 0; i < keys.Count; i++) if (keys[i].Enabled && keys[i].Id == id) return i;
            return -1;
        }

        public bool HasKey(int id) { return Index(id) >= 0; }

        public int SelectedId
        {
            get { return sel >= 0 ? keys[sel].Id : -1; }
            set { if (sel < 0 || keys[sel].Id != value) sel = Index(value); Invalidate(); }
        }

        public void SetChanged(Func<int, bool> isChanged)
        {
            foreach (var k in keys) k.Changed = k.Enabled && isChanged(k.Id);
            Invalidate();
        }

        static int Pad { get { return Card.RowPad; } }

        float UnitFor(int width) { return Math.Max(1, Math.Min(Ui.Px(38), (width - 2 * Pad) / bounds.Width)); }

        public int MeasureHeight(int width) { return (int)Math.Ceiling(bounds.Height * UnitFor(width)) + Ui.Px(28); }

        void Fit()
        {
            unit = UnitFor(Width);
            off = new PointF((Width - bounds.Width * unit) / 2 - bounds.X * unit, Ui.Px(14) - bounds.Y * unit);
        }

        Matrix ToPx(int group)
        {
            var m = new Matrix(unit, 0, 0, unit, off.X, off.Y);
            m.Multiply(groups[group]);
            return m;
        }

        RectangleF PxBounds(KeyCap k)
        {
            var pts = new[] { new PointF(k.R.Left, k.R.Top), new PointF(k.R.Right, k.R.Top), new PointF(k.R.Right, k.R.Bottom), new PointF(k.R.Left, k.R.Bottom) };
            using (var m = ToPx(k.Group)) m.TransformPoints(pts);
            float x0 = pts[0].X, x1 = x0, y0 = pts[0].Y, y1 = y0;
            foreach (var p in pts) { x0 = Math.Min(x0, p.X); x1 = Math.Max(x1, p.X); y0 = Math.Min(y0, p.Y); y1 = Math.Max(y1, p.Y); }
            return new RectangleF(x0, y0, x1 - x0, y1 - y0);
        }

        public Rectangle KeyBounds(int id)
        {
            Fit();
            int i = Index(id);
            return i < 0 ? Rectangle.Empty : Rectangle.Round(PxBounds(keys[i]));
        }

        int Hit(Point p)
        {
            Fit();
            var inv = new Matrix[groups.Count];
            try
            {
                for (int g = 0; g < groups.Count; g++) { inv[g] = ToPx(g); inv[g].Invert(); }
                for (int i = keys.Count - 1; i >= 0; i--)
                {
                    if (!keys[i].Enabled) continue;
                    var pts = new[] { new PointF(p.X, p.Y) };
                    inv[keys[i].Group].TransformPoints(pts);
                    if (keys[i].R.Contains(pts[0])) return i;
                }
            }
            finally { foreach (var m in inv) if (m != null) m.Dispose(); }
            return -1;
        }

        void SelectKey(int i, bool click)
        {
            if (i < 0) return;
            bool changed = i != sel;
            sel = i;
            Invalidate();
            if (changed && SelectionChanged != null) SelectionChanged(keys[i].Id);
            if (click && KeyClicked != null) KeyClicked(keys[i].Id, Rectangle.Round(PxBounds(keys[i])));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = Hit(e.Location);
            if (h != hot) { hot = h; Cursor = h >= 0 ? Cursors.Hand : Cursors.Default; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hot = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { Fit(); SelectKey(Hit(e.Location), true); }
            base.OnMouseClick(e);
        }

        protected override bool IsInputKey(Keys k)
        {
            return k == Keys.Up || k == Keys.Down || k == Keys.Left || k == Keys.Right || base.IsInputKey(k);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            if (sel < 0) for (int i = 0; i < keys.Count && sel < 0; i++) if (keys[i].Enabled) SelectKey(i, false);
            base.OnGotFocus(e);
        }

        // Arrow keys move to the nearest key that way.
        protected override void OnKeyDown(KeyEventArgs e)
        {
            Fit();
            if (sel >= 0 && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)) SelectKey(sel, true);
            else if (sel >= 0 && (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up || e.KeyCode == Keys.Down))
            {
                RectangleF a = PxBounds(keys[sel]);
                float ax = a.X + a.Width / 2, ay = a.Y + a.Height / 2, best = float.MaxValue;
                int pick = -1;
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i == sel || !keys[i].Enabled) continue;
                    RectangleF b = PxBounds(keys[i]);
                    float dx = b.X + b.Width / 2 - ax, dy = b.Y + b.Height / 2 - ay;
                    float along, across;
                    switch (e.KeyCode)
                    {
                        case Keys.Left: along = -dx; across = dy; break;
                        case Keys.Right: along = dx; across = dy; break;
                        case Keys.Up: along = -dy; across = dx; break;
                        default: along = dy; across = dx; break;
                    }
                    if (along < unit * 0.3f) continue;
                    float score = along + 2 * Math.Abs(across);
                    if (score < best) { best = score; pick = i; }
                }
                SelectKey(pick, false);
            }
            base.OnKeyDown(e);
        }

        static GraphicsPath Cushion(Shape s, Matrix[] mats)
        {
            RectangleF r = s.R;
            r.Inflate(-0.16f, -0.16f);
            GraphicsPath p = Ui.Round(r, Math.Max(0.1f, s.Radius - 0.16f));
            p.Transform(mats[s.Group]);
            return p;
        }

        protected override void Draw(Graphics g)
        {
            Fit();
            var mats = new Matrix[groups.Count];
            for (int i = 0; i < groups.Count; i++) mats[i] = ToPx(i);
            try
            {
                // The case: every part's outline first, then every part's fill over it, so only
                // the outside edge shows.
                using (var pen = new Pen(Art.BodyEdge, Ui.Hair * 2))
                    foreach (var s in shapes)
                        using (var p = Ui.Round(s.R, s.Radius)) { p.Transform(mats[s.Group]); g.DrawPath(pen, p); }
                foreach (bool palm in new[] { false, true })
                    using (var b = new SolidBrush(palm ? Art.PalmRest : Art.Body))
                        foreach (var s in shapes)
                            if (s.PalmRest == palm)
                                using (var p = Ui.Round(s.R, s.Radius)) { p.Transform(mats[s.Group]); g.FillPath(b, p); }
                // The palm rest's cushion: a line just inside its edge, where it rounds over. Where its
                // pieces overlap, each piece's line hides inside the others.
                var palms = shapes.FindAll(s => s.PalmRest);
                using (var pen = new Pen(Art.Contour, Ui.Hair))
                    for (int i = 0; i < palms.Count; i++)
                    {
                        GraphicsState state = g.Save();
                        for (int j = 0; j < palms.Count; j++)
                            if (j != i)
                                using (var p = Cushion(palms[j], mats)) using (var rgn = new Region(p)) g.ExcludeClip(rgn);
                        using (var p = Cushion(palms[i], mats)) g.DrawPath(pen, p);
                        g.Restore(state);
                    }

                Font font = Sized(Ui.SmallFamily, Math.Max(Ui.Px(9), Math.Min(Ui.Px(12), unit * 0.33f)));
                Font icons = Sized(Ui.IconFamily, Math.Max(Ui.Px(9), Math.Min(Ui.Px(14), unit * 0.4f)));
                Font tight = Sized(Ui.SmallFamily, Math.Max(7 * Ui.S, Math.Min(font.Size - Ui.S, unit * 0.27f)));
                bool faces = unit >= Ui.Px(14);
                for (int i = 0; i < keys.Count; i++)
                {
                    KeyCap k = keys[i];
                    Color fill, edge, text;
                    if (i == sel && k.Enabled) { fill = edge = Ui.Accent; text = Ui.OnAccent; }
                    else if (!k.Enabled) { fill = Art.KeyDim; edge = Art.KeyDimEdge; text = Ui.Text3; }
                    else
                    {
                        fill = k.Changed ? Ui.Blend(Art.Key, Ui.Accent, 0.3f) : Art.Key;
                        if (i == hot) fill = Ui.Blend(fill, Ui.Text, 0.08f);
                        edge = k.Changed ? Ui.Accent : Art.KeyEdge;
                        text = Ui.Text;
                    }
                    RectangleF r = k.R;
                    r.Inflate(-0.06f, -0.06f);
                    using (var p = Ui.Round(r, 0.14f))
                    {
                        p.Transform(mats[k.Group]);
                        using (var b = new SolidBrush(fill)) g.FillPath(b, p);
                        using (var pen = new Pen(edge, Ui.Hair)) g.DrawPath(pen, p);
                    }
                    // The key's top sits a little in from its sides and nearer its back edge, so
                    // the front of the key shows below it. Small drawings leave it out.
                    float back = Math.Min(0.05f, r.Height * 0.12f), front = Math.Min(0.15f, r.Height * 0.25f);
                    var top = new RectangleF(r.X + 0.07f, r.Y + back, r.Width - 0.14f, r.Height - back - front);
                    if (faces)
                        using (var p = Ui.Round(top, 0.1f))
                        using (var pen = new Pen(Color.FromArgb(k.Enabled ? 110 : 60, i == sel && k.Enabled ? Ui.OnAccent : edge), Ui.Hair))
                        {
                            p.Transform(mats[k.Group]);
                            g.DrawPath(pen, p);
                        }
                    RectangleF area = faces ? top : r;
                    var c = new[] { new PointF(area.X + area.Width / 2, area.Y + area.Height / 2) };
                    mats[k.Group].TransformPoints(c);
                    int w = (int)(area.Width * unit) - Ui.Px(1), wide = (int)(r.Width * unit) - Ui.Px(1), h = (int)(r.Height * unit);
                    var tr = new Rectangle((int)Math.Round(c[0].X - w / 2f), (int)Math.Round(c[0].Y - h / 2f), w, h);
                    if (k.Glyph != null)
                    {
                        // Short keys (a laptop's arrows) get a smaller icon.
                        Font gf = h < icons.Size * 1.6f ? Sized(Ui.IconFamily, Math.Max(Ui.Px(7), Math.Min(Ui.Px(14), h * 0.62f))) : icons;
                        Ui.Glyph(g, k.Glyph, gf, text, tr);
                    }
                    else if (!string.IsNullOrEmpty(k.Label))
                    {
                        // A smaller size when the label doesn't fit; none at all when that doesn't either.
                        Font f = Ui.Measure(k.Label, font, 0, false).Width <= w ? font
                            : Ui.Measure(k.Label, tight, 0, false).Width <= w ? tight : null;
                        if (f == null && faces && Ui.Measure(k.Label, tight, 0, false).Width <= wide)
                        {
                            // Too wide for the top: the label runs over its sides, which break around it.
                            Size s = Ui.Measure(k.Label, tight, 0, false);
                            using (var b = new SolidBrush(fill))
                                g.FillRectangle(b, c[0].X - s.Width / 2f - Ui.Px(1), c[0].Y - s.Height / 2f, s.Width + Ui.Px(2), s.Height);
                            tr = new Rectangle((int)Math.Round(c[0].X - wide / 2f), tr.Y, wide, h);
                            f = tight;
                        }
                        if (f != null) Ui.DrawText(g, k.Label, f, text, tr, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    }
                }
                if (sel >= 0 && ShowFocus)
                {
                    RectangleF fr = PxBounds(keys[sel]);
                    fr.Inflate(Ui.Px(3), Ui.Px(3));
                    Ui.FocusRing(g, fr, Ui.Px(5));
                }
            }
            finally { foreach (var m in mats) m.Dispose(); }
        }
    }
}
