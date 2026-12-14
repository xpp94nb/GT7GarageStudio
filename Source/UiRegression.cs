using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Windows.Forms;
using GT7Freecam;
using GT7GarageStudio;
using Microsoft.Win32.SafeHandles;

// Offline GUI smoke: the main panel is never shown. The independent hint-layer
// test uses only this process's own offscreen window. No game lookup, keyboard
// polling, global hook, real-game connection or input lease is ever started.
internal static class UiRegression
{
    private static readonly List<string> Results = new List<string>();
    private static readonly string Work = AppDomain.CurrentDomain.BaseDirectory;
    private static int checks;
    private static readonly BindingFlags Private = BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Public;
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [STAThread] private static int Main()
    {
        Directory.CreateDirectory(Work);
        try
        {
            Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
            TestCloseThenDispose(); TestOffline(); TestCompactInteractions(); TestExposureStepper(); TestAttachedAndRestoreFailure(); TestExtraLightControls(); TestFrontFogShortcutIntegration(); TestLightEquipmentStates(); TestHudOverlayIndependence(); TestHandoffAbort(); TestF8Activation(); TestAdjustmentShortcuts();
            Log("PASS all " + checks + " GUI assertions. No game or desktop input was accessed."); return 0;
        }
        catch(Exception error){Log("FAIL " + error);return 1;}
        finally{File.WriteAllLines(Path.Combine(Work,"ui-regression-results.txt"),Results.ToArray());}
    }
    private static void TestCloseThenDispose()
    {
        int cancelled=0;
        using(SafeMainForm form=new SafeMainForm(false)) {
            IntPtr window=form.Handle;
            F<System.Threading.CancellationTokenSource>(form,"networkStop").Token.Register(delegate { ++cancelled; });
            form.Close();
            Check(form.IsDisposed && !form.FinishUpdate(),"window close finishes cleanup without a staged update");
            // Main disposes again when it leaves the using block.
        }
        Check(cancelled==1,"close and dispose cancel network work exactly once");
    }
    private static void TestOffline()
    {
        using(SafeMainForm form=new SafeMainForm(false))
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop(); EnsureHandles(form); form.PerformLayout();
            Check(F<StudioSession>(form,"session")==null,"offline constructor does not connect");
            Check(!form.Visible,"test form remains hidden");
            Check(!F<bool>(form,"watchGame") && F<Button>(form,"checkUpdate").Enabled,"offline test does not start game discovery or network checks");
            MethodInfo setPad=typeof(SafeMainForm).GetMethod("SetControllerStatus",Private);
            Label pad=F<Label>(form,"padStatus");
            setPad.Invoke(form,new object[]{new ControllerInput {Connected=true,IsDualSense=true}});
            Check(pad.Text=="DualSense 已连接" && F<StudioSession>(form,"session")==null,"native DualSense status visible before session");
            setPad.Invoke(form,new object[]{new ControllerInput {Connected=true}});
            Check(pad.Text=="XInput 手柄已连接","XInput status names the correct source");
            setPad.Invoke(form,new object[]{new ControllerInput()});
            Check(!pad.Text.Contains("已连接"),"disconnected status does not keep a stale controller");
            Check(form.Region!=null && !form.Region.IsVisible(0,0) && !form.Region.IsVisible(form.Width-1,0) &&
                  !form.Region.IsVisible(0,form.Height-1) && !form.Region.IsVisible(form.Width-1,form.Height-1) &&
                  form.Region.IsVisible(form.Width/2,form.Height/2),"all four screen corners are rounded and the center stays interactive");
            Check(form.GetType().GetField("pid",Private)==null && form.GetType().GetField("find",Private)==null,"no manual PID or search controls");
            Check(F<Button>(form,"toggle").Enabled && F<Button>(form,"toggle").Text.Contains("F8"),"offline F8 action remains available to find a game started later");
            foreach(string name in new string[]{"reset","fov","fovTrack","exposure","head","turn","frontFog","rearFog","brakeLight","reverseLight","flashLight","specialLight","rankLight","restoreExposure","restoreLights","restoreAll","shotTimingToggle","nextShot","toggleHud"})
                Check(!F<Control>(form,name).Enabled,"offline game control disabled: "+name);
            NumericUpDown speed=F<NumericUpDown>(form,"speed"),fov=F<NumericUpDown>(form,"fov");
            Check(speed.Enabled && speed.Value==.5M && speed.Minimum==.05M && speed.Maximum==30M,"speed default and limits preserved");
            Check(fov.Value==50M && fov.Minimum==1M && fov.Maximum==150M,"default FOV is fifty with supported one-to-150-degree limits");
            Check(F<CheckBox>(form,"pauseDriving").Checked,"input pause defaults to checked");
            NumericUpDown shotMinutes=F<NumericUpDown>(form,"shotMinutes");
            Check(shotMinutes.Enabled && shotMinutes.Value==60 && shotMinutes.Minimum==1 && shotMinutes.Maximum==240,"shot duration defaults to sixty minutes with one-to-240-minute range");
            Check(!F<CheckBox>(form,"shotTimingToggle").Checked,"automatic shot timing starts unchecked");
            Check(F<StudioSlider>(form,"exposure").Minimum==-30 && F<StudioSlider>(form,"exposure").Maximum==30,"exposure limits preserved");
            Check(F<ComboBox>(form,"head").Items.Count==5 && F<ComboBox>(form,"turn").Items.Count==4,"complete headlamp and turn modes present");
            Check(!F<CheckBox>(form,"brakeLight").Checked && !F<CheckBox>(form,"reverseLight").Checked,"new light switches default to off without connection");
            Check(!F<CheckBox>(form,"flashLight").Checked && !F<CheckBox>(form,"specialLight").Checked,"extra-light switches default to unchecked");
            ComboBox rank=F<ComboBox>(form,"rankLight");Check(rank.Items.Count==100 && rank.SelectedIndex==0 && rank.Items[0].ToString().Contains("原生") && !rank.Items[0].ToString().Contains("关闭"),"ranking control offers native cancellation and all ninety-nine manual positions");
            Check(F<StudioSlider>(form,"fovTrack").Minimum==1 && F<StudioSlider>(form,"fovTrack").Maximum==150 && F<StudioSlider>(form,"fovTrack").Value==50,"compact FOV slider matches numeric defaults and limits");
            Check(F<StudioSlider>(form,"speedTrack").Enabled && F<StudioSlider>(form,"speedTrack").Minimum==0 && F<StudioSlider>(form,"speedTrack").Maximum==1000,"compact speed slider exposes its available logarithmic input range");
            Check(F<CheckBox>(form,"hintsSwitch").Checked && F<CheckBox>(form,"hintsSwitch").Enabled,"shortcut hints remain an available preference before connection");
            Check(form.ActivePage==0,"compact studio initially selects the camera page");
            InspectPages(form,null,"integrated-ui-offline");
            form.SelectPage(0);
            SavePreview(form,Path.Combine(Work,"integrated-ui-offline.png"));
            Check(F<StudioSession>(form,"session")==null && !form.Visible,"rendering does not show or connect the form");
        }
    }
    private static void InspectPages(SafeMainForm form,GameBackend backend,string previewPrefix)
    {
        Panel[] pages=F<Panel[]>(form,"pages");StudioButton[] navigation=F<StudioButton[]>(form,"navigation");
        Check(form.Width<=420 && form.Height<=510,"window stays within compact bounds");
        Check(pages.Length==4 && navigation.Length==4,"compact studio exposes four pages and four navigation buttons");
        int writes=backend==null?0:backend.Memory.WriteCount;
        Rectangle shared=pages[0].Bounds;long clientArea=(long)form.ClientSize.Width*form.ClientSize.Height;
        string[] names={"camera","lights","shortcuts","settings"};
        for(int selected=0;selected<4;selected++)
        {
            form.SelectPage(selected);form.PerformLayout();
            Check(form.ActivePage==selected,"page selection records the requested active page: "+names[selected]);
            int marked=0;
            for(int index=0;index<4;index++)
            {
                if(navigation[index].Selected)marked++;
                Check(navigation[index].Selected==(index==selected),"only the active navigation button is selected: "+selected+" / "+index);
                Check(pages[index].Parent==form && form.Controls.Contains(pages[index]),"page remains an owned direct child of the form: "+index);
                Check(pages[index].Bounds==shared && shared.Width>0 && shared.Height>0 && form.ClientRectangle.Contains(shared),"overlapping pages share a nonempty bounded content rectangle: "+index);
                Check((long)shared.Width*shared.Height>=clientArea*4/10 && (long)shared.Width*shared.Height<=clientArea,"content page uses a usable bounded share of the compact window: "+index);
            }
            Check(marked==1,"navigation identifies exactly one active page without relying on hidden Form.Visible");
            SavePreview(form,Path.Combine(Work,previewPrefix+"-"+names[selected]+".png"));
        }
        // Both walkers already visit every child of every page, including
        // inactive pages. One whole-tree pass covers all four layouts.
        InspectBounds(form,"Compact pages",null);InspectInteractiveOverlap(form,null);
        foreach(string name in new string[]{"fov","fovTrack","speed","speedTrack","exposure","shotTimingToggle","shotMinutes","nextShot","reset","restoreExposure"})
            Check(pages[0].Contains(F<Control>(form,name)),"camera page contains its live editor: "+name);
        foreach(string name in new string[]{"head","turn","frontFog","rearFog","brakeLight","reverseLight","flashLight","specialLight","rankLight"})
            Check(pages[1].Contains(F<Control>(form,name)),"lighting page contains its native control: "+name);
        Check(pages[3].Contains(F<CheckBox>(form,"hintsSwitch")),"settings page contains shortcut-hint preference");
        foreach(string name in new string[]{"toggle","toggleHud","restoreAll"})
        {
            bool insidePage=false;foreach(Panel page in pages)insidePage|=page.Contains(F<Control>(form,name));
            Check(!insidePage && form.Contains(F<Control>(form,name)),"global recovery/action remains outside page selection: "+name);
        }
        if(backend!=null)Check(backend.Memory.WriteCount==writes,"navigating and rendering every page performs zero game writes");
    }
    private static void TestCompactInteractions()
    {
        using(Fixture fixture=new Fixture())using(SafeMainForm form=new SafeMainForm(false))
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop();Set(form,"session",fixture.Session);Call(form,"RefreshValues");Call(form,"RefreshEnabled");EnsureHandles(form);
            InspectPages(form,fixture.Lighting,"integrated-ui-attached-pages");form.SelectPage(0);
            StudioSlider lens=F<StudioSlider>(form,"fovTrack"),speedTrack=F<StudioSlider>(form,"speedTrack");NumericUpDown lensNumber=F<NumericUpDown>(form,"fov"),speedNumber=F<NumericUpDown>(form,"speed");
            Check(lens.Enabled && lens.Value==60,"attached FOV slider reads the native camera with its numeric partner");
            lens.Value=35;Check(lensNumber.Value==35 && fixture.Camera.Fov==35,"FOV slider updates numeric field and the enabled camera once requested");
            lensNumber.Value=67;Check(lens.Value==67 && fixture.Camera.Fov==67,"numeric FOV edit synchronizes the compact slider");
            PressStep(lensNumber,Mark.Plus);Check(lensNumber.Value==68 && lens.Value==68 && fixture.Camera.Fov==68,"FOV plus button follows the numeric one-degree increment and synchronizes the slider");
            PressStep(lensNumber,Mark.Minus);Check(lensNumber.Value==67 && lens.Value==67 && fixture.Camera.Fov==67,"FOV minus button reverses the numeric step without changing its direction");
            Check(fixture.NativeFov==60,"compact lens edits leave the original camera FOV unchanged");
            speedTrack.Value=0;Check(speedNumber.Value==.05M && Math.Abs(fixture.Camera.Speed-.05F)<.0001F,"speed-slider lower endpoint synchronizes numeric and camera speed");
            speedTrack.Value=1000;Check(speedNumber.Value==30M && fixture.Camera.Speed==30F,"speed-slider upper endpoint synchronizes numeric and camera speed");
            speedTrack.Value=500;Check(Math.Abs((double)speedNumber.Value-Math.Sqrt(.05*30))<.02,"speed-slider midpoint follows logarithmic rather than linear speed");
            speedNumber.Value=1;int one=speedTrack.Value;Check(one>0 && one<1000 && fixture.Camera.Speed==1F,"numeric speed edit updates the slider and camera");
            PressStep(speedNumber,Mark.Plus);Check(speedNumber.Value==1.1M && Math.Abs(fixture.Camera.Speed-1.1F)<.0001F,"speed plus button uses the numeric one-tenth increment");
            PressStep(speedNumber,Mark.Minus);Check(speedNumber.Value==1M && fixture.Camera.Speed==1F && speedTrack.Value==one,"speed minus button returns numeric and logarithmic slider to the prior speed");
            speedTrack.Value=0;speedTrack.Value=one;Check(Math.Abs((double)speedNumber.Value-1)<.02,"numeric-to-slider round trip retains the requested speed within display precision");
            int writes=fixture.Lighting.Memory.WriteCount,cameraWrites=fixture.Camera.MemoryWriteAttempts;bool cameraEnabled=fixture.Camera.Enabled,hudEnabled=fixture.Session.Hud.Enabled;CheckBox hints=F<CheckBox>(form,"hintsSwitch");form.SelectPage(3);
            hints.Checked=false;Check(!F<bool>(form,"shortcutHintsVisible") && !hints.Checked,"settings switch hides shortcut hints without requiring a hotkey");
            Call(form,"ToggleShortcutHints");Check(F<bool>(form,"shortcutHintsVisible") && hints.Checked,"shortcut action updates the settings switch in the opposite direction");
            Check(writes==fixture.Lighting.Memory.WriteCount && cameraWrites==fixture.Camera.MemoryWriteAttempts && cameraEnabled==fixture.Camera.Enabled && hudEnabled==fixture.Session.Hud.Enabled,"page and hint preferences change neither camera publication nor native HUD state");
            Call(form,"RefreshValues");Call(form,"RefreshEnabled");Check(lens.Value==(int)lensNumber.Value,"value refresh keeps numeric and slider lens views synchronized");
            Check(F<HudShortcutHook>(form,"hudShortcutHook")==null && F<object>(form,"studioShortcuts")==null,"compact fixture rendering installs no global shortcut hook");
        }
    }
    private static StudioButton StepButton(Control input,Mark symbol)
    {
        Check(input.Parent!=null,"step editor belongs to its composed field");
        StudioButton found=null;int count=0;
        foreach(Control child in input.Parent.Controls)
        {
            StudioButton button=child as StudioButton;
            if(button!=null && button.Symbol==symbol){found=button;count++;}
        }
        Check(count==1,"composed editor has exactly one "+symbol+" step button");return found;
    }
    private static void Press(Button button)
    {typeof(Button).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(button,new object[]{EventArgs.Empty});}
    private static void PressStep(Control input,Mark symbol)
    {StudioButton button=StepButton(input,symbol);Check(button.Enabled,"requested step button is available: "+symbol);Press(button);}
    private static void ExposureView(SafeMainForm form,Fixture fixture,float expected,string message)
    {
        Check(Math.Abs(fixture.Lighting.Exposure-expected)<.0001F && F<StudioSlider>(form,"exposure").Value==(int)Math.Round(expected*10),message+" backend and slider");
        string text=F<Label>(form,"value").Text;
        Check(text.Contains(expected.ToString("+0.0;-0.0;0.0")) && text.Contains("EV"),message+" displayed EV");
    }
    private static void TestExposureStepper()
    {
        using(Fixture fixture=new Fixture())using(SafeMainForm form=new SafeMainForm(false))
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop();Set(form,"session",fixture.Session);Call(form,"RefreshValues");Call(form,"RefreshEnabled");form.SelectPage(0);
            Label value=F<Label>(form,"value");StudioSlider slider=F<StudioSlider>(form,"exposure");
            StudioButton minus=StepButton(value,Mark.Minus),plus=StepButton(value,Mark.Plus);
            Check(minus.Enabled && plus.Enabled,"connected exposure offers both horizontal step buttons");
            float original=fixture.Lighting.Exposure;int cameraWrites=fixture.Camera.MemoryWriteAttempts;float fov=fixture.Camera.Fov;
            ExposureView(form,fixture,original,"exposure field reads the original native value");
            Press(plus);ExposureView(form,fixture,original+.5F,"exposure plus requests half an EV");
            Press(minus);ExposureView(form,fixture,original,"exposure minus reverses exactly half an EV");
            slider.Value=-15;ExposureView(form,fixture,-1.5F,"direct slider editing updates native and label views");
            Press(plus);ExposureView(form,fixture,-1F,"plus direction remains correct for negative EV");
            Press(minus);ExposureView(form,fixture,-1.5F,"minus direction remains correct for negative EV");
            slider.Value=28;Press(plus);ExposureView(form,fixture,3F,"half-EV request clamps at the upper limit");
            int writes=fixture.Lighting.Memory.WriteCount;Press(plus);ExposureView(form,fixture,3F,"repeated plus remains at the upper limit");
            Check(fixture.Lighting.Memory.WriteCount==writes,"plus at the maximum performs no redundant native write");
            slider.Value=-28;Press(minus);ExposureView(form,fixture,-3F,"half-EV request clamps at the lower limit");
            writes=fixture.Lighting.Memory.WriteCount;Press(minus);ExposureView(form,fixture,-3F,"repeated minus remains at the lower limit");
            Check(fixture.Lighting.Memory.WriteCount==writes,"minus at the minimum performs no redundant native write");
            Press(F<Button>(form,"restoreExposure"));ExposureView(form,fixture,original,"restore-exposure click restores the first native value and refreshes both views");
            Check(!fixture.Lighting.HasPendingScope("exposure") && fixture.Camera.MemoryWriteAttempts==cameraWrites && fixture.Camera.Fov==fov && fixture.Camera.Enabled,"exposure-only restoration preserves camera pose and activation");
            Press(plus);Press(F<Button>(form,"restoreAll"));ExposureView(form,fixture,original,"restore-all click also restores exposure and refreshes the composed editor");
            Check(!fixture.Lighting.HasPendingScope("exposure") && !fixture.Camera.Enabled && F<StudioSession>(form,"session")==fixture.Session,"restore-all finishes exposure and camera recovery while retaining the linked session");
        }
    }
    private static void TestAttachedAndRestoreFailure()
    {
        using(Fixture fixture=new Fixture())
        using(SafeMainForm form=new SafeMainForm(false))
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop(); Set(form,"session",fixture.Session); Call(form,"RefreshValues"); Call(form,"RefreshEnabled");
            foreach(string name in new string[]{"toggle","reset","fov","exposure","head","turn","frontFog","rearFog","brakeLight","reverseLight","flashLight","specialLight","rankLight","restoreExposure","restoreLights","restoreAll"})
                Check(F<Control>(form,name).Enabled,"attached camera+lighting control enabled: "+name);
            Check(F<Button>(form,"linkBadge").Text=="已连接","automatic connection indicator reflects the attached session");
            Check(F<Button>(form,"toggle").Text.Contains("还原") && F<Button>(form,"restoreAll").Enabled,"shared session retains recovery actions");
            Check(F<StudioSlider>(form,"exposure").Value==2 && F<NumericUpDown>(form,"fov").Value==60,"state synchronization reads synthetic game values");
            Check(fixture.Lighting.Memory.WriteCount==0,"mounting and refreshing controls do not write game values");
            Check(F<CheckBox>(form,"shotTimingToggle").Enabled && !F<Button>(form,"nextShot").Enabled,"attached panel allows shot timing but not next shot before enabling it");
            F<CheckBox>(form,"shotTimingToggle").Checked=true;
            Check(fixture.Session.ShotTiming.Enabled && fixture.Session.ShotTiming.IsAdvancing,"shot-timing checkbox starts native transition settling");
            fixture.AdvanceTiming(0,true);fixture.AdvanceTiming(3,true);Call(form,"RefreshValues");Call(form,"RefreshEnabled");
            Check(fixture.Session.ShotTiming.Paused && !F<Button>(form,"nextShot").Enabled,"freecam pauses active shot hold and disables next-shot action");
            Check(fixture.TurntableHeld,"settled freecam UI holds the vehicle turntable with the camera track");
            int timingWrites=fixture.Lighting.Memory.WriteCount;F<NumericUpDown>(form,"shotMinutes").Value=2;
            Check(fixture.Session.ShotTiming.HoldDuration==TimeSpan.FromMinutes(2) && timingWrites==fixture.Lighting.Memory.WriteCount,"editing shot minutes updates duration without a game write");
            Call(form,"RefreshShotTimingValues");Check(timingWrites==fixture.Lighting.Memory.WriteCount && F<Label>(form,"shotTimingStatus").Text.Length>0,"shot-timing status refresh is read-only");
            F<CheckBox>(form,"shotTimingToggle").Checked=false;Check(!fixture.Session.ShotTiming.Enabled && fixture.Camera.Enabled && fixture.PlaybackRestored,"stopping shot timing preserves freecam and restores native speed");
            fixture.SetFreecam(false);F<CheckBox>(form,"shotTimingToggle").Checked=true;fixture.AdvanceTiming(3,false);fixture.AdvanceTiming(6,false);Call(form,"RefreshEnabled");
            Check(F<Button>(form,"nextShot").Enabled,"next-shot action enables after settled hold with freecam off");
            typeof(Button).GetMethod("OnClick",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(F<Button>(form,"nextShot"),new object[]{EventArgs.Empty});
            Check(fixture.Session.ShotTiming.IsAdvancing && !F<Button>(form,"toggle").Enabled && !F<Button>(form,"nextShot").Enabled,"next-shot click runs native transition and blocks mid-transition freecam enable");
            Check(fixture.TurntableReleased,"next-shot UI releases the vehicle turntable for native camera handoff");
            F<CheckBox>(form,"shotTimingToggle").Checked=false;fixture.SetFreecam(true);F<NumericUpDown>(form,"shotMinutes").Value=60;Call(form,"RefreshValues");Call(form,"RefreshEnabled");
            F<ComboBox>(form,"head").SelectedIndex=4;Check(fixture.Lighting.HeadlampMode==4 && fixture.Camera.Enabled && fixture.PlaybackRestored,"headlamp dropdown updates mode while preserving freecam and original stage speed");
            F<ComboBox>(form,"head").SelectedIndex=1;Check(fixture.Lighting.HeadlampMode==1,"headlamp dropdown updates the requested off mode");
            typeof(Button).GetMethod("OnClick",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(F<Button>(form,"restoreLights"),new object[]{EventArgs.Empty});Check(F<ComboBox>(form,"head").SelectedIndex==1,"restore-lights button restores the original native mode");
            fixture.Lighting.Feature.brake_lights=false; fixture.Lighting.Feature.reverse_lights=false; Call(form,"RefreshEnabled");
            Check(!F<CheckBox>(form,"brakeLight").Enabled && !F<CheckBox>(form,"reverseLight").Enabled,"new light controls respect feature availability");
            fixture.Lighting.Feature.brake_lights=true; fixture.Lighting.Feature.reverse_lights=true; Call(form,"RefreshEnabled");
            F<CheckBox>(form,"brakeLight").Checked=true; Check(fixture.Lighting.BrakeLightOn && !fixture.Lighting.ReverseLightOn,"brake checkbox independently writes brake light");
            F<CheckBox>(form,"reverseLight").Checked=true; Check(fixture.Lighting.BrakeLightOn && fixture.Lighting.ReverseLightOn,"reverse checkbox writes reverse light while brake stays on");
            int writes=fixture.Lighting.Memory.WriteCount; Call(form,"RefreshValues");
            Check(writes==fixture.Lighting.Memory.WriteCount && F<CheckBox>(form,"brakeLight").Checked && F<CheckBox>(form,"reverseLight").Checked,"refresh reads both new light states with zero writes");
            typeof(Button).GetMethod("OnClick",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(F<Button>(form,"restoreLights"),new object[]{EventArgs.Empty});
            Check(!F<CheckBox>(form,"brakeLight").Checked && !F<CheckBox>(form,"reverseLight").Checked && fixture.LightsRestored,"restore-lights button restores and refreshes both switches");
            F<CheckBox>(form,"brakeLight").Checked=true; F<CheckBox>(form,"reverseLight").Checked=true;
            EnsureHandles(form); form.PerformLayout(); SavePreview(form,Path.Combine(Work,"integrated-ui-attached.png"));
            fixture.Lighting.SetExposure(1.2F); fixture.Lighting.SetHeadlamp(4); fixture.Lighting.SetRearFog(true);
            fixture.FailCameraWrites();
            FormClosingEventArgs failed=new FormClosingEventArgs(CloseReason.UserClosing,false); Call(form,"OnClosing",form,failed); F<System.Windows.Forms.Timer>(form,"timer").Stop();
            Check(failed.Cancel,"failed camera restore cancels form closing");
            Check(Object.ReferenceEquals(F<StudioSession>(form,"session"),fixture.Session),"failed close retains the shared session");
            Check(!F<bool>(form,"closing") && F<bool>(form,"faulted"),"failed close leaves panel open in retry state");
            Check(F<Button>(form,"restoreAll").Enabled && F<Button>(form,"toggle").Enabled,"failed close preserves restore actions");
            Check(!F<StudioSlider>(form,"exposure").Enabled && !F<ComboBox>(form,"head").Enabled && !F<NumericUpDown>(form,"fov").Enabled && !F<StudioSlider>(form,"fovTrack").Enabled && !F<CheckBox>(form,"brakeLight").Enabled && !F<CheckBox>(form,"reverseLight").Enabled,"failed close disables further edits");
            Check(F<Label>(form,"status").Text.Contains("还原未完成"),"failed close explains recovery status");
            fixture.RestoreCameraWrites();
            FormClosingEventArgs success=new FormClosingEventArgs(CloseReason.UserClosing,false); Call(form,"OnClosing",form,success);
            Check(!success.Cancel && F<StudioSession>(form,"session")==null,"retry closes cleanly after restoration succeeds");
            Check(fixture.CameraRestored && fixture.ExposureRestored && fixture.LightsRestored,"normal close restores camera exposure and lights");
            Check(!form.Visible,"attached-state and close tests never show desktop window");
        }
    }
    private static void TestExtraLightControls()
    {
        using(Fixture fixture=new Fixture())using(SafeMainForm form=new SafeMainForm(false))
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop();Set(form,"session",fixture.Session);Call(form,"RefreshValues");Call(form,"RefreshEnabled");
            Check(fixture.Lighting.Memory.WriteCount==0 && F<ComboBox>(form,"rankLight").SelectedIndex==0 && !F<CheckBox>(form,"specialLight").Checked,"mounting extra-light controls reads native cancellation and negative special-light default without writes");
            fixture.Lighting.Feature.front_fog=false;fixture.Lighting.Feature.flash_lights=false;fixture.Lighting.Feature.special_lights=false;fixture.Lighting.Feature.ranking_lights=false;Call(form,"RefreshEnabled");
            foreach(string name in new string[]{"frontFog","flashLight","specialLight","rankLight"})Check(!F<Control>(form,name).Enabled,"extra-light feature gate disables: "+name);
            Check(fixture.Lighting.Memory.WriteCount==0,"availability refresh never writes extra-light values");
            fixture.Lighting.Feature.front_fog=true;fixture.Lighting.Feature.flash_lights=true;fixture.Lighting.Feature.special_lights=true;fixture.Lighting.Feature.ranking_lights=true;Call(form,"RefreshEnabled");
            F<CheckBox>(form,"frontFog").Checked=true;F<CheckBox>(form,"rearFog").Checked=true;Check(fixture.Lighting.FrontFogOn && fixture.Lighting.RearFogOn,"front and rain-fog checkboxes independently request both native lamps");
            F<CheckBox>(form,"frontFog").Checked=false;Check(!fixture.Lighting.FrontFogOn && fixture.Lighting.RearFogOn,"front-fog checkbox Off preserves requested rear fog");
            F<CheckBox>(form,"flashLight").Checked=true;F<CheckBox>(form,"specialLight").Checked=true;F<ComboBox>(form,"rankLight").SelectedIndex=99;
            Check(fixture.Lighting.FlashLightOn && fixture.Lighting.SpecialLightOn && fixture.Lighting.RankingLightPosition==99 && fixture.Camera.Enabled,"new light and rank events invoke native controls while freecam remains enabled");
            F<ComboBox>(form,"rankLight").SelectedIndex=0;Check(fixture.Lighting.RankingLightPosition==0,"ranking native selection cancels only the explicit rank override");
            fixture.Lighting.SetRankingLight(7);int writes=fixture.Lighting.Memory.WriteCount;Call(form,"RefreshValues");
            Check(writes==fixture.Lighting.Memory.WriteCount && F<CheckBox>(form,"flashLight").Checked && F<CheckBox>(form,"specialLight").Checked && F<ComboBox>(form,"rankLight").SelectedIndex==7,"extra-light refresh synchronizes backend state without invoking event writes");
            typeof(Button).GetMethod("OnClick",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(F<Button>(form,"restoreLights"),new object[]{EventArgs.Empty});
            Check(fixture.LightsRestored && !F<CheckBox>(form,"frontFog").Checked && !F<CheckBox>(form,"rearFog").Checked && !F<CheckBox>(form,"flashLight").Checked && !F<CheckBox>(form,"specialLight").Checked && F<ComboBox>(form,"rankLight").SelectedIndex==0,"restore-lights action restores and refreshes every extra-light control including original special float");
            F<CheckBox>(form,"frontFog").Checked=true;F<CheckBox>(form,"flashLight").Checked=true;F<CheckBox>(form,"specialLight").Checked=true;F<ComboBox>(form,"rankLight").SelectedIndex=3;
            form.SelectPage(1);EnsureHandles(form);form.PerformLayout();InspectBounds(form,"Attached extra lamps",null);InspectInteractiveOverlap(form,null);SavePreview(form,Path.Combine(Work,"integrated-ui-extra-lights.png"));
            fixture.FailCameraWrites();FormClosingEventArgs failed=new FormClosingEventArgs(CloseReason.UserClosing,false);Call(form,"OnClosing",form,failed);F<System.Windows.Forms.Timer>(form,"timer").Stop();
            Check(failed.Cancel && Object.ReferenceEquals(F<StudioSession>(form,"session"),fixture.Session) && fixture.LightsRestored,"camera restoration failure retains window while independently restoring all extra-light values");
            foreach(string name in new string[]{"frontFog","flashLight","specialLight","rankLight"})Check(!F<Control>(form,name).Enabled,"failed-close recovery disables extra edits: "+name);
            fixture.RestoreCameraWrites();FormClosingEventArgs success=new FormClosingEventArgs(CloseReason.UserClosing,false);Call(form,"OnClosing",form,success);Check(!success.Cancel && F<StudioSession>(form,"session")==null,"extra-light session closes cleanly on camera restoration retry");
        }
    }
    private static void TestFrontFogShortcutIntegration()
    {
        LightCapabilities equipped=new LightCapabilities(null,LightEquipment.Equipped,LightEquipment.Equipped,LightEquipment.Equipped,LightEquipment.Equipped,LightEquipment.Equipped,"self-process equipped");
        LightCapabilities noFog=new LightCapabilities(null,LightEquipment.NotEquipped,LightEquipment.Equipped,LightEquipment.Equipped,LightEquipment.Equipped,LightEquipment.Equipped,"self-process no front fog");
        using(Fixture fixture=new Fixture())
        {
            GameBackend backend=fixture.Lighting;Bindings binding=backend.Binding;LightingShortcuts shortcuts=new LightingShortcuts(backend);
            backend.SetHeadlamp(4);backend.SetTurn(2);uint baseWord=backend.Memory.U32(binding.State+0x1258);
            foreach(ExtraLampMode expected in new ExtraLampMode[]{ExtraLampMode.Brake,ExtraLampMode.Reverse,ExtraLampMode.FrontFog})
            {
                LightingShortcutResult result=shortcuts.Apply(LightingShortcutAction.ExtraLamps,true,equipped);
                Check(result.Applied && !result.NeedsRecovery && shortcuts.ExtraState==expected,"real backend other-light cycle reaches "+expected);
            }
            Check(backend.FrontFogOn && !backend.BrakeLightOn && !backend.ReverseLightOn && !backend.RearFogOn && !backend.FlashLightOn && !backend.SpecialLightOn,"front-fog destination is mutually exclusive through actual native setters");
            Check(backend.HasPendingScope("front_fog") && backend.Memory.U32(binding.State+0x1258)==(baseWord|0x200000) && backend.Memory.U8(binding.Car+0x6C55)==0x34,"front-fog uses its own journal and native state/override bits while preserving turn bits");
            Check(backend.HeadlampMode==4 && backend.TurnMode==2 && fixture.Camera.Enabled,"front-fog cycle preserves headlamp turn and active camera ownership");
            LightingShortcutResult rain=shortcuts.Apply(LightingShortcutAction.ExtraLamps,true,equipped);
            Check(rain.Applied && !rain.NeedsRecovery && shortcuts.ExtraState==ExtraLampMode.Rain && !backend.FrontFogOn && backend.RearFogOn,"next actual backend destination turns front fog off and rain light on");
            Check(backend.Memory.U32(binding.State+0x1258)==(baseWord|0x400000) && backend.Memory.U8(binding.Car+0x6C55)==0x54 && backend.HeadlampMode==4 && backend.TurnMode==2,"rain handoff changes only its shared native fog bits and retains head/turn selections");
            Check(String.IsNullOrEmpty(backend.RestoreAll()) && !backend.HasPendingChanges && fixture.LightsRestored,"RestoreAll exactly restores original light fields and override masks after the front-fog cycle");
            shortcuts.Reset();
            foreach(ExtraLampMode expected in new ExtraLampMode[]{ExtraLampMode.Brake,ExtraLampMode.Reverse,ExtraLampMode.Rain})
            {
                LightingShortcutResult result=shortcuts.Apply(LightingShortcutAction.ExtraLamps,true,noFog);
                Check(result.Applied && shortcuts.ExtraState==expected,"known missing front fog is skipped by real backend cycle: "+expected);
            }
            Check(!backend.FrontFogOn && !backend.HasPendingScope("front_fog") && backend.RearFogOn,"known missing inactive front fog never acquires the new front-fog scope");
            Check(String.IsNullOrEmpty(backend.RestoreAll()) && fixture.LightsRestored,"known-missing fog cycle restores exact original native bytes");
            shortcuts.Reset();backend.Feature.front_fog=false;
            for(int i=0;i<3;++i)Check(shortcuts.Apply(LightingShortcutAction.ExtraLamps,true,equipped).Applied,"feature-disabled front fog keeps remaining cycle usable: "+i);
            Check(shortcuts.ExtraState==ExtraLampMode.Rain && !backend.HasPendingScope("front_fog") && !backend.FrontFogOn,"disabled native front-fog feature is skipped even when metadata says equipped");
            Check(String.IsNullOrEmpty(backend.RestoreAll()) && fixture.LightsRestored,"feature-skipped cycle restores original light state");
        }
        using(Fixture fixture=new Fixture())
        {
            GameBackend backend=fixture.Lighting;Bindings binding=backend.Binding;backend.SetFrontFog(true);
            uint beforeWord=backend.Memory.U32(binding.State+0x1258);byte beforeFlag=backend.Memory.U8(binding.Car+0x6C55);
            // This fixture's special-channel NaN passes the boolean read but
            // fails its native setter after the plan has turned front fog off.
            // The real adapter must roll that earlier front-fog change back.
            byte[] invalid=BitConverter.GetBytes(Single.NaN);Marshal.Copy(invalid,0,new IntPtr(unchecked((long)(binding.Parameters+0x638))),4);
            LightingShortcutResult result=new LightingShortcuts(backend).Apply(LightingShortcutAction.ExtraLamps,true,equipped);
            Check(!result.Applied && !result.NeedsRecovery && backend.FrontFogOn,"later native-setter validation failure restores earlier front-fog Off without a recovery fault");
            Check(backend.HasPendingScope("front_fog") && !backend.HasPendingScope("rear_fog") && !backend.HasPendingScope("brake") && !backend.HasPendingScope("reverse") && !backend.HasPendingScope("flash"),"rollback uses the correct new front-fog scope index and retains only the pre-existing scope");
            Check(backend.Memory.U32(binding.State+0x1258)==beforeWord && backend.Memory.U8(binding.Car+0x6C55)==beforeFlag && backend.HeadlampMode==1 && backend.TurnMode==0,"failed transaction restores shared native word and override bits without affecting head/turn");
            byte[] original=BitConverter.GetBytes(-1f);Marshal.Copy(original,0,new IntPtr(unchecked((long)(binding.Parameters+0x638))),4);
            Check(String.IsNullOrEmpty(backend.RestoreAll()) && !backend.HasPendingChanges && fixture.LightsRestored,"RestoreAll still restores the original pre-shortcut bytes after front-fog rollback");
        }
    }
    private static void TestLightEquipmentStates()
    {
        using(Fixture fixture=new Fixture())using(SafeMainForm form=new SafeMainForm(false))
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop();Set(form,"session",fixture.Session);int writes=fixture.Lighting.Memory.WriteCount;Call(form,"RefreshValues");Call(form,"RefreshEnabled");
            Check(fixture.Lighting.Memory.WriteCount==writes && F<LightCapabilities>(form,"lightCapabilities")!=null,"capability discovery during value refresh is read-only");
            LightCapabilities absent=new LightCapabilities(12345,LightEquipment.NotEquipped,LightEquipment.NotEquipped,LightEquipment.NotEquipped,LightEquipment.NotEquipped,"synthetic equipment absence");
            Set(form,"lightCapabilities",absent);Call(form,"RefreshEnabled");
            foreach(string name in new string[]{"frontFog","rearFog","rankLight","flashLight"})Check(!F<Control>(form,name).Enabled,"known missing equipment disables only its mapped control: "+name);
            Check(F<CheckBox>(form,"specialLight").Enabled && F<ComboBox>(form,"head").Enabled && F<ComboBox>(form,"turn").Enabled,"missing flash/rank equipment does not infer special-light or ordinary lamp availability");
            foreach(string name in new string[]{"frontFog","rearFog","flashLight"})Check(F<CheckBox>(form,name).Text.Contains("未配备"),"missing-equipment checkbox explains availability: "+name);
            form.SelectPage(1);EnsureHandles(form);form.PerformLayout();InspectBounds(form,"Equipment unavailable",null);InspectInteractiveOverlap(form,null);SavePreview(form,Path.Combine(Work,"integrated-ui-unavailable-lights.png"));
            Set(form,"lightCapabilities",LightCapabilities.Unknown("synthetic unknown model"));Call(form,"RefreshEnabled");
            foreach(string name in new string[]{"frontFog","rearFog","rankLight","flashLight","specialLight"})Check(F<Control>(form,name).Enabled,"unknown equipment keeps an enabled native control available to try: "+name);
            Check(!F<CheckBox>(form,"frontFog").Text.Contains("未配备") && !F<CheckBox>(form,"flashLight").Text.Contains("未配备"),"unknown equipment does not claim that lamps are absent");
            Set(form,"lightCapabilities",new LightCapabilities(12345,LightEquipment.Equipped,LightEquipment.Equipped,LightEquipment.Equipped,LightEquipment.Equipped,"synthetic equipment presence"));Call(form,"RefreshEnabled");
            foreach(string name in new string[]{"frontFog","rearFog","rankLight","flashLight"})Check(F<Control>(form,name).Enabled,"known equipped native light control remains available: "+name);
            fixture.Lighting.Feature.front_fog=false;fixture.Lighting.Feature.flash_lights=false;Call(form,"RefreshEnabled");Check(!F<CheckBox>(form,"frontFog").Enabled && !F<CheckBox>(form,"flashLight").Enabled && F<CheckBox>(form,"specialLight").Enabled,"equipment presence still respects independent feature gates");
            fixture.Lighting.Feature.front_fog=true;fixture.Lighting.Feature.flash_lights=true;Call(form,"RefreshValues");Call(form,"RefreshEnabled");
            Check(fixture.Lighting.Memory.WriteCount==writes,"all three equipment states and discovery refreshes perform zero native writes");
        }
    }
    private static void TestHudOverlayIndependence()
    {
        Check(typeof(SafeMainForm).GetField("gameCursorShield",Private)==null,"production panel no longer owns a full-client mouse shield");
        bool shieldField=false;foreach(FieldInfo field in typeof(SafeMainForm).GetFields(Private))if(field.FieldType.Name=="GameCursorShield")shieldField=true;
        Check(!shieldField && typeof(SafeMainForm).Assembly.GetType("GT7GarageStudio.GameCursorShield")==null,"production GUI assembly contains no full-client shield type or panel reference");
        using(Fixture fixture=new Fixture())using(SafeMainForm form=new SafeMainForm(false))using(ShortcutOverlay overlay=new ShortcutOverlay())
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop();fixture.SetFreecam(false);Set(form,"session",fixture.Session);Set(form,"shortcutOverlay",overlay);
            overlay.SetGameBounds(new Rectangle(-30000,-30000,1280,720));overlay.SetState(50,.5F,false);IntPtr foreground=GetForegroundWindow();overlay.SetVisible(true);
            Check(IsWindowVisible(overlay.Handle) && overlay.Bounds.Right<0 && overlay.Bounds.Bottom<0,"independent overlay fixture is an owned offscreen window");
            Check(!fixture.Session.Hud.Enabled && !fixture.Session.ShotTiming.Enabled && !fixture.Camera.Enabled,"hint-visibility fixture begins with camera timer and native HUD control disabled");
            int writes=fixture.Lighting.Memory.WriteCount;Call(form,"RefreshHudControls",false);
            Check(IsWindowVisible(overlay.Handle) && F<Button>(form,"toggleHud").Enabled,"connected HUD refresh preserves hints before either F8 or F9 is enabled");
            Call(form,"RefreshHudControls",false);
            Check(IsWindowVisible(overlay.Handle) && !fixture.Session.Hud.Enabled,"HUD-inactive or restored control refresh never retracts an independent hint layer");
            Call(form,"RefreshShortcutOverlay",false);Check(!IsWindowVisible(overlay.Handle),"leaving the game foreground hides the existing hint layer without probing a game window");
            overlay.SetVisible(true);Call(form,"RefreshHudControls",true);Check(!IsWindowVisible(overlay.Handle),"connection-busy HUD refresh hides existing hints");
            overlay.SetVisible(true);Set(form,"faulted",true);Call(form,"RefreshHudControls",false);Check(!IsWindowVisible(overlay.Handle),"faulted HUD refresh hides hints during recovery");Set(form,"faulted",false);
            overlay.SetVisible(true);Set(form,"closing",true);Call(form,"RefreshHudControls",false);Check(!IsWindowVisible(overlay.Handle),"closing HUD refresh hides hints immediately");Set(form,"closing",false);
            overlay.SetVisible(true);Set(form,"session",null);Call(form,"RefreshHudControls",false);Check(!IsWindowVisible(overlay.Handle) && !F<Button>(form,"toggleHud").Enabled,"disconnected HUD refresh hides hints and disables its action");
            Check(fixture.Lighting.Memory.WriteCount==writes && F<HudShortcutHook>(form,"hudShortcutHook")==null,"overlay lifecycle refreshes do not write game values or install a global shortcut hook");
            Call(form,"DisposeShortcutOverlay");Check(overlay.IsDisposed && F<ShortcutOverlay>(form,"shortcutOverlay")==null,"hint-layer disposal releases only its owned window");
            Check(!form.Visible && GetForegroundWindow()==foreground,"HUD and hint-layer regression never shows the panel or changes foreground");
        }
    }
    private static void TestHandoffAbort()
    {
        using(Fixture fixture=new Fixture())using(SafeMainForm form=new SafeMainForm(false))
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop();Set(form,"session",fixture.Session);fixture.SetFreecam(false);fixture.Session.ShotTiming.ObserveNativeSwitch();
            Set(form,"nativeSwitchInProgress",true);Set(form,"resumeAfterNativeSwitch",true);Call(form,"RefreshEnabled");
            int writes=fixture.Lighting.Memory.WriteCount;Call(form,"ToggleCamera");
            Check(!F<bool>(form,"resumeAfterNativeSwitch") && !fixture.Camera.Enabled && fixture.Session.ShotTiming.IsAdvancing,"F8 action cancels pending freecam restart while leaving native transition running");
            Check(writes==fixture.Lighting.Memory.WriteCount,"canceling pending freecam restart performs no native writes");
            Set(form,"resumeAfterNativeSwitch",true);Call(form,"HandleFailure",new InvalidOperationException("synthetic transition failure"));
            Check(!F<bool>(form,"nativeSwitchInProgress") && !F<bool>(form,"resumeAfterNativeSwitch") && F<bool>(form,"faulted"),"operation failure clears all shoulder-handoff restart state");
            Check(!fixture.Camera.Enabled && !fixture.Session.ShotTiming.IsAdvancing && !fixture.Session.ShotTiming.NativeSwitchPending,"failed monitor handoff cannot re-enable camera or remain pending");
            Check(writes==fixture.Lighting.Memory.WriteCount,"monitor-only failure cleanup never writes camera or native playback");
        }
    }
    private static void TestF8Activation()
    {
        using(Fixture fixture=new Fixture())using(SafeMainForm form=new SafeMainForm(false))
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop();fixture.SetFreecam(false);fixture.PrepareCameraEnable();F<CheckBox>(form,"pauseDriving").Checked=false;
            Set(form,"session",fixture.Session);Call(form,"RefreshValues");Call(form,"RefreshEnabled");
            Check(!fixture.Camera.Enabled && !fixture.Session.ShotTiming.Enabled && fixture.NativeFov==60,"F8 fixture begins with original native camera and no active timing");
            fixture.FailCameraWrites();bool rejected=false;try{fixture.Session.EnableFreeCamera(TimeSpan.FromMinutes(60));}catch{rejected=true;}
            Check(rejected && !fixture.Camera.Enabled && !fixture.Session.ShotTiming.Enabled && fixture.CameraRestored && fixture.PlaybackRestored,"failed camera activation rolls back newly started automatic timing and retains native state");fixture.RestoreCameraWrites();
            Call(form,"ToggleCamera");
            Check(fixture.Camera.Enabled && fixture.Session.ShotTiming.Enabled,"F8 activation enables freecam and automatic shot timing together");
            Check(fixture.Camera.Fov==50 && fixture.PublishedFov==50 && F<NumericUpDown>(form,"fov").Value==50,"F8 activation publishes and displays fifty-degree FOV");
            Check(fixture.NativeFov==60 && F<CheckBox>(form,"shotTimingToggle").Checked,"activation preserves native FOV and synchronizes the timing checkbox");
            fixture.AdvanceTiming(0,true);fixture.AdvanceTiming(3,true);Call(form,"RefreshEnabled");
            Check(fixture.Session.ShotTiming.Paused && !fixture.Session.ShotTiming.IsAdvancing && !F<Button>(form,"nextShot").Enabled,"activated freecam pauses its shot hold after native settling");
            Check(fixture.TurntableHeld,"F8 activation settles into a held turntable without stopping native stage time");
            fixture.Camera.Fov=72;fixture.Session.EnableFreeCamera(TimeSpan.FromMinutes(5));
            Check(fixture.Camera.Fov==72 && fixture.PublishedFov==72,"repeated enable helper preserves an active user's edited FOV");
            typeof(Button).GetMethod("OnClick",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(F<Button>(form,"reset"),new object[]{EventArgs.Empty});
            Check(fixture.Camera.Fov==50 && fixture.PublishedFov==50,"Home/recenter restores the activation's fifty-degree FOV");
            Call(form,"ToggleCamera");
            Check(!fixture.Camera.Enabled && fixture.CameraRestored && fixture.Session.ShotTiming.Enabled,"F8 off restores camera while retaining automatic shot timing");
            Check(fixture.TurntableHeld,"F8 off preserves the still-active shot timer's turntable hold");
            Check(fixture.Camera.Fov==60 && F<NumericUpDown>(form,"fov").Value==60,"F8 off reads the unchanged original native FOV");
            Call(form,"ToggleCamera");Check(fixture.Camera.Enabled && fixture.PublishedFov==50,"a second F8 activation starts at fifty degrees again");
            Call(form,"ToggleCamera");fixture.AdvanceTiming(3,false);fixture.Session.ShotTiming.NextShot();Call(form,"RefreshEnabled");
            int writes=fixture.Lighting.Memory.WriteCount;Call(form,"ToggleCamera");
            Check(!fixture.Camera.Enabled && fixture.Session.ShotTiming.IsAdvancing && writes==fixture.Lighting.Memory.WriteCount,"F8 during an existing native transition waits without enabling or writing camera state");
            Check(!F<Button>(form,"toggle").Enabled,"camera enable control remains unavailable during native transition");
            fixture.Session.ShotTiming.Stop();Call(form,"RefreshEnabled");Call(form,"ToggleCamera");
            Check(fixture.Camera.Enabled && fixture.PublishedFov==50,"F8 can activate normally once native transition control is stopped");
            string warning=fixture.Session.RestoreAll();Check(String.IsNullOrEmpty(warning) && fixture.CameraRestored && fixture.PlaybackRestored && !fixture.Session.ShotTiming.Enabled,"shared restoration restores native camera and original rate after repeated F8 cycles");
            Check(!form.Visible,"F8 regression never displays or automates a desktop window");
        }
    }
    private static void TestAdjustmentShortcuts()
    {
        using(Fixture fixture=new Fixture())using(SafeMainForm form=new SafeMainForm(false))
        {
            F<System.Windows.Forms.Timer>(form,"timer").Stop();fixture.SetFreecam(false);fixture.Lighting.SetExposure(0);Set(form,"session",fixture.Session);Call(form,"RefreshValues");Call(form,"RefreshEnabled");
            int writes=fixture.Lighting.Memory.WriteCount;Shortcut(form,false,true,false,false,true,0);
            Check(fixture.Lighting.Exposure==0 && fixture.Camera.Fov==60 && writes==fixture.Lighting.Memory.WriteCount,"adjustment shortcuts do nothing outside the foreground game");
            Shortcut(form,true,true,false,false,false,0);Check(fixture.Lighting.Exposure==.5F && F<StudioSlider>(form,"exposure").Value==5,"PageUp increases exposure by half an EV and synchronizes the panel");
            Shortcut(form,true,true,false,false,false,.399);Check(fixture.Lighting.Exposure==.5F,"held exposure shortcut observes the initial repeat delay");
            Shortcut(form,true,true,false,false,false,.4);Shortcut(form,true,true,false,false,false,.501);Check(fixture.Lighting.Exposure==1.5F,"held exposure shortcut repeats half-EV steps at one hundred milliseconds");
            Shortcut(form,true,false,false,false,false,.55);Shortcut(form,true,false,true,false,false,.56);Check(fixture.Lighting.Exposure==1,"PageDown independently decreases exposure by half an EV");
            Shortcut(form,false,true,false,false,false,1);Shortcut(form,true,true,false,false,false,1.01);Check(fixture.Lighting.Exposure==1.5F,"foreground loss resets held shortcuts so the next foreground press is immediate");
            Shortcut(form,true,false,false,false,true,1.1);Check(!fixture.Camera.Enabled && fixture.Camera.Fov==60,"FOV shortcut is ignored when freecam is not enabled");
            Check(fixture.Lighting.HeadlampMode==1 && !fixture.Lighting.BrakeLightOn && !fixture.Lighting.ReverseLightOn,"exposure shortcuts work with native camera without altering lights");
            fixture.Lighting.SetExposure(3);Shortcut(form,false,false,false,false,false,2);Shortcut(form,true,true,false,false,false,2.01);Check(fixture.Lighting.Exposure==3,"exposure shortcut clamps at plus three EV");
            fixture.Lighting.SetExposure(-3);Shortcut(form,true,false,false,false,false,2.1);Shortcut(form,true,false,true,false,false,2.11);Check(fixture.Lighting.Exposure==-3,"exposure shortcut clamps at minus three EV");
            fixture.SetFreecam(true);fixture.Camera.Fov=60;Shortcut(form,false,false,false,false,false,3);Shortcut(form,true,false,false,false,true,3.01);
            Check(fixture.Camera.Fov==65 && F<NumericUpDown>(form,"fov").Value==65,"period widens freecam FOV by five degrees and synchronizes the panel");
            Shortcut(form,true,false,false,true,false,3.02);Check(fixture.Camera.Fov==60,"comma narrows freecam FOV by five degrees");
            fixture.Camera.Fov=148;Shortcut(form,false,false,false,false,false,4);Shortcut(form,true,false,false,false,true,4.01);Check(fixture.Camera.Fov==150,"FOV shortcut clamps at one hundred fifty degrees");
            fixture.Camera.Fov=3;Shortcut(form,true,false,false,false,false,4.1);Shortcut(form,true,false,false,true,false,4.11);Check(fixture.Camera.Fov==1,"FOV shortcut clamps at one degree");
            Shortcut(form,false,false,false,true,true,5);Check(fixture.Camera.Fov==1,"background FOV shortcuts cannot change an enabled freecam");
            Check(fixture.NativeFov==60,"all FOV shortcuts leave the original native camera lens untouched");
        }
    }
    private static void Shortcut(SafeMainForm form,bool gameFront,bool up,bool down,bool comma,bool period,double now)
    {Call(form,"ApplyAdjustmentShortcuts",gameFront,up,down,comma,period,now);}
    private static void InspectBounds(Control parent,string path,Control hidden)
    {
        foreach(Control child in parent.Controls)
        {
            if(child==hidden)continue;
            string name=path+"/"+child.GetType().Name+" "+child.Text.Replace("\n"," / ");
            Check(parent.ClientRectangle.Contains(child.Bounds),"inside parent: "+name); InspectBounds(child,name,hidden);
        }
    }
    private static bool Interactive(Control control){return control is Button||control is StudioSlider||control is TrackBar||control is ComboBox||control is CheckBox||control is TextBox||control is NumericUpDown;}
    private static void InspectInteractiveOverlap(Control parent,Control hidden)
    {
        for(int i=0;i<parent.Controls.Count;i++)for(int j=i+1;j<parent.Controls.Count;j++)
        {
            Control a=parent.Controls[i],b=parent.Controls[j]; if(a==hidden||b==hidden||!Interactive(a)||!Interactive(b))continue;
            Check(!a.Bounds.IntersectsWith(b.Bounds),"interactive controls do not overlap: "+a.GetType().Name+" / "+b.GetType().Name);
        }
        foreach(Control child in parent.Controls)if(!(child is NumericUpDown))InspectInteractiveOverlap(child,hidden);
    }
    private static void EnsureHandles(Control control){IntPtr handle=control.Handle;foreach(Control child in control.Controls)EnsureHandles(child);}
    private static void SavePreview(SafeMainForm form,string path){form.SavePreview(path);}
    private static T F<T>(object value,string name){return (T)value.GetType().GetField(name,Private).GetValue(value);}
    private static void Set(object value,string name,object data){value.GetType().GetField(name,Private).SetValue(value,data);}
    private static void Call(object value,string name,params object[] args){try{value.GetType().GetMethod(name,Private|BindingFlags.DeclaredOnly).Invoke(value,args);}catch(TargetInvocationException error){throw error.InnerException;}}
    private static void Check(bool value,string message){checks++;if(!value)throw new InvalidOperationException(message);Log("PASS "+message);}
    private static void Log(string message){Results.Add(message);Console.WriteLine(message);}

    // A self-process-only native fixture. The fabricated table values are never
    // executed. Camera methods only read/publish parameters or restore pointers.
    private sealed class Fixture:IDisposable
    {
        private IntPtr allocation,settingsMap,writer,restrictedWriter,cameraTables;
        private ulong source,state,settings,car,impl,clone,secondary,parameters,activeState,scheduler,array,cam,yaw;
        private double timingNow;
        internal readonly CameraController Camera;
        internal readonly GameBackend Lighting;
        internal readonly StudioSession Session;
        [DllImport("kernel32.dll",SetLastError=true)]private static extern IntPtr VirtualAlloc(IntPtr at,UIntPtr size,uint allocation,uint protection);
        [DllImport("kernel32.dll")]private static extern bool VirtualFree(IntPtr at,UIntPtr size,uint type);
        [DllImport("kernel32.dll",SetLastError=true)]private static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll")]private static extern bool CloseHandle(IntPtr handle);
        internal Fixture()
        {
            allocation=VirtualAlloc(IntPtr.Zero,new UIntPtr(0x40000),0x3000,4); Check(allocation!=IntPtr.Zero,"self-process GUI fixture allocated");
            settingsMap=VirtualAlloc(P(0x145910000UL),new UIntPtr(0x10000),0x3000,4);Check(settingsMap==P(0x145910000UL),"self-process settings fixture allocated");
            ulong block=unchecked((ulong)allocation.ToInt64()),component=block,owner=block+0x100,stage=block+0x200,native=block+0x5000;impl=block+0x1000;
            source=block+0x4000;car=block+0x8000;ulong render=block+0x13000,remote=block+0x20000;parameters=block+0x14000;state=block+0x10000;settings=block+0x1A000;
            U64(component,0x145414A70);U64(component+8,owner);U64(component+0x20,car);U64(owner+0x48,stage);U64(stage,0x145419688);U64(stage+8,impl);U64(impl+0x198,source);
            U64(source,remote+0x110);U64(source+0x20,remote+0x210);U64(source+0x80,0x145414310);U64(source+0x88,native);
            Float(source+0x28,60);Float(source+0x38,1);Float(source+0x3C,2);Float(source+0x40,3);Float(source+0x44,1);Float(source+0x48,2);Float(source+0x4C,2);Float(source+0x54,1);
            U64(car+0x2228,state);U64(car+0x60,render);U64(render+0x138,parameters);Float(parameters+0x4DE0,1);U64(0x145916D40,settings);Float(settings+0x10C,.25F);Marshal.WriteInt32(P(state+0x1258),0x4000);
            Marshal.WriteInt32(P(state+0x1254),0x30);Float(state+0x68,.6875F);Marshal.WriteByte(P(car+0x6C54),0x5A);
            activeState=block+0x30000;U64(car+0xA8,activeState);Marshal.WriteInt32(P(activeState+0x1258),0x4000);
            Float(parameters+0x638,-1);Marshal.WriteInt16(P(car+0x7D48),-1);
            InitializeCameraScheduler(block);
            ulong normal=block+0x24000,path=block+0x26000,environment=block+0x28000,fadeRender=block+0x29000,fadeParameters=block+0x2B000;
            U64(impl+0x30,normal);U64(normal,0x145417E58);U64(normal+0x48,stage);U64(normal+0x160,source);U64(source+8,normal);Float(impl+0xD80,.75F);
            byte[] pathBytes=System.Text.Encoding.ASCII.GetBytes("/stage/Menu/Home_Garage_001.evs");Marshal.Copy(pathBytes,0,P(path),pathBytes.Length);U64(impl+0xC70,path);U64(impl+0xC80,(ulong)pathBytes.Length);U64(impl+0xC88,(ulong)pathBytes.Length);
            U64(impl+0x218,environment);U64(environment,fadeRender);U64(fadeRender+0x16F0,fadeParameters);Float(fadeParameters+0x1C8,0);clone=remote+0x110;secondary=remote+0x210;
            int ownPid;using(Process self=Process.GetCurrentProcess())ownPid=self.Id;IntPtr reader=OpenProcess(0x100410,false,ownPid);writer=OpenProcess(0x100438,false,ownPid);
            Check(reader!=IntPtr.Zero && writer!=IntPtr.Zero,"GUI fixture camera handles own process");
            Camera=(CameraController)FormatterServices.GetUninitializedObject(typeof(CameraController));Set(Camera,"sync",new object());Set(Camera,"reader",reader);Set(Camera,"writer",writer);Set(Camera,"<Pid>k__BackingField",ownPid);
            Set(Camera,"component",component);Set(Camera,"owner",owner);Set(Camera,"car",car);Set(Camera,"stage",stage);Set(Camera,"stageImpl",impl);Set(Camera,"source",source);Set(Camera,"nativeImpl",native);Set(Camera,"remoteBase",remote);Set(Camera,"cloneVtable",remote+0x110);Set(Camera,"cloneSecondaryVtable",remote+0x210);
            Pose pose=new Pose{Eye=new GT7Freecam.V3(1,2,3),Target=new GT7Freecam.V3(1,2,2),Up=new GT7Freecam.V3(0,1,0),Fov=60};Set(Camera,"pose",pose);Set(Camera,"initialPose",pose);Set(Camera,"enabled",true);Camera.Speed=.5F;
            byte[] template=new byte[0x100];Marshal.Copy(P(source),template,0,template.Length);Set(Camera,"cameraTemplate",template);Set(Camera,"journal",new CameraController.CameraJournal());Set(Camera,"journalPath",Path.Combine(Work,"ui-synthetic-camera.xml"));
            ProcessMemory memory=(ProcessMemory)FormatterServices.GetUninitializedObject(typeof(ProcessMemory));IntPtr handle=OpenProcess(0x100438,false,ownPid);Check(handle!=IntPtr.Zero,"GUI fixture lighting handle owns process");Set(memory,"handle",new SafeFileHandle(handle,true));Set(memory,"Pid",ownPid);Set(memory,"Base",0x140000000UL);
            Bindings binding=new Bindings{Component=component,Owner=owner,Stage=stage,Impl=impl,Camera=source,Car=car,State=state,Render=render,Parameters=parameters,Exposure=settings+0x10C};
            Features features=new Features{exposure=true,headlamps=true,turn_signals=true,front_fog=true,rear_fog=true,brake_lights=true,reverse_lights=true,flash_lights=true,special_lights=true,ranking_lights=true};Lighting=(GameBackend)Activator.CreateInstance(typeof(GameBackend),Private,null,new object[]{memory,binding,features},null);
            Session=(StudioSession)Activator.CreateInstance(typeof(StudioSession),Private,null,new object[]{Lighting,Camera},null);
            Set(Session,"ShotTiming",new ShotTimingController(Lighting,delegate{return timingNow;}));
        }
        internal void FailCameraWrites(){int pid;using(Process self=Process.GetCurrentProcess())pid=self.Id;restrictedWriter=OpenProcess(0x100410,false,pid);Set(Camera,"writer",restrictedWriter);}
        internal void RestoreCameraWrites(){Set(Camera,"writer",writer);if(restrictedWriter!=IntPtr.Zero)CloseHandle(restrictedWriter);restrictedWriter=IntPtr.Zero;}
        internal void AdvanceTiming(double now,bool paused){timingNow=now;Session.ShotTiming.Update(paused);}
        private void InitializeCameraScheduler(ulong block)
        {
            scheduler=block+0x32000;array=block+0x33000;cam=array+0x88;ulong names=block+0x33800;U64(impl+0xC38,scheduler);U64(scheduler,0x1454DA8C8);U64(scheduler+0xE0,array);Marshal.WriteInt32(P(scheduler+0xE8),3);U64(scheduler+0x90,block+0x33B00);Marshal.WriteInt32(P(impl+0x175C),0x100040);
            ulong owner=block+0x100,posture=block+0x38000;yaw=block+0x38200;U64(owner,0x145417AB0);U64(owner+0x80,posture);U64(posture,0x145415660);U64(posture+8,owner);Marshal.WriteByte(P(posture+0x18),4);U64(posture+0x28,yaw);Marshal.WriteByte(P(yaw+0x245),0xA5);Float(yaw+0x248,12.5F);Float(yaw+0x24C,2.5F);Float(yaw+0x250,-10);Float(yaw+0x254,.5F);
            string[] first={"SCN","CAM","CAR"},second={"generic","generic","car0"};byte[] flags={0xA3,0x23,0xC3};
            for(int index=0;index<3;index++)
            {
                ulong entry=array+(ulong)(index*0x88),name1=names+(ulong)(index*0x20),name2=name1+0x10;byte[] a=System.Text.Encoding.ASCII.GetBytes(first[index]+"\0"),b=System.Text.Encoding.ASCII.GetBytes(second[index]+"\0");Marshal.Copy(a,0,P(name1),a.Length);Marshal.Copy(b,0,P(name2),b.Length);
                U64(entry,0x1454DCF50);U64(entry+8,scheduler+0x90);U64(entry+0x10,block+0x33A00+(ulong)(index*0x20));U64(entry+0x48,name1);U64(entry+0x50,name2);Marshal.WriteByte(P(entry+0x5A),flags[index]);Marshal.WriteInt32(P(entry+0x5C),0x456780);Marshal.WriteInt32(P(entry+0x60),0x456770);Marshal.WriteInt32(P(entry+0x64),0x1000);U64(entry+0x38,0xA000000D00003B4CUL);Marshal.WriteInt16(P(entry+0x68),(short)(index==1?13:index));
                if(index==2){ulong handler=block+0x33A40;U64(handler,0x14541AC00);U64(handler+8,block+0x200);U64(handler+0x10,owner);}
            }
        }

        internal void SetFreecam(bool enabled){U64(source,enabled?clone:0x1454141E0);U64(source+0x20,enabled?secondary:0x145414290);Set(Camera,"enabled",enabled);}
        internal void PrepareCameraEnable()
        {
            cameraTables=VirtualAlloc(P(0x145410000),new UIntPtr(0x10000),0x3000,4);Check(cameraTables==P(0x145410000),"self-process original camera table page allocated for activation regression");
            U64(0x1454141D0,0);U64(0x145414280,unchecked((ulong)-32L));U64(0x145414248,0x1420B0080);U64(0x1454142A0,0x1427782E0);U64(0x1454142A8,0x1420B02E0);
        }
        internal float NativeFov{get{return BitConverter.ToSingle(Read(source+0x28,4),0);}}
        internal float PublishedFov{get{ulong remote=Camera.CloneVtable-0x110,slot=unchecked((ulong)Marshal.ReadInt64(P(remote+0x1000)));return BitConverter.ToSingle(Read(slot+0x28,4),0);}}
        internal bool PlaybackRestored{get{return BitConverter.ToSingle(Read(impl+0xD80,4),0)==.75F && Marshal.ReadByte(P(cam+0x5A))==0x23 && (Marshal.ReadInt32(P(impl+0x175C))&0x80000)==0 && Marshal.ReadByte(P(yaw+0x245))==0xA5 && BitConverter.ToSingle(Read(yaw+0x248,4),0)==12.5F && BitConverter.ToSingle(Read(yaw+0x250,4),0)==-10;}}
        internal bool TurntableHeld{get{return Marshal.ReadByte(P(yaw+0x245))==0xA4 && BitConverter.ToSingle(Read(impl+0xD80,4),0)==.75F;}}
        internal bool TurntableReleased{get{return Marshal.ReadByte(P(yaw+0x245))==0xA5 && BitConverter.ToSingle(Read(yaw+0x248,4),0)==12.5F && BitConverter.ToSingle(Read(yaw+0x250,4),0)==-10;}}
        internal bool CameraRestored{get{return unchecked((ulong)Marshal.ReadInt64(P(source)))==0x1454141E0 && unchecked((ulong)Marshal.ReadInt64(P(source+0x20)))==0x145414290;}}
        internal bool ExposureRestored{get{return Math.Abs(BitConverter.ToSingle(Read(settings+0x10C,4),0)-.25F)<.0001F;}}
        internal bool LightsRestored{get{return Marshal.ReadInt32(P(state+0x1258))==0x4000 && BitConverter.ToSingle(Read(state+0x64,4),0)==0 && Marshal.ReadInt32(P(state+0x1254))==0x30 && Marshal.ReadByte(P(car+0x6C51))==0 && Marshal.ReadByte(P(car+0x6C52))==0 && BitConverter.ToSingle(Read(state+0x68,4),0)==.6875F && Marshal.ReadByte(P(car+0x6C54))==0x5A && Marshal.ReadByte(P(car+0x6C55))==0 && Marshal.ReadByte(P(car+0x6C56))==0 && BitConverter.ToSingle(Read(parameters+0x638,4),0)==-1 && Marshal.ReadInt16(P(car+0x7D48))==-1;}}
        public void Dispose(){try{if(Camera!=null && !F<bool>(Camera,"disposed")){RestoreCameraWrites();Session.Dispose();}}finally{if(cameraTables!=IntPtr.Zero)VirtualFree(cameraTables,UIntPtr.Zero,0x8000);if(settingsMap!=IntPtr.Zero)VirtualFree(settingsMap,UIntPtr.Zero,0x8000);if(allocation!=IntPtr.Zero)VirtualFree(allocation,UIntPtr.Zero,0x8000);}}
        private static IntPtr P(ulong value){return new IntPtr(unchecked((long)value));}
        private static void U64(ulong at,ulong value){Marshal.WriteInt64(P(at),unchecked((long)value));}
        private static void Float(ulong at,float value){byte[] bytes=BitConverter.GetBytes(value);Marshal.Copy(bytes,0,P(at),4);}
        private static byte[] Read(ulong at,int length){byte[] bytes=new byte[length];Marshal.Copy(P(at),bytes,0,length);return bytes;}
    }
}
