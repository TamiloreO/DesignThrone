using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace DesignThrone
{
    internal sealed class TimelineControl : Control
    {
        private static Color Background=>UI.Back;
        private static Color Panel=>UI.Panel;
        private static Color Mint=>UI.Mint;
        private static Color MainText=>UI.Text;
        private static Color Slate=>UI.Dim;
        private static Color Indigo=>UI.Alt;
        private static Color Coral=>UI.Coral;
        private readonly ToolTip tip;
        private Font smallFont;
        private Font labelFont;
        private List<Clip> clips = new List<Clip>();
        private Dictionary<string, Bitmap> thumbnails;
        private ProjectOptions options;
        private ulong selected;
        private double playhead;
        private double pixelsPerSecond = 64;
        private double scroll;
        private bool fit = true;
        private DragMode drag;
        private Clip trimClip;
        private double trimDelta;
        private double dragOriginTime;
        private double trimMinimum;
        private double trimMaximum;
        private string tooltipText = "";
        private enum DragMode { None, Seek, TrimStart, TrimEnd }

        public event Action<double> Seek;
        public event Action<ulong> SelectClip;
        public event Action<ulong, bool, double> Trim;

        public TimelineControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.Selectable, true);
            BackColor = Background;
            ForeColor = MainText;
            Font = new Font("Segoe UI", 9f);
            smallFont = UI.LabelFace(8);
            labelFont = UI.LabelFace(9);
            TabStop = true;
            AccessibleName = "Editing timeline";
            AccessibleRole = AccessibleRole.Pane;
            AccessibleDescription = "Left and Right seek; Up and Down select clips; Enter seeks to the selected clip. Plus and Minus zoom; F fits. Drag selected clip edges to trim. Escape cancels a trim.";
            tip = new ToolTip { InitialDelay = 450, ReshowDelay = 100, AutoPopDelay = 6000, ShowAlways = true };
            Size = new Size(1000, 190);
        }

        public void UpdateData(List<Clip> clips, ulong selected, double playhead,
            ProjectOptions options, Dictionary<string, Bitmap> thumbnails)
        {
            // Model and bitmap ownership remain with the caller; never edit a clip during a gesture.
            this.clips = clips == null ? new List<Clip>() : new List<Clip>(clips);
            this.selected = selected;
            this.playhead = Math.Max(0, Finite(playhead));
            this.options = options;
            this.thumbnails = thumbnails;
            if (trimClip != null && !this.clips.Exists(c => c != null && c.Id == trimClip.Id))
                CancelGesture();
            Recalculate();
            Invalidate();
        }

        public void RefreshFonts(){smallFont.Dispose();labelFont.Dispose();smallFont=UI.LabelFace(8);labelFont=UI.LabelFace(9);Invalidate();}
        public void SetTime(double seconds, bool follow)
        {
            playhead = Math.Max(0, Finite(seconds));
            if (follow && drag == DragMode.None)
            {
                double visible = ViewWidth / pixelsPerSecond;
                if (playhead < scroll || playhead > scroll + visible - 16 / pixelsPerSecond)
                    scroll = Math.Max(0, playhead - visible * 0.25);
                ClampScroll();
            }
            Invalidate();
        }

        public void Zoom(int direction)
        {
            if (direction == 0) { fit = true; Recalculate(); }
            else
            {
                double anchor = Math.Max(scroll, Math.Min(scroll + ViewWidth / pixelsPerSecond, playhead));
                ZoomAt(direction, XAt(anchor));
            }
            Invalidate();
        }

        private int Gutter { get { return Math.Min(124, Math.Max(92, Width / 8)); } }
        private int ViewWidth { get { return Math.Max(1, Width - Gutter - 12); } }
        private int RulerHeight { get { return Math.Max(28, Math.Min(42, (int)(Height * .19))); } }
        private int FooterHeight { get { return Math.Max(19, Math.Min(25, (int)(Height * .12))); } }
        private int RowGap { get { return Math.Max(7, Math.Min(12, Height / 20)); } }
        private int RowHeight { get { return Math.Max(24, (Height - RulerHeight - FooterHeight - RowGap * 3) / 2); } }
        private Rectangle VideoRow { get { return new Rectangle(Gutter, RulerHeight + RowGap, ViewWidth, RowHeight); } }
        private Rectangle MusicRow { get { return new Rectangle(Gutter, VideoRow.Bottom + RowGap, ViewWidth, RowHeight); } }
        private Rectangle TrackArea { get { return new Rectangle(Gutter, RulerHeight, ViewWidth, Math.Max(1, Height - RulerHeight - FooterHeight)); } }
        private double TotalDuration
        {
            get
            {
                double end = 0;
                foreach (Clip c in clips)
                    if (c != null) end = Math.Max(end, Finite(c.Start) + Math.Max(0, Finite(c.Duration)));
                return end;
            }
        }
        private double Extent { get { return Math.Max(1, TotalDuration); } }
        private static double Finite(double value) { return double.IsNaN(value) || double.IsInfinity(value) ? 0 : value; }
        private float XAt(double time) { return (float)(Gutter + (time - scroll) * pixelsPerSecond); }
        private double TimeAt(float x) { return Math.Max(0, scroll + (x - Gutter) / pixelsPerSecond); }
        private void Recalculate()
        {
            if (fit) { pixelsPerSecond = Math.Max(.01, Math.Min(1200, (ViewWidth - 18) / Extent)); scroll = 0; }
            ClampScroll();
        }
        private void ClampScroll()
        {
            scroll = Math.Max(0, Math.Min(scroll, Math.Max(0, Extent + 24 / pixelsPerSecond - ViewWidth / pixelsPerSecond)));
        }
        private void ZoomAt(int direction, float x)
        {
            double time = TimeAt(x);
            double min = Math.Max(.01, (ViewWidth - 18) / Extent / 2);
            pixelsPerSecond = Math.Max(min, Math.Min(1200, pixelsPerSecond * (direction > 0 ? 1.25 : .8)));
            fit = false;
            scroll = time - (x - Gutter) / pixelsPerSecond;
            ClampScroll();
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Recalculate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.Clear(Background);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush b = new SolidBrush(Panel))
            {
                g.FillRectangle(b, new Rectangle(0, 0, Width, RulerHeight));
                g.FillRectangle(b, VideoRow);
                g.FillRectangle(b, MusicRow);
            }
            using (Pen line = new Pen(UI.Line))
            {
                g.DrawLine(line, Gutter - 1, 0, Gutter - 1, Height - FooterHeight);
                g.DrawLine(line, 0, Height - FooterHeight, Width, Height - FooterHeight);
            }
            DrawText(g, UI.Caption("Timeline"), labelFont, Slate, new Rectangle(13, 0, Gutter - 22, RulerHeight));
            DrawTrackLabel(g, "VIDEO", clips.Count + (clips.Count == 1 ? " clip" : " clips"), VideoRow, Indigo);
            bool music = options != null && !string.IsNullOrWhiteSpace(options.MusicPath);
            DrawTrackLabel(g, "MUSIC", music ? "Soundtrack" : "No soundtrack", MusicRow, Mint);

            GraphicsState state = g.Save();
            g.SetClip(new Rectangle(Gutter, 0, ViewWidth, Height - FooterHeight));
            DrawRuler(g);
            foreach (Clip c in clips) if (c != null) DrawClip(g, c);
            if (clips.Count == 0)
                DrawText(g, "Add media to begin editing", Font, Slate, VideoRow);
            if (music && TotalDuration > 0) DrawMusic(g);
            else DrawText(g, "No music added", smallFont, UI.Dim, MusicRow);
            DrawPlayhead(g);
            g.Restore(state);

            string status = drag == DragMode.TrimStart || drag == DragMode.TrimEnd
                ? "Trim " + (trimDelta >= 0 ? "+" : "") + trimDelta.ToString("0.00", CultureInfo.InvariantCulture) + " s · release to apply"
                : FormatTime(playhead) + "  /  " + FormatTime(TotalDuration);
            DrawText(g, status, smallFont, drag == DragMode.None ? Slate : Mint,
                new Rectangle(13, Height - FooterHeight, Math.Max(1, Width / 2 - 13), FooterHeight));
            string hint = "Wheel: scroll   Ctrl+wheel: zoom   F: fit";
            DrawText(g, hint, smallFont, Slate, new Rectangle(Width / 2, Height - FooterHeight, Width / 2 - 12, FooterHeight), TextFormatFlags.Right);
            if (Focused)
                using (Pen p = new Pen(Color.FromArgb(90, UI.Mint))) g.DrawRectangle(p, 1, 1, Math.Max(0, Width - 3), Math.Max(0, Height - 3));
        }

        private void DrawTrackLabel(Graphics g, string title, string subtitle, Rectangle row, Color color)
        {
            using (SolidBrush b = new SolidBrush(color)) g.FillRectangle(b, 13, row.Top + 9, 3, Math.Max(12, row.Height - 18));
            DrawText(g, UI.Caption(title), labelFont, MainText, new Rectangle(23, row.Top + 3, Gutter - 29, row.Height / 2));
            DrawText(g, subtitle, smallFont, Slate, new Rectangle(23, row.Top + row.Height / 2 - 2, Gutter - 29, row.Height / 2));
        }
        private void DrawRuler(Graphics g)
        {
            double raw = 85 / pixelsPerSecond;
            double power = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(.00001, raw))));
            double fraction = raw / power;
            double step = (fraction <= 1 ? 1 : fraction <= 2 ? 2 : fraction <= 5 ? 5 : 10) * power;
            double minor = step / 5;
            double finish = scroll + ViewWidth / pixelsPerSecond;
            using (Pen grid = new Pen(UI.Button))
            using (Pen tick = new Pen(UI.Dim))
            {
                for (double t = Math.Floor(scroll / minor) * minor; t <= finish + minor; t += minor)
                {
                    float x = XAt(t);
                    bool major = Math.Abs(t / step - Math.Round(t / step)) < .001;
                    g.DrawLine(tick, x, RulerHeight - (major ? 9 : 4), x, RulerHeight - 1);
                    if (major)
                    {
                        g.DrawLine(grid, x, RulerHeight, x, Height - FooterHeight);
                        DrawText(g, FormatTick(t, step), smallFont, Slate, new Rectangle((int)x + 5, 1, 100, RulerHeight - 10));
                    }
                }
            }
        }
        private RectangleF ClipBounds(Clip c)
        {
            double start = c.Start, duration = c.Duration;
            if (trimClip != null && trimClip.Id == c.Id)
            {
                if (drag == DragMode.TrimStart) { start += trimDelta; duration -= trimDelta; }
                else if (drag == DragMode.TrimEnd) duration += trimDelta;
            }
            return new RectangleF(XAt(start), VideoRow.Top + 2, (float)Math.Max(1, duration * pixelsPerSecond), Math.Max(1, VideoRow.Height - 4));
        }
        private void DrawClip(Graphics g, Clip c)
        {
            RectangleF r = ClipBounds(c);
            if (r.Right < Gutter || r.Left > Gutter + ViewWidth) return;
            bool active = c.Id == selected;
            using (SolidBrush b = new SolidBrush(active ? UI.Active : UI.Button))
                g.FillRectangle(b, r);
            GraphicsState state = g.Save();
            g.SetClip(r, CombineMode.Intersect);
            float visibleLeft = Math.Max(r.Left, Gutter);
            float visibleRight = Math.Min(r.Right, Gutter + ViewWidth);
            int imageSize = Math.Max(20, (int)r.Height - 14);
            int textLeft = (int)visibleLeft + 12;
            Bitmap image;
            if (visibleRight - visibleLeft > 125 && c.Source != null && thumbnails != null &&
                !string.IsNullOrEmpty(c.Source.Path) && thumbnails.TryGetValue(c.Source.Path, out image) && image != null)
            {
                Rectangle dest = new Rectangle(textLeft, (int)r.Top + 7, imageSize, imageSize);
                double scale = Math.Max((double)dest.Width / image.Width, (double)dest.Height / image.Height);
                float sw = (float)(dest.Width / scale), sh = (float)(dest.Height / scale);
                g.DrawImage(image, dest, new RectangleF((image.Width - sw) / 2, (image.Height - sh) / 2, sw, sh), GraphicsUnit.Pixel);
                textLeft += imageSize + 10;
            }
            string title = c.Style != null && !string.IsNullOrWhiteSpace(c.Style.Title) ? c.Style.Title :
                c.Source != null && !string.IsNullOrEmpty(c.Source.Path) ? System.IO.Path.GetFileName(c.Source.Path) : "Video clip";
            int textWidth = Math.Max(0, (int)visibleRight - textLeft - 12);
            bool transition = c.Previous != null && c.Style.Transition != "Cut";
            bool stickers = c.Style.Stickers.Count > 0;
            bool badges = transition || stickers;
            bool badgeRow = badges && r.Height >= 48;
            int center = (int)(r.Top + r.Height / 2);
            DrawText(g, title, labelFont, MainText, new Rectangle(textLeft, (int)r.Top + 3, textWidth, badgeRow?14:Math.Max(16, center - (int)r.Top - 1)));
            double duration = c.Duration + (trimClip != null && trimClip.Id == c.Id ? (drag == DragMode.TrimStart ? -trimDelta : trimDelta) : 0);
            string detail = duration.ToString("0.00", CultureInfo.InvariantCulture) + " s  ·  " + c.Speed.ToString("0.##", CultureInfo.InvariantCulture) + "×";
            if(badges && !badgeRow)detail+=(transition?" · Transition":"")+(stickers?" · Stickers: "+c.Style.Stickers.Count:"");
            DrawText(g, detail, smallFont, active ? Mint : Indigo, new Rectangle(textLeft, badgeRow?(int)r.Top+17:center-1, textWidth, badgeRow?14:Math.Max(16, (int)r.Bottom - center - 3)));
            if(transition){
                float width=(float)Math.Min(r.Width,Math.Max(4,c.Style.TransitionSeconds*pixelsPerSecond));
                using(var brush=new SolidBrush(Color.FromArgb(70,Indigo)))g.FillRectangle(brush,r.Left,r.Top,width,r.Height);
                using(var pen=new Pen(Indigo,2))g.DrawLine(pen,r.Left+2,r.Top+4,r.Left+2,r.Bottom-4);
            }
            if(badgeRow){
                string badge=(transition?"Transition: "+c.Style.Transition:"")+(transition && stickers?"  ·  ":"")+(stickers?"Stickers: "+c.Style.Stickers.Count:"");
                DrawText(g,badge,smallFont,Mint,new Rectangle(textLeft,(int)r.Bottom-17,textWidth,14));
            }
            if(stickers && visibleRight-visibleLeft<125)using(var brush=new SolidBrush(Mint))g.FillEllipse(brush,visibleLeft+8,r.Bottom-11,5,5);
            g.Restore(state);
            using (Pen border = new Pen(active ? Mint : UI.Line, active ? 2 : 1))
                g.DrawRectangle(border, r.X + 1, r.Y + 1, Math.Max(0, r.Width - 2), Math.Max(0, r.Height - 2));
            if (active)
            {
                using (Pen p = new Pen(Mint, 2))
                {
                    float middle = r.Top + r.Height / 2;
                    if (r.Width >= 18)
                    {
                        g.DrawLine(p, r.Left + 5, middle - 7, r.Left + 5, middle + 7);
                        g.DrawLine(p, r.Right - 5, middle - 7, r.Right - 5, middle + 7);
                    }
                }
            }
        }
        private void DrawMusic(Graphics g)
        {
            Rectangle row = MusicRow;
            float left = Math.Max(Gutter, XAt(0));
            float right = Math.Min(Gutter + ViewWidth, XAt(TotalDuration));
            if (right <= left) return;
            Rectangle r = new Rectangle((int)left, row.Top + 5, Math.Max(1, (int)(right - left)), Math.Max(1, row.Height - 10));
            using (SolidBrush b = new SolidBrush(UI.Track)) g.FillRectangle(b, r);
            using (Pen p = new Pen(UI.Alt)) g.DrawRectangle(p, r.X, r.Y, Math.Max(0, r.Width - 1), Math.Max(0, r.Height - 1));
            string name = System.IO.Path.GetFileName(options.MusicPath);
            DrawText(g, name, Font, UI.Alt, new Rectangle(r.X + 12, r.Y, Math.Max(0, r.Width - 24), r.Height));
        }
        private void DrawPlayhead(Graphics g)
        {
            float x = XAt(playhead);
            if (x < Gutter || x > Gutter + ViewWidth) return;
            using (Pen p = new Pen(Coral, 1.5f)) g.DrawLine(p, x, RulerHeight - 9, x, Height - FooterHeight - 1);
            using (SolidBrush b = new SolidBrush(Coral))
                g.FillPolygon(b, new[] { new PointF(x - 5, RulerHeight - 12), new PointF(x + 5, RulerHeight - 12), new PointF(x + 5, RulerHeight - 7), new PointF(x, RulerHeight - 2), new PointF(x - 5, RulerHeight - 7) });
        }
        private static void DrawText(Graphics g, string text, Font font, Color color, Rectangle bounds, TextFormatFlags extra = TextFormatFlags.Left)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            TextRenderer.DrawText(g, text, font, bounds, color, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis |
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.PreserveGraphicsClipping | extra);
        }
        private static string FormatTime(double seconds)
        {
            seconds = Math.Max(0, Finite(seconds));
            int minutes = (int)(seconds / 60);
            return minutes.ToString("00", CultureInfo.InvariantCulture) + ":" + (seconds % 60).ToString("00.00", CultureInfo.InvariantCulture);
        }
        private static string FormatTick(double seconds, double step)
        {
            if (seconds < 0) return "";
            if (step < 1) return seconds.ToString("0.0#", CultureInfo.InvariantCulture) + "s";
            long whole = (long)Math.Round(seconds);
            return (whole / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (whole % 60).ToString("00", CultureInfo.InvariantCulture);
        }

        private Clip HitClip(Point point)
        {
            if (!VideoRow.Contains(point)) return null;
            // Prefer the selected clip when overlapping clips are present.
            foreach (Clip c in clips) if (c != null && c.Id == selected && ClipBounds(c).Contains(point)) return c;
            for (int i = clips.Count - 1; i >= 0; i--)
                if (clips[i] != null && ClipBounds(clips[i]).Contains(point)) return clips[i];
            return null;
        }
        private DragMode HitTrim(Clip c, Point point)
        {
            if (c == null || c.Id != selected) return DragMode.None;
            RectangleF r = ClipBounds(c);
            float grip = Math.Min(9, r.Width / 3);
            if (Math.Abs(point.X - r.Left) <= grip && r.Left >= Gutter) return DragMode.TrimStart;
            if (Math.Abs(point.X - r.Right) <= grip && r.Right <= Gutter + ViewWidth) return DragMode.TrimEnd;
            return DragMode.None;
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            if (e.X < Gutter || e.X > Gutter + ViewWidth || e.Y >= Height - FooterHeight) return;
            Clip c = HitClip(e.Location);
            DragMode mode = HitTrim(c, e.Location);
            if (mode != DragMode.None)
            {
                trimClip = c;
                trimDelta = 0;
                dragOriginTime = scroll + (e.X - Gutter) / pixelsPerSecond;
                double speed = c.Speed > 0 ? c.Speed : 1;
                double minimumLength = Math.Min(c.Duration, Math.Max(.01, options != null && options.Fps > 0 ? 1.0 / options.Fps : 1.0 / 30));
                if (mode == DragMode.TrimStart)
                {
                    trimMinimum = Math.Max(-c.Start, -Math.Max(0, c.SourceIn) / speed);
                    trimMaximum = c.Duration - minimumLength;
                }
                else
                {
                    trimMinimum = minimumLength - c.Duration;
                    trimMaximum = c.Source != null && !c.Source.IsImage && c.Source.Duration > 0
                        ? Math.Max(0, (c.Source.Duration - c.SourceOut) / speed) : Extent * 10;
                }
                drag = mode;
            }
            else
            {
                if (c != null) { selected = c.Id; var select = SelectClip; if (select != null) select(c.Id); }
                drag = DragMode.Seek;
                SeekTo(TimeAt(e.X));
            }
            Capture = true;
            Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag != DragMode.None)
            {
                // Pan the viewport as a gesture reaches either edge.
                if (e.X < Gutter + 8) scroll = Math.Max(0, scroll - 10 / pixelsPerSecond);
                else if (e.X > Gutter + ViewWidth - 8) scroll += 10 / pixelsPerSecond;
                ClampScroll();
                if (drag == DragMode.Seek) SeekTo(TimeAt(e.X));
                else trimDelta = Math.Max(trimMinimum, Math.Min(trimMaximum,
                    scroll + (e.X - Gutter) / pixelsPerSecond - dragOriginTime));
                Invalidate();
                return;
            }
            Clip c = HitClip(e.Location);
            DragMode mode = HitTrim(c, e.Location);
            Cursor = mode != DragMode.None ? Cursors.SizeWE : e.X >= Gutter && e.Y < Height - FooterHeight ? Cursors.Hand : Cursors.Default;
            string text = mode != DragMode.None ? "Drag to trim " + (mode == DragMode.TrimStart ? "start" : "end") + " · Escape cancels" :
                c != null ? "Click to select and seek · drag selected edges to trim" : "";
            if(c!=null)text+="\nClip "+c.Id+" · Incoming transition: "+(c.Previous==null?"None (first clip)":c.Style.Transition)+"\nTimed stickers: "+c.Style.Stickers.Count+" / 8 · Effects: Ctrl+T · Cuts: Ctrl+K";
            if (text != tooltipText) { tooltipText = text; tip.SetToolTip(this, text); }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left || drag == DragMode.None) return;
            Clip c = trimClip;
            DragMode completed = drag;
            double delta = trimDelta;
            // Release capture before invoking the caller; it may synchronously refresh the models.
            CancelGesture();
            if (c != null && (completed == DragMode.TrimStart || completed == DragMode.TrimEnd) && Math.Abs(delta) > .000001)
            { var handler = Trim; if (handler != null) handler(c.Id, completed == DragMode.TrimStart, delta); }
        }
        private void CancelGesture()
        {
            drag = DragMode.None;
            trimClip = null;
            trimDelta = 0;
            Capture = false;
            Cursor = Cursors.Default;
            Invalidate();
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture && drag != DragMode.None) CancelGesture();
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (drag == DragMode.None) { Cursor = Cursors.Default; tip.SetToolTip(this, ""); tooltipText = ""; }
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (drag != DragMode.None) return;
            if ((ModifierKeys & Keys.Control) != 0)
                ZoomAt(e.Delta > 0 ? 1 : -1, Math.Max(Gutter, Math.Min(Gutter + ViewWidth, e.X)));
            else { scroll -= e.Delta / 120.0 * 90 / pixelsPerSecond; ClampScroll(); }
            Invalidate();
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x020E) // WM_MOUSEHWHEEL: positive delta scrolls right.
            {
                int delta = unchecked((short)((m.WParam.ToInt64() >> 16) & 0xffff));
                if (drag == DragMode.None) { scroll += delta / 120.0 * 90 / pixelsPerSecond; ClampScroll(); Invalidate(); }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }
        private void SeekTo(double time)
        {
            playhead = Math.Max(0, Math.Min(Extent, Finite(time)));
            Invalidate();
            var handler = Seek;
            if (handler != null) handler(playhead);
        }
        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down ||
                key == Keys.Home || key == Keys.End || base.IsInputKey(keyData);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            bool handled = true;
            double frame = options != null && options.Fps > 0 ? 1.0 / options.Fps : 1.0 / 30;
            if (e.KeyCode == Keys.Escape) CancelGesture();
            else if (drag != DragMode.None) return;
            else if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
            {
                SeekTo(playhead + (e.KeyCode == Keys.Left ? -1 : 1) * (e.Control ? 5 : e.Shift ? 1 : frame));
                SetTime(playhead, true);
            }
            else if (e.KeyCode == Keys.Home) { SeekTo(0); SetTime(playhead, true); }
            else if (e.KeyCode == Keys.End) { SeekTo(TotalDuration); SetTime(playhead, true); }
            else if (e.KeyCode == Keys.Add || e.KeyCode == Keys.Oemplus) Zoom(1);
            else if (e.KeyCode == Keys.Subtract || e.KeyCode == Keys.OemMinus) Zoom(-1);
            else if (e.KeyCode == Keys.F || e.KeyCode == Keys.D0 || e.KeyCode == Keys.NumPad0) Zoom(0);
            else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
            {
                List<Clip> ordered = clips.FindAll(c => c != null);
                ordered.Sort((a, b) => a.Start.CompareTo(b.Start));
                if (ordered.Count > 0)
                {
                    int index = ordered.FindIndex(c => c.Id == selected);
                    index = index < 0 ? 0 : Math.Max(0, Math.Min(ordered.Count - 1, index + (e.KeyCode == Keys.Down ? 1 : -1)));
                    selected = ordered[index].Id;
                    var handler = SelectClip; if (handler != null) handler(selected);
                    SeekTo(ordered[index].Start);
                    SetTime(playhead, true);
                }
            }
            else if (e.KeyCode == Keys.Enter)
            {
                Clip c = clips.Find(item => item != null && item.Id == selected);
                if (c != null) { SeekTo(c.Start); SetTime(playhead, true); }
            }
            else handled = false;
            if (handled) { e.Handled = true; e.SuppressKeyPress = true; Invalidate(); }
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); if (drag != DragMode.None) CancelGesture(); Invalidate(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { tip.Dispose(); smallFont.Dispose(); labelFont.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
