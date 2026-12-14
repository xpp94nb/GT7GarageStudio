using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace GT7GarageStudio
{
    internal enum Mark { None, Focus, Camera, Lamp, Keys, Settings, Eye, Undo, Home, Restore, Next, Down, Minus, Plus, Close, Minimize, Info, Search, Aperture, Lens, Speed, Exposure, Timer, Clock, Turn, Rank, Fog, Rain, Brake, Reverse, Flash, Bulb, Gamepad }
    internal enum Finish { Default, Primary, Tab, Bare, Status, Step, Close, Action, Item }

    // All geometry uses the same 96-DPI logical coordinates as the form.
    internal static class Ink
    {
        internal static readonly Color Base = Hex(0x1B1C1C), Field = Hex(0x101111), Hover = Hex(0x303131),
            Line = Hex(0x424343), Rim = Hex(0x5C5D5D), White = Hex(0xF5F5F5), Muted = Hex(0xBABBBB),
            Dim = Hex(0x919292), Accent = Hex(0xFF6B31), Deep = Hex(0x0B0B0B), Warning = Hex(0xFFB477);
        internal static Color Hex(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }
        internal static Font Ui(float size, bool strong = false)
        { return new Font("Microsoft YaHei UI", size, strong ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel); }
        internal static Font Latin(float size)
        { return new Font("Segoe UI Semibold", size, FontStyle.Regular, GraphicsUnit.Pixel); }
        internal static float Scale=1;
        internal static int Px(double units) { return (int)Math.Round(units*Scale,MidpointRounding.AwayFromZero); }
        internal static int Dip(int pixels) { return (int)Math.Round(pixels/Scale); }
        internal static Rectangle Pixels(int x,int y,int w,int h)
        { return Rectangle.FromLTRB(Px(x),Px(y),Px(x+w),Px(y+h)); }
        internal static void Smooth(Graphics g)
        { g.ScaleTransform(Scale,Scale); g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = Scale <= 1.25f ? TextRenderingHint.AntiAlias : TextRenderingHint.AntiAliasGridFit; }
        internal static void Text(Graphics g, string s, Font font, Color color, RectangleF rect, StringAlignment align = StringAlignment.Center, bool wrap = false)
        {
            using (Brush brush = new SolidBrush(color))
            using (StringFormat format = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter, FormatFlags = wrap ? StringFormatFlags.LineLimit : StringFormatFlags.NoWrap })
                g.DrawString(s, font, brush, rect, format);
        }
        internal static void Box(Graphics g, RectangleF rect, float radius, Color fill, Color border)
        {
            using (GraphicsPath path = ShortcutOverlayRenderer.Rounded(rect, radius))
            {
                if (fill.A != 0) using (Brush b = new SolidBrush(fill)) g.FillPath(b, path);
                if (border.A != 0) using (Pen p = new Pen(border)) g.DrawPath(p, path);
            }
        }
        internal static void Dot(Graphics g, float x, float y, float r, Color c)
        { using (Brush b = new SolidBrush(c)) g.FillEllipse(b, x-r, y-r, 2*r, 2*r); }

        internal static void Shutter(Graphics g,float x,float y,float r,Color color)
        {
            using(Pen pen=new Pen(color,r*.13f)) {
                g.DrawEllipse(pen,x-r,y-r,2*r,2*r);
                for(int i=0;i<6;i++) {
                    double a=i*Math.PI/3;
                    g.DrawLine(pen,x+r*.42f*(float)Math.Cos(a),y+r*.42f*(float)Math.Sin(a),
                        x+r*.98f*(float)Math.Cos(a-1.13),y+r*.98f*(float)Math.Sin(a-1.13));
                }
            }
        }
        internal static void Focus(Graphics g,int w,int h,bool active)
        {
            if(!active) return;
            RectangleF area=new RectangleF(1,1,w-2,h-2);
            using(GraphicsPath path=ShortcutOverlayRenderer.Rounded(area,5))
            using(Brush fill=new SolidBrush(Hover))
            using(Pen border=new Pen(White,1.4f)) { g.FillPath(fill,path); g.DrawPath(border,path); }
        }

        // Stroke icons drawn on a 20-unit grid. No icon font or external assets.
        internal static void Icon(Graphics g, Mark mark, float x, float y, float size, Color c)
        {
            GraphicsState saved = g.Save();
            g.TranslateTransform(x, y); g.ScaleTransform(size/20f, size/20f);
            using (Pen p = new Pen(c, 1.55f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                switch (mark)
                {
                    case Mark.Aperture: Shutter(g,10,10,8,c);break;
                    case Mark.Lens:
                        g.DrawLine(p,2,10,9,3);g.DrawLine(p,2,10,9,17);
                        g.DrawLine(p,18,10,11,3);g.DrawLine(p,18,10,11,17);
                        g.DrawArc(p,1,6,8,8,-45,90);g.DrawArc(p,11,6,8,8,135,90);break;
                    case Mark.Speed:
                        g.DrawArc(p,2,3,16,16,150,240);
                        g.DrawLine(p,10,12,14,7); Dot(g,10,12,1.7f,c);
                        for(int j=0;j<5;j++) {
                            double a=(j-2)*.72;
                            g.DrawLine(p,10+6*(float)Math.Sin(a),11-6*(float)Math.Cos(a),10+8*(float)Math.Sin(a),11-8*(float)Math.Cos(a));
                        } break;
                    case Mark.Exposure:
                        g.DrawRectangle(p,2,2,16,16);g.DrawLine(p,2,18,18,2);
                        g.DrawLine(p,5,7,9,7);g.DrawLine(p,7,5,7,9);g.DrawLine(p,11,13,15,13);break;
                    case Mark.Clock: g.DrawEllipse(p,2,2,16,16);g.DrawLines(p,new Point[]{new Point(10,5),new Point(10,11),new Point(14,13)});break;
                    case Mark.Timer: g.DrawEllipse(p,3,4,14,14);g.DrawLine(p,8,1,12,1);g.DrawLine(p,15,5,17,3);g.DrawLine(p,10,7,10,11);break;
                    case Mark.Turn:
                        g.DrawPolygon(p,new Point[]{new Point(1,10),new Point(7,5),new Point(7,8),new Point(13,8),new Point(13,5),new Point(19,10),new Point(13,15),new Point(13,12),new Point(7,12),new Point(7,15)});break;
                    case Mark.Rank:
                        g.DrawLines(p,new Point[]{new Point(2,15),new Point(2,9),new Point(7,9),new Point(7,5),new Point(13,5),new Point(13,11),new Point(18,11),new Point(18,15),new Point(2,15)});break;
                    case Mark.Rain: g.DrawArc(p,2,4,16,15,180,180);g.DrawLine(p,2,11,18,11);g.DrawLine(p,10,2,10,16);g.DrawArc(p,6,14,4,4,0,180);break;
                    case Mark.Fog: g.DrawLine(p,4,4,5,16);goto case Mark.Lamp;
                    case Mark.Brake:
                        g.DrawEllipse(p,4,4,12,12);g.DrawArc(p,1,1,18,18,140,80);g.DrawArc(p,1,1,18,18,-40,80);g.DrawLine(p,10,7,10,10);Dot(g,10,13,1,c);break;
                    case Mark.Reverse:
                        g.DrawLines(p,new Point[]{new Point(3,8),new Point(16,8),new Point(16,15),new Point(9,15)});
                        g.DrawLines(p,new Point[]{new Point(7,4),new Point(3,8),new Point(7,12)});break;
                    case Mark.Flash:
                        g.DrawPolygon(p,new Point[]{new Point(6,6),new Point(14,6),new Point(15,14),new Point(5,14)});
                        g.DrawLine(p,4,17,16,17);g.DrawLine(p,10,1,10,3);g.DrawLine(p,2,4,4,6);g.DrawLine(p,16,6,18,4);g.DrawLine(p,1,10,3,10);g.DrawLine(p,17,10,19,10);break;
                    case Mark.Bulb:
                        g.DrawArc(p,4,2,12,12,120,300);g.DrawLine(p,7,13,7,15);g.DrawLine(p,13,13,13,15);g.DrawLine(p,7,15,13,15);g.DrawLine(p,8,18,12,18);break;
                    case Mark.Gamepad:
                        using(GraphicsPath joy=ShortcutOverlayRenderer.Rounded(new RectangleF(1,5,18,11),4)) g.DrawPath(p,joy);
                        g.DrawLine(p,4,10,8,10);g.DrawLine(p,6,8,6,12);Dot(g,13,11,1,c);Dot(g,16,9,1,c);break;
                    case Mark.Focus:
                        for (int i=0;i<4;i++) {
                            g.DrawLines(p, new Point[]{new Point(2,7),new Point(2,3),new Point(7,3)});
                            g.TranslateTransform(20,0); g.RotateTransform(90);
                        }
                        g.DrawEllipse(p, 6.5f,6.5f,7,7); break;
                    case Mark.Camera:
                        g.DrawPolygon(p, new Point[]{new Point(2,6),new Point(6,6),new Point(8,3),new Point(12,3),
                            new Point(14,6),new Point(18,6),new Point(18,16),new Point(2,16)});
                        g.DrawEllipse(p,7,8,6,6); break;
                    case Mark.Lamp:
                        g.DrawBezier(p,10,4,21,4,21,16,10,16);
                        g.DrawBezier(p,10,4,8,6,8,14,10,16);
                        for(int i=6;i<=14;i+=4) g.DrawLine(p,2,i+1,6,i); break;
                    case Mark.Keys:
                        using (GraphicsPath path=ShortcutOverlayRenderer.Rounded(new RectangleF(1,4,18,12),2)) g.DrawPath(p,path);
                        for(int i=4;i<=16;i+=3) { Dot(g,i,7,0.8f,c); Dot(g,i,10,0.8f,c); }
                        g.DrawLine(p,7,13,13,13); break;
                    case Mark.Settings:
                        g.DrawLine(p,2,6,5,6); g.DrawLine(p,10,6,18,6); g.DrawEllipse(p,5,3.5f,5,5);
                        g.DrawLine(p,2,14,10,14); g.DrawLine(p,15,14,18,14); g.DrawEllipse(p,10,11.5f,5,5); break;
                    case Mark.Eye:
                        g.DrawBezier(p,1,10,6,1,14,1,19,10); g.DrawBezier(p,1,10,6,19,14,19,19,10);
                        g.DrawEllipse(p,7,7,6,6); break;
                    case Mark.Home:
                        g.DrawEllipse(p,4,4,12,12); Dot(g,10,10,2,c);
                        g.DrawLine(p,10,1,10,5);g.DrawLine(p,10,15,10,19);g.DrawLine(p,1,10,5,10);g.DrawLine(p,15,10,19,10); break;
                    case Mark.Undo: case Mark.Restore:
                        g.DrawArc(p,3,3,14,14,-155,295);g.DrawLines(p,new Point[]{new Point(3,3),new Point(3,8),new Point(8,8)});
                        if(mark==Mark.Restore) g.DrawLines(p,new Point[]{new Point(10,7),new Point(10,11),new Point(13,12)}); break;
                    case Mark.Next: g.DrawPolygon(p,new Point[]{new Point(4,4),new Point(13,10),new Point(4,16)});g.DrawLine(p,16,4,16,16);break;
                    case Mark.Down: g.DrawLines(p,new Point[]{new Point(5,8),new Point(10,13),new Point(15,8)}); break;
                    case Mark.Plus: g.DrawLine(p,10,4,10,16); goto case Mark.Minus;
                    case Mark.Minimize: case Mark.Minus: g.DrawLine(p,4,10,16,10); break;
                    case Mark.Close: g.DrawLine(p,4,4,16,16);g.DrawLine(p,4,16,16,4);break;
                    case Mark.Info: g.DrawEllipse(p,2,2,16,16); Dot(g,10,6,1,c);g.DrawLine(p,10,9,10,14);break;
                    case Mark.Search: g.DrawEllipse(p,2,2,11,11);g.DrawLine(p,12,12,18,18);break;
                }
            }
            g.Restore(saved);
        }
    }

    internal sealed class StudioButton : Button
    {
        internal Mark Symbol;
        internal Finish Style;
        internal Color Indicator;
        private bool over, pressed, selected;
        public bool Selected { get { return selected; } set { if (selected != value) { selected = value; Invalidate(); } } }
        internal StudioButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand;
            UseVisualStyleBackColor = false; BackColor = Ink.Base;
        }
        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { pressed=false; Invalidate(); base.OnMouseCaptureChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g=e.Graphics; g.Clear(BackColor); Ink.Smooth(g);
            int w=Ink.Dip(Width),h=Ink.Dip(Height);
            float mid=h/2f;
            bool tab=Style==Finish.Tab,primary=Style==Finish.Primary,hot=Enabled && over, focus=Focused && ShowFocusCues;
            Color fg=Enabled ? Ink.White : Ink.Dim;
            if(tab) {
                fg=Selected ? Ink.Deep : hot ? Ink.White : Ink.Muted;
                using(GraphicsPath path=ShortcutOverlayRenderer.Rounded(new RectangleF(1,.8f,w-2,h+6),6))
                using(Brush fill=new LinearGradientBrush(new Rectangle(0,0,w,h), Selected ? Ink.Hex(0xFF773B) : hot ? Ink.Hover : Ink.Hex(0x101010),
                    Selected ? Ink.Hex(0xFD5B22) : Ink.Hex(0x0B0B0B),90f))
                using(Pen p=new Pen(Selected || focus ? Ink.Hex(0xF2DBCF) : hot ? Ink.Dim : Ink.Deep)) {
                    g.FillPath(fill,path);g.DrawPath(p,path);
                }
            } else if(Style==Finish.Step) {
                fg=hot ? Ink.Accent : Enabled ? Ink.Muted : Ink.Hex(0x626363);
                if(hot || focus) Ink.Box(g,new RectangleF(1,2,w-2,h-4),3,Ink.Hover,focus ? Ink.White : Color.Transparent);
            } else if(Style==Finish.Default) {
                Ink.Box(g,new RectangleF(1,1,w-2,h-2),4,pressed ? Ink.Rim : hot ? Ink.Hover : Ink.Hex(0x252626),
                    hot || focus ? Ink.White : Ink.Line);
            } else {
                if(Style==Finish.Bare || Style==Finish.Status || Style==Finish.Close) {
                    fg=hot ? Ink.White : Enabled ? Ink.Muted : Ink.Dim;
                    if(hot || focus) Ink.Box(g,new RectangleF(1,1,w-2,h-2),4,Style==Finish.Close ? Ink.Hex(0xA62C22) : Ink.Hover,focus ? Ink.White : Color.Transparent);
                } else Ink.Focus(g,w,h,hot || focus);
            }
            if (Style==Finish.Status) {
                float tw=g.MeasureString(Text,Font).Width,start=(w-tw-31)/2f;
                Ink.Dot(g,start+4,mid,3,Indicator);
                Ink.Text(g,Text,Font,fg,new RectangleF(start+11,0,tw+2,h));
                Ink.Icon(g,Mark.Down,start+tw+16,mid-7,14,fg);return;
            }
            if(Text.Length==0) {
                if(Style==Finish.Step) {
                    float dx=Symbol==Mark.Plus ? 3 : -3;
                    using(Brush b=new SolidBrush(fg)) g.FillPolygon(b,new PointF[]{new PointF(w/2f-dx,mid-4),new PointF(w/2f+dx,mid),new PointF(w/2f-dx,mid+4)});
                } else Ink.Icon(g,Symbol,w/2f-8,mid-8,16,fg);
                return;
            }
            string[] parts=Text.Split(new string[]{" · "},StringSplitOptions.None);
            bool cap=parts.Length==2;
            float icon=Symbol==Mark.None ? 0 : primary ? 32 : tab ? 19 : 16;
            float gap=icon==0 ? 0 : primary ? 8 : 6,key=cap ? 32 : 0;
            float twidth=Math.Min(w-icon-gap-key-4,g.MeasureString(parts[0],Font).Width+1);
            float left=(w-twidth-icon-gap-key)/2f;
            if(Style==Finish.Item) { left=9; gap=11; }
            if(primary) {
                Color c=Enabled ? Ink.Accent : Ink.Dim;
                Ink.Dot(g,left+16,mid,16,c); Ink.Dot(g,left+16,mid,14.6f,Ink.Deep);
                Ink.Shutter(g,left+16,mid,8,c);
            } else if(icon>0) Ink.Icon(g,Symbol,left,mid-icon/2,icon,fg);
            Ink.Text(g,parts[0],Font,fg,new RectangleF(left+icon+gap,0,twidth,h));
            if(cap) {
                RectangleF r=new RectangleF(w-left-24,mid-8,24,16);
                Ink.Box(g,r,2,fg,Color.Transparent);
                using(Font small=Ink.Latin(11)) Ink.Text(g,parts[1],small,Ink.Deep,r);
            }
        }
    }

    internal sealed class StudioSwitch : CheckBox
    {
        internal Mark Symbol;
        private bool over;
        internal StudioSwitch()
        {
            AutoSize=false; Cursor=Cursors.Hand;
            SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        }
        protected override void OnMouseEnter(EventArgs e) { over=true;Invalidate();base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over=false;Invalidate();base.OnMouseLeave(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g=e.Graphics;g.Clear(BackColor);Ink.Smooth(g);
            int w=Ink.Dip(Width), h=Ink.Dip(Height);
            bool hot=Enabled && (over || Focused && ShowFocusCues);
            Ink.Focus(g,w,h,hot);
            bool missing=Text.Contains("未配备");
            Color fg=hot ? Ink.White : Enabled ? Ink.Muted : missing ? Ink.Hex(0x626363) : Ink.Dim;
            Ink.Icon(g,Symbol,9,h/2f-9,18,fg);
            Ink.Text(g,Text.Replace("（未配备）",""),Font,fg,new RectangleF(36,0,w-131,h),StringAlignment.Near);
            using(Font large=Ink.Ui(missing ? 12 : 16))
                Ink.Text(g,missing ? "未配备" : Checked ? "开" : "关",large,Enabled ? Ink.White : fg,new RectangleF(w-96,0,84,h),StringAlignment.Far);
        }
    }

    internal sealed class StudioSlider : Control
    {
        internal int Minimum, Maximum = 100;
        internal bool Bipolar;
        private int current;
        private bool dragging, over;
        internal event EventHandler ValueChanged;
        internal int Value
        {
            get { return current; }
            set {
                int bounded = Math.Max(Minimum,Math.Min(Maximum,value));
                if (current==bounded) return;
                current=bounded; Invalidate();
                if(ValueChanged!=null) ValueChanged(this,EventArgs.Empty);
            }
        }
        internal StudioSlider()
        {
            SetStyle(ControlStyles.Selectable|ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
            Cursor=Cursors.Hand; AccessibleRole=AccessibleRole.Slider;
        }
        private void MoveThumb(int x) { Value=Minimum+(int)Math.Round((Maximum-Minimum)*(x/Ink.Scale-8.0)/Math.Max(1,Ink.Dip(Width)-16)); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if(e.Button==MouseButtons.Left) { Focus(); dragging=true; Capture=true; MoveThumb(e.X); }
        }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if(dragging && Capture) MoveThumb(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { dragging=false; Capture=false; base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { if(!Capture) dragging=false; base.OnMouseCaptureChanged(e); }
        protected override void OnMouseEnter(EventArgs e) { over=true;Invalidate();base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over=false;Invalidate();base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override bool IsInputKey(Keys code)
        { return (code>=Keys.Left && code<=Keys.Down) || code==Keys.Home || code==Keys.End || base.IsInputKey(code); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            switch (e.KeyCode) {
                case Keys.Left: case Keys.Down: Value--; break;
                case Keys.Right: case Keys.Up: Value++; break;
                case Keys.Home: Value=Minimum; break;
                case Keys.End: Value=Maximum; break;
                default: return;
            }
            e.Handled=true;
        }
        protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); if(Focused) Value+=Math.Sign(e.Delta); }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g=e.Graphics; Ink.Smooth(g);
            float y=Ink.Dip(Height)/2f, x=8+(Ink.Dip(Width)-16f)*(Value-Minimum)/(Maximum-Minimum), start=Bipolar? Ink.Dip(Width)/2f : 8;
            float w=Ink.Dip(Width)-16f;
            bool active=Enabled && (over || dragging || Focused && ShowFocusCues);
            using (Pen tick=new Pen(Enabled ? Ink.Hex(0x777878) : Ink.Hex(0x525454),.75f)) {
                for(int i=0;i<=20;i++) {
                    float dx=8+w*i/20;
                    g.DrawLine(tick,dx,y+3,dx,y+(i%5==0 ? 8 : 5));
                }
            }
            using(Pen rail=new Pen(Enabled ? Ink.Dim : Ink.Rim,1.4f))
            {
                g.DrawLine(rail,8,y,8+w,y);
                rail.Color=active ? Ink.Accent : Enabled ? Ink.White : Ink.Dim;
                if(Math.Abs(start-x)>.1f) g.DrawLine(rail,start,y,x,y);
            }
            using(Brush b=new SolidBrush(active ? Ink.Accent : Enabled ? Ink.White : Ink.Dim))
                g.FillPolygon(b,new PointF[]{new PointF(x-4,y-7),new PointF(x+4,y-7),new PointF(x+4,y-2),new PointF(x,y+2),new PointF(x-4,y-2)});
        }
    }

    internal sealed class StudioField : Panel
    {
        internal bool Flat;
        internal StudioField()
        {
            BackColor=Ink.Base; DoubleBuffered=true;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Ink.Smooth(e.Graphics);
            if(!Flat || ContainsFocus && ShowFocusCues) Ink.Box(e.Graphics,new RectangleF(.5f,.5f,Ink.Dip(Width)-1,Ink.Dip(Height)-1),4,Flat ? Ink.Base : Ink.Field,ContainsFocus ? Ink.Accent : Ink.Line);
        }
        protected override void OnEnter(EventArgs e) { Invalidate(); base.OnEnter(e); }
        protected override void OnLeave(EventArgs e) { Invalidate(); base.OnLeave(e); }
    }

    // Keep native validation, wheel, typing, decimal and arrow-key behaviour.
    // The surrounding field provides the two wider horizontal step buttons.
    internal sealed class StudioNumber : NumericUpDown
    {
        internal StudioNumber()
        {
            BorderStyle=BorderStyle.None; BackColor=Ink.Field; ForeColor=Ink.White;
            UpDownAlign=LeftRightAlignment.Left; TextAlign=HorizontalAlignment.Right; Font=new Font("Segoe UI",16*Ink.Scale,FontStyle.Regular,GraphicsUnit.Pixel);
            Enter += delegate { Select(0,Text.Length); };

        }
        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(BackColor); }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            foreach(Control child in Controls)
            {
                if(!(child is TextBox)) child.Visible=false;
            }
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); PerformLayout(); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); PerformLayout(); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); PerformLayout(); }
    }

    internal sealed class StudioCombo : ComboBox
    {
        internal Mark Symbol;
        private bool over;
        protected override void OnMouseEnter(EventArgs e) { over=true; Invalidate();base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over=false; Invalidate();base.OnMouseLeave(e); }
        private bool unavailable;
        internal bool Unavailable { get { return unavailable; } set { if(unavailable!=value) { unavailable=value; Invalidate(); } } }
        internal StudioCombo()
        {
            DropDownStyle=ComboBoxStyle.DropDownList; DrawMode=DrawMode.OwnerDrawFixed;
            BackColor=Ink.Field; ForeColor=Ink.White; FlatStyle=FlatStyle.Flat; ItemHeight=Ink.Px(23);
            IntegralHeight=false; DropDownHeight=Ink.Px(216); Cursor=Cursors.Hand;
            SetStyle(ControlStyles.UserPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
        }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if(e.Index<0 || e.Index>=Items.Count) return;
            GraphicsState saved=e.Graphics.Save();
            bool on=(e.State&DrawItemState.Selected)!=0;
            using(Brush b=new SolidBrush(on ? Ink.Line : Ink.Field)) e.Graphics.FillRectangle(b,e.Bounds);
            Ink.Smooth(e.Graphics);
            Rectangle area=new Rectangle(Ink.Dip(e.Bounds.X),Ink.Dip(e.Bounds.Y),Ink.Dip(e.Bounds.Width),Ink.Dip(e.Bounds.Height)); area.Inflate(-10,0);
            Ink.Text(e.Graphics,GetItemText(Items[e.Index]),Font,on ? Ink.Accent : Ink.White,area,StringAlignment.Near); e.Graphics.Restore(saved);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g=e.Graphics; Ink.Smooth(g); g.Clear(Ink.Base);
            int w=Ink.Dip(Width),h=Ink.Dip(Height);
            bool hot=Enabled && (over || Focused && ShowFocusCues || DroppedDown);
            Ink.Focus(g,w,h,hot);
            Color fg=hot ? Ink.White : Enabled ? Ink.Muted : Ink.Dim;
            Ink.Icon(g,Symbol,9,h/2f-9,18,fg);
            Ink.Text(g,AccessibleName,Font,fg,new RectangleF(36,0,w-205,h),StringAlignment.Near);
            string display=Unavailable ? "未配备" : SelectedIndex==0 && Symbol==Mark.Rank ? "原生" : Text;
            using(Font big=Ink.Ui(Unavailable ? 12 : 15)) Ink.Text(g,display,big,Enabled ? Ink.White : Unavailable ? Ink.Hex(0x626363) : fg,new RectangleF(w-192,0,Unavailable ? 180 : 161,h),StringAlignment.Far);
            if(!Unavailable) Ink.Icon(g,Mark.Down,w-24,h/2f-7,14,fg);
        }
        protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
    }

    internal sealed class StudioLabel : Label
    {
        internal Mark Symbol;
        internal StudioLabel() { AutoSize=false; DoubleBuffered=true; UseMnemonic=false; TextAlign=ContentAlignment.MiddleLeft; }
        protected override void OnPaint(PaintEventArgs e)
        {
            Ink.Smooth(e.Graphics);
            int offset=Symbol==Mark.None ? 0 : 36;
            if(offset!=0) Ink.Icon(e.Graphics,Symbol,9,Ink.Dip(Height)/2f-9,18,ForeColor);
            Ink.Text(e.Graphics,Text,Font,ForeColor,new Rectangle(offset,0,Ink.Dip(Width)-offset,Ink.Dip(Height)),
                TextAlign==ContentAlignment.MiddleCenter ? StringAlignment.Center : TextAlign==ContentAlignment.MiddleRight ? StringAlignment.Far : StringAlignment.Near,true);
        }
    }

    internal sealed class KeyGuide : Panel
    {
        internal KeyGuide() { DoubleBuffered=true; AccessibleName="键盘与手柄快捷键"; }
        private static void Row(Graphics g,int x,int y,string keys,string action,Font keyFont,Font ui)
        {
            foreach(string k in keys.Split('|')) {
                int width=k.Length>=4 ? 46 : k.Length==3 ? 34 : 25;
                RectangleF cap = new RectangleF(x+.5f,y+.5f,width,23);
                Ink.Box(g,cap,5,Ink.Field,Ink.Rim); Ink.Text(g,k,keyFont,Ink.White,cap);
                x+=width+5;
            }
            Ink.Text(g,action,ui,Ink.Muted,new RectangleF(x+3,y,105,24),StringAlignment.Near);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g=e.Graphics; Ink.Smooth(g);
            using(Font k=Ink.Latin(12)) using(Font u=Ink.Ui(12)) {
                g.TranslateTransform(0,33);
                Row(g,0,5,"WASD","平移",k,u); Row(g,188,5,"←↑↓→","转向",k,u);
                Row(g,0,38,"Q|E","下降 / 上升",k,u); Row(g,188,38,"Shift|Ctrl","加速 / 微调",k,u);
                Row(g,0,71,"PgUp|PgDn","曝光 ±0.5",k,u); Row(g,188,71,"< ,|> .","视野 − / +5°",k,u);
                Row(g,0,104,"8|9","大灯 / 转向灯",k,u); Row(g,188,104,"0|=","其他灯 / 尾翼",k,u);
                Row(g,0,137,"Home","回到起点",k,u); Row(g,188,137,"-","快捷键提示",k,u);
                using(Pen p=new Pen(Ink.Line)) g.DrawLine(p,0,200,Ink.Dip(Width),200);
                Ink.Text(g,"左摇杆移动      右摇杆转向      L2 / R2 升降",u,Ink.White,new Rectangle(5,210,Ink.Dip(Width)-6,22),StringAlignment.Near);
                Ink.Text(g,"L1 / R1 切换镜头    ·    移动时请保持游戏在前台",u,Ink.Muted,new Rectangle(5,239,Ink.Dip(Width)-6,22),StringAlignment.Near);
            }
        }
    }
}
