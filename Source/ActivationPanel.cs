using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GT7GarageStudio
{
    internal sealed partial class SafeMainForm
    {
        private StudioShortcutHook studioShortcuts;
        private LightingShortcuts lampShortcuts;
        private bool shortcutHintsVisible = true;
        private bool activationInProgress, recoveringDeparture;
        private double nextDepartureRetry;
        private Func<int[]> gameDiscovery = EnumerateGamePids;
        private Func<int, IProgress<string>, CancellationToken, Task<StudioSession>> sessionConnector = null;

        private static int[] EnumerateGamePids()
        {
            Process[] games = Process.GetProcessesByName("GT7");
            try { return games.Select(delegate(Process game) { return game.Id; }).ToArray(); }
            finally { foreach (Process game in games) game.Dispose(); }
        }
        internal static int ChooseActivationPid(int[] candidates, int preferred, int entered)
        {
            int[] games = (candidates ?? new int[0]).Where(delegate(int item) { return item > 0; }).Distinct().ToArray();
            if (games.Contains(preferred)) return preferred;
            if (games.Length == 1) return games[0];
            if (games.Contains(entered)) return entered;
            return games.Length == 0 ? 0 : -1;
        }
        private int ForegroundGamePid()
        {
            uint foreground; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out foreground);
            if (foreground == 0 || foreground == (uint)ownPid) return 0;
            try
            {
                using (Process candidate = Process.GetProcessById((int)foreground))
                    return String.Equals(candidate.ProcessName, "GT7", StringComparison.OrdinalIgnoreCase) ? candidate.Id : 0;
            }
            catch { return 0; }
        }
        private bool CanUseStudioShortcut(StudioShortcutAction action)
        {
            if (closing || IsDisposed) return false;
            if (action == StudioShortcutAction.Activate && (activationInProgress || (connecting != null && (!autoProbeBusy || activateOnConnect)))) return false;
            // F7 retains its existing dedicated listener while connected.
            if (action == StudioShortcutAction.Hud) return false;
            uint foreground; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out foreground);
            if (action == StudioShortcutAction.Activate)
                return foreground == (uint)ownPid || (session != null && foreground == (uint)session.Pid) || ForegroundGamePid() != 0;
            if (action == StudioShortcutAction.Hints)
                return foreground == (uint)ownPid || (session != null && foreground == (uint)session.Pid);
            return session != null && !faulted && connecting == null && foreground == (uint)session.Pid;
        }
        private void StartStudioShortcuts()
        {
            if (studioShortcuts == null) studioShortcuts = new StudioShortcutHook(CanUseStudioShortcut);
        }
        private void StopStudioShortcuts()
        {
            if (studioShortcuts == null) return;
            studioShortcuts.Dispose(); studioShortcuts = null;
        }
        private void ToggleShortcutHints()
        {
            shortcutHintsVisible = !shortcutHintsVisible;
            hintsSwitch.Checked = shortcutHintsVisible;
            if (!shortcutHintsVisible) HideShortcutOverlay();
            status.Text = shortcutHintsVisible ? "快捷键提示已开启；游戏前台显示。" : "快捷键提示已隐藏；按主键盘 - 恢复显示。";
        }
        private async void ActivateFromF8()
        {
            try { await ActivateCameraAsync(ForegroundGamePid()); }
            catch (Exception error) { if (!closing) HandleFailure(error); }
        }
        private async Task<bool> ActivateCameraAsync(int preferredPid)
        {
            if (activationInProgress || closing || handlingFailure) return false;
            if (connecting!=null) {
                if(autoProbeBusy && !activateOnConnect) {
                    activateOnConnect=true;
                    status.Text="正在连接，成功后启用自由相机…";
                    RefreshEnabled();
                }
                return false;
            }
            activationInProgress = true;
            try
            {
                if (session != null)
                {
                    if (faulted || !session.SceneValid())
                    {
                        if (!Disconnect()) return false;
                    }
                    else { ToggleCamera(); return !faulted; }
                }
                int target = ChooseActivationPid(gameDiscovery(), preferredPid, 0);
                if (target == 0) { status.Text = "等待 GT7 启动，进入车库后按 F8 启用相机。"; return false; }
                if (target < 0) { status.Text = "请切到游戏窗口按 F8。"; return false; }
                status.Text = "F8 正在查找车库并连接…";
                nextProbe=clock.Elapsed.TotalSeconds+4;
                return await ConnectToGameAsync(target, true);
            }
            finally { activationInProgress = false; }
        }
        private void HandleGarageDeparture()
        {
            if (session == null) return;
            if (Disconnect())
            {
                status.Text = "已离开车库，已自动还原并释放连接。进入车库后按 F8 重新启用。";
                return;
            }
            recoveringDeparture = true; nextDepartureRetry = clock.Elapsed.TotalSeconds + .5;
            status.Text = "离开车库后的还原尚未完成，正在重试；也可按 F8 重试。";
        }
        private bool CheckGarageLifecycle(double now)
        {
            if (session == null || connecting != null || closing || handlingFailure) return false;
            if (recoveringDeparture)
            {
                if (now >= nextDepartureRetry) HandleGarageDeparture();
                return true;
            }
            if (session.SceneValid()) return false;
            HandleGarageDeparture(); return true;
        }
        private void ApplyLampShortcut(LightingShortcutAction action)
        {
            if (session == null || faulted || closing || connecting != null) return;
            if (CheckGarageLifecycle(clock.Elapsed.TotalSeconds)) return;
            Act(delegate
            {
                if (lampShortcuts == null) lampShortcuts = new LightingShortcuts(backend);
                // Refresh read-only equipment after entering a new binding.
                lightCapabilities = LightCapabilities.Read(backend);
                LightingShortcutResult result = lampShortcuts.Apply(action, true, lightCapabilities);
                if (result.NeedsRecovery) throw new InvalidOperationException(result.Message);
                if (result.Applied) { RefreshValues(); RefreshEnabled(); }
                status.Text = result.Message;
            });
        }
        private void PollLampShortcuts(bool gameFront)
        {
            if (studioShortcuts == null || !studioShortcuts.Active) return;
            bool headlamp = studioShortcuts.ConsumePressed(StudioShortcutAction.Headlamp);
            bool turn = studioShortcuts.ConsumePressed(StudioShortcutAction.Turn);
            bool extra = studioShortcuts.ConsumePressed(StudioShortcutAction.Extra);
            bool aero = studioShortcuts.ConsumePressed(StudioShortcutAction.Aero);
            if (!gameFront) return;
            if (headlamp) ApplyLampShortcut(LightingShortcutAction.Headlamp);
            if (turn) ApplyLampShortcut(LightingShortcutAction.TurnSignals);
            if (extra) ApplyLampShortcut(LightingShortcutAction.ExtraLamps);
            if (aero) ApplyAeroShortcut();
        }
    }
}
