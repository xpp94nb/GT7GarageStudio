using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using GT7Freecam;

namespace GT7GarageStudio
{
    internal sealed partial class SafeMainForm
    {
        private CameraController camera { get { return session == null ? null : session.Camera; } }
        private PadLease padLease;
        private bool handlingFailure, faulted, f8Down, homeDown;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private double previousTime, nextStatus;
        private int ownPid;
        private ushort previousShoulders;
        private bool nativeSwitchInProgress, resumeAfterNativeSwitch;
        private readonly DualSenseInput dualSense = new DualSenseInput();
        private bool watchingControllers, rawInputReady;
        private double nextIdleControllerCheck;
        private string controllerStatus = "正在检测手柄…";
        private string inputStatus = "";
        private readonly Button toggle = new StudioButton(), reset = new StudioButton();
        private readonly NumericUpDown speed = new StudioNumber(), fov = new StudioNumber();
        private readonly CheckBox pauseDriving = new StudioSwitch();
        private readonly Label cameraStatus = new StudioLabel(), padStatus = new StudioLabel();

        private void BuildCameraPanel()
        {
            using (Process self = Process.GetCurrentProcess()) ownPid = self.Id;
            Panel cam=pages[0]; Section(cam,"相机设置",1);
            ButtonAt(this,toggle,"启用自由相机 · F8",Mark.Aperture,Finish.Primary,5,449,163,46).Font=noteFont;
            toggle.Click+=delegate { ActivateFromF8(); };
            tips.SetToolTip(toggle,"自动查找并连接 GT7，启用自由相机时设置 FOV 50° 并开启镜头延时");
            ButtonAt(cam,reset,"回到起点",Mark.Home,Finish.Default,0,279,180,32);
            reset.Click+=delegate { Act(delegate { camera.Recenter(); SyncFov(); }); };
            Track(fovTrack,"视角 FOV",32,1,150);
            Number(fov,"视野",32,1,150,1,1,50);
            BindTrack(fovTrack,fov,n=>(int)Math.Round(n),x=>x);
            fov.ValueChanged+=delegate { if(!updating && camera!=null && camera.Enabled) Act(delegate { camera.Fov=(float)fov.Value; }); };
            Track(speedTrack,"移动速度",66,0,1000);
            Number(speed,"移动速度",66,.05M,30M,2,.1M,.5M);
            double span=Math.Log((double)(speed.Maximum/speed.Minimum));
            BindTrack(speedTrack,speed,n=>(int)Math.Round(1000*Math.Log((double)(n/speed.Minimum))/span),
                x=>Math.Round(speed.Minimum*(decimal)Math.Exp(x*span/1000),2));
            speed.ValueChanged+=delegate { if(!updating && camera!=null) Act(delegate { camera.Speed=(float)speed.Value; }); };
            BuildExposure(); BuildShotTimingPanel();
        }
        private void RefreshCameraEnabled(bool ready, bool busy)
        {
            bool linked = session != null;
            bool acceptActivation=autoProbeBusy && !activateOnConnect;
            toggle.Enabled = (!busy || acceptActivation) && !closing;
            if (linked && !camera.Enabled && (session.ShotTiming.IsAdvancing || nativeSwitchInProgress)) toggle.Enabled = false;
            toggle.Text = busy && !acceptActivation ? "正在连接…" : (linked && camera.Enabled ? "还原游戏相机 · F8" : "启用自由相机 · F8");
            reset.Enabled = ready && camera.Enabled; fov.Enabled = ready && camera.Enabled;
            speed.Enabled = !busy; pauseDriving.Enabled = !busy && !faulted;
        }
        private void SyncFov()
        {
            if (camera == null) return;
            bool previous = updating; updating = true;
            try { float lens = camera.Fov; if (!Single.IsNaN(lens) && !Single.IsInfinity(lens)) fov.Value = Math.Max(fov.Minimum, Math.Min(fov.Maximum, (decimal)lens)); }
            finally { updating = previous; }
        }
        private void RefreshCameraStatus()
        { cameraStatus.Text = camera.Enabled ? "自由摄像机运行中\n" + camera.Describe() : "游戏自动展示镜头\nF8 开启镜头延时，并设 FOV 50。"; }
        private void ToggleCamera()
        {
            if (session == null || connecting != null) return;
            Act(delegate
            {
                if (nativeSwitchInProgress) { resumeAfterNativeSwitch = false; status.Text = "已取消换镜后的自由相机恢复，等待原生转场完成。"; return; }
                if (camera.Enabled) { try { camera.Disable(); } finally { StopPadLease(); } }
                else
                {
                    if (faulted) return;
                    if (session.ShotTiming.IsAdvancing) { status.Text = "请等自动镜头转场和布光完成后，再启用自由相机。"; return; }
                    session.EnableFreeCamera(TimeSpan.FromMinutes((double)shotMinutes.Value)); StartPadLease();
                }
                SyncFov(); RefreshCameraStatus(); RefreshShotTimingValues(); RefreshEnabled();
                status.Text = camera.Enabled ? "自由相机已开启 · FOV 50° · 镜头延时已开启" : "游戏镜头已恢复，其他设置保持不变";
            });
        }
        private void HandleFailure(Exception error)
        {
            if (handlingFailure) return;
            if (ReleaseExitedGame()) return;
            if (session != null && !session.SceneValid()) { HandleGarageDeparture(); return; }
            handlingFailure = true; faulted = true; CancelControllerShotSwitch(); StopPadLease(); HideShortcutOverlay(); string message = error.Message;
            if (aeroController != null) aeroController.Cancel();
            try { if (session != null) { string warning = session.RestoreAll(); if (!String.IsNullOrEmpty(warning)) message += " " + warning; } }
            catch (Exception restoreError) { message += " 还原未完成：" + restoreError.Message; }
            finally { handlingFailure = false; if (!ReleaseExitedGame()) { status.Text = message + " 请点“全部还原”重试，或按 F8 重新连接。"; RefreshEnabled(); } }
        }
        private void RestoreEverything()
        {
            if (session == null) return;
            if (ReleaseExitedGame()) return;
            CancelControllerShotSwitch(); StopPadLease(); HideShortcutOverlay();
            try
            {
                string warning = session.RestoreAll(); if (ReleaseExitedGame()) return;
                faulted = session.Hud.HasPendingChanges || camera.Enabled || backend.HasPendingChanges || !session.SceneValid();
                ShowRestore(warning, "已还原相机、曝光和灯光。连接保留，可继续调整。");
                if (!faulted) RefreshValues(); else cameraStatus.Text = "场景已变化，请按 F8 重新连接。";
                if (!faulted) aeroController = null;
            }
            catch (Exception error) { faulted = true; status.Text = "还原未完成：" + error.Message + " 请再次点击还原。"; }
            RefreshEnabled();
        }
        private void StartPadLease()
        {
            StopPadLease();
            if (!pauseDriving.Checked || camera == null || !camera.Enabled) return;
            string message; padLease = PadLease.TryStart(camera.Pid, out message); inputStatus = message; RefreshPadStatus();
        }
        private void StopPadLease()
        {
            if (padLease == null) return;
            try { padLease.Dispose(); inputStatus = padLease.Message ?? "游戏按键已恢复。"; }
            catch (Exception error) { inputStatus = "按键释放失败：" + error.Message + " 租期最多 1 秒后失效。"; }
            finally { padLease = null; RefreshPadStatus(); }
        }
        private void StartControllerWatch()
        {
            watchingControllers = true;
            rawInputReady = dualSense.Start(Handle);
            HandleCreated += delegate { rawInputReady = dualSense.Start(Handle); };
        }
        private ControllerInput PollController(double now)
        {
            if (!watchingControllers || closing) return new ControllerInput();
            ControllerInput pad = dualSense.Read(now);
            // Prefer the physical device so a mirrored XInput pad cannot add
            // the same movement twice. Limit idle polling before garage entry.
            if (!pad.Connected) {
                if (session == null && now < nextIdleControllerCheck) return pad;
                pad = ControllerInput.Read();
                nextIdleControllerCheck = now + .25;
            }
            SetControllerStatus(pad);
            return pad;
        }
        private void SetControllerStatus(ControllerInput pad)
        {
            string text = pad.IsDualSense ? "DualSense 已连接" : pad.Connected ? "XInput 手柄已连接" :
                rawInputReady ? "未检测到手柄" : "未检测到 XInput，DualSense 读取不可用";
            if (controllerStatus != text) {
                controllerStatus = text;
                // A held shoulder on attachment is not a new camera cut.
                previousShoulders = pad.Shoulders;
                RefreshPadStatus();
            }
        }
        private void RefreshPadStatus()
        {
            string text = controllerStatus;
            if (!String.IsNullOrEmpty(inputStatus)) text += " · " + inputStatus;
            if (padStatus.Text != text) padStatus.Text = text;
        }
        private void CancelControllerShotSwitch() { nativeSwitchInProgress = false; resumeAfterNativeSwitch = false; previousShoulders = 0; }
        private void BeginControllerShotSwitch()
        {
            if (!nativeSwitchInProgress) resumeAfterNativeSwitch = camera.Enabled;
            if (camera.Enabled) camera.Disable();
            StopPadLease();
            nativeSwitchInProgress = true;
            // Release our neutral-input lease so the physical L1/R1 press can
            // reach GT7. Observe the native cut; do not synthesize game buttons.
            session.ShotTiming.ObserveNativeSwitch();
            status.Text = "手柄原生换镜中，等待转场和布光完成。";
            RefreshEnabled();
        }
        private void FinishControllerShotSwitch(ControllerInput pad)
        {
            if (!nativeSwitchInProgress || session.ShotTiming.IsAdvancing || pad.Shoulders != 0) return;
            bool resume = resumeAfterNativeSwitch;
            nativeSwitchInProgress = resumeAfterNativeSwitch = false;
            if (resume) { camera.Enable(50f); StartPadLease(); SyncFov(); }
            status.Text = resume ? "手柄换镜完成，已从新镜头恢复自由相机。" : "手柄原生换镜完成。";
            RefreshCameraStatus(); RefreshEnabled();
        }
        private void TickCamera(object sender, EventArgs args)
        { try { PollKeys(); } catch (Exception error) { HandleFailure(error); } }
        private void PollKeys()
        {
            bool listener = studioShortcuts != null && studioShortcuts.Active;
            bool queuedActivation = listener && studioShortcuts.ConsumePressed(StudioShortcutAction.Activate);
            if (listener && studioShortcuts.ConsumePressed(StudioShortcutAction.Hints)) ToggleShortcutHints();
            if (ReleaseExitedGame()) { if (queuedActivation) ActivateFromF8(); return; }
            double now = clock.Elapsed.TotalSeconds;
            ControllerInput pad = PollController(now);
            float delta = (float)Math.Max(0, Math.Min(.05, now - previousTime)); previousTime = now;
            bool f8 = Down(Keys.F8), home = Down(Keys.Home);
            // Observe our own F7 edge. No host shortcut is consumed
            // or remapped; the HUD button remains available without the hook.
            bool hudPressed = hudShortcutHook != null && hudShortcutHook.Active && hudShortcutHook.ConsumePressed();
            bool togglePressed = listener ? queuedActivation : f8 && !f8Down;
            bool resetPressed = home && !homeDown; f8Down = f8; homeDown = home;
            if (togglePressed && CanUseStudioShortcut(StudioShortcutAction.Activate)) { ActivateFromF8(); return; }
            if(session==null && watchGame && now>=nextProbe && !autoProbeBusy && connecting==null) { ProbeGame(); return; }
            if (connecting != null || session == null || handlingFailure || closing) return;
            if (CheckGarageLifecycle(now)) return;
            uint frontPid; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out frontPid);
            bool gameFront = frontPid == (uint)session.Pid, panelFront = frontPid == (uint)ownPid;
            bool shoulderPressed = gameFront && (pad.Shoulders & ~previousShoulders) != 0;
            previousShoulders = pad.Shoulders;
            if ((gameFront || panelFront) && hudPressed) { ToggleHud(); return; }
            if (faulted) return;
            PollLampShortcuts(gameFront);
            if (session == null || faulted) return;
            UpdateAeroAnimation(gameFront);
            session.Hud.Update();
            RefreshShortcutOverlay(gameFront);
            if (shoulderPressed) BeginControllerShotSwitch();
            session.ShotTiming.Update(camera.Enabled);
            FinishControllerShotSwitch(pad);
            ApplyAdjustmentShortcuts(gameFront, Down(Keys.PageUp), Down(Keys.PageDown), Down(Keys.Oemcomma), Down(Keys.OemPeriod), now);
            if (now >= nextStatus)
            {
                nextStatus = now + .5;
                if (!session.SceneValid()) { HandleGarageDeparture(); return; }
                if (camera.Enabled) RefreshCameraStatus();
                RefreshShotTimingValues(); RefreshEnabled();
            }
            if (!camera.Enabled) { StopPadLease(); return; }
            if (padLease != null) { padLease.Update(); inputStatus = padLease.Message; RefreshPadStatus(); }
            if (!gameFront) return;
            if (resetPressed) { camera.Recenter(); SyncFov(); }
            float scale = Down(Keys.ShiftKey) ? 5f : 1f; if (Down(Keys.ControlKey)) scale *= .15f;
            float move = camera.Speed * scale * delta;
            float forward = Combine((Down(Keys.W) ? 1 : 0) - (Down(Keys.S) ? 1 : 0), pad.MoveY);
            float right = Combine((Down(Keys.D) ? 1 : 0) - (Down(Keys.A) ? 1 : 0), pad.MoveX);
            float up = Combine((Down(Keys.E) ? 1 : 0) - (Down(Keys.Q) ? 1 : 0), pad.Vertical);
            float length = (float)Math.Sqrt(forward * forward + right * right + up * up);
            if (length > 0) { float divisor = Math.Max(1f, length); camera.Translate(forward * move / divisor, right * move / divisor, up * move / divisor); }
            float yaw = Combine((Down(Keys.Right) ? 1 : 0) - (Down(Keys.Left) ? 1 : 0), pad.LookX);
            float pitch = Combine((Down(Keys.Up) ? 1 : 0) - (Down(Keys.Down) ? 1 : 0), pad.LookY);
            if (yaw != 0 || pitch != 0) camera.Rotate(yaw * 1.1f * delta, pitch * 1.1f * delta);
        }
        private static bool Down(Keys key) { return (Native.GetAsyncKeyState((int)key) & 0x8000) != 0; }
        private static float Combine(int keyboard, float stick) { return Math.Max(-1f, Math.Min(1f, keyboard + stick)); }
    }
}
