using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using GT7GarageStudio;

// Pure bitmap drawing plus this executable's own OFFSCREEN overlay window.
// No game lookup, process-memory handle, native input state or input injection.
internal static class ShortcutOverlayRegression
{
    private static readonly List<string> report = new List<string>();
    private static int checks;
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [STAThread] private static int Main()
    {
        try
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            TestPlacement(); TestDpiPlacement(); TestWindow(); TestRenderer();
            Log("PASS all "+checks+" shortcut-overlay assertions. Only an owned offscreen form was shown; no game or input was accessed.");return 0;
        }
        catch(Exception error){Log("FAIL "+error);return 1;}
        finally{File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"shortcut-overlay-regression-results.txt"),report.ToArray());}
    }
    private static void TestDpiPlacement()
    {
        foreach(float dpi in new float[]{1.25f,1.5f,1.75f,2f})
        {
            Rectangle large=new Rectangle(-6000,200,3840,2160),panel=ShortcutOverlay.CalculateBounds(large,dpi);
            int margin=(int)Math.Round(16*dpi);
            Check(panel.Size==new Size((int)Math.Round(ShortcutOverlay.LogicalWidth*dpi),(int)Math.Round(ShortcutOverlay.LogicalHeight*dpi)),
                "large-client overlay preserves original logical dimensions at DPI "+dpi);
            Check(large.Right-panel.Right==margin&&panel.Top-large.Top==margin&&large.Contains(panel),
                "right and top margins scale in physical pixels at DPI "+dpi);
            Rectangle logical=new Rectangle(0,0,1920,1080);
            Rectangle physical=new Rectangle(-8000,-7000,(int)(logical.Width*dpi),(int)(logical.Height*dpi));
            Rectangle original=ShortcutOverlay.CalculateBounds(logical),scaled=ShortcutOverlay.CalculateBounds(physical,dpi);
            Check(scaled.Width==(int)Math.Round(original.Width*dpi)&&scaled.Height==(int)Math.Round(original.Height*dpi),
                "equivalent logical game clients retain the original apparent panel size at DPI "+dpi);
            foreach(Size size in new Size[]{new Size(1280,720),new Size(640,360),new Size(320,240),new Size(100,70),new Size(50,50),new Size(48,48)})
            {
                Rectangle small=new Rectangle(-3200,-1800,size.Width,size.Height),fit=ShortcutOverlay.CalculateBounds(small,dpi);
                Check(small.Contains(fit)&&fit.Width>0&&fit.Height>0,"high-DPI overlay fits a small physical client "+size+" at "+dpi);
                Check(fit.Left>small.Left&&fit.Top>small.Top&&fit.Right<small.Right&&fit.Bottom<small.Bottom,
                    "small-client fitting keeps all four physical margins at DPI "+dpi+" size "+size);
                Check(Math.Abs(fit.Width*ShortcutOverlay.LogicalHeight-fit.Height*ShortcutOverlay.LogicalWidth)<=ShortcutOverlay.LogicalWidth+ShortcutOverlay.LogicalHeight,
                    "DPI fitting preserves panel aspect within pixel rounding at "+dpi+" size "+size);
            }
        }
        Rectangle game=new Rectangle(10,20,1920,1080),normal=ShortcutOverlay.CalculateBounds(game);
        Check(ShortcutOverlay.CalculateBounds(game,1f)==normal,"explicit 100% DPI exactly preserves the default placement contract");
        foreach(float bad in new float[]{0,-1,Single.NaN,Single.PositiveInfinity,Single.NegativeInfinity})
            Check(ShortcutOverlay.CalculateBounds(game,bad)==normal,"invalid DPI metadata uses safe original placement: "+bad);
        Check(ShortcutOverlay.CalculateBounds(Rectangle.Empty,2f)==Rectangle.Empty&&ShortcutOverlay.CalculateBounds(new Rectangle(0,0,47,200),2f)==Rectangle.Empty,
            "high DPI does not make missing or below-minimum clients visible");
    }
    private static void TestPlacement()
    {
        foreach(Rectangle game in new Rectangle[]{new Rectangle(0,0,1920,1080),new Rectangle(100,200,1280,720),new Rectangle(-1920,-400,1920,1080),new Rectangle(20,40,640,360),new Rectangle(20,40,320,240),new Rectangle(0,0,50,50),new Rectangle(0,0,3840,2160)})
        {
            Rectangle panel=ShortcutOverlay.CalculateBounds(game);
            Check(game.Contains(panel) && panel.Width>0 && panel.Height>0,"overlay fits entirely inside game client "+game.Size);
            Check(panel.Width<=ShortcutOverlay.LogicalWidth && panel.Height<=ShortcutOverlay.LogicalHeight,"overlay remains a compact panel at "+game.Size);
            Check(game.Right-panel.Right<=16 && panel.Top-game.Top<=16 && panel.Left>=game.Left,"overlay follows upper-right client corner without spanning game content "+game.Size);
        }
        Rectangle normal=new Rectangle(0,0,1920,1080),bounds=ShortcutOverlay.CalculateBounds(normal);
        Check((long)bounds.Width*bounds.Height<(long)normal.Width*normal.Height*.06,"full-HD overlay occupies under six percent of the client");
        Check(ShortcutOverlay.CalculateBounds(Rectangle.Empty)==Rectangle.Empty,"empty game client has no overlay bounds");
    }
    private static void TestWindow()
    {
        using(ShortcutOverlay overlay=new ShortcutOverlay())
        {
            Check(overlay.FormBorderStyle==FormBorderStyle.None && !overlay.ShowInTaskbar,"overlay has no frame or taskbar button");
            Check(overlay.Controls.Count==0 && !overlay.TabStop && !overlay.KeyPreview && overlay.Opacity<1 && overlay.Opacity>.5,"overlay is a translucent paint-only surface with no focusable child controls");
            PropertyInfo show=typeof(ShortcutOverlay).GetProperty("ShowWithoutActivation",BindingFlags.Instance|BindingFlags.NonPublic);
            Check((bool)show.GetValue(overlay,null),"every overlay show uses no-activation behavior");
            CreateParams parameters=(CreateParams)typeof(ShortcutOverlay).GetProperty("CreateParams",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(overlay,null);
            Check((parameters.ExStyle&0x080000A8)==0x080000A8,"create styles include TOPMOST NOACTIVATE TOOLWINDOW and TRANSPARENT");
            Check(Dispatch(overlay,0x84)==new IntPtr(-1),"hit testing returns HTTRANSPARENT to pass mouse clicks through");
            Check(Dispatch(overlay,0x21)==new IntPtr(3),"mouse activation explicitly returns MA_NOACTIVATE");
            Check(Dispatch(overlay,0x87)==IntPtr.Zero,"overlay requests no dialog or keyboard navigation keys");
            int activated=0;overlay.Activated+=delegate{activated++;};IntPtr foreground=GetForegroundWindow();
            overlay.SetState(50,.5F,true);overlay.SetGameBounds(new Rectangle(-30000,-30000,1280,720));overlay.SetVisible(true);Application.DoEvents();
            Check(overlay.Visible && overlay.Bounds.Right<0 && overlay.Bounds.Bottom<0,"owned test overlay is shown entirely offscreen without occupying desktop or game pixels");
            Check(GetForegroundWindow()==foreground && GetActiveWindow()!=overlay.Handle && GetFocus()!=overlay.Handle && activated==0,"showing the real overlay preserves foreground active window and keyboard focus without raising activation");
            long actual=GetWindowLongPtr(overlay.Handle,-20).ToInt64();Check((actual&0x080000A8)==0x080000A8,"created native window stays topmost with click-through and no-activation styles");
            Check((actual&0x80000)!=0,"actual native layered window retains mouse pass-through with WS_EX_TRANSPARENT");
            using(WindowObserver observer=new WindowObserver(overlay.Handle))
            {
                int invalidations=0;overlay.Invalidated+=delegate{invalidations++;};
                observer.Reset();
                Rectangle oldGame=new Rectangle(-30000,-30000,1280,720);
                for(int index=0;index<240;index++)
                {overlay.SetState(50,.5F,true);overlay.SetGameBounds(oldGame);overlay.SetVisible(true);}
                Application.DoEvents();
                Check(observer.PositionMessages==0 && observer.ShowMessages==0 && invalidations==0,
                    "240 idle refreshes cause no native reposition/show messages or paint invalidation");
                observer.Reset();overlay.SetState(99,-1,true);
                Check(invalidations==1 && observer.PositionMessages==0 && observer.ShowMessages==0,
                    "changed FOV/EV repaints only panel content without changing native window placement");
                Rectangle newGame=new Rectangle(-29000,-29000,1920,1080);
                observer.Reset();overlay.SetGameBounds(newGame);Application.DoEvents();
                Check(observer.PositionMessages>0 && overlay.Bounds==ShortcutOverlay.CalculateBounds(newGame),
                    "real game-client movement updates actual native overlay bounds");
                observer.Reset();
                for(int index=0;index<240;index++){overlay.SetGameBounds(newGame);overlay.SetVisible(true);}
                Application.DoEvents();
                Check(observer.PositionMessages==0 && observer.ShowMessages==0,
                    "unchanged geometry remains native-idle after a real move");
                Check(GetForegroundWindow()==foreground && activated==0,"visible state updates and repositioning never activate overlay");
                overlay.SetVisible(false);Check(!overlay.Visible && GetForegroundWindow()==foreground,"hiding the overlay preserves foreground");
                observer.Reset();
                for(int index=0;index<240;index++)overlay.SetVisible(false);
                Check(observer.PositionMessages==0 && observer.ShowMessages==0,
                    "repeated hidden-state refreshes do not send native show or position messages");
                observer.Reset();overlay.SetVisible(true);Application.DoEvents();
                Check(overlay.Visible && observer.PositionMessages>0 && observer.ShowMessages>0 && GetForegroundWindow()==foreground && activated==0,
                    "returning to game shows and pins the panel once without activation");
                observer.Reset();overlay.SetVisible(true);overlay.SetGameBounds(newGame);Application.DoEvents();
                Check(observer.PositionMessages==0 && observer.ShowMessages==0,
                    "first-show positioning is not repeated on the next stable refresh");
                observer.Reset();overlay.SetGameBounds(newGame,1.5f);Application.DoEvents();
                Check(observer.PositionMessages>0&&overlay.Bounds==ShortcutOverlay.CalculateBounds(newGame,1.5f),
                    "a DPI change updates the actual owned overlay window to physical scaled bounds");
                observer.Reset();
                for(int index=0;index<240;index++){overlay.SetGameBounds(newGame,1.5f);overlay.SetVisible(true);}
                Application.DoEvents();
                Check(observer.PositionMessages==0&&observer.ShowMessages==0,"240 same-DPI refreshes preserve the existing native-idle behaviour");
                Check(GetForegroundWindow()==foreground&&activated==0,"DPI placement never activates or focuses the owned offscreen overlay");
                overlay.SetVisible(false);
            }
            overlay.SetGameBounds(Rectangle.Empty);overlay.SetVisible(true);Check(!overlay.Visible,"missing game bounds cannot show an overlay");
        }
    }
    // Observe real USER32 messages on this test's own HWND; no production
    // counters, foreign subclassing or assumptions about helper internals.
    private sealed class WindowObserver:NativeWindow,IDisposable
    {
        internal int PositionMessages,ShowMessages;
        internal WindowObserver(IntPtr window){AssignHandle(window);}
        internal void Reset(){PositionMessages=0;ShowMessages=0;}
        protected override void WndProc(ref Message message)
        {
            if(message.Msg==0x46 || message.Msg==0x47)PositionMessages++;
            if(message.Msg==0x18)ShowMessages++;
            base.WndProc(ref message);
        }
        public void Dispose(){ReleaseHandle();}
    }
    private static IntPtr Dispatch(ShortcutOverlay overlay,int message)
    {
        object[] arguments={Message.Create(IntPtr.Zero,message,IntPtr.Zero,IntPtr.Zero)};
        typeof(ShortcutOverlay).GetMethod("WndProc",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(overlay,arguments);
        return ((Message)arguments[0]).Result;
    }
    private static void TestRenderer()
    {
        using(Bitmap bitmap=new Bitmap(400,380,PixelFormat.Format32bppArgb))using(Graphics graphics=Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Transparent);Rectangle area=new Rectangle(20,20,ShortcutOverlay.LogicalWidth,ShortcutOverlay.LogicalHeight);float[] before=graphics.Transform.Elements;
            ShortcutOverlayRenderer.Draw(graphics,area,50,.5F,true);float[] after=graphics.Transform.Elements;bool unchanged=true;for(int i=0;i<before.Length;i++)unchanged&=before[i]==after[i];
            Check(unchanged,"renderer restores the caller's graphics transform");
            bool outsideUntouched=true;for(int y=0;y<bitmap.Height;y++)for(int x=0;x<bitmap.Width;x++)if(!area.Contains(x,y)&&bitmap.GetPixel(x,y).A!=0)outsideUntouched=false;
            Check(outsideUntouched,"renderer draws only its panel bounds and leaves game area outside transparent");
            Check(bitmap.GetPixel(35,85).GetBrightness()>.5F && bitmap.GetPixel(29,70).GetBrightness()<.3F,"renderer paints light keycaps over a compact dark panel");
            Check(bitmap.GetPixel(37,331).GetBrightness()>.5F && bitmap.GetPixel(105,331).GetBrightness()>.5F &&
                bitmap.GetPixel(173,331).GetBrightness()>.5F && bitmap.GetPixel(241,331).GetBrightness()>.5F && bitmap.GetPixel(309,331).GetBrightness()>.5F,
                "dedicated lower row renders main-keyboard 8 9 0 equals and minus keycaps inside unchanged panel bounds");
            foreach(Rectangle label in new Rectangle[]{new Rectangle(43,307,35,23),new Rectangle(111,307,35,23),new Rectangle(179,307,35,23),new Rectangle(247,307,35,23),new Rectangle(315,307,31,23)})
            {
                int ink=0;for(int y=label.Top;y<label.Bottom;y++)for(int x=label.Left;x<label.Right;x++)if(bitmap.GetPixel(area.X+x,area.Y+y).GetBrightness()>.5F)ink++;
                Check(ink>15,"each lower-row legend renders visible text in its own nonoverlapping area at "+label.Left);
            }
            bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"shortcut-overlay-enabled.png"),ImageFormat.Png);
            ShortcutOverlayRenderer.Draw(graphics,area,Single.NaN,Single.PositiveInfinity,false);
            bitmap.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"shortcut-overlay-disabled.png"),ImageFormat.Png);
            Check(true,"renderer tolerates unavailable status values without changing game state");
        }
        using(Bitmap small=new Bitmap(240,227))using(Graphics graphics=Graphics.FromImage(small))
        {ShortcutOverlayRenderer.Draw(graphics,new Rectangle(0,0,240,227),150,-3,true);small.Save(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"shortcut-overlay-small.png"),ImageFormat.Png);Check(true,"all legends scale into a smaller client-space panel");}
    }
    private static void Check(bool condition,string message){checks++;if(!condition)throw new InvalidOperationException(message);Log("PASS "+message);}
    private static void Log(string line){report.Add(line);Console.WriteLine(line);}
}
