using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GT7GarageStudio
{
    internal sealed partial class SafeMainForm
    {
        private readonly Button toggleHud = new StudioButton();
        private ShortcutOverlay shortcutOverlay;
        private HudShortcutHook hudShortcutHook;

        private void StartHudShortcutHook()
        {
            StopHudShortcutHook();
            hudShortcutHook = new HudShortcutHook(delegate
            {
                if (session == null || closing || connecting != null) return false;
                uint foreground; Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out foreground);
                return foreground == (uint)session.Pid || foreground == (uint)ownPid;
            });
        }
        private void StopHudShortcutHook()
        {
            if (hudShortcutHook != null) { hudShortcutHook.Dispose(); hudShortcutHook = null; }
        }

        private void BuildHudControls()
        {
            ButtonAt(this,toggleHud,"隐藏 HUD · F7",Mark.None,Finish.Action,174,450,116,44).Font=noteFont;
            toggleHud.Click += delegate { ToggleHud(); };
        }
        private void RefreshHudControls(bool busy)
        {
            bool controlled = session != null && (session.Hud.Enabled || session.Hud.HasPendingChanges);
            toggleHud.Enabled = session != null && !busy && !closing && (!faulted || controlled);
            bool shortcutReady = hudShortcutHook != null && hudShortcutHook.Active;
            toggleHud.Text = (controlled ? "恢复 HUD" : "隐藏 HUD") + (shortcutReady || session==null ? " · F7" : "");
            toggleHud.AccessibleDescription = shortcutReady ? "F7 切换 HUD；宿主原快捷键保持正常。" : "HUD 快捷键不可用，请点击面板按钮。";
            if (session == null || busy || faulted || closing) HideShortcutOverlay();
        }
        private void ToggleHud()
        {
            if (session == null || connecting != null || closing) return;
            Act(delegate
            {
                if (session.Hud.Enabled || session.Hud.HasPendingChanges)
                {
                    string warning = session.Hud.Restore();
                    if (session.Hud.HasPendingChanges) throw new InvalidOperationException(warning);
                    ShowRestore(warning, "游戏 HUD 已恢复。");
                }
                else
                {
                    if (faulted) return;
                    session.Hud.Enable();
                    status.Text = "HUD 隐藏已启用 · F7 恢复；镜头和键盘控制保持运行。";
                }
                RefreshEnabled();
            });
        }
        private void RefreshShortcutOverlay(bool gameFront)
        {
            if (!shortcutHintsVisible || !OverlayPresentationPolicy.ShouldShow(session != null, gameFront, connecting != null, faulted, closing))
            { HideShortcutOverlay(); return; }
            IntPtr gameWindow = Native.GetForegroundWindow();
            uint owner; Native.GetWindowThreadProcessId(gameWindow, out owner);
            HudUiNative.Rect client; Native.Point origin = new Native.Point();
            if (owner != (uint)session.Pid || HudUiNative.IsIconic(gameWindow) ||
                !HudUiNative.GetClientRect(gameWindow, out client) || !HudUiNative.ClientToScreen(gameWindow, ref origin))
            { HideShortcutOverlay(); return; }
            Rectangle gameBounds = new Rectangle(origin.X, origin.Y, client.Right - client.Left, client.Bottom - client.Top);
            if (shortcutOverlay == null || shortcutOverlay.IsDisposed) shortcutOverlay = new ShortcutOverlay();
            shortcutOverlay.SetGameBounds(gameBounds,Ink.Scale);
            shortcutOverlay.SetState(camera.Fov, backend.Exposure, camera.Enabled);
            shortcutOverlay.SetVisible(true);
        }
        private void HideShortcutOverlay()
        {
            if (shortcutOverlay != null && !shortcutOverlay.IsDisposed) shortcutOverlay.SetVisible(false);
        }
        private void DisposeShortcutOverlay()
        {
            if (shortcutOverlay != null) { shortcutOverlay.Dispose(); shortcutOverlay = null; }
        }
        private static class HudUiNative
        {
            [StructLayout(LayoutKind.Sequential)] internal struct Rect { internal int Left, Top, Right, Bottom; }
            [DllImport("user32.dll")] internal static extern bool GetClientRect(IntPtr window, out Rect rectangle);
            [DllImport("user32.dll")] internal static extern bool ClientToScreen(IntPtr window, ref Native.Point point);
            [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr window);
        }
    }
}
