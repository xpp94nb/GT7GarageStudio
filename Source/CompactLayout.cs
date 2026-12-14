using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GT7GarageStudio
{
    internal sealed partial class SafeMainForm
    {
        private readonly Panel[] pages = new Panel[4];
        private readonly StudioButton[] navigation = new StudioButton[4];
        private readonly StudioButton linkBadge = new StudioButton();
        private readonly CheckBox hintsSwitch = new StudioSwitch();
        private readonly StudioSlider fovTrack = new StudioSlider(), speedTrack = new StudioSlider();
        private readonly ToolTip tips = new ToolTip { InitialDelay=350, ReshowDelay=100, AutoPopDelay=20000, ShowAlways=true };
        private readonly Font noteFont=Ink.Ui(12), titleFont=Ink.Ui(15,true);
        internal int ActivePage { get; private set; }

        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        // Set awareness before any HWND is created. Use the system DPI on this
        // legacy framework and fit the full panel in a small desktop work area.
        internal static void ConfigureDisplay()
        {
            SetProcessDPIAware();
            using(Graphics screen=Graphics.FromHwnd(IntPtr.Zero)) Ink.Scale=screen.DpiX/96f;
            Rectangle work=Screen.PrimaryScreen.WorkingArea;
            Ink.Scale=Math.Max(1f,Math.Min(Ink.Scale,Math.Min((work.Width-12)/404f,(work.Height-12)/500f)));
        }
        private void InitializeWindow()
        {
            Text = "GT7 车库相机";
            FormBorderStyle = FormBorderStyle.None; MaximizeBox = false; MinimizeBox = true;
            AutoScaleMode = AutoScaleMode.None; StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(Ink.Px(404),Ink.Px(500)); Font = Ink.Ui(13);
            BackColor = Ink.Base; ForeColor=Ink.White; DoubleBuffered=true;
            using(GraphicsPath edge=ShortcutOverlayRenderer.Rounded(new RectangleF(0,0,ClientSize.Width,ClientSize.Height),Ink.Px(13)))
                Region=new Region(edge);
            Icon=System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            Disposed += delegate { tips.Dispose(); noteFont.Dispose(); titleFont.Dispose(); };
        }

        // Use the native move loop for dragging the empty title area, preserving
        // Alt+F4, the taskbar and system minimize/restore behaviour.
        protected override CreateParams CreateParams
        {
            get { CreateParams cp=base.CreateParams; cp.Style |= 0x20000 | 0x80000; return cp; }
        }
        protected override void WndProc(ref Message m)
        {
            if(watchingControllers && (m.Msg==DualSenseInput.InputMessage || m.Msg==DualSenseInput.DeviceChange))
                dualSense.OnMessage(m.Msg,m.WParam,m.LParam,clock.Elapsed.TotalSeconds);
            const int HitTest=0x84, Client=1, Caption=2, CaptionDoubleClick=0xA3;
            if(m.Msg==CaptionDoubleClick && m.WParam.ToInt32()==Caption) return;
            base.WndProc(ref m);
            if(m.Msg==HitTest && m.Result.ToInt32()==Client)
            {
                long xy=m.LParam.ToInt64();
                Point p=PointToClient(new Point((short)xy,(short)(xy>>16)));
                if(p.Y>=0 && p.Y<Ink.Px(42) && GetChildAtPoint(p)==null) m.Result=new IntPtr(Caption);
            }
        }
        private static readonly Color HeaderBand=Ink.Hex(0x111212), ActionBand=Ink.Hex(0x0D0E0E);
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g=e.Graphics; Ink.Smooth(g);
            using(Brush b=new SolidBrush(HeaderBand)) g.FillRectangle(b,0,0,404,82);
            using(Brush b=new SolidBrush(ActionBand)) g.FillRectangle(b,0,444,404,56);
            using(Brush b=new SolidBrush(Ink.Accent)) g.FillRectangle(b,0,81,404,1.5f);
            using(Pen p=new Pen(Ink.Line)) {
                g.DrawLine(p,14,402,390,402);
                g.DrawLine(p,69,14,69,31);
                g.DrawLine(p,171,461,171,483);g.DrawLine(p,293,461,293,483);
            }
            using(Font brand = new Font("Arial",21,FontStyle.Bold|FontStyle.Italic,GraphicsUnit.Pixel))
                Ink.Text(g,"GT7",brand,Ink.White,new Rectangle(12,0,52,45));
            Ink.Text(g,"车库相机",titleFont,Ink.White,new Rectangle(78,0,72,45));
            Ink.Icon(g,Mark.Info,20,415,16,faulted ? Ink.Warning : Ink.Dim);
        }

        private void Section(Panel p,string name,int y,int h=27,bool line=true)
        {
            Label l=LabelAt(p,name,0,y,368,h);
            l.ForeColor=Ink.Accent;l.Font=noteFont;l.TextAlign=ContentAlignment.MiddleCenter;
            if(line) Line(p,y+h);
        }
        private static void Put(Control parent,Control c,int x,int y,int w,int h)
        { c.Bounds=Ink.Pixels(x,y,w,h); c.TabIndex=parent.Controls.Count; parent.Controls.Add(c); }
        private Label LabelAt(Control parent, string s, int x,int y,int w,int h)
        {
            Label label=new StudioLabel { Text=s, ForeColor=Ink.White }; Put(parent,label,x,y,w,h); return label;
        }
        private void Note(Control parent,Label label,string s,int x,int y,int w,int h)
        {
            label.Font=noteFont; label.ForeColor=Ink.Muted; label.Text=s; Put(parent,label,x,y,w,h);
            label.TextChanged += delegate { tips.SetToolTip(label,label.Text); };
            tips.SetToolTip(label,s);
        }
        private static void Line(Control parent,int y)
        { Put(parent,new Panel { BackColor=Ink.Line },0,y,Ink.Dip(parent.Width),1); }
        private StudioButton ButtonAt(Control parent,Button button,string s,Mark mark,Finish style,int x,int y,int w,int h)
        {
            StudioButton b=(StudioButton)button;
            b.Text=s; b.Symbol=mark; b.Style=style;
            if(parent==this) b.BackColor= y<82 ? HeaderBand : ActionBand;
            Put(parent,b,x,y,w,h);
            return b;
        }
        private void BuildLayout()
        {
            ButtonAt(this,linkBadge,"未连接",Mark.None,Finish.Status,206,6,110,32);
            linkBadge.Font=noteFont; linkBadge.Click+=delegate { SelectPage(3); };
            tips.SetToolTip(linkBadge,"打开设置");
            StudioButton mini=ButtonAt(this,new StudioButton(),"",Mark.Minimize,Finish.Bare,318,5,34,34);
            mini.AccessibleName="最小化"; mini.Click+=delegate { WindowState=FormWindowState.Minimized; };
            StudioButton close=ButtonAt(this,new StudioButton(),"",Mark.Close,Finish.Close,356,5,34,34);
            close.AccessibleName="关闭并还原"; close.Click+=delegate { Close(); };
            tips.SetToolTip(close,"关闭并还原");
            string[] tabs={"相机","灯光","快捷键","设置"};
            Mark[] symbols={Mark.Camera,Mark.Lamp,Mark.Keys,Mark.Settings};
            for(int i=0;i<pages.Length;i++)
            {
                int index=i;
                navigation[i]=ButtonAt(this,new StudioButton(),tabs[i],symbols[i],Finish.Tab,14+94*i,44,94,37);
                navigation[i].AccessibleRole=AccessibleRole.PageTab;
                navigation[i].Click+=delegate { SelectPage(index); };
                pages[i]=i==2 ? new KeyGuide() : new Panel();
                pages[i].AccessibleName=tabs[i]; pages[i].Visible=false;
                Put(this,pages[i],18,84,368,316);
            }

            BuildConnection(); BuildLights();
            Section(pages[2],"键盘操作",1);Section(pages[2],"手柄操作",206,27,false);
            ButtonAt(this,restoreAll,"全部还原",Mark.Restore,Finish.Action,297,451,102,42);
            restoreAll.Click+=delegate { RestoreEverything(); };
            tips.SetToolTip(restoreAll,"还原全部修改，保留连接");
            Note(this,status,"",42,403,344,40);
            status.Cursor=Cursors.Help;
            status.Click+=delegate { if(status.Text.Length>0) tips.Show(status.Text,status,0,Ink.Px(-42),15000); };
            SelectPage(0);
        }
        internal void SelectPage(int index)
        {
            if(index<0 || index>=pages.Length) throw new ArgumentOutOfRangeException("index");
            SuspendLayout();
            ActivePage=index;
            for(int i=0;i<pages.Length;i++) {
                pages[i].Visible=i==index;
                navigation[i].Selected=i==index;
            }
            ResumeLayout(true);
        }
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(keyData==(Keys.Control|Keys.Tab) || keyData==(Keys.Control|Keys.Shift|Keys.Tab))
            {
                SelectPage((ActivePage+((keyData&Keys.Shift)!=0 ? 3 : 1))%pages.Length);
                navigation[ActivePage].Focus(); return true;
            }
            return base.ProcessCmdKey(ref msg,keyData);
        }
        private void BuildConnection()
        {
            Panel p=pages[3];
            Section(p,"软件更新",2);
            BuildUpdatePanel(p);
            Section(p,"操作设置",109);
            ((StudioSwitch)pauseDriving).Symbol=Mark.Gamepad; ((StudioSwitch)hintsSwitch).Symbol=Mark.Keys;
            pauseDriving.Text="自由相机时暂停游戏按键"; pauseDriving.Checked=true;
            pauseDriving.CheckedChanged+=delegate {
                if(pauseDriving.Checked && camera!=null && camera.Enabled && !faulted) StartPadLease();
                else StopPadLease();
            };
            Put(p,pauseDriving,0,141,368,33);
            hintsSwitch.Text="显示游戏内快捷键提示"; hintsSwitch.Checked=shortcutHintsVisible;
            hintsSwitch.CheckedChanged+=delegate { if(hintsSwitch.Checked!=shortcutHintsVisible) ToggleShortcutHints(); };
            Put(p,hintsSwitch,0,175,368,33);
            Section(p,"运行状态",211,22);
            Note(p,padStatus,"正在检测手柄…",7,236,354,28);
            Note(p,cameraStatus,"相机未启用\nF8 开启镜头延时，并设 FOV 50。",7,264,354,52);
        }
        private void ConnectionIndicator()
        {
            string text=faulted ? "需还原" : connecting!=null ? "连接中" : session==null ? "未连接" : "已连接";
            Color dot=faulted || connecting!=null ? Ink.Warning : session==null ? Ink.Dim : Ink.Accent;
            if(linkBadge.Text!=text || linkBadge.Indicator!=dot) {
                linkBadge.Indicator=dot; linkBadge.Text=text; linkBadge.Invalidate();
                status.ForeColor=faulted ? Ink.Warning : Ink.Muted; Invalidate(Ink.Pixels(17,410,22,26));
            }
        }

        private void LampMenu(string title,ComboBox box,int y,object[] options,Action<int> apply)
        {
            Panel p=pages[1];
            ((StudioCombo)box).Symbol=box==head ? Mark.Lamp : box==turn ? Mark.Turn : Mark.Rank;
            box.AccessibleName=title; box.Items.AddRange(options); box.SelectedIndex=0;
            Put(p,box,0,y,368,28);
            box.SelectedIndexChanged+=delegate { if(!updating) Act(delegate { apply(box.SelectedIndex); }); };
        }
        private void LampSwitch(CheckBox c,string s,Mark icon,int y,Action<bool> apply)
        {
            c.Text=s; ((StudioSwitch)c).Symbol=icon; Put(pages[1],c,0,y,368,24);
            c.CheckedChanged+=delegate { if(!updating) Act(delegate { apply(c.Checked); }); };
        }
        private void BuildLights()
        {
            Panel p=pages[1];
            Section(p,"车辆灯光",0,22);
            LampMenu("大灯模式",head,24,new object[]{"自动","关闭","示宽灯","近光灯","远光灯"},i=>backend.SetHeadlamp(i));
            LampMenu("转向灯",turn,53,new object[]{"关闭","左转向灯","右转向灯","双闪警示灯"},i=>backend.SetTurn(i));
            object[] ranks=new object[100]; ranks[0]="原生（取消名次覆盖）";
            for(int i=1;i<=99;i++) ranks[i]="第 "+i+" 名";
            LampMenu("排名灯",rankLight,82,ranks,i=>backend.SetRankingLight(i));
            Section(p,"辅助灯光",111,21);
            LampSwitch(reverseLight,"倒车灯",Mark.Reverse,134,b=>backend.SetReverseLight(b));
            LampSwitch(frontFog,"前雾灯",Mark.Fog,158,b=>backend.SetFrontFog(b));
            LampSwitch(rearFog,"雨灯／后雾灯",Mark.Rain,182,b=>backend.SetRearFog(b));
            LampSwitch(brakeLight,"刹车灯",Mark.Brake,206,b=>backend.SetBrakeLight(b));
            LampSwitch(flashLight,"闪灯／信号灯",Mark.Flash,230,b=>backend.SetFlashLight(b));
            LampSwitch(specialLight,"特殊光照",Mark.Bulb,254,b=>backend.SetSpecialLight(b));
            Note(p,lampNote,"可用灯光取决于当前车型",8,278,246,38);
            ButtonAt(p,restoreLights,"还原灯光",Mark.Undo,Finish.Default,255,282,112,31);
            restoreLights.Click+=delegate { Act(delegate { ShowRestore(backend.RestoreLights(),"已还原灯光。"); RefreshValues(); }); };
        }

        private void Stepper(Control input,string name,int y,Action<int> step)
        {
            StudioField field=new StudioField { Flat=true }; Put(pages[0],field,239,y,129,32);
            StudioButton minus=ButtonAt(field,new StudioButton(),"",Mark.Minus,Finish.Step,1,2,18,28);
            StudioButton plus=ButtonAt(field,new StudioButton(),"",Mark.Plus,Finish.Step,110,2,18,28);
            minus.BackColor=plus.BackColor=Ink.Base;
            minus.AccessibleName="减少"+name; plus.AccessibleName="增加"+name;
            minus.Click+=delegate { step(-1); }; plus.Click+=delegate { step(1); };
            input.BackColor=Ink.Base; input.AccessibleName=name;
            string suffix=input==fov ? "°" : input==speed ? "m/s" : input==shotMinutes ? "分钟" : "";
            int suffixWidth=suffix=="" ? 0 : input==fov ? 30 : 31;
            if(suffixWidth>0) {
                Label unit=LabelAt(field,suffix,109-suffixWidth,0,suffixWidth+1,32);
                unit.Font=input==fov ? titleFont : noteFont;unit.ForeColor=Ink.Muted;
            }
            int h=input is Label ? 28 : Ink.Dip(input.Height);
            Put(field,input,19,(32-h)/2,88-suffixWidth,h); input.Top=(field.Height-input.Height)/2;
            input.EnabledChanged+=delegate { minus.Enabled=plus.Enabled=input.Enabled; };
        }
        private void Number(NumericUpDown n,string name,int y,decimal min,decimal max,int digits,decimal increment,decimal initial)
        {
            n.Minimum=min; n.Maximum=max; n.DecimalPlaces=digits; n.Increment=increment; n.Value=initial;
            Stepper(n,name,y,delegate(int direction) {
                n.Value=Math.Max(min,Math.Min(max,n.Value+increment*direction));
            });
        }
        private void Track(StudioSlider track,string label,int y,int min,int max)
        {
            StudioLabel caption=(StudioLabel)LabelAt(pages[0],label,0,y,116,32);
            caption.Symbol=track==fovTrack ? Mark.Lens : track==speedTrack ? Mark.Speed : Mark.Exposure;
            caption.ForeColor=Ink.Muted;
            track.Minimum=min; track.Maximum=max; track.AccessibleName=label;
            Put(pages[0],track,116,y,124,32);
        }
        // Guard each direction so a rounded slider position never feeds back into
        // a precisely typed value, or into a freshly read camera pose.
        private static void BindTrack(StudioSlider track,NumericUpDown number,Func<decimal,int> position,Func<int,decimal> valueAt)
        {
            bool syncing=false;
            track.Value=position(number.Value);
            number.EnabledChanged+=delegate { track.Enabled=number.Enabled; };
            number.ValueChanged+=delegate {
                if(syncing) return;
                syncing=true; try { track.Value=position(number.Value); } finally { syncing=false; }
            };
            track.ValueChanged+=delegate {
                if(syncing) return;
                syncing=true; try { number.Value=Math.Max(number.Minimum,Math.Min(number.Maximum,valueAt(track.Value))); }
                finally { syncing=false; }
            };
        }
        private void BuildExposure()
        {
            Track(exposure,"曝光补偿",100,-30,30); exposure.Bipolar=true;
            value.TextAlign=ContentAlignment.MiddleCenter; value.Font=Ink.Latin(15); value.Text="0.0 EV";
            Stepper(value,"曝光",100,i=>Act(delegate { StepExposure(i); }));
            exposure.ValueChanged+=delegate {
                value.Text=(exposure.Value/10f).ToString("+0.0;-0.0;0.0")+" EV";
                if(!updating) Act(delegate { backend.SetExposure(exposure.Value/10f); });
            };
            exposure.EnabledChanged+=delegate { value.Enabled=exposure.Enabled; value.ForeColor=exposure.Enabled ? Ink.White : Ink.Muted; };
            ButtonAt(pages[0],restoreExposure,"还原曝光",Mark.Undo,Finish.Default,188,279,180,32);
            restoreExposure.Click+=delegate { Act(delegate { ShowRestore(backend.RestoreScope("exposure"),"已还原曝光。"); RefreshValues(); }); };
        }

        // Hidden-form previews render only the selected page, including controls
        // whose native windows have not been shown. Never look up a game here.
        internal void SavePreview(string path)
        {
            EnsureHandles(this); PerformLayout();
            using(Bitmap bitmap=new Bitmap(Width,Height))
            {
                DrawToBitmap(bitmap,new Rectangle(Point.Empty,Size));
                using(Graphics g=Graphics.FromImage(bitmap))
                {
                    foreach(Control child in Controls)
                    {
                        int index=Array.IndexOf<Panel>(pages,child as Panel);
                        if(index>=0 && index!=ActivePage) continue;
                        PaintPreview(child,g,0,0);
                    }
                }
                using(Graphics g=Graphics.FromImage(bitmap)) {
                    g.CompositingMode=CompositingMode.SourceCopy;
                    g.ExcludeClip(Region);
                    g.FillRectangle(Brushes.Transparent,0,0,bitmap.Width,bitmap.Height);
                }
                bitmap.Save(Path.GetFullPath(path),ImageFormat.Png);
            }
        }
        private static void EnsureHandles(Control c)
        {
            IntPtr handle=c.Handle;
            foreach(Control child in c.Controls) EnsureHandles(child);
        }
        private static void PaintPreview(Control c,Graphics g,int x,int y)
        {
            if(c.Width<=0 || c.Height<=0) return;
            x+=c.Left; y+=c.Top;
            using(Bitmap b=new Bitmap(c.Width,c.Height))
            {
                c.DrawToBitmap(b,new Rectangle(Point.Empty,c.Size)); g.DrawImageUnscaled(b,x,y);
            }
            if(c is NumericUpDown || c is ComboBox) return;
            foreach(Control child in c.Controls) PaintPreview(child,g,x,y);
        }
    }
}
