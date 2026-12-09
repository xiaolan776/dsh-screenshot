// DshShot — WeChat-style full-screen capture overlay for the DeepSeek Harness
// screenshot plugin. Compiled with C# 5 by Add-Type inside the plugin's
// PowerShell helper (see index.js), so this file must stay C# 5 compatible:
// no string interpolation, no expression-bodied members, no null-conditional
// operators, no auto-property initializers.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace DshShot
{
    /** Annotation kinds the toolbar offers. */
    public enum ToolKind { Rect, Ellipse, Arrow, Pen, Text, Mosaic, Number }

    /** One committed annotation, in frame coordinates. */
    public sealed class Shape
    {
        public ToolKind Kind;
        public Point Start;
        public Point End;
        public List<Point> Points = new List<Point>();
        public string Text = "";
        public Color Stroke = Color.Red;
        public float TextSize = 15f;
        public int Number;
    }

    /** One toolbar hit area. */
    public sealed class Btn
    {
        public string Id;
        public Rectangle Rect;
    }

    /** Windows interop: find, minimize and restore the Harness main window. */
    public static class Win
    {
        private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern int GetWindowTextLength(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder text, int capacity);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out WindowBox box);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int command);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowBox
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        /** Main-window class of the Electron shell. */
        private const string MainWindowClass = "Chrome_WidgetWin_1";
        /** Harness window owner process name. */
        private const string HarnessProcess = "DeepSeek Harness";
        private const int SW_MINIMIZE = 6;
        private const int SW_RESTORE = 9;

        /** Make this process DPI aware so every coordinate is a physical pixel. */
        public static void MakeDpiAware()
        {
            try { SetProcessDPIAware(); }
            catch { }
        }

        /** Largest visible titled Harness window, or 0 when none is on screen. */
        public static long FindMainWindow()
        {
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsWindowVisible(hWnd)) return true;
                if (GetWindowTextLength(hWnd) <= 0) return true;
                StringBuilder cls = new StringBuilder(256);
                GetClassName(hWnd, cls, cls.Capacity);
                if (cls.ToString() != MainWindowClass) return true;
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                string name;
                try { name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; }
                catch { return true; }
                if (!string.Equals(name, HarnessProcess, StringComparison.OrdinalIgnoreCase)) return true;
                WindowBox box;
                if (!GetWindowRect(hWnd, out box)) return true;
                long area = (long)(box.Right - box.Left) * (long)(box.Bottom - box.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    best = hWnd;
                }
                return true;
            }, IntPtr.Zero);
            return best.ToInt64();
        }

        /** Minimize the Harness main window; returns its handle, or 0 when it is gone. */
        public static long HideMainWindow()
        {
            long handle = FindMainWindow();
            if (handle == 0) return 0;
            ShowWindow(new IntPtr(handle), SW_MINIMIZE);
            return handle;
        }

        /** Bring one minimized window back and focus it. */
        public static void Restore(long handle)
        {
            if (handle == 0) return;
            ShowWindow(new IntPtr(handle), SW_RESTORE);
            SetForegroundWindow(new IntPtr(handle));
        }

        /** Activate one window without changing its state. */
        public static void Focus(long handle)
        {
            if (handle == 0) return;
            SetForegroundWindow(new IntPtr(handle));
        }
    }

    /** WeChat's own palette, metrics, and display scale. */
    public static class Look
    {
        public static readonly Color Accent = Color.FromArgb(7, 193, 96);
        public static readonly Color Text = Color.FromArgb(31, 35, 41);
        public static readonly Color Muted = Color.FromArgb(120, 128, 138);
        public static readonly Color Line = Color.FromArgb(219, 224, 230);
        public static readonly Color BarFill = Color.FromArgb(255, 255, 255);
        public static readonly Color Veil = Color.FromArgb(120, 0, 0, 0);
        public static readonly Color CheckFill = Color.FromArgb(47, 111, 219);
        public static readonly Color Red = Color.FromArgb(230, 67, 64);
        public static readonly Color Amber = Color.FromArgb(245, 194, 67);
        public static readonly Color Green = Color.FromArgb(7, 193, 96);
        public static readonly Color Blue = Color.FromArgb(47, 128, 237);

        /**
         * Device pixels per logical pixel. The process is DPI aware, so every
         * coordinate is physical; the whole overlay is drawn in logical units
         * multiplied by this factor, which keeps it the same visual size on a
         * 100% and a 200% display.
         */
        public static float Scale = 1f;

        /** Read the desktop DPI and adopt it as the UI scale. */
        public static void ReadScale()
        {
            try
            {
                using (Graphics probe = Graphics.FromHwnd(IntPtr.Zero))
                {
                    float scale = probe.DpiX / 96f;
                    Scale = Math.Min(4f, Math.Max(1f, scale));
                }
            }
            catch
            {
                Scale = 1f;
            }
        }

        /** One logical length in device pixels. */
        public static int Px(int value)
        {
            return (int)Math.Round(value * Scale);
        }

        /** One logical font size in device pixels. */
        public static float FontPx(float value)
        {
            return value * Scale;
        }

        public static int BarHeight { get { return Px(40); } }
        public static int Button { get { return Px(30); } }
        public static int Icon { get { return Px(18); } }
        public static int HandleHalf { get { return Px(4); } }
        public static int MosaicBlock { get { return Math.Max(3, Px(9)); } }
    }

    /** Drawing helpers shared by the live overlay and the headless renders. */
    public static class Ink
    {
        /** Stroke width of every annotation, in logical pixels. */
        public const float Width = 3f;

        /** @param ctx - target surface. @param shape - annotation to draw. */
        public static void Draw(Graphics ctx, Shape shape)
        {
            if (shape.Kind == ToolKind.Mosaic)
            {
                // Live paints sample the frozen frame; Compose samples its own
                // canvas so earlier annotations are covered too.
                return;
            }
            if (shape.Kind == ToolKind.Number)
            {
                DrawNumber(ctx, shape);
                return;
            }
            using (Pen pen = new Pen(shape.Stroke, Width * Look.Scale))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                switch (shape.Kind)
                {
                    case ToolKind.Rect:
                        ctx.DrawRectangle(pen, Box(shape.Start, shape.End));
                        break;
                    case ToolKind.Ellipse:
                        ctx.DrawEllipse(pen, Box(shape.Start, shape.End));
                        break;
                    case ToolKind.Arrow:
                        DrawArrow(ctx, pen, shape.Start, shape.End);
                        break;
                    case ToolKind.Pen:
                        if (shape.Points.Count > 1) ctx.DrawLines(pen, shape.Points.ToArray());
                        break;
                    case ToolKind.Text:
                        if (shape.Text.Length > 0)
                        {
                            using (Font font = new Font("Microsoft YaHei UI", Look.FontPx(shape.TextSize), FontStyle.Regular, GraphicsUnit.Pixel))
                            using (SolidBrush brush = new SolidBrush(shape.Stroke))
                            {
                                ctx.DrawString(shape.Text, font, brush, shape.Start.X, shape.Start.Y);
                            }
                        }
                        break;
                }
            }
        }

        /** Numbered callout: filled disc with a white digit. */
        private static void DrawNumber(Graphics ctx, Shape shape)
        {
            Rectangle box = ShapeBox(shape);
            using (SolidBrush fill = new SolidBrush(shape.Stroke))
            {
                ctx.FillEllipse(fill, box);
            }
            using (Font font = new Font("Microsoft YaHei UI", Look.FontPx(13f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (SolidBrush white = new SolidBrush(Color.White))
            using (StringFormat format = new StringFormat())
            {
                format.Alignment = StringAlignment.Center;
                format.LineAlignment = StringAlignment.Center;
                ctx.DrawString(shape.Number.ToString(), font, white, box, format);
            }
        }

        /** Square box around a numbered callout (Mosaic and Number share it). */
        public static Rectangle ShapeBox(Shape shape)
        {
            Rectangle box = Box(shape.Start, shape.End);
            if (shape.Kind == ToolKind.Number && box.Width < Look.Px(24))
            {
                int radius = Look.Px(12);
                box = new Rectangle(shape.Start.X - radius, shape.Start.Y - radius, radius * 2, radius * 2);
            }
            return box;
        }

        /** Axis-aligned rectangle between two points. */
        public static Rectangle Box(Point a, Point b)
        {
            int x = Math.Min(a.X, b.X);
            int y = Math.Min(a.Y, b.Y);
            return new Rectangle(x, y, Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
        }

        /** Straight shaft plus a solid head. */
        private static void DrawArrow(Graphics ctx, Pen pen, Point from, Point to)
        {
            ctx.DrawLine(pen, from, to);
            double angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
            float size = (12f + Width * 2f) * Look.Scale;
            PointF left = new PointF(
                (float)(to.X - size * Math.Cos(angle - 0.42)),
                (float)(to.Y - size * Math.Sin(angle - 0.42)));
            PointF right = new PointF(
                (float)(to.X - size * Math.Cos(angle + 0.42)),
                (float)(to.Y - size * Math.Sin(angle + 0.42)));
            using (SolidBrush head = new SolidBrush(pen.Color))
            {
                ctx.FillPolygon(head, new PointF[] { new PointF(to.X, to.Y), left, right });
            }
        }

        /** Pixel patch: downscale then blow up with nearest neighbour. */
        public static void Pixelate(Graphics target, Bitmap source, Rectangle sourceRect, Rectangle destRect)
        {
            int width = Math.Max(1, sourceRect.Width);
            int height = Math.Max(1, sourceRect.Height);
            int smallWidth = Math.Max(1, width / Look.MosaicBlock);
            int smallHeight = Math.Max(1, height / Look.MosaicBlock);
            using (Bitmap small = new Bitmap(smallWidth, smallHeight))
            {
                using (Graphics into = Graphics.FromImage(small))
                {
                    into.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    into.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    into.DrawImage(source, new Rectangle(0, 0, smallWidth, smallHeight),
                        sourceRect.X, sourceRect.Y, sourceRect.Width, sourceRect.Height, GraphicsUnit.Pixel);
                }
                InterpolationMode previous = target.InterpolationMode;
                PixelOffsetMode previousOffset = target.PixelOffsetMode;
                target.InterpolationMode = InterpolationMode.NearestNeighbor;
                target.PixelOffsetMode = PixelOffsetMode.Half;
                target.DrawImage(small, destRect);
                target.InterpolationMode = previous;
                target.PixelOffsetMode = previousOffset;
            }
        }

        /** Rounded rectangle path; the caller owns the returned path. */
        public static GraphicsPath Rounded(Rectangle box, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = radius * 2;
            if (box.Width < d || box.Height < d)
            {
                path.AddRectangle(box);
                return path;
            }
            path.AddArc(box.Left, box.Top, d, d, 180, 90);
            path.AddArc(box.Right - d, box.Top, d, d, 270, 90);
            path.AddArc(box.Right - d, box.Bottom - d, d, d, 0, 90);
            path.AddArc(box.Left, box.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    /** The full-screen selector: frozen desktop, selection handles, annotations, WeChat toolbar. */
    public sealed class ShotForm : Form
    {
        private readonly Bitmap frame;
        private readonly bool english;
        private Rectangle sel = Rectangle.Empty;
        private readonly List<Shape> shapes = new List<Shape>();
        private readonly List<Shape> history = new List<Shape>();
        private readonly List<Btn> buttons = new List<Btn>();
        private ToolKind tool = ToolKind.Rect;
        private bool toolActive;
        private Color stroke = Look.Red;
        private int nextNumber = 1;

        private int dragMode;
        private Point dragFrom;
        private Point dragTo;
        private int resizeHandle = -1;
        private Rectangle resizeBase;
        private Point moveFrom;
        private Rectangle moveBase;
        private Shape active;
        private TextBox editing;
        private Point editAnchor;
        private Point pointer;
        private bool hasPointer;
        private int hover = -1;

        private const int ModeNone = 0;
        private const int ModeNew = 1;
        private const int ModeResize = 2;
        private const int ModeMove = 3;
        private const int ModeDraw = 4;

        /** `done`, `cancel`, `copied`, or `saved`. */
        public string Outcome = "cancel";
        /** Where a confirmed crop is written. */
        public string OutputPath;

        /** @param frozen - frozen desktop frame. @param bounds - virtual screen. @param englishUi - English labels. */
        public ShotForm(Bitmap frozen, Rectangle bounds, bool englishUi)
        {
            frame = frozen;
            english = englishUi;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            TopMost = true;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;
            BackColor = Color.Black;
            Cursor = Cursors.Cross;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Activate();
            try { Win.Focus(Handle.ToInt64()); }
            catch { }
        }

        private string Label(string zh, string en)
        {
            return english ? en : zh;
        }

        // ---------------------------------------------------------------- paint

        protected override void OnPaint(PaintEventArgs e)
        {
            RenderTo(e.Graphics);
        }

        /** Paint the complete overlay; the self test renders through the same code. */
        public void RenderTo(Graphics ctx)
        {
            ctx.InterpolationMode = InterpolationMode.NearestNeighbor;
            ctx.PixelOffsetMode = PixelOffsetMode.Half;
            ctx.DrawImage(frame, new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
            Rectangle area = sel;
            if (area.IsEmpty && dragMode == ModeNew) area = Ink.Box(dragFrom, dragTo);
            if (area.IsEmpty)
            {
                using (SolidBrush veil = new SolidBrush(Look.Veil)) ctx.FillRectangle(veil, ClientRectangle);
                DrawHint(ctx);
                if (hasPointer && dragMode == ModeNew) DrawLoupe(ctx);
                return;
            }
            DrawVeilOutside(ctx, area);
            if (!sel.IsEmpty)
            {
                GraphicsState state = ctx.Save();
                ctx.SetClip(sel, CombineMode.Intersect);
                for (int i = 0; i < shapes.Count; i++) DrawShape(ctx, shapes[i]);
                if (active != null) DrawShape(ctx, active);
                ctx.Restore(state);
            }
            DrawSelection(ctx, area, !sel.IsEmpty);
            DrawSizeBadge(ctx, area);
            DrawToolbar(ctx);
            if (dragMode == ModeNew) DrawLoupe(ctx);
        }

        /** Headless render of one fixed state: selection, sample annotations, open toolbar. */
        public void RenderStill(Graphics ctx)
        {
            RenderTo(ctx);
        }

        /** Annotations that need the live frame (mosaic) are split out here. */
        private void DrawShape(Graphics ctx, Shape shape)
        {
            if (shape.Kind == ToolKind.Mosaic)
            {
                Rectangle box = Ink.ShapeBox(shape);
                if (box.Width >= 2 && box.Height >= 2) Ink.Pixelate(ctx, frame, box, box);
                return;
            }
            Ink.Draw(ctx, shape);
        }

        /** Dim everything outside one area. */
        private void DrawVeilOutside(Graphics ctx, Rectangle area)
        {
            using (SolidBrush veil = new SolidBrush(Look.Veil))
            {
                ctx.FillRectangle(veil, 0, 0, ClientSize.Width, area.Top);
                ctx.FillRectangle(veil, 0, area.Bottom, ClientSize.Width, ClientSize.Height - area.Bottom);
                ctx.FillRectangle(veil, 0, area.Top, area.Left, area.Height);
                ctx.FillRectangle(veil, area.Right, area.Top, ClientSize.Width - area.Right, area.Height);
            }
        }

        /** Centered instruction shown before a selection exists. */
        private void DrawHint(Graphics ctx)
        {
            string hint = Label("拖动鼠标选择截图区域 · Esc 取消", "Drag to select a region · Esc cancels");
            using (Font font = new Font("Microsoft YaHei UI", Look.FontPx(15f), FontStyle.Regular, GraphicsUnit.Pixel))
            {
                Size size = TextRenderer.MeasureText(hint, font);
                Rectangle box = new Rectangle(
                    (ClientSize.Width - size.Width) / 2 - Look.Px(18),
                    (ClientSize.Height - size.Height) / 2 - Look.Px(12),
                    size.Width + Look.Px(36),
                    size.Height + Look.Px(24));
                using (GraphicsPath path = Ink.Rounded(box, Look.Px(10)))
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(190, 28, 30, 34)))
                using (Pen line = new Pen(Color.FromArgb(60, 255, 255, 255)))
                {
                    ctx.FillPath(fill, path);
                    ctx.DrawPath(line, path);
                }
                TextRenderer.DrawText(ctx, hint, font, box, Color.FromArgb(238, 244, 250),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        /** WeChat's green edge plus its eight white resize handles. */
        private void DrawSelection(Graphics ctx, Rectangle area, bool handles)
        {
            using (Pen edge = new Pen(Look.Accent, 1.5f * Look.Scale))
            {
                ctx.DrawRectangle(edge, area.Left, area.Top, area.Width - 1, area.Height - 1);
            }
            if (!handles) return;
            Rectangle[] boxes = HandleBoxes();
            using (SolidBrush fill = new SolidBrush(Color.White))
            using (Pen edge = new Pen(Look.Accent, 1.5f * Look.Scale))
            {
                for (int i = 0; i < boxes.Length; i++)
                {
                    Rectangle glyph = boxes[i];
                    glyph.Inflate(-Look.Px(1), -Look.Px(1));
                    ctx.FillRectangle(fill, glyph);
                    ctx.DrawRectangle(edge, glyph.Left, glyph.Top, glyph.Width - 1, glyph.Height - 1);
                }
            }
        }

        /** WeChat prints the crop size just above the selection's left edge. */
        private void DrawSizeBadge(Graphics ctx, Rectangle area)
        {
            string text = area.Width.ToString() + " × " + area.Height.ToString();
            using (Font font = new Font("Microsoft YaHei UI", Look.FontPx(12f), FontStyle.Regular, GraphicsUnit.Pixel))
            {
                Size size = TextRenderer.MeasureText(text, font);
                int top = area.Top - size.Height - Look.Px(10);
                if (top < Look.Px(4)) top = area.Top + Look.Px(4);
                Rectangle box = new Rectangle(
                    area.Left,
                    top,
                    size.Width + Look.Px(16),
                    size.Height + Look.Px(6));
                using (GraphicsPath path = Ink.Rounded(box, Look.Px(6)))
                using (SolidBrush fill = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
                {
                    ctx.FillPath(fill, path);
                }
                TextRenderer.DrawText(ctx, text, font, box, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        /** Small zoom window that follows the cursor while a region is dragged. */
        private void DrawLoupe(Graphics ctx)
        {
            int size = Look.Px(112);
            int zoom = 6;
            int source = Math.Max(6, size / zoom);
            int offset = Look.Px(18);
            int left = pointer.X + offset;
            int top = pointer.Y + offset;
            if (left + size > ClientSize.Width - Look.Px(8)) left = pointer.X - size - offset;
            if (top + size > ClientSize.Height - Look.Px(8)) top = pointer.Y - size - offset;
            if (left < Look.Px(8)) left = Look.Px(8);
            if (top < Look.Px(8)) top = Look.Px(8);
            Rectangle box = new Rectangle(left, top, size, size);
            Rectangle from = new Rectangle(pointer.X - source / 2, pointer.Y - source / 2, source, source);
            using (SolidBrush fill = new SolidBrush(Color.White))
            {
                ctx.FillRectangle(fill, box);
            }
            ctx.SetClip(box, CombineMode.Intersect);
            ctx.InterpolationMode = InterpolationMode.NearestNeighbor;
            ctx.PixelOffsetMode = PixelOffsetMode.Half;
            ctx.DrawImage(frame, box, from.X, from.Y, from.Width, from.Height, GraphicsUnit.Pixel);
            ctx.ResetClip();
            using (Pen cross = new Pen(Color.FromArgb(160, 0, 0, 0), Math.Max(1f, Look.Scale)))
            {
                ctx.DrawLine(cross, box.Left + size / 2, box.Top, box.Left + size / 2, box.Bottom);
                ctx.DrawLine(cross, box.Left, box.Top + size / 2, box.Right, box.Top + size / 2);
            }
            using (Pen edge = new Pen(Look.Accent, 1.5f * Look.Scale))
            {
                ctx.DrawRectangle(edge, box.Left, box.Top, box.Width - 1, box.Height - 1);
            }
        }

        // -------------------------------------------------------------- toolbar

        /** Button ids in WeChat order: tools, colors, history, output, confirm. */
        private static readonly string[] ToolIds = new string[]
        {
            "rect", "ellipse", "arrow", "pen", "text", "mosaic", "number"
        };
        private static readonly string[] HistoryIds = new string[] { "undo", "redo" };
        private static readonly string[] OutputIds = new string[] { "save", "copy" };
        private static readonly Color[] Colors = new Color[]
        {
            Look.Red, Look.Amber, Look.Green, Look.Blue
        };

        /** Lay the bar out against the selection and paint it. */
        private void DrawToolbar(Graphics ctx)
        {
            List<Btn> relative = LayoutToolbar();
            if (relative.Count == 0) return;
            Rectangle bar = BarRect(relative);
            for (int i = 0; i < relative.Count; i++)
            {
                relative[i].Rect.Offset(bar.Left, bar.Top);
            }
            buttons.Clear();
            buttons.AddRange(relative);
            using (GraphicsPath shadow = Ink.Rounded(new Rectangle(bar.Left + Look.Px(1), bar.Top + Look.Px(2), bar.Width, bar.Height), Look.Px(9)))
            using (SolidBrush soft = new SolidBrush(Color.FromArgb(38, 0, 0, 0)))
            {
                ctx.FillPath(soft, shadow);
            }
            using (GraphicsPath path = Ink.Rounded(bar, Look.Px(9)))
            using (SolidBrush fill = new SolidBrush(Look.BarFill))
            using (Pen line = new Pen(Look.Line, Math.Max(1f, Look.Scale)))
            {
                ctx.FillPath(fill, path);
                ctx.DrawPath(line, path);
            }
            for (int i = 0; i < relative.Count; i++)
            {
                DrawItem(ctx, relative[i], i);
            }
        }

        /** Selection-aware position: right-aligned below it, above when the screen ends. */
        private Rectangle BarRect(List<Btn> items)
        {
            Rectangle first = items[0].Rect;
            Rectangle last = items[items.Count - 1].Rect;
            int gap = Look.Px(8);
            int width = last.Right - first.Left + Look.Px(20);
            int left = sel.Right - width;
            int top = sel.Bottom + gap;
            if (top + Look.BarHeight > ClientSize.Height - gap)
            {
                top = sel.Top - Look.BarHeight - gap;
                if (top < gap) top = Math.Max(gap, sel.Bottom + gap);
            }
            if (left < gap) left = gap;
            if (left + width > ClientSize.Width - gap) left = Math.Max(gap, ClientSize.Width - width - gap);
            return new Rectangle(left, top, width, Look.BarHeight);
        }

        /** Build every button rectangle relative to the bar's top-left. */
        private List<Btn> LayoutToolbar()
        {
            List<Btn> items = new List<Btn>();
            if (sel.IsEmpty) return items;
            int x = Look.Px(10);
            int y = (Look.BarHeight - Look.Button) / 2;
            for (int i = 0; i < ToolIds.Length; i++)
            {
                items.Add(Make(ToolIds[i], ref x, y, Look.Button));
            }
            items.Add(Separator(ref x, y));
            int dot = Look.Px(18);
            for (int i = 0; i < Colors.Length; i++)
            {
                Btn color = new Btn();
                color.Id = "color" + i.ToString();
                color.Rect = new Rectangle(x + Look.Px(2), (Look.BarHeight - dot) / 2, dot, dot);
                items.Add(color);
                x += dot + Look.Px(4);
            }
            items.Add(Separator(ref x, y));
            for (int i = 0; i < HistoryIds.Length; i++) items.Add(Make(HistoryIds[i], ref x, y, Look.Button));
            x += Look.Px(4);
            for (int i = 0; i < OutputIds.Length; i++) items.Add(Make(OutputIds[i], ref x, y, Look.Button));
            items.Add(Separator(ref x, y));
            items.Add(Make("cancel", ref x, y, Look.Button));
            items.Add(Make("ok", ref x, y, Look.Button + Look.Px(4)));
            return items;
        }

        /** Thin group divider between tool, colour, and action runs. */
        private static Btn Separator(ref int x, int y)
        {
            x += Look.Px(5);
            Btn item = new Btn();
            item.Id = "sep";
            item.Rect = new Rectangle(x, y, Math.Max(1, Look.Px(1)), Look.Button);
            x += Math.Max(1, Look.Px(1)) + Look.Px(5);
            return item;
        }

        private static Btn Make(string id, ref int x, int y, int size)
        {
            Btn item = new Btn();
            item.Id = id;
            item.Rect = new Rectangle(x, y, size, size);
            x += size + Look.Px(2);
            return item;
        }

        /** One button: hover plate, active tool plate, or a glyph. */
        private void DrawItem(Graphics ctx, Btn item, int index)
        {
            Rectangle box = item.Rect;
            int inset = Look.Px(1);
            if (item.Id == "sep")
            {
                using (SolidBrush line = new SolidBrush(Look.Line))
                {
                    ctx.FillRectangle(line, box.Left, box.Top + Look.Px(7),
                        Math.Max(1, box.Width), box.Height - Look.Px(14));
                }
                return;
            }
            if (item.Id == "ok")
            {
                using (SolidBrush fill = new SolidBrush(Look.CheckFill))
                {
                    ctx.FillEllipse(fill, box.Left + inset, box.Top + inset, box.Width - inset * 2, box.Height - inset * 2);
                }
                DrawGlyph(ctx, "ok", box, Color.White);
                return;
            }
            if (item.Id.StartsWith("color"))
            {
                int which = item.Id[5] - '0';
                Color dot = Colors[which];
                int pad = Look.Px(3);
                Rectangle circle = new Rectangle(box.Left + pad, box.Top + pad, box.Width - pad * 2, box.Height - pad * 2);
                using (SolidBrush fill = new SolidBrush(dot)) ctx.FillEllipse(fill, circle);
                if (stroke.ToArgb() == dot.ToArgb())
                {
                    int ring = Look.Px(2);
                    using (Pen outline = new Pen(Look.Text, Math.Max(1f, Look.Scale * 1.4f)))
                    {
                        ctx.DrawEllipse(outline, circle.Left - ring, circle.Top - ring, circle.Width + ring * 2, circle.Height + ring * 2);
                    }
                }
                return;
            }
            bool plate = IsTool(item.Id) ? (toolActive && ToolOf(item.Id) == tool) : hover == index;
            if (plate)
            {
                using (GraphicsPath path = Ink.Rounded(box, Look.Px(7)))
                using (SolidBrush fill = new SolidBrush(IsTool(item.Id) ? Color.FromArgb(232, 246, 238) : Color.FromArgb(240, 242, 245)))
                {
                    ctx.FillPath(fill, path);
                }
            }
            Color ink = IsTool(item.Id) && toolActive && ToolOf(item.Id) == tool ? Look.Accent : Look.Text;
            DrawGlyph(ctx, item.Id, box, ink);
        }

        private static bool IsTool(string id)
        {
            for (int i = 0; i < ToolIds.Length; i++) if (ToolIds[i] == id) return true;
            return false;
        }

        private static ToolKind ToolOf(string id)
        {
            if (id == "ellipse") return ToolKind.Ellipse;
            if (id == "arrow") return ToolKind.Arrow;
            if (id == "pen") return ToolKind.Pen;
            if (id == "text") return ToolKind.Text;
            if (id == "mosaic") return ToolKind.Mosaic;
            if (id == "number") return ToolKind.Number;
            return ToolKind.Rect;
        }

        /** Vector glyphs in logical units, so no icon font is required. */
        private void DrawGlyph(Graphics ctx, string id, Rectangle box, Color color)
        {
            GraphicsState saved = ctx.Save();
            ctx.TranslateTransform(box.Left + box.Width / 2f, box.Top + box.Height / 2f);
            ctx.ScaleTransform(Look.Scale, Look.Scale);
            float cx = 0f;
            float cy = 0f;
            using (Pen pen = new Pen(color, 1.7f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                switch (id)
                {
                    case "rect":
                        ctx.DrawRectangle(pen, cx - 8, cy - 6, 16, 12);
                        break;
                    case "ellipse":
                        ctx.DrawEllipse(pen, cx - 8, cy - 6, 16, 12);
                        break;
                    case "arrow":
                        ctx.DrawLine(pen, cx - 8, cy + 7, cx + 6, cy - 5);
                        ctx.DrawLine(pen, cx + 7, cy - 6, cx + 1, cy - 6);
                        ctx.DrawLine(pen, cx + 7, cy - 6, cx + 7, cy);
                        break;
                    case "pen":
                        ctx.DrawLine(pen, cx - 6, cy + 7, cx + 6, cy - 5);
                        ctx.DrawLine(pen, cx - 7, cy + 8, cx - 2, cy + 7);
                        break;
                    case "text":
                        ctx.DrawLine(pen, cx - 7, cy - 6, cx + 7, cy - 6);
                        ctx.DrawLine(pen, cx, cy - 6, cx, cy + 7);
                        break;
                    case "mosaic":
                        using (SolidBrush fill = new SolidBrush(color))
                        {
                            for (int row = 0; row < 3; row++)
                            {
                                for (int col = 0; col < 3; col++)
                                {
                                    ctx.FillRectangle(fill, cx - 8 + col * 6, cy - 7 + row * 6, 5, 5);
                                }
                            }
                        }
                        break;
                    case "number":
                        ctx.DrawEllipse(pen, cx - 8, cy - 8, 16, 16);
                        using (Font font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (SolidBrush fill = new SolidBrush(color))
                        using (StringFormat format = new StringFormat())
                        {
                            format.Alignment = StringAlignment.Center;
                            format.LineAlignment = StringAlignment.Center;
                            ctx.DrawString("1", font, fill, new RectangleF(cx - 8, cy - 8, 16, 16), format);
                        }
                        break;
                    case "undo":
                    case "redo":
                        int dir = id == "undo" ? -1 : 1;
                        ctx.DrawArc(pen, cx - 8, cy - 7, 16, 14, dir < 0 ? 200 : 20, dir < 0 ? -230 : 230);
                        ctx.DrawLine(pen, cx + dir * 7, cy - 6, cx + dir * 7, cy);
                        ctx.DrawLine(pen, cx + dir * 7, cy - 6, cx + dir * 11.5f, cy - 3);
                        break;
                    case "save":
                        ctx.DrawLine(pen, cx, cy - 8, cx, cy + 3);
                        ctx.DrawLine(pen, cx, cy + 4, cx - 4, cy);
                        ctx.DrawLine(pen, cx, cy + 4, cx + 4, cy);
                        ctx.DrawLine(pen, cx - 7, cy + 8, cx + 7, cy + 8);
                        break;
                    case "copy":
                        ctx.DrawRectangle(pen, cx - 8, cy - 8, 11, 11);
                        ctx.DrawRectangle(pen, cx - 3, cy - 3, 11, 11);
                        break;
                    case "ok":
                        ctx.DrawLine(pen, cx - 5, cy + 1, cx - 1, cy + 5);
                        ctx.DrawLine(pen, cx - 1, cy + 5, cx + 6, cy - 5);
                        break;
                    case "cancel":
                        ctx.DrawLine(pen, cx - 5, cy - 5, cx + 5, cy + 5);
                        ctx.DrawLine(pen, cx + 5, cy - 5, cx - 5, cy + 5);
                        break;
                }
            }
            ctx.Restore(saved);
        }

        // --------------------------------------------------------------- handles

        /** Eight handle hit boxes, doubled for comfortable grabbing. */
        private Rectangle[] HandleBoxes()
        {
            int h = Look.HandleHalf;
            int midX = sel.Left + sel.Width / 2;
            int midY = sel.Top + sel.Height / 2;
            int right = sel.Right;
            int bottom = sel.Bottom;
            return new Rectangle[]
            {
                new Rectangle(sel.Left - h, sel.Top - h, h * 2 + 1, h * 2 + 1),
                new Rectangle(midX - h, sel.Top - h, h * 2 + 1, h * 2 + 1),
                new Rectangle(right - h, sel.Top - h, h * 2 + 1, h * 2 + 1),
                new Rectangle(right - h, midY - h, h * 2 + 1, h * 2 + 1),
                new Rectangle(right - h, bottom - h, h * 2 + 1, h * 2 + 1),
                new Rectangle(midX - h, bottom - h, h * 2 + 1, h * 2 + 1),
                new Rectangle(sel.Left - h, bottom - h, h * 2 + 1, h * 2 + 1),
                new Rectangle(sel.Left - h, midY - h, h * 2 + 1, h * 2 + 1),
            };
        }

        /** Handle under one point, or -1. */
        private int HandleAt(Point at)
        {
            if (sel.IsEmpty) return -1;
            Rectangle[] boxes = HandleBoxes();
            for (int i = 0; i < boxes.Length; i++)
            {
                Rectangle box = boxes[i];
                box.Inflate(3, 3);
                if (box.Contains(at)) return i;
            }
            return -1;
        }

        /** New selection rectangle after dragging one handle. */
        private static Rectangle Resized(Rectangle baseRect, int handle, int dx, int dy)
        {
            int left = baseRect.Left;
            int top = baseRect.Top;
            int right = baseRect.Right;
            int bottom = baseRect.Bottom;
            if (handle == 0 || handle == 6 || handle == 7) left += dx;
            if (handle == 2 || handle == 3 || handle == 4) right += dx;
            if (handle == 0 || handle == 1 || handle == 2) top += dy;
            if (handle == 4 || handle == 5 || handle == 6) bottom += dy;
            if (right - left < 8) { left = baseRect.Left; right = baseRect.Right; }
            if (bottom - top < 8) { top = baseRect.Top; bottom = baseRect.Bottom; }
            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        // ---------------------------------------------------------------- mouse

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Right)
            {
                CancelAll();
                return;
            }
            if (editing != null) CommitText();
            if (e.Button != MouseButtons.Left) return;
            if (!sel.IsEmpty)
            {
                for (int i = 0; i < buttons.Count; i++)
                {
                    if (!buttons[i].Rect.Contains(e.Location)) continue;
                    Perform(buttons[i].Id);
                    return;
                }
            }
            int handle = HandleAt(e.Location);
            if (handle >= 0)
            {
                dragMode = ModeResize;
                resizeHandle = handle;
                resizeBase = sel;
                dragFrom = e.Location;
                return;
            }
            if (sel.IsEmpty)
            {
                dragMode = ModeNew;
                dragFrom = e.Location;
                dragTo = e.Location;
                Invalidate();
                return;
            }
            if (!sel.Contains(e.Location)) return;
            // No tool picked yet: dragging inside moves the whole selection.
            if (!toolActive)
            {
                dragMode = ModeMove;
                moveFrom = e.Location;
                moveBase = sel;
                return;
            }
            if (tool == ToolKind.Text)
            {
                StartText(e.Location);
                return;
            }
            if (tool == ToolKind.Number)
            {
                Shape mark = new Shape();
                mark.Kind = ToolKind.Number;
                mark.Start = e.Location;
                mark.End = e.Location;
                mark.Stroke = stroke;
                mark.Number = nextNumber++;
                shapes.Add(mark);
                history.Clear();
                Invalidate();
                return;
            }
            dragMode = ModeDraw;
            active = new Shape();
            active.Kind = tool;
            active.Stroke = stroke;
            active.TextSize = 15f;
            active.Start = e.Location;
            active.End = e.Location;
            active.Points.Add(e.Location);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            pointer = e.Location;
            hasPointer = true;
            int was = hover;
            hover = -1;
            for (int i = 0; i < buttons.Count; i++)
            {
                if (buttons[i].Rect.Contains(e.Location)) { hover = i; break; }
            }
            Cursor next = CursorFor(e.Location);
            if (Cursor != next) Cursor = next;
            if (was != hover) Invalidate();
            switch (dragMode)
            {
                case ModeNew:
                    dragTo = Clamp(e.Location);
                    Invalidate();
                    return;
                case ModeResize:
                    sel = Resized(resizeBase, resizeHandle, e.X - dragFrom.X, e.Y - dragFrom.Y);
                    Invalidate();
                    return;
                case ModeMove:
                    int dx = e.X - moveFrom.X;
                    int dy = e.Y - moveFrom.Y;
                    sel = new Rectangle(moveBase.Left + dx, moveBase.Top + dy, moveBase.Width, moveBase.Height);
                    Invalidate();
                    return;
                case ModeDraw:
                    if (active == null) return;
                    active.End = Clamp(e.Location);
                    if (active.Kind == ToolKind.Pen) active.Points.Add(active.End);
                    Invalidate();
                    return;
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int mode = dragMode;
            dragMode = ModeNone;
            if (mode == ModeNew)
            {
                Rectangle box = Ink.Box(dragFrom, Clamp(e.Location));
                sel = box.Width < Look.Px(8) || box.Height < Look.Px(8) ? Rectangle.Empty : box;
                Invalidate();
                return;
            }
            if (mode == ModeDraw && active != null)
            {
                Shape finished = active;
                active = null;
                bool tiny = finished.Kind != ToolKind.Pen
                    && (Math.Abs(finished.End.X - finished.Start.X) < 4
                        || Math.Abs(finished.End.Y - finished.Start.Y) < 4);
                bool penEmpty = finished.Kind == ToolKind.Pen && finished.Points.Count < 2;
                if (!tiny && !penEmpty)
                {
                    shapes.Add(finished);
                    history.Clear();
                }
                Invalidate();
            }
        }

        protected override void OnDoubleClick(EventArgs e)
        {
            base.OnDoubleClick(e);
            Point at = PointToClient(Cursor.Position);
            if (sel.IsEmpty || !sel.Contains(at)) return;
            if (HandleAt(at) >= 0) return;
            for (int i = 0; i < buttons.Count; i++)
            {
                if (buttons[i].Rect.Contains(at) && buttons[i].Id != "sep") return;
            }
            DoOk();
        }

        private Point Clamp(Point at)
        {
            return new Point(
                Math.Min(Math.Max(at.X, 0), ClientSize.Width - 1),
                Math.Min(Math.Max(at.Y, 0), ClientSize.Height - 1));
        }

        /** Cursor for one point: resize arrows on handles, move inside, cross elsewhere. */
        private Cursor CursorFor(Point at)
        {
            if (sel.IsEmpty) return Cursors.Cross;
            int handle = HandleAt(at);
            if (handle == 0 || handle == 4) return Cursors.SizeNWSE;
            if (handle == 2 || handle == 6) return Cursors.SizeNESW;
            if (handle == 1 || handle == 5) return Cursors.SizeNS;
            if (handle == 3 || handle == 7) return Cursors.SizeWE;
            if (!sel.Contains(at)) return Cursors.Default;
            if (!toolActive) return Cursors.SizeAll;
            if (tool == ToolKind.Text) return Cursors.IBeam;
            return Cursors.Cross;
        }

        // -------------------------------------------------------------- toolbar

        /** Run one toolbar action by id. */
        private void Perform(string id)
        {
            if (id.StartsWith("color"))
            {
                stroke = Colors[id[5] - '0'];
                Invalidate();
                return;
            }
            if (IsTool(id))
            {
                tool = ToolOf(id);
                toolActive = true;
                Invalidate();
                return;
            }
            if (id == "undo") { Undo(); return; }
            if (id == "redo") { Redo(); return; }
            if (id == "save") { DoSave(); return; }
            if (id == "copy") { DoCopy(); return; }
            if (id == "ok") { DoOk(); return; }
            if (id == "cancel") { CancelAll(); return; }
        }

        private void Undo()
        {
            if (shapes.Count == 0) return;
            Shape last = shapes[shapes.Count - 1];
            shapes.RemoveAt(shapes.Count - 1);
            history.Add(last);
            if (last.Kind == ToolKind.Number && nextNumber > 1) nextNumber--;
            Invalidate();
        }

        private void Redo()
        {
            if (history.Count == 0) return;
            Shape last = history[history.Count - 1];
            history.RemoveAt(history.Count - 1);
            shapes.Add(last);
            if (last.Kind == ToolKind.Number) nextNumber++;
            Invalidate();
        }

        // ----------------------------------------------------------------- text

        /** Place an inline editor at one click point inside the selection. */
        private void StartText(Point at)
        {
            CommitText();
            editAnchor = at;
            TextBox box = new TextBox();
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Multiline = false;
            box.Font = new Font("Microsoft YaHei UI", Look.FontPx(14f), FontStyle.Regular, GraphicsUnit.Pixel);
            box.ForeColor = stroke;
            box.BackColor = Color.White;
            box.Width = Math.Min(Look.Px(240), Math.Max(Look.Px(120), sel.Right - at.X - Look.Px(4)));
            box.Location = at;
            box.KeyDown += OnTextKey;
            editing = box;
            Controls.Add(box);
            box.Focus();
            Invalidate();
        }

        private void OnTextKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                CancelText();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                CommitText();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        private void CommitText()
        {
            if (editing == null) return;
            string text = editing.Text.Trim();
            TextBox box = editing;
            editing = null;
            Controls.Remove(box);
            box.Dispose();
            if (text.Length > 0)
            {
                Shape shape = new Shape();
                shape.Kind = ToolKind.Text;
                shape.Text = text;
                shape.Start = new Point(editAnchor.X, editAnchor.Y - 2);
                shape.Stroke = stroke;
                shape.TextSize = 15f;
                shapes.Add(shape);
                history.Clear();
            }
            Invalidate();
        }

        private void CancelText()
        {
            if (editing == null) return;
            TextBox box = editing;
            editing = null;
            Controls.Remove(box);
            box.Dispose();
            Invalidate();
        }

        // --------------------------------------------------------------- finish

        /** Crop the selection with its annotations. */
        private Bitmap Crop()
        {
            using (Bitmap canvas = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics ctx = Graphics.FromImage(canvas))
                {
                    ctx.SmoothingMode = SmoothingMode.AntiAlias;
                    ctx.DrawImage(frame, 0, 0);
                    RenderAnnotations(ctx, canvas);
                }
                Bitmap output = new Bitmap(Math.Max(1, sel.Width), Math.Max(1, sel.Height), PixelFormat.Format24bppRgb);
                using (Graphics crop = Graphics.FromImage(output))
                {
                    crop.Clear(Color.Black);
                    crop.DrawImage(canvas, new Rectangle(0, 0, output.Width, output.Height),
                        sel.X, sel.Y, sel.Width, sel.Height, GraphicsUnit.Pixel);
                }
                return output;
            }
        }

        /** Draw every committed annotation onto a full-size canvas (mosaic samples it). */
        public void RenderAnnotations(Graphics ctx, Bitmap canvas)
        {
            for (int i = 0; i < shapes.Count; i++) DrawOnCanvas(ctx, canvas, shapes[i]);
        }

        /** Compose one annotation onto the full-size canvas (mosaic samples it). */
        private static void DrawOnCanvas(Graphics ctx, Bitmap canvas, Shape shape)
        {
            if (shape.Kind == ToolKind.Mosaic)
            {
                Rectangle box = Ink.ShapeBox(shape);
                if (box.Width >= 2 && box.Height >= 2) Ink.Pixelate(ctx, canvas, box, box);
                return;
            }
            Ink.Draw(ctx, shape);
        }

        private void DoOk()
        {
            if (sel.IsEmpty || OutputPath == null) { CancelAll(); return; }
            CommitText();
            using (Bitmap crop = Crop())
            {
                crop.Save(OutputPath, ImageFormat.Png);
            }
            Outcome = "done";
            Close();
        }

        private void DoCopy()
        {
            if (sel.IsEmpty) return;
            CommitText();
            using (Bitmap crop = Crop())
            {
                try
                {
                    Clipboard.SetImage(crop);
                    Outcome = "copied";
                }
                catch
                {
                    Outcome = "cancel";
                }
            }
            Close();
        }

        private void DoSave()
        {
            if (sel.IsEmpty) return;
            CommitText();
            using (Bitmap crop = Crop())
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = Label("保存截图", "Save screenshot");
                dialog.Filter = "PNG (*.png)|*.png";
                dialog.FileName = "screenshot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png";
                dialog.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    crop.Save(dialog.FileName, ImageFormat.Png);
                    Outcome = "saved";
                    Close();
                    return;
                }
            }
            Outcome = "cancel";
            Close();
        }

        /** Esc, right click, or the cancel button: leave without an image. */
        private void CancelAll()
        {
            Outcome = "cancel";
            Close();
        }

        // ------------------------------------------------------------- keyboard

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (editing != null) return base.ProcessCmdKey(ref msg, keyData);
            if (keyData == Keys.Escape)
            {
                CancelAll();
                return true;
            }
            if (keyData == Keys.Enter && !sel.IsEmpty)
            {
                DoOk();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Z))
            {
                Undo();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Y))
            {
                Redo();
                return true;
            }
            if (keyData == (Keys.Control | Keys.C) && !sel.IsEmpty)
            {
                DoCopy();
                return true;
            }
            if (keyData == (Keys.Control | Keys.S) && !sel.IsEmpty)
            {
                DoSave();
                return true;
            }
            if (!sel.IsEmpty && (keyData == Keys.Left || keyData == Keys.Right
                || keyData == Keys.Up || keyData == Keys.Down))
            {
                int step = (keyData & Keys.Shift) == Keys.Shift ? 10 : 1;
                int dx = keyData == Keys.Left ? -step : keyData == Keys.Right ? step : 0;
                int dy = keyData == Keys.Up ? -step : keyData == Keys.Down ? step : 0;
                sel = new Rectangle(sel.Left + dx, sel.Top + dy, sel.Width, sel.Height);
                Invalidate();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /** Test hook: preload a selection and sample annotations for a headless render. */
        public void DebugState(Rectangle box, bool annotated)
        {
            sel = box;
            tool = ToolKind.Pen;
            toolActive = true;
            stroke = Look.Red;
            pointer = new Point(box.Left + box.Width / 2, box.Top + box.Height / 2);
            hasPointer = false;
            if (!annotated) return;
            Shape rect = new Shape();
            rect.Kind = ToolKind.Rect;
            rect.Start = new Point(box.Left + 28, box.Top + 28);
            rect.End = new Point(box.Left + 230, box.Top + 140);
            rect.Stroke = Look.Red;
            shapes.Add(rect);

            Shape arrow = new Shape();
            arrow.Kind = ToolKind.Arrow;
            arrow.Start = new Point(box.Left + 60, box.Bottom - 70);
            arrow.End = new Point(box.Right - 60, box.Top + 90);
            arrow.Stroke = Look.Green;
            shapes.Add(arrow);

            Shape pen = new Shape();
            pen.Kind = ToolKind.Pen;
            pen.Stroke = Look.Blue;
            for (int i = 0; i < 48; i++)
            {
                pen.Points.Add(new Point(
                    box.Left + 80 + i * 6,
                    box.Top + 190 + (int)(26 * Math.Sin(i / 4.0))));
            }
            shapes.Add(pen);

            Shape mosaic = new Shape();
            mosaic.Kind = ToolKind.Mosaic;
            mosaic.Start = new Point(box.Right - 260, box.Bottom - 150);
            mosaic.End = new Point(box.Right - 120, box.Bottom - 70);
            shapes.Add(mosaic);

            Shape number = new Shape();
            number.Kind = ToolKind.Number;
            number.Start = new Point(box.Left + 300, box.Bottom - 120);
            number.End = number.Start;
            number.Number = 1;
            number.Stroke = Look.Red;
            shapes.Add(number);

            Shape text = new Shape();
            text.Kind = ToolKind.Text;
            text.Text = "备注：这里要改";
            text.Start = new Point(box.Left + 300, box.Top + 220);
            text.Stroke = Look.Amber;
            shapes.Add(text);
            nextNumber = 2;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) CancelText();
            base.Dispose(disposing);
        }
    }

    /** Process entry points used by the PowerShell helper. */
    public static class Entry
    {
        /** Show the selector over the frozen frame; returns done/cancel/copied/saved. */
        public static string Run(string framePath, string outputPath, bool english)
        {
            Win.MakeDpiAware();
            Look.ReadScale();
            using (Bitmap frozen = new Bitmap(framePath))
            {
                Rectangle screen = SystemInformation.VirtualScreen;
                Rectangle bounds = new Rectangle(screen.Left, screen.Top, frozen.Width, frozen.Height);
                using (ShotForm form = new ShotForm(frozen, bounds, english))
                {
                    form.OutputPath = outputPath;
                    form.ShowDialog();
                    return form.Outcome;
                }
            }
        }

        /** Headless composite of a synthetic crop; proves compile, paint and crop. */
        public static string SelfTest(string framePath, string outputPath)
        {
            Look.ReadScale();
            using (Bitmap frozen = new Bitmap(framePath))
            using (ShotForm form = new ShotForm(frozen, new Rectangle(0, 0, frozen.Width, frozen.Height), false))
            {
                form.ClientSize = new Size(frozen.Width, frozen.Height);
                Rectangle sel = new Rectangle(
                    frozen.Width / 5, frozen.Height / 5,
                    Math.Max(64, frozen.Width / 2), Math.Max(48, frozen.Height / 3));
                form.DebugState(sel, true);
                using (Bitmap output = RenderCrop(form, frozen, sel))
                {
                    output.Save(outputPath, ImageFormat.Png);
                    return output.Width.ToString() + "x" + output.Height.ToString();
                }
            }
        }

        /** Headless render of the whole overlay, for reviewing the UI without a window. */
        public static string RenderUI(string framePath, string outputPath, bool annotated)
        {
            Look.ReadScale();
            using (Bitmap frozen = new Bitmap(framePath))
            using (ShotForm form = new ShotForm(frozen, new Rectangle(0, 0, frozen.Width, frozen.Height), false))
            {
                form.ClientSize = new Size(frozen.Width, frozen.Height);
                Rectangle sel = new Rectangle(
                    frozen.Width / 6, frozen.Height / 5,
                    frozen.Width / 2, frozen.Height / 2);
                form.DebugState(sel, annotated);
                using (Bitmap canvas = new Bitmap(frozen.Width, frozen.Height))
                {
                    using (Graphics ctx = Graphics.FromImage(canvas))
                    {
                        ctx.SmoothingMode = SmoothingMode.AntiAlias;
                        form.RenderTo(ctx);
                    }
                    canvas.Save(outputPath, ImageFormat.Png);
                }
            }
            return "rendered";
        }

        /** Compose through the form so the headless paths share the live code. */
        private static Bitmap RenderCrop(ShotForm form, Bitmap frozen, Rectangle sel)
        {
            using (Bitmap canvas = new Bitmap(frozen.Width, frozen.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics ctx = Graphics.FromImage(canvas))
                {
                    ctx.SmoothingMode = SmoothingMode.AntiAlias;
                    ctx.DrawImage(frozen, 0, 0);
                    form.RenderAnnotations(ctx, canvas);
                }
                Bitmap output = new Bitmap(Math.Max(1, sel.Width), Math.Max(1, sel.Height), PixelFormat.Format24bppRgb);
                using (Graphics crop = Graphics.FromImage(output))
                {
                    crop.Clear(Color.Black);
                    crop.DrawImage(canvas, new Rectangle(0, 0, output.Width, output.Height),
                        sel.X, sel.Y, sel.Width, sel.Height, GraphicsUnit.Pixel);
                }
                return output;
            }
        }
    }
}
