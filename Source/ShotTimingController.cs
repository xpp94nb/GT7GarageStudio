using System;
using System.Diagnostics;
using System.Text;

namespace GT7GarageStudio
{
    // Controls only the native garage timeline. Camera pose, renderer hooks,
    // exposure and input remain owned by their existing integrated controls.
    internal sealed class ShotTimingController
    {
        private enum Playback { Holding, FindingNextShot, FinishingTransition }
        private readonly GameBackend backend;
        private readonly Func<double> clock;
        private Playback playback;
        private double phaseStarted, lastUpdate, heldSeconds;
        private double fadeClearedAt = Double.NaN;
        private TimeSpan holdDuration = TimeSpan.FromHours(1);
        private float originalRate;
        private ulong normalCamera;
        private string scenePath;
        private NativeShot previousShot;
        private string status = "自动镜头延时未启用。";
        private bool restoreRequired;
        private bool monitorOnly, nativeSwitchPending;

        internal bool Enabled { get; private set; }
        internal bool Paused { get; private set; }
        internal bool NativeSwitchPending { get { return nativeSwitchPending; } }
        internal bool IsAdvancing { get { return restoreRequired || monitorOnly || (Enabled && playback != Playback.Holding); } }
        internal TimeSpan HoldDuration { get { return holdDuration; } }
        internal TimeSpan Remaining
        {
            get { return !Enabled || playback != Playback.Holding ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Max(0, holdDuration.TotalSeconds - heldSeconds)); }
        }
        internal string StatusText
        {
            get
            {
                if (!Enabled) return status;
                if (Paused) return "自由相机已启用，自动镜头倒计时已暂停。";
                return status;
            }
        }

        internal ShotTimingController(GameBackend lighting)
            : this(lighting, delegate { return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency; }) { }

        internal ShotTimingController(GameBackend lighting, Func<double> clock)
        {
            if (lighting == null) throw new ArgumentNullException("lighting");
            if (clock == null) throw new ArgumentNullException("clock");
            backend = lighting; this.clock = clock;
        }

        internal void SetDuration(TimeSpan duration)
        {
            // UI constrains this to 1..240 minutes. Positive sub-minute values
            // permit deterministic offline regression without any waiting.
            if (duration <= TimeSpan.Zero || duration > TimeSpan.FromMinutes(240))
                throw new ArgumentOutOfRangeException("duration", "单镜头时长必须大于零且不超过 240 分钟。");
            holdDuration = duration;
            if (Enabled && playback == Playback.Holding && !restoreRequired)
            {
                heldSeconds = 0;
                lastUpdate = ReadTime();
            }
        }

        internal void Start(TimeSpan duration)
        {
            SetDuration(duration);
            if (restoreRequired) throw new InvalidOperationException("相机时间轴尚未还原，请先关闭延时并重试。");
            if (Enabled) return;
            if (HasPendingTiming()) throw new InvalidOperationException("相机时间轴尚未还原，请先关闭延时并重试。");
            VerifyGarage(true);
            float rate = backend.Memory.F32(backend.Binding.Impl + 0xD80);
            if (!Vec3.Finite(rate) || rate < 0 || rate > 10) throw new InvalidOperationException("车库播放速度尚未就绪，请稍后再试。");
            originalRate = rate;
            previousShot = ReadNativeShot();
            double now = ReadTime();
            Enabled = true; Paused = false; heldSeconds = 0; lastUpdate = now;
            monitorOnly = false; nativeSwitchPending = false;
            try { FinishTransition(now); }
            catch (Exception error) { FailAndRestore(error); }
        }

        internal string Stop()
        {
            bool wasMonitoring = monitorOnly;
            monitorOnly = false; nativeSwitchPending = false;
            if (!Enabled && !HasPendingTiming())
            {
                if (wasMonitoring) status = "已取消原生镜头转场监测。";
                return String.Empty;
            }
            // Both scopes must be attempted even when the first restore fails.
            // Retain the enabled retry state until neither journal is pending.
            StringBuilder warnings = new StringBuilder();
            foreach (string scope in new string[] { "camera_timeline", "playback" })
            {
                string result;
                try { result = backend.RestoreScope(scope); }
                catch (Exception error) { result = error.Message; }
                if (!String.IsNullOrEmpty(result))
                {
                    if (warnings.Length != 0) warnings.Append("；");
                    warnings.Append(result);
                }
            }
            string warning = warnings.ToString();
            if (HasPendingTiming())
            {
                Enabled = true; Paused = false; restoreRequired = true;
                status = "相机时间轴还原未完成，请保留窗口重试。" + (String.IsNullOrEmpty(warning) ? String.Empty : " " + warning);
                return status;
            }
            Enabled = false; Paused = false; heldSeconds = 0; restoreRequired = false;
            status = String.IsNullOrEmpty(warning) ? "自动镜头延时已关闭，已恢复原生相机时间轴和播放速度。" : warning;
            return warning;
        }

