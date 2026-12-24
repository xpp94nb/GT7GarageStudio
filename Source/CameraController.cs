using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Serialization;

namespace GT7Freecam
{
    public sealed class CameraController : IDisposable
    {
        // Retained as the historical build identity for old callers/records;
        // executable admission is based on PE shape plus native live guards.
        public const string ExpectedSha256 = "64b242a33f3b03ce22132ac29952ce83fa25c19c6d6679ec55c940480b46dc99";
        private const ulong ImageBase = 0x140000000UL;
        private readonly GarageLayout layout;
        private ulong CameraVtable { get { return ImageBase + layout.Camera; } }
        private ulong CameraSecondaryVtable { get { return ImageBase + layout.CameraSecondary; } }
        private ulong CameraTertiaryVtable { get { return ImageBase + layout.CameraTertiary; } }
        private ulong CarComponentVtable { get { return ImageBase + layout.CarComponent; } }
        private ulong StageVtable { get { return ImageBase + layout.Stage; } }
        private const int PrimaryTableBytes = 0xb0, SecondaryTableBytes = 0x80;
        private const int PrimaryStubOffset = 0x400, ProjectionStubOffset = 0x600, SecondaryStubOffset = 0x800;
        private const int ControlOffset = 0x1000, Slot0Offset = 0x2000, Slot1Offset = 0x2200, SequenceOffset = 0x100;
        private const int NativeSnapshotOffset = 0x3000, NativeSnapshotBytes = 0x1000;
        private readonly object sync = new object();
        private IntPtr reader, writer;
        private readonly ulong creationTime;
        private readonly string path;
        private readonly string sha256;
        private ulong component, owner, stage, stageImpl, source, nativeImpl, car;
        private ulong remoteBase, cloneVtable, cloneSecondaryVtable;
        private byte[] cameraTemplate;
        private bool enabled, disposed, originalExitProven, sceneBindingReleased;
        internal int MemoryReadAttempts { get; private set; }
        internal int MemoryWriteAttempts { get; private set; }
        private Pose pose, initialPose;
        private float speed = 0.5F;
        private int activeSlot;
        private ulong sequence;
        private string journalPath;
        private CameraJournal journal;

        public int Pid { get; private set; }
        public bool Enabled { get { lock (sync) return enabled; } }
        public string SceneName { get { return "车库"; } }
        public ulong SourceAddress { get { return source; } }
        public ulong OriginalVtable { get { return CameraVtable; } }
        public ulong CloneVtable { get { return cloneVtable; } }
        public ulong SecondaryVtable { get { return CameraSecondaryVtable; } }
        public ulong CloneSecondaryVtable { get { return cloneSecondaryVtable; } }
        public string JournalPath { get { return journalPath; } }
        internal bool OriginalProcessExited { get { lock (sync) return OriginalProcessExitedCore(); } }
        internal bool SceneBindingReleased { get { lock (sync) return sceneBindingReleased; } }
        internal bool OwnsLiveProcessHandle(IntPtr candidate)
        {
            lock (sync)
            {
                if (reader == IntPtr.Zero || candidate == IntPtr.Zero || creationTime == 0) return false;
                try
                {
                    return Native.WaitForSingleObject(reader, 0) == 0x102 && Native.GetProcessId(reader) == (uint)Pid &&
                        ReadCreationTime(reader) == creationTime && Native.GetProcessId(candidate) == (uint)Pid &&
                        ReadCreationTime(candidate) == creationTime;
                }
                catch { return false; }
            }
        }
        private bool OriginalProcessExitedCore()
        {
            if (originalExitProven) return true;
            // reader was opened with SYNCHRONIZE and remains bound to the
            // original kernel process object, even if Windows reuses its PID.
            if (reader == IntPtr.Zero || Native.WaitForSingleObject(reader, 0) != 0) return false;
            try
            {
                if (creationTime == 0 || Native.GetProcessId(reader) != (uint)Pid || ReadCreationTime(reader) != creationTime) return false;
            }
            catch { return false; }
            originalExitProven = true; return true;
        }
        internal bool OwnsExitedProcessHandle(IntPtr candidate)
        {
            lock (sync)
            {
                if (!OriginalProcessExitedCore() || candidate == IntPtr.Zero || creationTime == 0) return false;
                try { return Native.GetProcessId(candidate) == (uint)Pid && ReadCreationTime(candidate) == creationTime; }
                catch { return false; }
            }
        }
        internal void DisposeAfterExit()
        {
            lock (sync)
            {
                if (!OriginalProcessExitedCore()) throw new InvalidOperationException("尚未确认原游戏进程退出，已保留相机恢复记录。");
                DisposeAfterExitCore();
            }
        }
        private void DisposeAfterExitCore()
        {
            enabled = false;
            // Logging failure must not keep a dead process's handles/session
            // alive. No game read, write or remote allocation API is used.
            try { RecordState("process-exited"); } catch { }
            if (writer != IntPtr.Zero) Native.CloseHandle(writer);
            if (reader != IntPtr.Zero) Native.CloseHandle(reader);
            writer = reader = IntPtr.Zero; remoteBase = cloneVtable = cloneSecondaryVtable = 0;
            cameraTemplate = null; disposed = true;
        }
        public float Speed
        {
            get { lock (sync) return speed; }
            set { if (!Finite(value) || value < 0.05F || value > 30F) throw new ArgumentOutOfRangeException("value", "移动速度必须为 0.05–30 米/秒。"); lock (sync) speed = value; }
        }
        public float Fov
        {
            get { lock (sync) { ThrowDisposed(); ValidateBinding(); if (!enabled) ReadLivePose(); return pose.Fov; } }
            set
            {
                if (!Finite(value) || value < 1 || value > 150) throw new ArgumentOutOfRangeException("value", "FOV 必须为 1–150 度。");
                lock (sync) { RequireEnabled(); pose.Fov = value; PublishPose(); }
            }
        }
        public Pose CurrentPose
        {
            get { lock (sync) { ThrowDisposed(); ValidateBinding(); if (!enabled) ReadLivePose(); return pose; } }
        }

