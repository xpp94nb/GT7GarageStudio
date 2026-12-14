using System;
using System.Diagnostics;

namespace GT7GarageStudio
{
    internal sealed class AeroControlResult
    {
        internal readonly bool Applied, NeedsRecovery;
        internal readonly string Message;
        internal AeroControlResult(bool applied, bool needsRecovery, string message)
        { Applied = applied; NeedsRecovery = needsRecovery; Message = message; }
    }

    internal sealed class AeroController
    {
        internal const double FullTravelSeconds = 1.2, MaximumFrameSeconds = .05;
        private readonly GameBackend backend;
        private readonly Func<double> clock;
        private float[] current, start;
        private bool ownsScope, targetOne, moving, paused, foreground, recoveryRequired;
        private double lastTime, elapsed, duration;
        private long scopeEpoch;
        internal AeroController(GameBackend backend)
            : this(backend, delegate { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }) { }
        internal AeroController(GameBackend backend, Func<double> clock)
        {
            if (backend == null) throw new ArgumentNullException("backend");
            if (clock == null) throw new ArgumentNullException("clock");
            this.backend = backend; this.clock = clock;
        }
        internal bool HasPendingChanges { get { return backend.HasPendingScope("aero"); } }
        // Requested endpoint, rather than proof the native animation finished.
        internal bool IsDeployed { get { SynchronizeOwnership(); return ownsScope && targetOne && !recoveryRequired; } }
        internal bool IsAnimating { get { SynchronizeOwnership(); return ownsScope && moving; } }
        internal bool IsPaused { get { SynchronizeOwnership(); return ownsScope && moving && paused; } }
        internal float[] CurrentDeployments { get { SynchronizeOwnership(); return current == null ? new float[7] : (float[])current.Clone(); } }
        // UI progress only. Actual native channel values are never clamped.
        internal double Progress { get { SynchronizeOwnership(); return current == null ? 0 : Math.Max(0, Math.Min(1, (double)current[0])); } }
        internal string StatusText
        {
            get
            {
                SynchronizeOwnership();
                return !HasPendingChanges ? "原生" : recoveryRequired ? "等待还原" : paused ? "已暂停" :
                    moving ? (targetOne ? "正在移向位置 1" : "正在移向位置 0") : (targetOne ? "位置 1" : "位置 0");
            }
        }
        private static AeroControlResult Idle() { return new AeroControlResult(false, false, String.Empty); }
        private double ReadTime()
        {
            double now = clock();
            if (Double.IsNaN(now) || Double.IsInfinity(now)) throw new InvalidOperationException("可动空气部件计时器状态异常。");
            return now;
        }
        private void SynchronizeOwnership()
        {
            if (ownsScope && (!HasPendingChanges || backend.AeroRestoreEpoch != scopeEpoch))
            {
                ownsScope = moving = paused = foreground = false;
                targetOne = false; recoveryRequired = HasPendingChanges;
            }
        }
        internal void Cancel()
        {
            ownsScope = moving = paused = foreground = false;
            targetOne = false; recoveryRequired = HasPendingChanges;
        }
        private void BeginSegment(bool next, double now)
        {
            targetOne = next; start = (float[])current.Clone(); elapsed = 0;
            double distance = 0, target = targetOne ? 1 : 0;
            foreach (float value in start) distance = Math.Max(distance, Math.Abs(target - (double)value));
            // Standard0..1 travel takes1.2s; reversal uses only the remaining
            // distance. Unusual native starting ranges take at most1.2s.
            duration = FullTravelSeconds * Math.Min(1, distance);
            moving = distance != 0; paused = false; foreground = true; lastTime = now;
        }