        internal void NextShot()
        {
            if (!Enabled) throw new InvalidOperationException("请先启用自动镜头延时。");
            if (restoreRequired) throw new InvalidOperationException("相机时间轴尚未还原，请先关闭延时并重试。");
            if (Paused) throw new InvalidOperationException("请先关闭自由相机，再切换自动镜头。");
            try
            {
                VerifyGarage(false);
                double now = ReadTime();
                if (now < lastUpdate) throw new InvalidOperationException("镜头计时器状态异常。");
                lastUpdate = now;
                BeginAdvance(now);
            }
            catch (Exception error) { FailAndRestore(error); }
        }

        internal void ObserveNativeSwitch()
        {
            if (restoreRequired) throw new InvalidOperationException("相机时间轴尚未还原，请先关闭延时并重试。");
            try
            {
                VerifyGarage(!Enabled && !monitorOnly);
                backend.SetCameraTimelineHeld(false);
                double now = ReadTime();
                previousShot = ReadNativeShot();
                lastUpdate = now;
                nativeSwitchPending = true;
                if (Enabled) FinishTransition(now);
                else
                {
                    // Shoulder-button handoff may need transition monitoring
                    // even with timing disabled. Never capture or change D80.
                    monitorOnly = true; Paused = false;
                    playback = Playback.FinishingTransition; phaseStarted = now;
                    fadeClearedAt = Double.NaN;
                    status = "正在等待原生选镜转场结束及 3 秒布光…";
                }
            }
            catch (Exception error) { FailAndRestore(error); }
        }

        internal void Update() { Update(false); }

        internal void Update(bool pauseHolding)
        {
            if ((!Enabled && !monitorOnly) || restoreRequired) return;
            try
            {
                VerifyGarage(false);
                double now = ReadTime();
                if (now < lastUpdate) throw new InvalidOperationException("镜头计时器状态异常。");
                double delta = now - lastUpdate; lastUpdate = now;
                bool wasPaused = Paused;
                NativeShot shot = ReadNativeShot();
                bool cut = shot.IsCutFrom(previousShot);
                bool timelineCut = shot.IsTimelineCutFrom(previousShot);
                previousShot = shot;
                float fade = ReadFadeOpacity();
                if (playback == Playback.FindingNextShot)
                {
                    Paused = false;
                    // The motion player keeps running while its application to
                    // the camera is held. Releasing it can jump to the current
                    // frame of the same shot; that is not an automatic cut.
                    // The verified garage scripts signal real changes through
                    // their CAM sequence or a native screen fade.
                    if (timelineCut || fade > 0.01f || now - phaseStarted >= 18) FinishTransition(now);
                    return;
                }
                if (playback == Playback.FinishingTransition)
                {
                    Paused = false;
                    if (cut || fade > 0.01f) fadeClearedAt = Double.NaN;
                    else if (Double.IsNaN(fadeClearedAt)) fadeClearedAt = now;
                    if (!Double.IsNaN(fadeClearedAt) && now - fadeClearedAt >= 3)
                    {
                        if (monitorOnly)
                        {
                            monitorOnly = false; nativeSwitchPending = false;
                            status = "原生镜头切换已完成。";
                            return;
                        }
                        Hold(now, pauseHolding);
                        return;
                    }
                    if (now - phaseStarted >= 12)
                        throw new InvalidOperationException("展车转场未能稳定结束，已停止镜头延时。");
                    return;
                }
                // Native L1/R1 selection can start a cut/fade even while the
                // timeline is held. Let its transition and lighting finish.
                if (cut || fade > 0.01f) { FinishTransition(now); return; }
                Paused = pauseHolding;
                if (!pauseHolding && !wasPaused) heldSeconds += delta;
                if (!pauseHolding && heldSeconds >= holdDuration.TotalSeconds) { BeginAdvance(now); return; }
                backend.SetCameraTimelineHeld(true);
            }
            catch (Exception error) { FailAndRestore(error); }
        }

        private void BeginAdvance(double now)
        {
            backend.SetCameraTimelineHeld(false);
            previousShot = ReadNativeShot();
            playback = Playback.FindingNextShot; Paused = false; phaseStarted = now;
            fadeClearedAt = Double.NaN;
            status = "正在加速寻找下一镜头…";
            backend.SetPlaybackRate(3);
        }

        private void FinishTransition(double now)
        {
            backend.SetCameraTimelineHeld(false);
            playback = Playback.FinishingTransition; Paused = false; phaseStarted = now;
            fadeClearedAt = Double.NaN;
            status = "正在等待转场结束及 3 秒布光…";
            backend.SetPlaybackRate(originalRate > 0 ? originalRate : 1);
        }

        private void Hold(double now, bool paused)
        {
            backend.SetCameraTimelineHeld(true);
            previousShot = ReadNativeShot();
            playback = Playback.Holding; phaseStarted = now; lastUpdate = now;
            heldSeconds = 0; Paused = paused; nativeSwitchPending = false;
            status = "已延长当前自动镜头，按设定时长切换下一镜头。";
        }