        private CameraController(Process process)
        {
            Pid = process.Id;
            reader = Native.OpenProcess(0x100410, false, Pid);
            Check(reader != IntPtr.Zero, "读取游戏进程");
            try { path = ReadProcessPath(reader); sha256 = ReadVerifiedSha256(path); creationTime = ReadCreationTime(reader); layout = GarageLayout.Detect(ImageBase, ReadU64); }
            catch { Native.CloseHandle(reader); reader = IntPtr.Zero; throw; }
        }

        public static CameraController Connect(int preferredPid)
        {
            if (IntPtr.Size != 8) throw new InvalidOperationException("请使用 64 位自由摄像机程序。");
            Process[] processes = preferredPid == 0 ? Process.GetProcessesByName("GT7") : new Process[] { Process.GetProcessById(preferredPid) };
            if (processes.Length != 1)
            {
                foreach (Process process in processes) process.Dispose();
                throw new InvalidOperationException(processes.Length == 0 ? "未找到正在运行的 GT7.exe。" : "检测到多个 GT7，请只保留一个游戏实例。");
            }
            CameraController controller = null;
            try
            {
                using (Process process = processes[0]) controller = new CameraController(process);
                List<Binding> bindings = controller.FindBindings(true);
                if (bindings.Count == 0) bindings = controller.FindBindings(false);
                if (bindings.Count != 1) throw new InvalidOperationException(bindings.Count == 0 ? "未找到当前车库摄像机。请进入车库三维展示后重新连接。" : "检测到多个车库场景，请重新进入车库后连接。");
                controller.Bind(bindings[0]); controller.ReadLivePose();
                return controller;
            }
            catch { if (controller != null) controller.Dispose(); throw; }
        }

        internal static CameraController ConnectBound(int pid, ulong garageComponent, ulong expectedSource)
        {
            if (IntPtr.Size != 8) throw new InvalidOperationException("请使用 64 位自由摄像机程序。");
            CameraController controller = null;
            try
            {
                using (Process process = Process.GetProcessById(pid)) controller = new CameraController(process);
                // The lighting backend already selected and verified this
                // active garage. Do not let another cached garage in memory
                // turn a same-PID reconnect into an ambiguous global scan.
                Binding binding = controller.ReadBinding(garageComponent);
                if (binding.Camera != expectedSource) throw new InvalidOperationException("连接过程中车库相机已切换，请重试。");
                controller.Bind(binding); controller.ReadLivePose();
                return controller;
            }
            catch { if (controller != null) controller.Dispose(); throw; }
        }

        public void Enable()
        {
            EnableCore(null);
        }

        public void Enable(float initialFov)
        {
            if (!Finite(initialFov) || initialFov < 1 || initialFov > 150) throw new ArgumentOutOfRangeException("initialFov", "FOV 必须为 1–150 度。");
            EnableCore(initialFov);
        }