        internal AeroControlResult Toggle(bool gameForeground, LightCapabilities capabilities)
        {
            SynchronizeOwnership();
            if (!gameForeground) return new AeroControlResult(false, recoveryRequired && HasPendingChanges, "请切回 GT7 游戏后按 = 调节可动空气部件。");
            if (recoveryRequired && HasPendingChanges)
                return new AeroControlResult(false, true, "可动空气部件尚未还原，请先重试还原全部。");
            try
            {
                double now = ReadTime();
                if (ownsScope)
                {
                    if (now < lastTime) throw new InvalidOperationException("可动空气部件计时器发生倒退。");
                    BeginSegment(!targetOne, now);
                }
                else
                {
                    if (HasPendingChanges)
                    {
                        recoveryRequired = true;
                        return new AeroControlResult(false, true, "仍有可动空气部件还原记录，请先重试还原全部。");
                    }
                    float[] visible = AeroPoseReader.Read(backend);
                    // Acquire ownership with the exact visible pose, never an
                    // override-buffer default or the requested endpoint.
                    backend.SetActiveWingDeployments(visible);
                    current = (float[])visible.Clone(); scopeEpoch = backend.AeroRestoreEpoch;
                    ownsScope = true; recoveryRequired = false; BeginSegment(true, now);
                }
                string message = moving ? "正在平滑移向可动空气部件位置 " : "可动空气部件已在位置 ";
                message += (targetOne ? "1" : "0") + "；再按 = 从当前位置反向。";
                if (capabilities == null || capabilities.VariableWing == LightEquipment.Unknown)
                    message += "配备未知，按车型原生动画联动。";
                else if (capabilities.VariableWing == LightEquipment.NotEquipped)
                    message += "车型未报告可动翼，扩散器配备未知。";
                return new AeroControlResult(true, false, message);
            }
            catch (Exception error) { return Fail(error); }
        }
        internal AeroControlResult Update(bool gameForeground)
        {
            SynchronizeOwnership();
            if (!ownsScope) return Idle();
            try
            {
                double now = ReadTime();
                if (now < lastTime) throw new InvalidOperationException("可动空气部件计时器发生倒退。");
                double delta = now - lastTime; lastTime = now;
                if (!gameForeground) { foreground = false; paused = moving; return Idle(); }
                bool resumed = !foreground; foreground = true; paused = false;
                if (resumed || !moving || delta <= 0) return Idle();
                double nextElapsed = Math.Min(duration, elapsed + Math.Min(delta, MaximumFrameSeconds));
                // Subtracting a large monotonic clock base can leave a few
                // ulps at the boundary. Finish at the exact float endpoint.
                if (duration - nextElapsed <= 1e-9) nextElapsed = duration;
                double fraction = nextElapsed >= duration ? 1 : nextElapsed / duration;
                float[] next = new float[7]; double target = targetOne ? 1 : 0;
                for (int channel = 0; channel < next.Length; ++channel)
                    next[channel] = fraction >= 1 ? (float)target :
                        (float)((double)start[channel] + (target - (double)start[channel]) * fraction);
                backend.SetActiveWingDeployments(next);
                current = next; elapsed = nextElapsed; moving = fraction < 1;
                return new AeroControlResult(true, false, moving ? String.Empty :
                    "可动空气部件已平滑移至位置 " + (targetOne ? "1" : "0") + "（按车型原生动画）。");
            }
            catch (Exception error) { return Fail(error); }
        }
        private AeroControlResult Fail(Exception error)
        {
            ownsScope = moving = paused = foreground = false;
            string warning;
            try { warning = backend.RestoreAero(); }
            catch (Exception restoreError) { warning = restoreError.Message; }
            recoveryRequired = HasPendingChanges; targetOne = false;
            string message = "可动空气部件动画已停止：" + error.Message;
            if (!String.IsNullOrEmpty(warning)) message += "；还原：" + warning;
            message += recoveryRequired ? "；已保留原始记录，请重试还原全部。" : "；本工具的可动空气部件修改已还原。";
            return new AeroControlResult(false, recoveryRequired, message);
        }
    }
}