        private void FailAndRestore(Exception error)
        {
            bool controlledPlayback = Enabled || HasPendingTiming();
            string warning = Stop();
            status = error.Message + (String.IsNullOrEmpty(warning) ? (controlledPlayback ? " 已恢复原生相机时间轴和播放速度。" : " 已停止转场监测。") : " " + warning);
            throw new InvalidOperationException(status, error);
        }

        private bool HasPendingTiming()
        {
            return backend.HasPendingScope("camera_timeline") || backend.HasPendingScope("playback");
        }

        private double ReadTime()
        {
            double value = clock();
            if (Double.IsNaN(value) || Double.IsInfinity(value)) throw new InvalidOperationException("镜头计时器状态异常。");
            return value;
        }

        private void VerifyGarage(bool initial)
        {
            if (!backend.SceneValid()) throw new InvalidOperationException("车库或车辆已改变，请重新连接后启用镜头延时。");
            ProcessMemory memory = backend.Memory;
            Bindings binding = backend.Binding;
            byte[] descriptor = memory.Read(binding.Impl + 0xC70, 32);
            ulong pathAddress = BitConverter.ToUInt64(descriptor, 0);
            long length = BitConverter.ToInt64(descriptor, 16), capacity = BitConverter.ToInt64(descriptor, 24);
            if (!PointerValid(pathAddress) || length < 24 || length > 100 || capacity < length)
                throw new InvalidOperationException("未找到可验证的车库展示场景路径。");
            string path = Encoding.ASCII.GetString(memory.Read(pathAddress, (int)length));
            if (!path.StartsWith("/stage/Menu/Home_Garage_", StringComparison.OrdinalIgnoreCase) ||
                !path.EndsWith(".evs", StringComparison.OrdinalIgnoreCase) || path.IndexOf('\0') >= 0)
                throw new InvalidOperationException("自动镜头延时仅支持车库展示场景。");
            ulong normal = memory.U64(binding.Impl + 0x30);
            if (!PointerValid(normal) || memory.U64(normal) != memory.Base + memory.Layout.NormalCamera ||
                memory.U64(normal + 0x48) != binding.Stage || memory.U64(normal + 0x160) != binding.Camera ||
                memory.U64(binding.Camera + 8) != normal)
                throw new InvalidOperationException("原生车库镜头链接已改变，请重新连接。");
            if (!initial && (normal != normalCamera || !String.Equals(path, scenePath, StringComparison.Ordinal)))
                throw new InvalidOperationException("车库展示场景已切换，已停止镜头延时。");
            if (initial) { normalCamera = normal; scenePath = path; }
        }

        private float ReadFadeOpacity()
        {
            ProcessMemory memory = backend.Memory;
            ulong environment = memory.U64(backend.Binding.Impl + 0x218);
            if (environment == 0) return 0;
            ulong render = memory.U64(environment);
            if (render == 0) return 0;
            ulong parameters = memory.U64(render + 0x16F0);
            if (parameters == 0) return 0;
            float fade = memory.F32(parameters + 0x1C8);
            if (!Vec3.Finite(fade) || fade < 0 || fade > 1.01f)
                throw new InvalidOperationException("车库转场透明度无效，已停止镜头延时。");
            return fade;
        }

        private static bool PointerValid(ulong value) { return value >= 0x10000 && value <= 0x7FFFFFFEFFFFUL; }

        private NativeShot ReadNativeShot()
        {
            CameraPose pose = backend.ReadPose();
            Vec3 direction = pose.Target - pose.Position;
            if (!pose.Position.Sane || !direction.Sane || direction.Length <= 0.0001f ||
                !Vec3.Finite(pose.Fov) || pose.Fov <= 0 || pose.Fov >= 179.8f)
                throw new InvalidOperationException("原生车库镜头尚未就绪。");
            return new NativeShot { Position = pose.Position, Direction = direction, Fov = pose.Fov,
                TimelineIdentity = backend.ReadCameraTimelineIdentity() };
        }

        private struct NativeShot
        {
            internal Vec3 Position, Direction;
            internal float Fov;
            internal string TimelineIdentity;
            internal bool IsTimelineCutFrom(NativeShot previous)
            {
                return !String.Equals(TimelineIdentity, previous.TimelineIdentity, StringComparison.Ordinal);
            }
            internal bool IsCutFrom(NativeShot previous)
            {
                if (IsTimelineCutFrom(previous)) return true;
                if ((Position - previous.Position).Length >= 0.9f || Math.Abs(Fov - previous.Fov) >= 16f) return true;
                float lengths = Direction.Length * previous.Direction.Length;
                return lengths > 0.001f && Vec3.Dot(Direction, previous.Direction) < lengths * 0.85f;
            }
        }
    }
}
