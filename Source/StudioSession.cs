using System;
using System.Collections.Generic;
using System.Threading;
using GT7Freecam;

namespace GT7GarageStudio
{
    // One target PID and one camera owner for all integrated controls. Connect
    // performs only reads; callers may run it on a worker thread.
    internal sealed class StudioSession : IDisposable
    {
        internal readonly GameBackend Lighting;
        internal readonly CameraController Camera;
        internal readonly ShotTimingController ShotTiming;
        internal readonly HudVisibilityController Hud;
        private bool disposed, originalExitProven;
        internal bool IsDisposed { get { return disposed; } }
        internal bool HasPendingRecovery
        {
            get { return !disposed && (Hud.Enabled || Hud.HasPendingChanges || Camera.Enabled || ShotTiming.Enabled ||
                ShotTiming.NativeSwitchPending || Lighting.HasPendingChanges); }
        }
        internal int Pid { get { return Lighting.Memory.Pid; } }
        internal bool OriginalProcessExited
        {
            get
            {
                if (originalExitProven) return true;
                if (Camera.OriginalProcessExited && Lighting.CanDisposeAfterExit(Camera)) originalExitProven = true;
                return originalExitProven;
            }
        }
        private bool ReleaseAfterExit()
        {
            if (!OriginalProcessExited) return false;
            // HUD/timing ownership records belong only to this discarded
            // session. Never call their restore paths against dead memory.
            Lighting.DisposeAfterExit(Camera);
            Camera.DisposeAfterExit();
            disposed = true; return true;
        }

        private StudioSession(GameBackend lighting, CameraController camera)
        {
            Lighting = lighting; Camera = camera;
            Lighting.AttachCameraOwner(Camera);
            ShotTiming = new ShotTimingController(Lighting);
            Hud = new HudVisibilityController(Lighting);
        }

        internal static StudioSession Connect(int pid, string folder, IProgress<string> progress, CancellationToken token)
        {
            if (pid <= 0) throw new ArgumentOutOfRangeException("pid", "请指定一个 GT7 游戏 PID。");
            if (progress == null) progress = new Progress<string>();
            GameBackend lighting = null;
            CameraController camera = null;
            try
            {
                token.ThrowIfCancellationRequested();
                lighting = GameBackend.Connect(pid, folder, progress, token);
                token.ThrowIfCancellationRequested();
                progress.Report("正在绑定同一车库的自由摄像机（只读）…");
                camera = CameraController.ConnectBound(pid, lighting.Binding.Component, lighting.Binding.Camera);
                token.ThrowIfCancellationRequested();
                StudioSession session = new StudioSession(lighting, camera);
                if (!session.SceneValid()) throw new InvalidOperationException("连接过程中车库场景发生变化，请重新连接。");
                progress.Report("已连接同一 GT7：自由摄像机、曝光和灯光可同时使用。");
                return session;
            }
            catch
            {
                // Neither backend writes during Connect, so cleanup cannot lose
                // a mutation or an installed camera interface.
                if (camera != null) camera.Dispose();
                if (lighting != null) lighting.Dispose();
                throw;
            }
        }

        internal bool SceneValid() { return !disposed && Lighting.SceneValid(); }

        internal void EnableFreeCamera(TimeSpan duration)
        {
            if (disposed) throw new ObjectDisposedException("StudioSession");
            if (Camera.Enabled) return;
            if (ShotTiming.IsAdvancing) throw new InvalidOperationException("请等自动镜头转场和布光完成后，再启用自由相机。");
            bool startedTiming = !ShotTiming.Enabled;
            try
            {
                if (startedTiming) ShotTiming.Start(duration);
                Camera.Enable(50f);
                ShotTiming.Update(true);
            }
            catch
            {
                // Preserve both backends and pending records if either restore
                // needs a retry; the form's failure handler reports the result.
                try { Camera.Disable(); } catch { }
                if (startedTiming) ShotTiming.Stop();
                throw;
            }
        }

        internal string RestoreAll()
        {
            if (disposed) return String.Empty;
            if (ReleaseAfterExit()) return String.Empty;
            List<string> warnings = new List<string>();
            try
            {
                string hudWarning = Hud.Restore();
                if (!String.IsNullOrEmpty(hudWarning)) warnings.Add("HUD 还原：" + hudWarning);
            }
            catch (Exception error) { warnings.Add("HUD 还原：" + error.Message); }
            string timingWarning = ShotTiming.Stop();
            if (!String.IsNullOrEmpty(timingWarning)) warnings.Add("自动镜头延时还原：" + timingWarning);
            // Restore the owned camera interfaces before restoring light fields.
            // Lighting's exact-owner check also works while the camera is active.
            try { Camera.Disable(); }
            catch (Exception error) { warnings.Add("自由摄像机还原：" + error.Message); }
            try
            {
                string warning = Lighting.RestoreAll();
                if (!String.IsNullOrEmpty(warning)) warnings.Add(warning);
                // A transient first restore failure may have been recovered by
                // RestoreAll. Keep the timing state aligned with its journal.
                if (ShotTiming.Enabled && !Lighting.HasPendingScope("playback") &&
                    !Lighting.HasPendingScope("camera_timeline")) ShotTiming.Stop();
            }
            catch (Exception error) { warnings.Add("曝光与灯光还原：" + error.Message); }
            return String.Join("；", warnings.ToArray());
        }

        // The caller stops pad input first. Keep this exact session and its
        // locks when false is returned; a later call can retry transient IO.
        internal bool TryDisconnect(out string warning)
        {
            warning = String.Empty;
            if (disposed) return true;
            List<string> warnings = new List<string>();
            try
            {
                string restored = RestoreAll();
                if (!String.IsNullOrEmpty(restored)) warnings.Add(restored);
            }
            catch (Exception error) { warnings.Add(error.Message); }
            try { Dispose(); }
            catch (Exception error) { warnings.Add(error.Message); }
            warning = String.Join("；", warnings.ToArray());
            return disposed;
        }

        public void Dispose()
        {
            if (disposed) return;
            if (ReleaseAfterExit()) return;
            string warning;
            try { warning = RestoreAll(); }
            catch { if (ReleaseAfterExit()) return; throw; }
            if (disposed || ReleaseAfterExit()) return;
            // Keep both references live when a restore remains pending. The UI
            // keeps this session and its process locks, allowing another attempt.
            if (Hud.Enabled || Hud.HasPendingChanges || ShotTiming.Enabled || Camera.Enabled || Lighting.HasPendingChanges)
                throw new InvalidOperationException(String.IsNullOrEmpty(warning) ? "仍有修改未还原，请保留窗口并重试。" : warning);
            Camera.Dispose();
            // Camera is already restored. Do not ask its disposed validator to
            // revalidate the empty lighting restore set.
            Lighting.Dispose();
            disposed = true;
        }
    }
}
