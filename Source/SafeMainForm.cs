using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace GT7GarageStudio
{
    internal sealed partial class SafeMainForm : Form
    {
        private readonly string folder = AppDomain.CurrentDomain.BaseDirectory;
        private StudioSession session;
        private GameBackend backend { get { return session == null ? null : session.Lighting; } }
        private CancellationTokenSource connecting;
        private Mutex pidMutex;
        private Mutex timelineMutex;
        private bool updating, closing;
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private bool watchGame, autoProbeBusy, activateOnConnect;
        private int startupTarget, retryCount, lastAutoPid;
        private double nextProbe;
        private readonly Label status = new StudioLabel(), value = new StudioLabel();
        private readonly StudioSlider exposure = new StudioSlider();
        private readonly ComboBox head = new StudioCombo(), turn = new StudioCombo();
        private readonly CheckBox frontFog = new StudioSwitch(), rearFog = new StudioSwitch();
        private readonly CheckBox brakeLight = new StudioSwitch(), reverseLight = new StudioSwitch();
        private readonly CheckBox flashLight = new StudioSwitch(), specialLight = new StudioSwitch();
        private readonly ComboBox rankLight = new StudioCombo();
        private LightCapabilities lightCapabilities;
        private readonly Label lampNote = new StudioLabel();
        private readonly Button restoreExposure = new StudioButton(), restoreLights = new StudioButton(), restoreAll = new StudioButton();

        internal SafeMainForm() : this(true) { }
        internal SafeMainForm(bool autoConnect)
        {
            InitializeWindow();
            BuildLayout(); BuildCameraPanel(); BuildHudControls(); FormClosing += OnClosing;
            timer.Interval = 16; timer.Tick += TickCamera; timer.Start();
            RefreshEnabled();
            watchGame=autoConnect;
            status.Text="等待 GT7 启动，进入车库后自动连接";
            Shown += delegate
            {
                StartStudioShortcuts();
                StartControllerWatch();
                if(watchGame) ProbeGame();
                CheckForUpdate(false);
            };
            Disposed += delegate { StopStudioShortcuts(); };
        }
        internal void ConnectWhenShown(int target) { startupTarget=target; watchGame=true; }

        // Discovery runs at most once every 1.5 seconds. Only one read-only
        // bind can be in flight. Back off after an unsuccessful garage scan.
        private async void ProbeGame()
        {
            try { await ProbeGameAsync(clock.Elapsed.TotalSeconds); }
            catch(Exception ex) {
                if(!closing && !IsDisposed) status.Text=ex.Message;
                nextProbe=clock.Elapsed.TotalSeconds+8;
            }
        }
        private async Task ProbeGameAsync(double now)
        {
            if(!watchGame || now<nextProbe || closing || IsDisposed || session!=null || handlingFailure ||
               activationInProgress || connecting!=null || autoProbeBusy) return;
            autoProbeBusy=true; nextProbe=now+1.5;
            try {
                int[] ids=gameDiscovery();
                int target=ChooseActivationPid(ids,0,startupTarget);
                startupTarget=0;
                if(target<=0) {
                    if(lastAutoPid!=target) status.Text=target<0 ? "请切到游戏窗口按 F8。" : "等待 GT7 启动，进入车库后自动连接";
                    lastAutoPid=target; retryCount=0; return;
                }
                if(lastAutoPid!=target) retryCount=0;
                lastAutoPid=target;
                if(retryCount==0) status.Text="已找到 GT7，正在等待车库展示…";
                bool ok=await ConnectToGameAsync(target,false);
                if(!ok) retryCount=Math.Min(3,retryCount+1);
                else retryCount=0;
                nextProbe=Math.Max(now,clock.Elapsed.TotalSeconds)+(ok ? 1.5 : retryCount==1 ? 3 : retryCount==2 ? 6 : 10);
            } finally { autoProbeBusy=false; activateOnConnect=false; }
        }
        private async Task<bool> ConnectToGameAsync(int target, bool activate)
        {
            if (session != null || connecting != null || closing || target <= 0) return false;
            pidMutex = new Mutex(false, "Local\\GT7GarageStudio.PID_" + target); bool owns = false;
            try { owns = pidMutex.WaitOne(0); } catch (AbandonedMutexException) { owns = true; }
            if (!owns) { pidMutex.Dispose(); pidMutex = null; status.Text = "另一个面板正在控制此 GT7，请先断开它。"; return false; }
            timelineMutex = new Mutex(false, "Local\\TuberGT7GarageCamera1171-" + target);
            try { owns = timelineMutex.WaitOne(0); } catch (AbandonedMutexException) { owns = true; }
            if (!owns) { ReleaseLock(); status.Text = "另一个车库镜头工具正在控制此 GT7，请先关闭它。"; return false; }
            connecting = new CancellationTokenSource(); CancellationToken token = connecting.Token; RefreshEnabled();
            bool connected = false;
            try
            {
                Progress<string> progress = new Progress<string>(delegate(string text) { if (!closing && !IsDisposed && connecting!=null && connecting.Token==token && (!autoProbeBusy || activateOnConnect)) status.Text = text; });
                StudioSession result = sessionConnector != null ? await sessionConnector(target, progress, token) :
                    await Task.Run(delegate { return StudioSession.Connect(target, folder, progress, token); }, token);
                if (result == null) throw new InvalidOperationException("连接未返回有效的车库会话。");
                if (result.Pid != target) { result.Dispose(); throw new InvalidOperationException("车库会话与所选游戏进程不一致。"); }
                if (closing || token.IsCancellationRequested) { result.Dispose(); return false; }
                session = result; faulted = false; camera.Speed = (float)speed.Value; RefreshValues(); if (Visible) StartHudShortcutHook(); status.Text = "车库已连接 · 按 F8 启用自由相机";
                if (hudShortcutHook == null || !hudShortcutHook.Active) status.Text += " HUD 快捷键不可用，请使用面板按钮。";
                lampShortcuts = new LightingShortcuts(backend); aeroController = null; recoveringDeparture = false; connected = true;
            }
            catch (OperationCanceledException) { if (!closing) status.Text = "已取消定位，游戏没有被修改。"; }
            catch (Exception error) {
                if(session!=null) Disconnect();
                if (!closing && !faulted) status.Text = autoProbeBusy && error.Message.StartsWith("未找到可验证") ? "正在等待车库展示，进入后自动连接" : error.Message;
            }
            finally { if (connecting != null) { connecting.Dispose(); connecting = null; } if (session == null) ReleaseLock(); if (!closing) RefreshEnabled(); else Close(); }
            activate=activate || activateOnConnect;
            if (connected && activate && !closing) ToggleCamera();
            if (connected && session != null && !faulted && !backend.GarageActivityKnown)
                status.Text += " 自动页面识别尚未确认，离开车库前请手动还原。";
            return connected && session != null && !faulted && (!activate || camera.Enabled);
        }
        private void ReleaseLock()
        {
            if (timelineMutex != null) { try { timelineMutex.ReleaseMutex(); } catch (ApplicationException) { } timelineMutex.Dispose(); timelineMutex = null; }
            if (pidMutex != null) { try { pidMutex.ReleaseMutex(); } catch (ApplicationException) { } pidMutex.Dispose(); pidMutex = null; }
        }
        private void ShowRestore(string warning, string success) { status.Text = String.IsNullOrEmpty(warning) ? success : warning; }
        private bool ReleaseExitedGame()
        {
            if (session == null || !session.OriginalProcessExited) return false;
            Disconnect(); // Also releases the hook, overlays, pad lease and PID locks.
            return true;
        }
        private bool Disconnect()
        {
            if (session == null) return true;
            CancelControllerShotSwitch();
            HideShortcutOverlay();
            StopPadLease();
            try
            {
                string warning;
                if (!session.TryDisconnect(out warning)) throw new InvalidOperationException(String.IsNullOrEmpty(warning) ? "尚有修改等待还原。" : warning);
                bool exited = session.OriginalProcessExited;
                session = null; lightCapabilities = null; lampShortcuts = null; aeroController = null; faulted = false; recoveringDeparture = false; StopHudShortcutHook(); ReleaseLock();
                if (studioShortcuts != null) studioShortcuts.ClearPending();
                nextProbe=clock.Elapsed.TotalSeconds+1.5; retryCount=0; lastAutoPid=0;
                ShowRestore(exited ? String.Empty : warning, exited ? "GT7 已退出，连接已释放。" : "已断开，并还原相机、曝光和灯光。");
                if (!closing) {
                    updating=true;
                    try {
                        fov.Value=50; exposure.Value=0; value.Text="0.0 EV";
                        head.SelectedIndex=turn.SelectedIndex=rankLight.SelectedIndex=0;
                        frontFog.Checked=rearFog.Checked=brakeLight.Checked=reverseLight.Checked=flashLight.Checked=specialLight.Checked=false;
                        lampNote.Text="可用灯光取决于当前车型";
                        inputStatus=""; RefreshPadStatus();
                        cameraStatus.Text="相机未启用";
                    } finally { updating=false; }
                }
                RefreshEnabled(); return true;
            }
            catch (Exception error) { faulted = true; status.Text = "还原未完成：" + error.Message + " 请点“全部还原”重试。"; RefreshEnabled(); return false; }
        }
        private void Act(Action action)
        {
            if (updating || session == null || closing || handlingFailure) return;
            if (ReleaseExitedGame()) return;
            try { action(); }
            catch (Exception error) { HandleFailure(error); }
        }
        private void RefreshValues()
        {
            updating = true;
            try
            {
                float ev = backend.Exposure; exposure.Value = Math.Max(-30, Math.Min(30, (int)Math.Round(ev * 10)));
                value.Text = ev.ToString("+0.0;-0.0;0.0") + " EV"; head.SelectedIndex = Math.Max(0, Math.Min(4, backend.HeadlampMode));
                turn.SelectedIndex = Math.Max(0, Math.Min(3, backend.TurnMode));
                frontFog.Checked = backend.FrontFogOn; rearFog.Checked = backend.RearFogOn;
                brakeLight.Checked = backend.BrakeLightOn; reverseLight.Checked = backend.ReverseLightOn;
                flashLight.Checked = backend.FlashLightOn; specialLight.Checked = backend.SpecialLightOn;
                rankLight.SelectedIndex = Math.Max(0, Math.Min(99, backend.RankingLightPosition));
                SyncFov(); RefreshCameraStatus();
                RefreshShotTimingValues();
                lightCapabilities = LightCapabilities.Read(backend);
                string equipment="倒车灯 " + EquipmentMark(lightCapabilities.Reverse) + "　雨灯 " + EquipmentMark(lightCapabilities.Rain) +
                    "　闪灯 " + EquipmentMark(lightCapabilities.Flash) + "\n前雾灯 " + EquipmentMark(lightCapabilities.Fog) +
                    "　排名灯 " + EquipmentMark(lightCapabilities.Rank);
                lampNote.Text=equipment.Contains("?") ? "部分灯具配置待确认" : "已读取车辆灯光配置";
                tips.SetToolTip(lampNote,equipment.Replace("?","待确认"));
            }
            finally { updating = false; }
        }
        private void RefreshEnabled()
        {
            bool linked = session != null, busy = connecting != null, ready = linked && !faulted && !closing;
            exposure.Enabled = ready && backend.Feature.exposure;
            head.Enabled = ready && backend.Feature.headlamps; turn.Enabled = ready && backend.Feature.turn_signals;
            frontFog.Enabled = ready && backend.Feature.front_fog && EquipmentAllows(lightCapabilities == null ? LightEquipment.Unknown : lightCapabilities.Fog);
            rearFog.Enabled = ready && backend.Feature.rear_fog && EquipmentAllows(lightCapabilities == null ? LightEquipment.Unknown : lightCapabilities.Rain);
            brakeLight.Enabled = ready && backend.Feature.brake_lights;
            reverseLight.Enabled = ready && backend.Feature.reverse_lights && EquipmentAllows(lightCapabilities == null ? LightEquipment.Unknown : lightCapabilities.Reverse);
            flashLight.Enabled = ready && backend.Feature.flash_lights && EquipmentAllows(lightCapabilities == null ? LightEquipment.Unknown : lightCapabilities.Flash);
            specialLight.Enabled = ready && backend.Feature.special_lights;
            rankLight.Enabled = ready && backend.Feature.ranking_lights && EquipmentAllows(lightCapabilities == null ? LightEquipment.Unknown : lightCapabilities.Rank);
            ((StudioCombo)rankLight).Unavailable=lightCapabilities!=null && lightCapabilities.Rank==LightEquipment.NotEquipped;
            frontFog.Text = EquipmentText("前雾灯", lightCapabilities == null ? LightEquipment.Unknown : lightCapabilities.Fog);
            rearFog.Text = EquipmentText("雨灯／后雾灯", lightCapabilities == null ? LightEquipment.Unknown : lightCapabilities.Rain);
            flashLight.Text = EquipmentText("闪灯／信号灯", lightCapabilities == null ? LightEquipment.Unknown : lightCapabilities.Flash);
            reverseLight.Text = EquipmentText("倒车灯", lightCapabilities == null ? LightEquipment.Unknown : lightCapabilities.Reverse);
            restoreExposure.Enabled = exposure.Enabled; restoreLights.Enabled = linked && (head.Enabled || turn.Enabled || frontFog.Enabled || rearFog.Enabled || brakeLight.Enabled || reverseLight.Enabled || flashLight.Enabled || specialLight.Enabled || rankLight.Enabled); restoreAll.Enabled = linked;
            RefreshCameraEnabled(ready, busy);
            RefreshShotTimingEnabled(ready, busy);
            RefreshHudControls(busy); ConnectionIndicator();
        }
        private static bool EquipmentAllows(LightEquipment equipment) { return equipment != LightEquipment.NotEquipped; }
        private static string EquipmentMark(LightEquipment equipment)
        { return equipment == LightEquipment.Equipped ? "有" : equipment == LightEquipment.NotEquipped ? "无" : "?"; }
        private static string EquipmentText(string name, LightEquipment equipment)
        { return equipment == LightEquipment.NotEquipped ? name + "（未配备）" : name; }
        private void OnClosing(object sender, FormClosingEventArgs args)
        {
            if (connecting != null) { args.Cancel = true; closing = true; connecting.Cancel(); status.Text = "正在结束定位，请稍候…"; return; }
            closing = true; timer.Stop();
            if (!Disconnect()) { verifiedUpdate=null; updateNote.Text="请先完成还原，再重试更新"; args.Cancel = true; closing = false; RefreshEnabled(); timer.Start(); return; }
            ReleaseLock(); StopStudioShortcuts(); StopHudShortcutHook(); DisposeShortcutOverlay(); timer.Dispose();
        }
    }
}