        private void EnableCore(float? initialFov)
        {
            lock (sync)
            {
                ThrowDisposed(); if (enabled) return;
                ValidateBinding(); ReadLivePose();
                if (initialFov.HasValue) pose.Fov = initialFov.Value;
                initialPose = pose;
                if (ReadU64(source) != CameraVtable || ReadU64(source + 0x20) != CameraSecondaryVtable) throw new InvalidOperationException("车库摄像机已被其他工具接管，请先还原。");
                cameraTemplate = Read(source, 0x100);
                byte[] nativeSnapshot = ReadNativeSnapshot();
                EnsureWriter();
                IntPtr allocation = Native.VirtualAllocEx(writer, IntPtr.Zero, new UIntPtr(0x4000), 0x3000, 4);
                Check(allocation != IntPtr.Zero, "分配车库摄像机缓冲区");
                // Keep every allocation until GT7 exits; an in-flight getter can still hold an old slot.
                remoteBase = Address(allocation); cloneVtable = remoteBase + 0x110; cloneSecondaryVtable = remoteBase + 0x210;
                activeSlot = 0; sequence = 0;
                byte[] code = new byte[0x1000];
                Buffer.BlockCopy(Read(CameraVtable - 16, PrimaryTableBytes), 0, code, 0x100, PrimaryTableBytes);
                Buffer.BlockCopy(Read(CameraSecondaryVtable - 16, SecondaryTableBytes), 0, code, 0x200, SecondaryTableBytes);
                PutU64(code, 0x110 + 0x68, remoteBase + PrimaryStubOffset);
                PutU64(code, 0x210 + 0x10, remoteBase + ProjectionStubOffset);
                PutU64(code, 0x210 + 0x18, remoteBase + SecondaryStubOffset);
                AddCode(code, PrimaryStubOffset, BuildForwarder(remoteBase + ControlOffset, ImageBase + layout.View, 0));
                AddCode(code, ProjectionStubOffset, BuildForwarder(remoteBase + ControlOffset, ImageBase + layout.Projection, 0x20));
                AddCode(code, SecondaryStubOffset, BuildForwarder(remoteBase + ControlOffset, ImageBase + layout.SecondaryView, 0x20));
                Write(remoteBase, code);
                // The two native view getters consult only +D40 and +F10..F4F
                // through syntheticCamera+88. Freeze that private parent-frame
                // input; the real implementation and renderer keep updating.
                Write(remoteBase + NativeSnapshotOffset, nativeSnapshot);
                byte[] payload = PoseBytes(0);
                Write(remoteBase + Slot0Offset, payload); Write(remoteBase + Slot1Offset, payload);
                WriteU64(remoteBase + ControlOffset, remoteBase + Slot0Offset);
                uint old;
                Check(Native.VirtualProtectEx(writer, Pointer(remoteBase + NativeSnapshotOffset), new UIntPtr(NativeSnapshotBytes), 2, out old), "设置车库摄像机父矩阵快照页");
                Check(Native.VirtualProtectEx(writer, Pointer(remoteBase), new UIntPtr(0x1000), 0x20, out old), "设置车库摄像机代码页");
                Check(Native.FlushInstructionCache(writer, Pointer(remoteBase), new UIntPtr(0x1000)), "刷新车库摄像机代码缓存");
                string logs = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "logs"); Directory.CreateDirectory(logs);
                journalPath = Path.Combine(logs, "camera-" + Pid + "-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-ffff", CultureInfo.InvariantCulture) + ".xml");
                journal = new CameraJournal { Schema = 2, Kind = "GT7GarageCamera", Pid = Pid, Path = path, Sha256 = sha256, CreationTime = creationTime,
                    Source = source, OriginalVtable = CameraVtable, CloneVtable = cloneVtable, OriginalSecondaryVtable = CameraSecondaryVtable,
                    CloneSecondaryVtable = cloneSecondaryVtable, RemoteBase = remoteBase, NativeImpl = nativeImpl, State = "prepared" };
                SaveJournal();
                try
                {
                    ValidateBinding();
                    if (ReadU64(source) != CameraVtable || ReadU64(source + 0x20) != CameraSecondaryVtable) throw new InvalidOperationException("启用前摄像机归属已变化。");
                    // Mark the transaction active before either swap so a partial install is always recoverable.
                    enabled = true; journal.State = "installing"; SaveJournal();
                    WriteU64(source + 0x20, cloneSecondaryVtable);
                    WriteU64(source, cloneVtable);
                    if (ReadU64(source) != cloneVtable || ReadU64(source + 0x20) != cloneSecondaryVtable) throw new InvalidOperationException("车库摄像机接管校验失败。");
                    journal.State = "enabled"; SaveJournal();
                }
                catch
                {
                    if (enabled) Disable();
                    throw;
                }
            }
        }

        public void Disable()
        {
            lock (sync)
            {
                if (disposed || !enabled) return;
                if (OriginalProcessExitedCore()) { DisposeAfterExitCore(); return; }
                if (!IsAlive()) throw new InvalidOperationException("无法确认原游戏进程状态，已保留相机恢复记录。");
                EnsureWriter();
                // Each interface has independent ownership. Restoration does not require the old Stage chain.
                Exception secondaryError = null, primaryError = null;
                try { RestorePointer(source + 0x20, cloneSecondaryVtable, CameraSecondaryVtable); }
                catch (Exception error) { secondaryError = error; }
                try { RestorePointer(source, cloneVtable, CameraVtable); }
                catch (Exception error) { primaryError = error; }
                if (secondaryError != null || primaryError != null)
                {
                    journal.State = "recovery-required"; SaveJournal();
                    throw new InvalidOperationException("车库摄像机还原未完成，请保留窗口重试。", primaryError ?? secondaryError);
                }
                enabled = false; RecordState("restored-or-scene-released");
            }
        }

        private bool RestorePointer(ulong address, ulong ours, ulong original)
        {
            ulong current;
            if (!TryReadU64(address, out current))
            {
                // An address in a proved MEM_FREE region no longer contains
                // the installed interface. Committed-but-unreadable memory or
                // a failed query is uncertainty, never proof of destruction.
                if (OriginalAddressReleased(address, 8)) { sceneBindingReleased = true; return false; }
                throw new IOException("摄像机指针暂时不可读，已保留恢复记录供重试。");
            }
            if (current != ours) return false;
            WriteU64(address, original);
            if (ReadU64(address) != original) throw new InvalidOperationException("车库摄像机指针还原校验失败。");
            return true;
        }
        private bool OriginalAddressReleased(ulong address, ulong length)
        {
            if (reader == IntPtr.Zero || creationTime == 0 || address > UInt64.MaxValue - length) return false;
            try
            {
                if (Native.WaitForSingleObject(reader, 0) != 0x102 || Native.GetProcessId(reader) != (uint)Pid ||
                    ReadCreationTime(reader) != creationTime) return false;
                Native.MemoryInfo info;
                if (Native.VirtualQueryEx(reader, Pointer(address), out info,
                    new UIntPtr((uint)Marshal.SizeOf(typeof(Native.MemoryInfo)))) == UIntPtr.Zero || info.State != 0x10000)
                    return false;
                ulong start = Address(info.BaseAddress), size = info.RegionSize.ToUInt64();
                if (size == 0 || start > address || size > UInt64.MaxValue - start || address + length > start + size) return false;
                return Native.WaitForSingleObject(reader, 0) == 0x102 && Native.GetProcessId(reader) == (uint)Pid &&
                    ReadCreationTime(reader) == creationTime;
            }
            catch { return false; }
        }

        public void Translate(float forward, float right, float up)
        {
            if (!Finite(forward) || !Finite(right) || !Finite(up)) throw new ArgumentOutOfRangeException("forward");
            lock (sync)
            {
                RequireEnabled(); V3 direction = (pose.Target - pose.Eye).Normalized;
                V3 lateral = V3.Cross(direction, pose.Up).Normalized;
                V3 change = direction * forward + lateral * right + new V3(0, 1, 0) * up;
                Pose proposed = pose; proposed.Eye += change; proposed.Target += change; ValidatePose(proposed);
                pose = proposed; PublishPose();
            }
        }

        public void Rotate(float yawRadians, float pitchRadians)
        {
            if (!Finite(yawRadians) || !Finite(pitchRadians)) throw new ArgumentOutOfRangeException("yawRadians");
            lock (sync)
            {
                RequireEnabled(); V3 offset = pose.Target - pose.Eye; float distance = offset.Length;
                V3 direction = offset.Normalized, up = pose.Up.Normalized;
                direction = V3.RotateAxisAngle(direction, new V3(0, 1, 0), -yawRadians);
                up = V3.RotateAxisAngle(up, new V3(0, 1, 0), -yawRadians);
                V3 right = V3.Cross(direction, up).Normalized;
                float pitch = (float)Math.Asin(Math.Max(-1, Math.Min(1, direction.Y)));
                float desired = Math.Max(-1.553343F, Math.Min(1.553343F, pitch + pitchRadians));
                direction = V3.RotateAxisAngle(direction, right, desired - pitch).Normalized;
                up = V3.Cross(right, direction).Normalized;
                Pose proposed = pose; proposed.Target = proposed.Eye + direction * distance; proposed.Up = up; ValidatePose(proposed);
                pose = proposed; PublishPose();
            }
        }

        public void Recenter() { lock (sync) { RequireEnabled(); pose = initialPose; PublishPose(); } }
        public string Describe()
        {
            lock (sync)
            {
                ThrowDisposed(); ValidateBinding(); if (!enabled) ReadLivePose();
                return String.Format(CultureInfo.InvariantCulture, "X {0:0.00}   Y {1:0.00}   Z {2:0.00}\nFOV {3:0.0}°   速度 {4:0.00} 米/秒", pose.Eye.X, pose.Eye.Y, pose.Eye.Z, pose.Fov, speed);
            }
        }

        private void RequireEnabled() { ThrowDisposed(); if (!enabled) throw new InvalidOperationException("请先启用车库自由摄像机。"); ValidateBinding(); }
        private void ThrowDisposed() { if (disposed) throw new ObjectDisposedException("CameraController"); }
        private void ReadLivePose() { pose = ReadPose(source); }
        private Pose ReadPose(ulong camera)
        {
            byte[] bytes = Read(camera, 0x90);
            Pose result = new Pose { Eye = ReadV3(bytes, 0x38), Target = ReadV3(bytes, 0x44), Up = ReadV3(bytes, 0x50), Fov = BitConverter.ToSingle(bytes, 0x28) };
            ValidatePose(result); return result;
        }
        private static void ValidatePose(Pose value)
        {
            if (!ValidPosition(value.Eye) || !ValidPosition(value.Target) || !ValidPosition(value.Up) || !Finite(value.Fov) || value.Fov <= 0 || value.Fov > 179 ||
                (value.Target - value.Eye).Length < 0.00001F || value.Up.Length < 0.00001F || V3.Cross(value.Target - value.Eye, value.Up).Length < 0.000001F)
                throw new InvalidOperationException("车库摄像机姿态无效，场景可能正在切换。");
        }

        private void ValidateBinding()
        {
            if (!IsAlive()) throw new InvalidOperationException("GT7 已退出，请重新连接。");
            if (ReadU64(component) != CarComponentVtable || ReadU64(component + 8) != owner || ReadU64(component + 0x20) != car ||
                ReadU64(owner + 0x48) != stage || ReadU64(stage) != StageVtable || ReadU64(stage + 8) != stageImpl || ReadU64(stageImpl + 0x198) != source ||
                ReadU64(source + 0x88) != nativeImpl || ReadU64(source + 0x80) != CameraTertiaryVtable)
                throw new InvalidOperationException("车库场景或车辆已变化，请还原后重新连接。");
            if (ReadU64(source) != (enabled ? cloneVtable : CameraVtable) || ReadU64(source + 0x20) != (enabled ? cloneSecondaryVtable : CameraSecondaryVtable))
                throw new InvalidOperationException("摄像机归属已变化，请还原后重新连接。");
            // Retain the real implementation as part of the live binding even
            // though forwarded view getters use their private enable snapshot.
            Read(nativeImpl + 0xd40, 4); Read(nativeImpl + 0xf10, 64);
        }

        private byte[] ReadNativeSnapshot()
        {
            // Check the parent input twice so an update across a render-frame
            // boundary does not publish a partly replaced matrix. No native
            // getter follows pointers from this private copy or writes to it.
            for (int attempt = 0; attempt < 4; ++attempt)
            {
                byte[] snapshot = Read(nativeImpl, NativeSnapshotBytes);
                uint flags = BitConverter.ToUInt32(snapshot, 0xd40);
                if ((ReadU32(nativeImpl + 0xd40) & 6) != (flags & 6)) continue;
                if ((flags & 6) == 6)
                {
                    byte[] matrix = Read(nativeImpl + 0xf10, 64);
                    bool same = true;
                    for (int i = 0; i < matrix.Length; ++i)
                        if (matrix[i] != snapshot[0xf10 + i]) { same = false; break; }
                    if (!same) continue;
                    for (int i = 0; i < 16; ++i)
                        if (!Finite(BitConverter.ToSingle(matrix, i * 4)))
                            throw new InvalidOperationException("车库摄像机父矩阵无效，请等待转场结束后重试。");
                }
                return snapshot;
            }
            throw new InvalidOperationException("车库摄像机父矩阵正在变化，请稍后重试。");
        }

        private Binding ReadBinding(ulong candidate)
        {
            if (ReadU64(candidate) != CarComponentVtable) throw new InvalidOperationException("车库组件无效。");
            Binding result = new Binding(); result.Component = candidate; result.Owner = ReadU64(candidate + 8); result.Car = ReadU64(candidate + 0x20);
            result.Stage = ReadU64(result.Owner + 0x48);
            if (ReadU64(result.Stage) != StageVtable || result.Car == 0) throw new InvalidOperationException("当前车辆场景无效。");
            result.StageImpl = ReadU64(result.Stage + 8); result.Camera = ReadU64(result.StageImpl + 0x198);
            if (ReadU64(result.Camera) != CameraVtable || ReadU64(result.Camera + 0x20) != CameraSecondaryVtable || ReadU64(result.Camera + 0x80) != CameraTertiaryVtable) throw new InvalidOperationException("当前车库摄像机接口无效。");
            result.NativeImpl = ReadU64(result.Camera + 0x88); Read(result.NativeImpl + 0xd40, 4); Read(result.NativeImpl + 0xf10, 64); ReadPose(result.Camera);
            return result;
        }
        private void Bind(Binding value) { component = value.Component; owner = value.Owner; car = value.Car; stage = value.Stage; stageImpl = value.StageImpl; source = value.Camera; nativeImpl = value.NativeImpl; }
        private sealed class Binding { internal ulong Component, Owner, Car, Stage, StageImpl, Camera, NativeImpl; }

        private void PublishPose()
        {
            int next = 1 - activeSlot; ulong destination = remoteBase + (ulong)(next == 0 ? Slot0Offset : Slot1Offset); sequence += 2;
            WriteU64(destination + SequenceOffset, sequence - 1);
            Write(destination, PoseBytes(sequence - 1));
            WriteU64(destination + SequenceOffset, sequence);
            WriteU64(remoteBase + ControlOffset, destination); activeSlot = next;
        }
        private byte[] PoseBytes(ulong seq)
        {
            byte[] bytes = new byte[0x108]; Buffer.BlockCopy(cameraTemplate, 0, bytes, 0, 0x100);
            PutU64(bytes, 0x88, remoteBase + NativeSnapshotOffset);
            PutF32(bytes, 0x28, pose.Fov); PutV3(bytes, 0x38, pose.Eye); PutV3(bytes, 0x44, pose.Target); PutV3(bytes, 0x50, pose.Up); PutU64(bytes, SequenceOffset, seq); return bytes;
        }

        // Called by game threads in SysV ABI. Five saved registers align RSP before CALL.
        // The original native getter performs all look-at/projection maths on a synthetic camera.
        // A post-call sequence check detects any buffer reuse during the native computation.
        private static byte[] BuildForwarder(ulong control, ulong function, int thisOffset)
        {
            if (thisOffset != 0 && thisOffset != 0x20) throw new ArgumentOutOfRangeException("thisOffset");
            List<byte> bytes = new List<byte>();
            bytes.AddRange(new byte[] { 0x53, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57, 0x49, 0x89, 0xfc, 0x49, 0xbd });
            bytes.AddRange(BitConverter.GetBytes(control));
            int loop = bytes.Count;
            bytes.AddRange(new byte[] { 0x4d, 0x8b, 0x75, 0x00, 0x4d, 0x8b, 0xbe, 0x00, 0x01, 0x00, 0x00, 0x41, 0xf6, 0xc7, 0x01 });
            int oddJump = bytes.Count; bytes.AddRange(new byte[] { 0x0f, 0x85, 0, 0, 0, 0 });
            bytes.AddRange(new byte[] { 0x4c, 0x89, 0xe7, 0x4c, 0x89, 0xf6 });
            if (thisOffset != 0) bytes.AddRange(new byte[] { 0x48, 0x83, 0xc6, 0x20 });
            bytes.AddRange(new byte[] { 0x48, 0xb8 }); bytes.AddRange(BitConverter.GetBytes(function));
            bytes.AddRange(new byte[] { 0xff, 0xd0, 0x4d, 0x3b, 0xbe, 0x00, 0x01, 0x00, 0x00 });
            int changedJump = bytes.Count; bytes.AddRange(new byte[] { 0x0f, 0x85, 0, 0, 0, 0 });
            bytes.AddRange(new byte[] { 0x4c, 0x89, 0xe0, 0x41, 0x5f, 0x41, 0x5e, 0x41, 0x5d, 0x41, 0x5c, 0x5b, 0xc3 });
            byte[] result = bytes.ToArray();
            Buffer.BlockCopy(BitConverter.GetBytes(loop - oddJump - 6), 0, result, oddJump + 2, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(loop - changedJump - 6), 0, result, changedJump + 2, 4);
            return result;
        }
        private static void AddCode(byte[] page, int offset, byte[] code) { if (code.Length > 0x200) throw new InvalidOperationException("车库摄像机代码超出保留区域。"); Buffer.BlockCopy(code, 0, page, offset, code.Length); }

        private List<Binding> FindBindings(bool preferredRange)
        {
            List<Binding> hits = new List<Binding>(); byte[] needle = BitConverter.GetBytes(CarComponentVtable); ulong address = 0;
            while (address < 0x7ffffffeffffUL)
            {
                Native.MemoryInfo info;
                if (Native.VirtualQueryEx(reader, Pointer(address), out info, new UIntPtr((uint)Marshal.SizeOf(typeof(Native.MemoryInfo)))) == UIntPtr.Zero || info.RegionSize == UIntPtr.Zero) break;
                ulong start = Address(info.BaseAddress), length = info.RegionSize.ToUInt64(); address = start + length;
                bool preferred = start >= 0xe400000000UL && start < 0xe500000000UL;
                if (preferredRange != preferred || info.State != 0x1000 || info.Type != 0x40000 || (info.Protect & 0x100) != 0 || !Writable(info.Protect)) continue;
                for (ulong offset = 0; offset < length; offset += 0x400000)
                {
                    byte[] bytes = TryRead(start + offset, (int)Math.Min(0x400000UL, length - offset)); if (bytes == null) continue;
                    for (int i = 0; i + 8 <= bytes.Length; i += 8)
                    {
                        if (bytes[i] != needle[0] || bytes[i + 1] != needle[1] || BitConverter.ToUInt64(bytes, i) != CarComponentVtable) continue;
                        try
                        {
                            Binding binding = ReadBinding(start + offset + (ulong)i);
                            bool exists = false; foreach (Binding other in hits) if (other.Camera == binding.Camera) { exists = true; break; }
                            if (!exists) hits.Add(binding);
                        }
                        catch (Exception error) { if (!(error is Win32Exception) && !(error is InvalidOperationException)) throw; }
                    }
                }
            }
            return hits;
        }

        private void EnsureWriter()
        {
            if (writer != IntPtr.Zero) return;
            if (!IsAlive() || ReadCreationTime(reader) != creationTime) throw new InvalidOperationException("GT7 进程身份已变化。");
            writer = Native.OpenProcess(0x100438, false, Pid); Check(writer != IntPtr.Zero, "接管车库摄像机所需的进程访问");
            if (ReadCreationTime(writer) != creationTime || !String.Equals(ReadProcessPath(writer), path, StringComparison.OrdinalIgnoreCase)) { Native.CloseHandle(writer); writer = IntPtr.Zero; throw new InvalidOperationException("GT7 进程身份校验失败。"); }
        }
        private bool IsAlive() { return reader != IntPtr.Zero && Native.WaitForSingleObject(reader, 0) == 0x102; }
        private byte[] Read(ulong address, int length) { byte[] bytes = TryRead(address, length); if (bytes == null) throw new InvalidOperationException("车库摄像机内存不可读，场景可能已切换。"); return bytes; }
        private byte[] TryRead(ulong address, int length)
        {
            ++MemoryReadAttempts;
            if (address < 0x10000 || address > 0x7ffffffeffffUL - (ulong)length) return null;
            byte[] bytes = new byte[length]; UIntPtr count;
            if (!Native.ReadProcessMemory(reader, Pointer(address), bytes, new UIntPtr((uint)length), out count) || count.ToUInt64() != (ulong)length) return null; return bytes;
        }
        private ulong ReadU64(ulong address) { return BitConverter.ToUInt64(Read(address, 8), 0); }
        private uint ReadU32(ulong address) { return BitConverter.ToUInt32(Read(address, 4), 0); }
        private bool TryReadU64(ulong address, out ulong value) { byte[] bytes = TryRead(address, 8); value = bytes == null ? 0 : BitConverter.ToUInt64(bytes, 0); return bytes != null; }
        private void Write(ulong address, byte[] bytes)
        {
            ++MemoryWriteAttempts;
            UIntPtr count; Check(Native.WriteProcessMemory(writer, Pointer(address), bytes, new UIntPtr((uint)bytes.Length), out count) && count.ToUInt64() == (ulong)bytes.Length, "写入车库摄像机内存");
        }
        private void WriteU64(ulong address, ulong value) { if ((address & 7) != 0) throw new InvalidOperationException("摄像机指针对齐失败。"); Write(address, BitConverter.GetBytes(value)); }
        private void RecordState(string state) { if (journal != null) { journal.State = state; SaveJournal(); } }
        private void SaveJournal()
        {
            string temporary = journalPath + ".tmp"; XmlSerializer serializer = new XmlSerializer(typeof(CameraJournal));
            using (FileStream stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None)) { serializer.Serialize(stream, journal); stream.Flush(true); }
            if (File.Exists(journalPath)) File.Replace(temporary, journalPath, null); else File.Move(temporary, journalPath);
        }
        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                if (OriginalProcessExitedCore()) { DisposeAfterExitCore(); return; }
                Disable();
                if (writer != IntPtr.Zero) Native.CloseHandle(writer); if (reader != IntPtr.Zero) Native.CloseHandle(reader);
                writer = reader = IntPtr.Zero; disposed = true;
            }
        }

        public static string Recover(string journalFile)
        {
            CameraJournal record;
            using (FileStream stream = File.OpenRead(journalFile)) record = (CameraJournal)new XmlSerializer(typeof(CameraJournal)).Deserialize(stream);
            NormalizeGamePath(record.Path);
            if (record.Schema != 2 || record.Kind != "GT7GarageCamera" || !ValidSha256(record.Sha256) ||
                (!new GarageLayout(false).SameTables(ImageBase,record.OriginalVtable,record.OriginalSecondaryVtable) &&
                 !new GarageLayout(true).SameTables(ImageBase,record.OriginalVtable,record.OriginalSecondaryVtable)) || record.CloneVtable != record.RemoteBase + 0x110 ||
                record.CloneSecondaryVtable != record.RemoteBase + 0x210 || (record.Source & 7) != 0) throw new InvalidOperationException("车库恢复记录校验失败。");
            Process process; try { process = Process.GetProcessById(record.Pid); } catch (ArgumentException) { return "游戏已退出，无需恢复。"; }
            CameraController controller; using (process) controller = new CameraController(process);
            using (controller)
            {
                ValidateRecoveryIdentity(record, controller.path, controller.creationTime, controller.sha256);
                if (!controller.layout.SameTables(ImageBase,record.OriginalVtable,record.OriginalSecondaryVtable))
                    throw new InvalidOperationException("恢复记录与当前车库相机接口不一致。");
                bool primaryOwned = controller.IsPointer(record.Source, record.CloneVtable), secondaryOwned = controller.IsPointer(record.Source + 0x20, record.CloneSecondaryVtable);
                if (!primaryOwned && !secondaryOwned) return "车库摄像机已还原或场景已释放，未写入任何内存。";
                controller.source = record.Source; controller.remoteBase = record.RemoteBase; controller.cloneVtable = record.CloneVtable; controller.cloneSecondaryVtable = record.CloneSecondaryVtable;
                controller.journal = record; controller.journalPath = Path.GetFullPath(journalFile);
                controller.EnsureWriter();
                Exception firstError = null;
                // A damaged or replaced interface must not prevent recovery of the other one.
                // Leave enabled=false here: Dispose must not touch an interface whose table failed validation.
                if (secondaryOwned)
                {
                    try { controller.CheckClonedTable(record, false); controller.RestorePointer(record.Source + 0x20, record.CloneSecondaryVtable, controller.CameraSecondaryVtable); }
                    catch (Exception error) { firstError = error; }
                }
                if (primaryOwned)
                {
                    try { controller.CheckClonedTable(record, true); controller.RestorePointer(record.Source, record.CloneVtable, controller.CameraVtable); }
                    catch (Exception error) { if (firstError == null) firstError = error; }
                }
                controller.RecordState(firstError == null ? "restored-or-scene-released" : "recovery-required");
                if (firstError != null) throw new InvalidOperationException("已处理可独立还原的接口，其余接口仍需恢复。", firstError);
                return "已还原车库摄像机。";
            }
        }
        private bool IsPointer(ulong address, ulong expected) { ulong observed; return TryReadU64(address, out observed) && observed == expected; }
        private void CheckClonedTable(CameraJournal record, bool primary)
        {
            ulong original = primary ? CameraVtable : CameraSecondaryVtable, cloned = primary ? record.CloneVtable : record.CloneSecondaryVtable;
            int length = primary ? PrimaryTableBytes : SecondaryTableBytes; byte[] expected = Read(original - 16, length);
            if (primary) PutU64(expected, 16 + 0x68, record.RemoteBase + PrimaryStubOffset);
            else { PutU64(expected, 16 + 0x10, record.RemoteBase + ProjectionStubOffset); PutU64(expected, 16 + 0x18, record.RemoteBase + SecondaryStubOffset); }
            byte[] observed = Read(cloned - 16, length);
            for (int i = 0; i < expected.Length; i++) if (expected[i] != observed[i]) throw new InvalidOperationException("车库摄像机远程表已变化，拒绝覆盖。");
        }

        private static string ReadProcessPath(IntPtr handle)
        {
            StringBuilder text = new StringBuilder(32768); uint length = (uint)text.Capacity;
            Check(Native.QueryFullProcessImageName(handle, 0, text, ref length), "读取游戏路径"); return Path.GetFullPath(text.ToString());
        }
        internal static string NormalizeGamePath(string executable)
        {
            if (String.IsNullOrWhiteSpace(executable)) throw new InvalidOperationException("GT7 程序路径为空。");
            string root = Path.GetPathRoot(executable);
            if (!Path.IsPathRooted(executable) || String.IsNullOrEmpty(root) || root.Length <= 2)
                throw new InvalidOperationException("GT7 程序必须使用完整的绝对路径。");
            string normalized = Path.GetFullPath(executable);
            if (!String.Equals(Path.GetFileName(normalized), "GT7.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("目标程序不是 GT7.exe。");
            return normalized;
        }
        internal static void ValidateRecoveryIdentity(CameraJournal record, string actualPath, ulong actualCreationTime)
        { ValidateRecoveryIdentity(record, actualPath, actualCreationTime, ReadVerifiedSha256(actualPath)); }
        internal static void ValidateRecoveryIdentity(CameraJournal record, string actualPath, ulong actualCreationTime, string actualSha256)
        {
            if (record == null || record.CreationTime != actualCreationTime ||
                !String.Equals(NormalizeGamePath(record.Path), NormalizeGamePath(actualPath), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("此恢复记录不属于当前 GT7 进程，安装路径或进程创建时间不匹配。");
            if (!ValidSha256(record.Sha256) || !ValidSha256(actualSha256) ||
                !String.Equals(record.Sha256, actualSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("此恢复记录的 GT7.exe 文件身份不匹配，拒绝写入另一份或已改变的程序。");
        }
        internal static void VerifyBinary(string executable)
        { ReadVerifiedSha256(executable); }
        private static bool ValidSha256(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value) if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'))) return false;
            return true;
        }
        internal static string ReadVerifiedSha256(string executable)
        {
            executable = NormalizeGamePath(executable);
            using (FileStream stream = File.OpenRead(executable))
            using (BinaryReader binary = new BinaryReader(stream))
            {
                // No release-name/hash whitelist. Only a structurally valid
                // AMD64 PE32+ image can proceed to the existing live vtable,
                // function-slot, object-chain and ABI checks.
                if (stream.Length < 0x40 || binary.ReadUInt16() != 0x5A4D) throw InvalidExecutable();
                stream.Position = 0x3C; uint pe = binary.ReadUInt32();
                if (pe < 0x40 || pe > stream.Length - 24) throw InvalidExecutable();
                stream.Position = pe;
                if (binary.ReadUInt32() != 0x4550 || binary.ReadUInt16() != 0x8664) throw InvalidExecutable();
                ushort sections = binary.ReadUInt16(); stream.Position = pe + 20;
                ushort optionalBytes = binary.ReadUInt16(), characteristics = binary.ReadUInt16();
                long optional = pe + 24L, sectionTable = optional + optionalBytes, sectionEnd = sectionTable + sections * 40L;
                if (sections == 0 || sections > 96 || optionalBytes < 112 || (characteristics & 2) == 0 ||
                    sectionEnd > stream.Length) throw InvalidExecutable();
                stream.Position = optional; if (binary.ReadUInt16() != 0x20B) throw InvalidExecutable();
                stream.Position = optional + 16; uint entry = binary.ReadUInt32();
                stream.Position = optional + 56; uint imageBytes = binary.ReadUInt32(), headerBytes = binary.ReadUInt32();
                if (imageBytes == 0 || entry >= imageBytes || headerBytes < sectionEnd || headerBytes > stream.Length || headerBytes > imageBytes)
                    throw InvalidExecutable();
                for (int i = 0; i < sections; ++i)
                {
                    stream.Position = sectionTable + i * 40L + 8;
                    uint virtualBytes = binary.ReadUInt32(), virtualAddress = binary.ReadUInt32(), rawBytes = binary.ReadUInt32(), raw = binary.ReadUInt32();
                    ulong mappedBytes = Math.Max((ulong)virtualBytes, (ulong)rawBytes);
                    if (virtualAddress > imageBytes || mappedBytes > (ulong)imageBytes - virtualAddress ||
                        (rawBytes != 0 && (raw < headerBytes || raw > stream.Length || rawBytes > stream.Length - raw))) throw InvalidExecutable();
                }
                stream.Position = 0;
                using (SHA256 algorithm = SHA256.Create())
                    return BitConverter.ToString(algorithm.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            }
        }
        private static InvalidOperationException InvalidExecutable()
        { return new InvalidOperationException("GT7.exe 不是有效的64位 AMD64 PE32+ 程序，已拒绝连接。"); }
        private static ulong ReadCreationTime(IntPtr handle)
        {
            Native.FileTime created, exited, kernel, user; Check(Native.GetProcessTimes(handle, out created, out exited, out kernel, out user), "读取进程创建时间"); return ((ulong)created.High << 32) | created.Low;
        }
        private static bool Writable(uint protection) { uint value = protection & 0xff; return value == 4 || value == 8 || value == 0x40 || value == 0x80; }
        private static void Check(bool condition, string operation) { if (!condition) throw new Win32Exception(Marshal.GetLastWin32Error(), operation); }
        private static IntPtr Pointer(ulong value) { return new IntPtr(unchecked((long)value)); }
        private static ulong Address(IntPtr value) { return unchecked((ulong)value.ToInt64()); }
        private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        private static bool ValidPosition(V3 value) { return Finite(value.X) && Finite(value.Y) && Finite(value.Z) && Math.Abs(value.X) < 1000000 && Math.Abs(value.Y) < 1000000 && Math.Abs(value.Z) < 1000000; }
        private static V3 ReadV3(byte[] bytes, int offset) { return new V3(BitConverter.ToSingle(bytes, offset), BitConverter.ToSingle(bytes, offset + 4), BitConverter.ToSingle(bytes, offset + 8)); }
        private static void PutV3(byte[] bytes, int offset, V3 value) { PutF32(bytes, offset, value.X); PutF32(bytes, offset + 4, value.Y); PutF32(bytes, offset + 8, value.Z); }
        private static void PutF32(byte[] bytes, int offset, float value) { Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, offset, 4); }
        private static void PutU64(byte[] bytes, int offset, ulong value) { Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, offset, 8); }

        public sealed class CameraJournal
        {
            public int Schema; public string Kind; public int Pid; public string Path, Sha256; public ulong CreationTime;
            public ulong Source, OriginalVtable, CloneVtable, OriginalSecondaryVtable, CloneSecondaryVtable, RemoteBase, NativeImpl; public string State;
        }
        private static class Native
        {
            [StructLayout(LayoutKind.Sequential)] internal struct MemoryInfo { internal IntPtr BaseAddress, AllocationBase; internal uint AllocationProtect; internal ushort PartitionId; internal UIntPtr RegionSize; internal uint State, Protect, Type; }
            [StructLayout(LayoutKind.Sequential)] internal struct FileTime { internal uint Low, High; }
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint GetProcessId(IntPtr handle);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool CloseHandle(IntPtr handle);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool ReadProcessMemory(IntPtr handle, IntPtr address, byte[] buffer, UIntPtr length, out UIntPtr read);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool WriteProcessMemory(IntPtr handle, IntPtr address, byte[] buffer, UIntPtr length, out UIntPtr written);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr VirtualAllocEx(IntPtr handle, IntPtr address, UIntPtr length, uint allocationType, uint protection);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool VirtualProtectEx(IntPtr handle, IntPtr address, UIntPtr length, uint protection, out uint oldProtection);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool FlushInstructionCache(IntPtr handle, IntPtr address, UIntPtr length);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern UIntPtr VirtualQueryEx(IntPtr handle, IntPtr address, out MemoryInfo info, UIntPtr length);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
            [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)] internal static extern bool QueryFullProcessImageName(IntPtr handle, uint flags, StringBuilder path, ref uint length);
            [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool GetProcessTimes(IntPtr handle, out FileTime creation, out FileTime exit, out FileTime kernel, out FileTime user);
        }
    }
}
