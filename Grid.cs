// EmojiPicker by Rohan Kumar - the emoji grid (C# 5).
// One custom-drawn element with its own virtual scrolling: only visible rows are drawn, scrolling is
// animated (smooth), and it never relies on a ScrollViewer, so cells can never go blank after scrolling.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace EmojiPicker
{
    public class EmojiGrid : FrameworkElement
    {
        public int Cols { get { return Math.Max(4, (int)(ActualWidth / 40.0)); } }   // grows/shrinks with the window
        public const double RowH = 40;
        const double IconSize = 30;
        const double BarZone = 12;       // mouse-active width of the scrollbar at the right edge

        public List<Entry> Items = new List<Entry>();
        public int Selected = -1;
        public int Hover = -1;
        public string EmptyText = "";

        public event Action<int, bool> Clicked;     // index, isRightClick
        public event Action<int> HoverChanged;      // index or -1

        double offset, target;
        bool animating;
        long lastTick;
        Point lastMouse = new Point(-1, -1);
        bool dragging; double dragGrab;
        bool overBar;
        bool mouseScroll;   // true when the current scroll animation came from wheel/scrollbar

        static readonly Brush selFill = Freeze(new SolidColorBrush(Color.FromArgb(70, 96, 205, 255)));
        static readonly Pen selPen = FreezePen(new Pen(new SolidColorBrush(Color.FromRgb(96, 205, 255)), 1.5));
        static readonly Brush hoverFill = Freeze(new SolidColorBrush(Color.FromArgb(34, 255, 255, 255)));
        static readonly Brush hit = Freeze(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));
        static readonly Brush dimText = Freeze(new SolidColorBrush(Color.FromRgb(150, 150, 150)));
        static readonly Brush barBrush = Freeze(new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)));
        static readonly Brush barBrushIdle = Freeze(new SolidColorBrush(Color.FromArgb(55, 255, 255, 255)));
        static readonly Typeface face = new Typeface("Segoe UI");

        static Brush Freeze(Brush b) { b.Freeze(); return b; }
        static Pen FreezePen(Pen p) { p.Freeze(); return p; }

        public EmojiGrid()
        {
            ClipToBounds = true;
            Focusable = false;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            Cursor = Cursors.Hand;
            SizeChanged += delegate { Relayout(); };
        }

        public void Relayout()
        {
            target = Math.Max(0, Math.Min(target, MaxOffset));
            offset = Math.Max(0, Math.Min(offset, MaxOffset));
            if (Selected >= 0) ScrollIntoView(Selected, true);
            InvalidateVisual();
        }

        double CellW { get { return ActualWidth / Cols; } }
        int Rows { get { return (Items.Count + Cols - 1) / Cols; } }
        double ContentH { get { return Rows * RowH; } }
        double MaxOffset { get { return Math.Max(0, ContentH - ActualHeight); } }

        // ---------- content ----------
        public void SetItems(List<Entry> items, int selected, bool resetScroll)
        {
            Items = items;
            Selected = items.Count == 0 ? -1 : Math.Max(0, Math.Min(selected, items.Count - 1));
            Hover = -1;
            if (resetScroll) { offset = 0; target = 0; StopAnim(); }
            else { target = Math.Max(0, Math.Min(target, MaxOffset)); offset = Math.Max(0, Math.Min(offset, MaxOffset)); }
            if (Selected >= 0) ScrollIntoView(Selected, resetScroll);
            InvalidateVisual();
        }

        public void Select(int i)
        {
            if (Items.Count == 0) return;
            Selected = Math.Max(0, Math.Min(i, Items.Count - 1));
            Hover = -1;
            ScrollIntoView(Selected, false);
            InvalidateVisual();
        }

        public Rect CellRect(int i)
        {
            int r = i / Cols, c = i % Cols;
            return new Rect(c * CellW, r * RowH - offset, CellW, RowH);
        }

        // ---------- scrolling ----------
        public void ScrollIntoView(int i, bool instant)
        {
            mouseScroll = false;
            double top = (i / Cols) * RowH;
            double h = ActualHeight > 0 ? ActualHeight : 300;
            double t = target;
            if (top < t) t = top;
            else if (top + RowH > t + h) t = top + RowH - h;
            target = Math.Max(0, Math.Min(t, Math.Max(0, ContentH - h)));
            if (instant) { offset = target; StopAnim(); }
            else StartAnim();
        }

        public void ScrollBy(double pixels)
        {
            mouseScroll = true;
            target = Math.Max(0, Math.Min(target + pixels, MaxOffset));
            StartAnim();
        }

        public void WheelNotches(int delta)   // delta: +120 per notch up
        {
            ScrollBy(-delta / 120.0 * RowH * 1.6);
        }

        void StartAnim()
        {
            if (animating) return;
            animating = true;
            lastTick = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnFrame;
        }

        void StopAnim()
        {
            if (!animating) return;
            animating = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        void OnFrame(object sender, EventArgs e)
        {
            long now = Stopwatch.GetTimestamp();
            double dt = (now - lastTick) / (double)Stopwatch.Frequency;
            lastTick = now;
            if (dt > 0.1) dt = 0.1;
            double k = 1 - Math.Exp(-dt * 20);
            offset += (target - offset) * k;
            if (Math.Abs(target - offset) < 0.4) { offset = target; StopAnim(); }
            // keep hover correct while content moves under a still mouse
            if (mouseScroll && lastMouse.X >= 0 && !dragging) UpdateHover(lastMouse, false);
            InvalidateVisual();
        }

        // ---------- scrollbar geometry ----------
        bool HasBar { get { return MaxOffset > 0; } }

        Rect ThumbRect()
        {
            double h = ActualHeight;
            double th = Math.Max(28, h * h / ContentH);
            double max = MaxOffset;
            double y = max <= 0 ? 0 : offset / max * (h - th);
            return new Rect(ActualWidth - (overBar || dragging ? 7 : 4), y, overBar || dragging ? 5 : 2.5, th);
        }

        // ---------- drawing ----------
        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            dc.DrawRectangle(hit, null, new Rect(0, 0, w, h));   // makes the whole area clickable
            if (Items.Count == 0)
            {
                if (EmptyText.Length > 0)
                {
                    FormattedText ft = new FormattedText(EmptyText, CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, face, 13, dimText);
                    ft.TextAlignment = TextAlignment.Center;
                    ft.MaxTextWidth = Math.Max(10, w - 40);
                    dc.DrawText(ft, new Point(20, h / 2 - 20));
                }
                return;
            }
            double cw = CellW;
            int first = Math.Max(0, (int)Math.Floor(offset / RowH));
            int last = Math.Min(Rows - 1, (int)Math.Floor((offset + h) / RowH));
            for (int r = first; r <= last; r++)
            {
                for (int c = 0; c < Cols; c++)
                {
                    int i = r * Cols + c;
                    if (i >= Items.Count) break;
                    Rect cell = new Rect(c * cw, r * RowH - offset, cw, RowH);
                    Rect box = new Rect(cell.X + 2, cell.Y + 2, cell.Width - 4, cell.Height - 4);
                    if (i == Selected) dc.DrawRoundedRectangle(selFill, selPen, box, 6, 6);
                    else if (i == Hover) dc.DrawRoundedRectangle(hoverFill, null, box, 6, 6);
                    ImageSource img = Art.Get(Items[i].Emoji);
                    if (img != null)
                        dc.DrawImage(img, new Rect(cell.X + (cw - IconSize) / 2, cell.Y + (RowH - IconSize) / 2, IconSize, IconSize));
                }
            }
            if (HasBar)
                dc.DrawRoundedRectangle(overBar || dragging ? barBrush : barBrushIdle, null, ThumbRect(), 2, 2);
        }

        // ---------- mouse ----------
        int IndexAt(Point p)
        {
            if (p.X < 0 || p.Y < 0 || p.X >= ActualWidth || p.Y >= ActualHeight) return -1;
            int c = (int)(p.X / CellW);
            int r = (int)Math.Floor((p.Y + offset) / RowH);
            if (c >= Cols || r < 0) return -1;
            int i = r * Cols + c;
            return i < Items.Count ? i : -1;
        }

        void UpdateHover(Point p, bool fromMove)
        {
            int i = IndexAt(p);
            if (HasBar && p.X >= ActualWidth - BarZone) i = -1;
            if (i != Hover)
            {
                Hover = i;
                InvalidateVisual();
                Action<int> h = HoverChanged;
                if (h != null) h(i);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Point p = e.GetPosition(this);
            if (dragging)
            {
                double th = ThumbRect().Height;
                double trackH = ActualHeight - th;
                if (trackH > 0)
                {
                    double y = Math.Max(0, Math.Min(p.Y - dragGrab, trackH));
                    offset = target = y / trackH * MaxOffset;
                    InvalidateVisual();
                }
                return;
            }
            bool nb = HasBar && p.X >= ActualWidth - BarZone;
            if (nb != overBar) { overBar = nb; InvalidateVisual(); }
            // only a real mouse movement may override the keyboard selection's name
            if (Math.Abs(p.X - lastMouse.X) < 0.5 && Math.Abs(p.Y - lastMouse.Y) < 0.5) return;
            lastMouse = p;
            UpdateHover(p, true);
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            lastMouse = new Point(-1, -1);
            if (overBar) { overBar = false; InvalidateVisual(); }
            if (!dragging) UpdateHover(new Point(-1, -1), false);
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            Point p = e.GetPosition(this);
            e.Handled = true;
            if (e.ChangedButton == MouseButton.Left && HasBar && p.X >= ActualWidth - BarZone)
            {
                Rect t = ThumbRect();
                if (p.Y >= t.Y && p.Y <= t.Bottom) { dragging = true; dragGrab = p.Y - t.Y; CaptureMouse(); }
                else ScrollBy(p.Y < t.Y ? -ActualHeight * 0.9 : ActualHeight * 0.9);
                return;
            }
            int i = IndexAt(p);
            if (i < 0) return;
            Selected = i;
            InvalidateVisual();
            Action<int, bool> h = Clicked;
            if (h != null) h(i, e.ChangedButton == MouseButton.Right);
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            if (dragging) { dragging = false; ReleaseMouseCapture(); InvalidateVisual(); }
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            WheelNotches(e.Delta);
            e.Handled = true;
        }
    }
}
