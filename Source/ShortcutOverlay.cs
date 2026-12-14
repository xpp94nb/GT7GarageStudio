using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GT7GarageStudio
{
    // A paint-only window: no child controls, hooks, keyboard polling or input focus.
    internal sealed class ShortcutOverlay : Form
    {
        internal const int LogicalWidth = 360, LogicalHeight = 340;
        private const int NoActivate = 0x08000000, ToolWindow = 0x80, Transparent = 0x20;
        private float currentFov = 50, currentEv;
        private bool cameraEnabled, hasGameBounds;
        private Rectangle desiredBounds;
        private Rectangle appliedBounds;
        private bool boundsApplied;

        internal ShortcutOverlay()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false;
            // Pin natively with NOACTIVATE. WinForms' TopMost property performs
            // an activating SetWindowPos when the first handle is created.
            StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(25, 31, 43); Opacity = .91; TabStop = false;
            SetStyle(ControlStyles.Selectable, false);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            ClientSize = new Size(LogicalWidth, LogicalHeight);
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams value = base.CreateParams; value.ExStyle |= NoActivate | ToolWindow | Transparent | 0x8; return value; }
        }
        internal void SetState(float fov, float ev, bool enabled)
        {
            if (currentFov == fov && currentEv == ev && cameraEnabled == enabled) return;
            currentFov = fov; currentEv = ev; cameraEnabled = enabled; Invalidate();
        }
        internal void SetGameBounds(Rectangle screenClient, float dpiScale = 1f)
        {
            if (IsDisposed) return;
            hasGameBounds = screenClient.Width >= 48 && screenClient.Height >= 48;
            if (!hasGameBounds) { SetVisible(false); return; }
            Rectangle previous = desiredBounds;
            desiredBounds = CalculateBounds(screenClient, dpiScale);
            if (!IsHandleCreated) { if (Bounds != desiredBounds) Bounds = desiredBounds; }
            else if (previous != desiredBounds) ApplyBounds(false);
        }
        internal void SetVisible(bool visible)
        {
            if (IsDisposed) return;
            if (!visible || !hasGameBounds)
            {
                if (IsHandleCreated && Native.IsWindowVisible(Handle)) Native.ShowWindow(Handle, 0);
                return;
            }
            IntPtr window = Handle;
            bool shown = Native.IsWindowVisible(window);
            // Pin once when shown/re-shown, or when its actual requested bounds
            // change. Idle 16ms status refreshes never reorder/show the window.
            ApplyBounds(!shown);
            if (!shown) Native.ShowWindow(window, 4); // SW_SHOWNOACTIVATE
        }
        private void ApplyBounds(bool force)
        {
            if (!force && boundsApplied && appliedBounds == desiredBounds) return;
            if (Native.SetWindowPos(Handle, new IntPtr(-1), desiredBounds.X, desiredBounds.Y,
                desiredBounds.Width, desiredBounds.Height, 0x10 | 0x200)) // NOACTIVATE | NOOWNERZORDER
            { appliedBounds = desiredBounds; boundsApplied = true; }
        }
        protected override void OnHandleDestroyed(EventArgs args)
        {
            boundsApplied = false;
            base.OnHandleDestroyed(args);
        }
        internal static Rectangle CalculateBounds(Rectangle screenClient, float dpiScale = 1f)
        {
            if (screenClient.Width < 48 || screenClient.Height < 48) return Rectangle.Empty;
            // A system-DPI-aware caller supplies physical screen coordinates.
            // Preserve the original layout's logical preferred size/margins,
            // then fit their physical counterpart into that same client.
            // Invalid presentation metadata falls back to the 100% layout;
            // it must never turn a cosmetic update into a session failure.
            double dpi = Single.IsNaN(dpiScale) || Single.IsInfinity(dpiScale) || dpiScale <= 0 ? 1 : dpiScale;
            int side = Math.Min(screenClient.Width, screenClient.Height);
            double logicalMargin = Math.Min(16, Math.Max(4, Math.Floor(side / dpi / 30)));
            int margin = (int)Math.Min(side / 4, Math.Max(1, Math.Round(logicalMargin * dpi)));
            double preferred = Math.Max(.85, Math.Min(1, screenClient.Width / dpi / 1000.0)) * dpi;
            double fit = Math.Min((screenClient.Width - 2.0 * margin) / LogicalWidth,
                (screenClient.Height - 2.0 * margin) / LogicalHeight);
            double scale = Math.Min(preferred, fit);
            int width = Math.Max(1, (int)Math.Round(LogicalWidth * scale));
            int height = Math.Max(1, (int)Math.Round(LogicalHeight * scale));
            return new Rectangle(screenClient.Right - margin - width, screenClient.Top + margin, width, height);
        }
        protected override void OnSizeChanged(EventArgs args)
        {
            base.OnSizeChanged(args);
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            using (GraphicsPath path = ShortcutOverlayRenderer.Rounded(new RectangleF(0, 0, ClientSize.Width, ClientSize.Height), 11))
            {
                Region previous = Region; Region = new Region(path); if (previous != null) previous.Dispose();
            }
        }
        protected override void OnPaint(PaintEventArgs args)
        { ShortcutOverlayRenderer.Draw(args.Graphics, ClientRectangle, currentFov, currentEv, cameraEnabled); }
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x84) { message.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            if (message.Msg == 0x21) { message.Result = new IntPtr(3); return; } // MA_NOACTIVATE
            if (message.Msg == 0x87) { message.Result = IntPtr.Zero; return; } // no dialog keys
            base.WndProc(ref message);
        }
        private static class Native
        {
            [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr window, IntPtr after,
                int x, int y, int width, int height, uint flags);
            [DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr window, int command);
            [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        }
    }

    internal static class ShortcutOverlayRenderer
    {
        private static readonly Color Panel = Color.FromArgb(25, 31, 43);
        private static readonly Color Bright = Color.FromArgb(240, 244, 249), Muted = Color.FromArgb(178, 190, 207);
        internal static void Draw(Graphics graphics, Rectangle bounds, float fov, float ev, bool cameraEnabled)
        {
            if (graphics == null) throw new ArgumentNullException("graphics");
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            GraphicsState saved = graphics.Save();
            try
            {
                graphics.SetClip(bounds); graphics.TranslateTransform(bounds.X, bounds.Y);
                graphics.ScaleTransform(bounds.Width / (float)ShortcutOverlay.LogicalWidth, bounds.Height / (float)ShortcutOverlay.LogicalHeight);
                graphics.SmoothingMode = SmoothingMode.AntiAlias; graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (GraphicsPath path = Rounded(new RectangleF(.5F, .5F, ShortcutOverlay.LogicalWidth - 1, ShortcutOverlay.LogicalHeight - 1), 12))
                using (Brush panel = new SolidBrush(Panel))
                using (Pen border = new Pen(Color.FromArgb(100, 132, 152), 1))
                { graphics.FillPath(panel, path); graphics.DrawPath(border, path); }
                Text(graphics, "车库快捷键", 14, 10, 170, 22, 15, Bright, true);
                Text(graphics, cameraEnabled ? "自由相机 · 开" : "自由相机 · 关", 207, 12, 139, 20, 11,
                    cameraEnabled ? Color.FromArgb(136, 223, 189) : Muted, false);
                string status = "FOV " + Number(fov, "0.0") + "°     EV " + Number(ev, "+0.0;−0.0;0.0");
                Text(graphics, status, 14, 34, 330, 19, 12, Bright, false);
                Key(graphics, "F8", 14, 60, 34, 25); Text(graphics, "相机", 55, 62, 57, 23, 12, Bright, false);
                Key(graphics, "F7", 126, 60, 34, 25); Text(graphics, "隐藏 / 恢复 HUD", 168, 62, 170, 23, 12, Bright, false);
                using (Pen divider = new Pen(Color.FromArgb(74, 88, 106))) graphics.DrawLine(divider, 14, 94, 346, 94);

                Color movement = cameraEnabled ? Bright : Muted;
                Key(graphics, "W", 43, 103, 25, 25); Key(graphics, "A", 14, 132, 25, 25);
                Key(graphics, "S", 43, 132, 25, 25); Key(graphics, "D", 72, 132, 25, 25);
                Text(graphics, "平移", 14, 162, 83, 19, 11, movement, false);
                Key(graphics, "Q", 120, 117, 29, 29); Key(graphics, "E", 159, 117, 29, 29);
                Text(graphics, "Q 降 / E 升", 111, 152, 100, 23, 11, movement, false);
                Key(graphics, "↑", 271, 103, 25, 25); Key(graphics, "←", 242, 132, 25, 25);
                Key(graphics, "↓", 271, 132, 25, 25); Key(graphics, "→", 300, 132, 25, 25);
                Text(graphics, "转向", 242, 162, 83, 19, 11, movement, false);
                Key(graphics, "Shift", 14, 187, 45, 24); Text(graphics, "加速", 65, 188, 47, 22, 11, movement, false);
                Key(graphics, "Ctrl", 124, 187, 40, 24); Text(graphics, "微调", 170, 188, 47, 22, 11, movement, false);
                Key(graphics, "Home", 234, 187, 45, 24); Text(graphics, "回起点", 285, 188, 62, 22, 11, movement, false);
                Key(graphics, "PgUp", 14, 220, 47, 25); Key(graphics, "PgDn", 68, 220, 47, 25);
                Text(graphics, "曝光 + / − 0.5 EV", 126, 221, 220, 23, 12, Bright, false);
                Key(graphics, "<\n,", 14, 254, 31, 38); Text(graphics, "FOV −5°", 56, 262, 110, 24, 12, movement, false);
                Key(graphics, ">\n.", 192, 254, 31, 38); Text(graphics, "FOV +5°", 234, 262, 110, 24, 12, movement, false);
                using (Pen divider = new Pen(Color.FromArgb(74, 88, 106))) graphics.DrawLine(divider, 14, 300, 346, 300);
                Key(graphics, "8", 14, 305, 25, 25); Text(graphics, "大灯", 43, 307, 35, 23, 11, Bright, false);
                Key(graphics, "9", 82, 305, 25, 25); Text(graphics, "转向", 111, 307, 35, 23, 11, Bright, false);
                Key(graphics, "0", 150, 305, 25, 25); Text(graphics, "其他", 179, 307, 35, 23, 11, Bright, false);
                Key(graphics, "=", 218, 305, 25, 25); Text(graphics, "活动", 247, 307, 35, 23, 11, Bright, false);
                Key(graphics, "-", 286, 305, 25, 25); Text(graphics, "提示", 315, 307, 31, 23, 11, Bright, false);
            }
            finally { graphics.Restore(saved); }
        }
        private static string Number(float value, string format)
        { return Single.IsNaN(value) || Single.IsInfinity(value) ? "—" : value.ToString(format, CultureInfo.InvariantCulture); }
        private static void Text(Graphics graphics, string value, float x, float y, float width, float height, float size, Color color, bool bold)
        {
            using (Font font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
            using (Brush brush = new SolidBrush(color))
            using (StringFormat format = new StringFormat { FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center })
                graphics.DrawString(value, font, brush, new RectangleF(x, y, width, height), format);
        }
        private static void Key(Graphics graphics, string label, float x, float y, float width, float height)
        {
            using (GraphicsPath path = Rounded(new RectangleF(x, y, width, height), 4))
            using (Brush cap = new SolidBrush(Color.FromArgb(234, 239, 246)))
            using (Pen border = new Pen(Color.FromArgb(166, 183, 204)))
            { graphics.FillPath(cap, path); graphics.DrawPath(border, path); }
            using (Font font = new Font("Consolas", label.IndexOf('\n') >= 0 ? 13 : 12, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Brush ink = new SolidBrush(Color.FromArgb(32, 43, 61)))
            using (StringFormat format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                graphics.DrawString(label, font, ink, new RectangleF(x, y - (label.IndexOf('\n') >= 0 ? 1 : 0), width, height), format);
        }
        internal static GraphicsPath Rounded(RectangleF rectangle, float radius)
        {
            GraphicsPath path = new GraphicsPath(); float diameter = Math.Min(radius * 2, Math.Min(rectangle.Width, rectangle.Height));
            path.AddArc(rectangle.X, rectangle.Y, diameter, diameter, 180, 90);
            path.AddArc(rectangle.Right - diameter, rectangle.Y, diameter, diameter, 270, 90);
            path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rectangle.X, rectangle.Bottom - diameter, diameter, diameter, 90, 90); path.CloseFigure(); return path;
        }
    }
}
