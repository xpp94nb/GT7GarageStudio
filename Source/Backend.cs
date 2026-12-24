using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace GT7GarageStudio
{
    internal static class Native
    {
        [StructLayout(LayoutKind.Explicit, Size = 48)]
        internal struct MemoryInfo
        {
            [FieldOffset(0)] public ulong BaseAddress;
            [FieldOffset(8)] public ulong AllocationBase;
            [FieldOffset(16)] public uint AllocationProtect;
            [FieldOffset(24)] public ulong RegionSize;
            [FieldOffset(32)] public uint State;
            [FieldOffset(36)] public uint Protect;
            [FieldOffset(40)] public uint Type;
        }
        [StructLayout(LayoutKind.Sequential)] internal struct Point { public int X, Y; }
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr OpenProcess(uint rights, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool ReadProcessMemory(SafeFileHandle handle, IntPtr address, byte[] buffer, UIntPtr count, out UIntPtr read);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool WriteProcessMemory(SafeFileHandle handle, IntPtr address, byte[] buffer, UIntPtr count, out UIntPtr written);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern UIntPtr VirtualQueryEx(SafeFileHandle handle, IntPtr address, out MemoryInfo info, UIntPtr size);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] internal static extern bool GetCursorPos(out Point point);
    }

    internal struct Vec3
    {
        internal float X, Y, Z;
        internal Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
        internal float Length { get { return (float)Math.Sqrt(X * X + Y * Y + Z * Z); } }
        internal Vec3 Normalized { get { float n = Length; return n > .00001f ? this / n : new Vec3(0, 0, -1); } }
        public static Vec3 operator +(Vec3 a, Vec3 b) { return new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static Vec3 operator -(Vec3 a, Vec3 b) { return new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static Vec3 operator *(Vec3 a, float s) { return new Vec3(a.X * s, a.Y * s, a.Z * s); }
        public static Vec3 operator /(Vec3 a, float s) { return a * (1f / s); }
        internal static float Dot(Vec3 a, Vec3 b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        internal static Vec3 Cross(Vec3 a, Vec3 b) { return new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X); }
        internal static Vec3 Rotate(Vec3 vector, Vec3 axis, float angle)
        {
            axis = axis.Normalized;
            float c = (float)Math.Cos(angle), s = (float)Math.Sin(angle);
            return vector * c + Cross(axis, vector) * s + axis * (Dot(axis, vector) * (1 - c));
        }
        internal bool Sane { get { return Finite(X) && Finite(Y) && Finite(Z) && Length < 100000; } }
        internal static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
    }

    internal struct CameraPose { internal Vec3 Position, Target, Up; internal float Fov; }
    internal sealed class Bindings
    {
        internal ulong Component, Owner, Stage, Impl, Camera, Car, State, Render, Parameters, Exposure;
    }
    internal sealed class Features
    {
        public bool exposure = true;
        public bool freecam = false;
        public bool headlamps = false;
        public bool taillamps = false;
        public bool turn_signals = false;
        public bool front_fog = false;
        public bool rear_fog = false;
        public bool brake_lights = false;
        public bool reverse_lights = false;
        public bool flash_lights = false;
        public bool special_lights = false;
        public bool ranking_lights = false;
        public bool light_scale = false;
        public bool active_aero = false;
        public string freecam_note = "自由相机由集成会话的专用 CameraController 管理。";
        public string lights_note = "车灯接口尚待画面验证，当前不启用。";
        internal static Features Load(string folder)
        {
            string path = Path.Combine(folder, "validated-features.json");
            if (!File.Exists(path)) {
                using(Stream defaults=typeof(Features).Assembly.GetManifestResourceStream("validated-features.json")) {
                    if(defaults==null) return new Features();
                    using(StreamReader reader=new StreamReader(defaults))
                        return new JavaScriptSerializer().Deserialize<Features>(reader.ReadToEnd());
                }
            }
            return new JavaScriptSerializer().Deserialize<Features>(File.ReadAllText(path));
        }
    }

    internal sealed class ProcessMemory : IDisposable
    {
        internal readonly int Pid;
        internal readonly ulong Base;
        internal readonly string ImagePath;
        internal readonly string ActualHash;
        internal readonly GT7Freecam.GarageLayout Layout;
        internal int WriteCount { get; private set; }
        internal int ReadAttempts { get; private set; }
        internal int WriteAttempts { get; private set; }
        private readonly SafeFileHandle handle;
        internal ProcessMemory(int pid, CancellationToken token)
        {
            Pid = pid;
            using (Process process = Process.GetProcessById(pid))
            {
                ImagePath = process.MainModule.FileName;
                if (!String.Equals(Path.GetFileName(ImagePath), "GT7.exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("拒绝连接：目标进程不是 GT7.exe。");
                Base = unchecked((ulong)process.MainModule.BaseAddress.ToInt64());
            }
            token.ThrowIfCancellationRequested();
            // File identity is retained for the cache/recovery record, not a
            // version allowlist. Native interface and active-scene validation
            // below must still succeed before this session can control them.
            ActualHash = GT7Freecam.CameraController.ReadVerifiedSha256(ImagePath);
            token.ThrowIfCancellationRequested();
            IntPtr native = Native.OpenProcess(0x438, false, pid);
            if (native == IntPtr.Zero) throw new InvalidOperationException("无法打开 GT7 进程（错误 " + Marshal.GetLastWin32Error() + "）。");
            handle = new SafeFileHandle(native, true);
            try
            {
                Layout=GT7Freecam.GarageLayout.Detect(Base,U64);
                // Compare this executable with its loaded exposure entry.
                // This is an image-consistency check, not a version allowlist
                // or a claim that every newer native ABI has been verified.
                byte[] disk = new byte[48];
                using (FileStream file = File.OpenRead(ImagePath)) { file.Position = (long)Layout.ExposureEntry; if (file.Read(disk, 0, disk.Length) != disk.Length) throw new IOException("当前 GT7 曝光接口数据不完整。"); }
                if (!Read(Base + Layout.ExposureEntry, 48).SequenceEqual(disk)) throw new InvalidOperationException("GT7 内存中的曝光接口签名不匹配。");
            }
            catch { Dispose(); throw; }
        }
        internal byte[] Read(ulong address, int size)
        {
            ++ReadAttempts;
            byte[] data = new byte[size]; UIntPtr read;
            if (!Native.ReadProcessMemory(handle, new IntPtr(unchecked((long)address)), data, (UIntPtr)size, out read) || read.ToUInt64() != (ulong)size)
                throw new IOException("读取游戏状态失败，场景可能已改变。");
            return data;
        }
        internal int TryRead(ulong address, byte[] buffer, int size)
        {
            ++ReadAttempts;
            UIntPtr read;
            Native.ReadProcessMemory(handle, new IntPtr(unchecked((long)address)), buffer, (UIntPtr)size, out read);
            return (int)Math.Min((ulong)size, read.ToUInt64());
        }
        internal ulong U64(ulong address) { return BitConverter.ToUInt64(Read(address, 8), 0); }
        internal uint U32(ulong address) { return BitConverter.ToUInt32(Read(address, 4), 0); }
        internal byte U8(ulong address) { return Read(address, 1)[0]; }
        internal float F32(ulong address) { return BitConverter.ToSingle(Read(address, 4), 0); }
        internal Vec3 V3(ulong address)
        {
            byte[] data = Read(address, 12);
            return new Vec3(BitConverter.ToSingle(data, 0), BitConverter.ToSingle(data, 4), BitConverter.ToSingle(data, 8));
        }
        internal void Write(ulong address, byte[] bytes)
        {
            ++WriteAttempts;
            UIntPtr written;
            if (!Native.WriteProcessMemory(handle, new IntPtr(unchecked((long)address)), bytes, (UIntPtr)bytes.Length, out written) || written.ToUInt64() != (ulong)bytes.Length)
                throw new IOException("写入游戏状态失败，控制已停止。");
            ++WriteCount;
        }
        internal bool Query(ulong address, out Native.MemoryInfo info)
        { return Native.VirtualQueryEx(handle, new IntPtr(unchecked((long)address)), out info, (UIntPtr)48).ToUInt64() != 0; }
        internal bool OriginalExitMatches(GT7Freecam.CameraController camera)
        {
            if (camera == null || camera.Pid != Pid || handle == null || handle.IsInvalid || handle.IsClosed) return false;
            bool retained = false;
            try
            {
                handle.DangerousAddRef(ref retained);
                // This handle has no SYNCHRONIZE access. The camera's original
                // process handle supplies the exit signal; PID and creation
                // time of this ORIGINAL handle must match that exact process.
                return camera.OwnsExitedProcessHandle(handle.DangerousGetHandle());
            }
            catch (ObjectDisposedException) { return false; }
            finally { if (retained) handle.DangerousRelease(); }
        }
        internal bool OriginalAddressReleased(ulong address, int length, GT7Freecam.CameraController camera)
        {
            if (camera == null || length <= 0 || address > UInt64.MaxValue - (ulong)length ||
                handle == null || handle.IsInvalid || handle.IsClosed) return false;
            bool retained = false;
            try
            {
                handle.DangerousAddRef(ref retained);
                if (!camera.OwnsLiveProcessHandle(handle.DangerousGetHandle())) return false;
                Native.MemoryInfo info;
                if (!Query(address, out info) || info.State != 0x10000 || info.RegionSize == 0 ||
                    info.BaseAddress > address || info.RegionSize > UInt64.MaxValue - info.BaseAddress ||
                    address + (ulong)length > info.BaseAddress + info.RegionSize) return false;
                return camera.OwnsLiveProcessHandle(handle.DangerousGetHandle());
            }
            catch { return false; }
            finally { if (retained) handle.DangerousRelease(); }
        }
        public void Dispose() { if (handle != null) handle.Dispose(); }
    }

    internal sealed class CameraTimelineToken
    {
        internal ulong Scheduler, Array, Entry, Accessor, Handler, Target, Name;
        internal ushort Count, Sequence;
    }
    internal sealed class CarYawToken
    {
        internal ulong Component, Entity, Stage, StageImpl, Posture, Impl;
    }
    internal sealed class Mutation
    {
        internal string Scope, Kind;
        internal ulong Address;
        internal uint Mask, OriginalBits;
        internal byte[] OriginalBytes;
        internal CameraTimelineToken TimelineOwner;
        internal CarYawToken YawOwner;
    }

    // A cached car/Stage chain can outlive the page that displayed it. This
    // token additionally follows the native Stage-to-SceneFace backlinks and
    // requires that face to remain in the active, visible MENU root tree.
    internal sealed class GarageInactiveException : InvalidOperationException
    { internal GarageInactiveException() : base("车库三维展示已不在当前活动页面，请返回车库后重新连接。") { } }
    internal sealed class GaragePresence
    {
        private ulong faceImpl, face, stageManager, root, context, update, manager, project, faceId, rootId;
        private string scenePath;
        private static bool Pointer(ulong value)
        { return value >= 0x10000 && value <= 0x7FFFFFFEFFFFUL && (value & 7) == 0; }
        private static void Require(bool condition)
        { if (!condition) throw new InvalidOperationException("车库三维展示已不在当前活动页面，请返回车库后重新连接。"); }
        private static void RequireActive(bool condition) { if (!condition) throw new GarageInactiveException(); }
        private static ulong P(ProcessMemory memory, ulong address)
        { ulong value = memory.U64(address); Require(Pointer(value)); return value; }
        private static bool WidgetType(ulong relative)
        {
            switch (relative)
            {
                case 0x5346ED8: case 0x5347F58: case 0x534A2D0: case 0x53509B0:
                case 0x5378788: case 0x536B898: case 0x536CE78: case 0x53519E0:
                case 0x5385288: case 0x53751F0: case 0x537A3C8: case 0x53533C8:
                case 0x512B468: return true;
                default: return false;
            }
        }
        internal static GaragePresence Capture(ProcessMemory memory, Bindings binding)
        {
            GaragePresence result = new GaragePresence();
            byte[] path = memory.Read(binding.Impl + 0xC70, 32);
            ulong text = BitConverter.ToUInt64(path, 0);
            long length = BitConverter.ToInt64(path, 16), capacity = BitConverter.ToInt64(path, 24);
            RequireActive(text >= 0x10000 && text <= 0x7FFFFFFEFFFFUL && length >= 24 && length <= 100 && capacity >= length);
            result.scenePath = Encoding.ASCII.GetString(memory.Read(text, (int)length));
            RequireActive(result.scenePath.StartsWith("/stage/Menu/Home_Garage_", StringComparison.OrdinalIgnoreCase) &&
                result.scenePath.EndsWith(".evs", StringComparison.OrdinalIgnoreCase) && result.scenePath.IndexOf('\0') < 0);

            // BBCFA0 writes StageImpl+CD8 = SceneFaceImpl+28. 20A5DE4 writes
            // StageImpl+FF0 = its StageManager. Neither link is inferred by name.
            ulong input = P(memory, binding.Impl + 0xCD8);
            Require(input >= 0x10028);
            result.faceImpl = input - 0x28;
            Require(memory.U64(result.faceImpl) == memory.Base + memory.Layout.FaceImpl);
            result.stageManager = P(memory, binding.Impl + 0xFF0);
            Require(memory.U64(result.stageManager) == memory.Base + memory.Layout.StageManager && memory.U64(result.faceImpl + 0x10) == result.stageManager);
            RequireActive(memory.U8(result.stageManager + 0xC31) != 0);
            result.face = P(memory, result.faceImpl + 0x288);
            result.root = P(memory, result.faceImpl + 0x280);
            Require(memory.U64(result.face) == memory.Base + memory.Layout.SceneFace &&
                memory.U64(result.face + memory.Layout.SceneLink) == result.faceImpl && memory.U64(result.root) == memory.Base + memory.Layout.RootWindow);
            result.faceId = memory.U64(result.face + 0x20); result.rootId = memory.U64(result.root + 0x20);
            result.project = P(memory, result.face + (ulong)memory.Layout.WidgetProject);
            result.context = P(memory, result.face + (ulong)memory.Layout.WidgetContext);
            Require(memory.U64(result.context) == memory.Base + memory.Layout.RenderContext);
            RequireActive(memory.U8(result.context + 0x366) != 0);
            result.update = P(memory, result.context + 0x20);
            result.manager = P(memory, memory.Base + memory.Layout.MenuInstance);
            Require(memory.U64(result.manager) == memory.Base + memory.Layout.MenuManager &&
                memory.U64(result.manager + 0xA8) == result.update && memory.U64(result.update) == memory.Base + memory.Layout.MenuUpdate &&
                memory.U64(result.update + 0x20) == result.manager);
            uint count = memory.U32(result.update + 0x6D8), index = memory.U32(result.context + 0x50);
            Require(count >= 1 && count <= 6 && index < count && memory.U64(result.update + 0x6A8 + index * 8) == result.context);
            ulong begin = memory.U64(result.context + 0x200), end = memory.U64(result.context + 0x208);
            Require(end >= begin && (end - begin) % 8 == 0 && end - begin <= 512 && (begin == end || Pointer(begin)));
            bool active = false;
            for (ulong at = begin; at < end; at += 8) if (memory.U64(at) == result.root) active = true;
            RequireActive(active);

            // StageManager's native stage-entry vector has 0x48-byte records
            // (20A5D66..5DB3). Verify this exact bound Stage is still owned.
            ulong stages = P(memory, result.stageManager + 0x238);
            begin = memory.U64(stages + 0x10); end = memory.U64(stages + 0x18);
            Require(end >= begin && (end - begin) % 0x48 == 0 && end - begin <= 128 * 0x48 && (begin == end || Pointer(begin)));
            int matches = 0;
            for (ulong at = begin; at < end; at += 0x48)
                if (memory.U64(at) == binding.Stage) ++matches;
            Require(matches <= 1 && memory.U64(binding.Stage) == memory.Base + memory.Layout.Stage && memory.U64(binding.Stage + 8) == binding.Impl);
            RequireActive(matches == 1);

            HashSet<ulong> seen = new HashSet<ulong>();
            ulong widget = result.face;
            while (true)
            {
                Require(Pointer(widget) && seen.Count < 128 && seen.Add(widget));
                ulong table = memory.U64(widget);
                Require(table >= memory.Base && WidgetType(memory.Layout.WidgetId(table - memory.Base)) &&
                    memory.U64(widget + (ulong)memory.Layout.WidgetContext) == result.context && memory.U64(widget + (ulong)memory.Layout.WidgetProject) == result.project);
                RequireActive((memory.U32(widget + memory.Layout.VisibilityFlags) & 0x40000000) != 0);
                ulong parent = memory.U64(widget + (ulong)memory.Layout.WidgetParent);
                if (parent == 0) { Require(!memory.Layout.Is20 && widget == result.root); break; }
                Require(Pointer(parent));
                ulong list = P(memory, widget + (ulong)memory.Layout.WidgetList);
                Require(memory.U64(parent + (ulong)memory.Layout.WidgetChildren) == list && memory.U64(list) == memory.Base + memory.Layout.ChildList && memory.U64(list + 8) == parent);
                ulong previous = memory.U64(widget + (ulong)memory.Layout.WidgetPrevious), next = memory.U64(widget + (ulong)memory.Layout.WidgetNext);
                Require(previous == 0 ? memory.U64(list + 0x10) == widget : Pointer(previous) && memory.U64(previous + (ulong)memory.Layout.WidgetNext) == widget);
                Require(next == 0 ? memory.U64(list + 0x18) == widget : Pointer(next) && memory.U64(next + (ulong)memory.Layout.WidgetPrevious) == widget);
                // 2.0 links an active root into the owning project. The
                // project is not itself a visible widget in this context.
                if (widget == result.root && memory.Layout.Is20)
                {
                    Require(parent == result.project && memory.U64(parent) == memory.Base + GT7Freecam.GarageLayout.Project20);
                    break;
                }
                widget = parent;
            }
            Require(memory.U64(memory.Base + memory.Layout.MenuInstance) == result.manager && memory.U64(result.manager + 0xA8) == result.update &&
                memory.U64(binding.Impl + 0xCD8) == result.faceImpl + 0x28 && memory.U64(binding.Impl + 0xFF0) == result.stageManager &&
                memory.U64(result.face + 0x20) == result.faceId && memory.U64(result.root + 0x20) == result.rootId);
            return result;
        }
        internal static bool TryCapture(ProcessMemory memory, Bindings binding, out GaragePresence result, out bool activityKnown)
        {
            try { result = Capture(memory, binding); activityKnown = true; return true; }
            catch (GarageInactiveException) { result = null; activityKnown = true; return false; }
            // The optional layout extension has not been live-verified for
            // every garage. An unrecognized layout must not make the original
            // independently verified car/camera interface unusable.
            catch (InvalidOperationException) { result = null; activityKnown = false; return true; }
            catch (IOException) { result = null; activityKnown = false; return false; }
        }
        internal bool IsCurrent(ProcessMemory memory, Bindings binding)
        {
            try
            {
                GaragePresence current = Capture(memory, binding);
                return current.faceImpl == faceImpl && current.face == face && current.stageManager == stageManager &&
                    current.root == root && current.context == context && current.update == update && current.manager == manager &&
                    current.project == project && current.faceId == faceId && current.rootId == rootId && current.scenePath == scenePath;
            }
            catch (InvalidOperationException) { return false; }
            // A failed read is not evidence that the previous objects died.
        }
        internal bool SameInstanceStillPresent(ProcessMemory memory)
        {
            // Restoration ignores page visibility, active-root membership and
            // readiness. Only an explicit replacement of the captured object
            // instance makes its old scene mutations obsolete. RPM failures
            // propagate so they cannot be mistaken for a replaced instance.
            return memory.U64(face) == memory.Base + memory.Layout.SceneFace && memory.U64(face + 0x20) == faceId &&
                memory.U64(root) == memory.Base + memory.Layout.RootWindow && memory.U64(root + 0x20) == rootId;
        }
    }

    internal sealed class GameBackend : IDisposable
    {
        internal readonly ProcessMemory Memory;
        internal readonly Bindings Binding;
        internal readonly Features Feature;
        private readonly List<Mutation> changes = new List<Mutation>();
        // Non-owning reference. StudioSession alone manages the camera lifecycle.
        private GT7Freecam.CameraController cameraOwner;
        private GaragePresence garagePresence;
        private long aeroRestoreEpoch;
        internal long AeroRestoreEpoch { get { return Interlocked.Read(ref aeroRestoreEpoch); } }
        private bool garageActivityKnown = true, garageInactive;
        internal bool GarageActivityKnown { get { return garageActivityKnown; } }
        private bool disposed, releasedAfterExit;
        internal bool HasPendingChanges { get { return changes.Count != 0; } }
        internal bool HasPendingScope(string scope) { return changes.Exists(delegate(Mutation change) { return change.Scope == scope; }); }
        private GameBackend(ProcessMemory memory, Bindings binding, Features features) { Memory = memory; Binding = binding; Feature = features; }

        internal static GameBackend Connect(int pid, string folder, IProgress<string> progress, CancellationToken token)
        {
            progress.Report("正在核对游戏接口（只读）…");
            ProcessMemory memory = new ProcessMemory(pid, token);
            try
            {
                Features features = Features.Load(folder) ?? new Features();
                List<ulong> candidates = new List<ulong>();
                string cache = Path.Combine(folder, "garage-cache.json");
                if (File.Exists(cache))
                {
                    try
                    {
                        Dictionary<string, object> data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(cache));
                        if (data.ContainsKey("component") && data.ContainsKey("game_sha256") &&
                            String.Equals(Convert.ToString(data["game_sha256"]),memory.ActualHash,StringComparison.OrdinalIgnoreCase)) candidates.Add(ParseAddress(Convert.ToString(data["component"])));
                    }
                    catch { }
                }
                if(!memory.Layout.Is20) { candidates.Add(0xE419D8F6A0UL); candidates.Add(0x17216F6A0UL); }
                Bindings binding = null; GaragePresence presence = null; bool activityKnown = false;
                foreach (ulong candidate in candidates.Distinct())
                {
                    token.ThrowIfCancellationRequested();
                    if (TryBind(memory, candidate, out binding) && GaragePresence.TryCapture(memory, binding, out presence, out activityKnown)) break;
                    binding = null;
                }
                if (binding == null) binding = Scan(memory, progress, token, out presence, out activityKnown);
                token.ThrowIfCancellationRequested();
                try
                {
                    File.WriteAllText(cache, new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                        {"component", "0x" + binding.Component.ToString("X")}, {"game_sha256", memory.ActualHash}, {"last_pid", pid}}));
                }
                catch { }
                GameBackend backend = new GameBackend(memory, binding, features);
                backend.garagePresence = presence; backend.garageActivityKnown = activityKnown;
                if (!activityKnown) progress.Report("当前车库接口已验证；活动页面识别暂未确认，自动离开检测可能受限。");
                return backend;
            }
            catch { memory.Dispose(); throw; }
        }
        private static ulong ParseAddress(string value)
        { return UInt64.Parse(value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value.Substring(2) : value, NumberStyles.HexNumber); }
        private static bool TryBind(ProcessMemory memory, ulong component, out Bindings result, ulong expectedCameraVtable = 0)
        {
            result = null;
            try
            {
                if (memory.U64(component) != memory.Base + memory.Layout.CarComponent) return false;
                Bindings b = new Bindings(); b.Component = component; b.Owner = memory.U64(component + 8);
                b.Stage = memory.U64(b.Owner + 0x48);
                if (memory.U64(b.Stage) != memory.Base + memory.Layout.Stage) return false;
                b.Impl = memory.U64(b.Stage + 8); b.Camera = memory.U64(b.Impl + 0x198);
                if (memory.U64(b.Camera) != (expectedCameraVtable == 0 ? memory.Base + memory.Layout.Camera : expectedCameraVtable)) return false;
                b.Car = memory.U64(component + 0x20); b.State = memory.U64(b.Car + 0x2228);
                if (b.State == 0 || ((memory.U32(b.State + 0x1258) & 0x1C000) >> 14) > 4) return false;
                b.Render = memory.U64(b.Car + 0x60); b.Parameters = memory.U64(b.Render + 0x138);
                float scale = memory.F32(b.Parameters + memory.Layout.LampScale);
                float fov = memory.F32(b.Camera + 0x28);
                Vec3 p = memory.V3(b.Camera + 0x38), t = memory.V3(b.Camera + 0x44), up = memory.V3(b.Camera + 0x50);
                if (!Vec3.Finite(fov) || fov <= .1f || fov >= 179.8f || !p.Sane || !t.Sane || !up.Sane || up.Length <= .0001f || (t - p).Length < .0001f || !Vec3.Finite(scale) || scale < 0 || scale > 100) return false;
                ulong settings = memory.U64(memory.Base + memory.Layout.ExposureSettings); b.Exposure = settings + 0x10C;
                float exposure = memory.F32(b.Exposure);
                if (settings == 0 || !Vec3.Finite(exposure) || exposure < -20 || exposure > 20) return false;
                result = b; return true;
            }
            catch { return false; }
        }
        private static unsafe Bindings Scan(ProcessMemory memory, IProgress<string> progress, CancellationToken token,
            out GaragePresence presence, out bool activityKnown)
        {
            presence = null; activityKnown = false;
            const int chunk = 8 * 1024 * 1024;
            byte[] buffer = new byte[chunk]; ulong cursor = 0, scanned = 0, needle = memory.Base + memory.Layout.CarComponent;
            Stopwatch report = Stopwatch.StartNew();
            progress.Report("正在定位车库场景（只读）…");
            while (cursor < 0x00007FFFFFFF0000UL)
            {
                token.ThrowIfCancellationRequested(); Native.MemoryInfo info;
                if (!memory.Query(cursor, out info) || info.RegionSize == 0) break;
                ulong next = info.BaseAddress + info.RegionSize;
                if (next <= cursor) break;
                uint protect = info.Protect & 0xFF;
                if (info.State == 0x1000 && info.Type == 0x40000 && (info.Protect & 0x100) == 0 && (protect == 4 || protect == 8 || protect == 0x40 || protect == 0x80))
                {
                    for (ulong at = info.BaseAddress; at < next; at += (ulong)chunk)
                    {
                        token.ThrowIfCancellationRequested();
                        int count = (int)Math.Min((ulong)chunk, next - at);
                        int read = memory.TryRead(at, buffer, count); scanned += (ulong)Math.Max(0, read);
                        fixed (byte* bytes = buffer)
                        {
                            for (int offset = (int)((8 - (at & 7)) & 7); offset + 8 <= read; offset += 8)
                            {
                                if (*(ulong*)(bytes + offset) != needle) continue;
                                Bindings found;
                                if (TryBind(memory, at + (ulong)offset, out found) &&
                                    GaragePresence.TryCapture(memory, found, out presence, out activityKnown)) return found;
                            }
                        }
                        if (report.ElapsedMilliseconds > 400) { progress.Report("正在定位车库场景…已检查 " + (scanned / 1073741824.0).ToString("0.0") + " GB"); report.Restart(); }
                    }
                }
                cursor = next;
            }
            throw new InvalidOperationException("未找到可验证的车库场景。请先在 GT7 中进入当前车辆的车库展示画面，再连接。");
        }
        internal void AttachCameraOwner(GT7Freecam.CameraController owner)
        {
            if (owner == null) throw new ArgumentNullException("owner");
            if (disposed || owner.Pid != Memory.Pid || owner.SourceAddress != Binding.Camera)
                throw new InvalidOperationException("曝光灯光与自由摄像机未绑定到同一 GT7 车库场景，已拒绝集成连接。");
            if (cameraOwner != null && !Object.ReferenceEquals(cameraOwner, owner))
                throw new InvalidOperationException("此车库会话已经绑定其他摄像机控制器。");
            // CurrentPose performs the camera's complete PID, scene, native-interface
            // and exact primary/secondary-table ownership validation without writing.
            GT7Freecam.Pose pose = owner.CurrentPose;
            cameraOwner = owner;
        }
        internal bool SceneValid()
        {
            if (!SceneStructureValid()) return false;
            try
            {
                if (garageInactive) return false;
                if (garagePresence != null) return garagePresence.IsCurrent(Memory, Binding);
                // Test-only private construction retains its original structural
                // validation. Real Connect marks an unrecognized layout unknown
                // and can latch a recognized active token on a later poll.
                if (garageActivityKnown) return true;
                GaragePresence current; bool known;
                bool active = GaragePresence.TryCapture(Memory, Binding, out current, out known);
                if (known) { garageActivityKnown = true; garageInactive = !active; garagePresence = current; }
                return active;
            }
            catch { return false; }
        }
        private bool SceneStructureValid()
        {
            if (disposed) return false;
            try
            {
                ulong expected = Memory.Base + Memory.Layout.Camera;
                if (cameraOwner != null)
                {
                    if (cameraOwner.Pid != Memory.Pid || cameraOwner.SourceAddress != Binding.Camera) return false;
                    GT7Freecam.Pose pose = cameraOwner.CurrentPose;
                    expected = cameraOwner.Enabled ? cameraOwner.CloneVtable : cameraOwner.OriginalVtable;
                    if (expected == 0) return false;
                }
                Bindings current;
                return TryBind(Memory, Binding.Component, out current, expected) && SameScene(current);
            }
            catch { return false; }
        }
        private bool SameScene(Bindings current)
        {
            return current.Owner == Binding.Owner && current.Stage == Binding.Stage && current.Impl == Binding.Impl &&
                current.Camera == Binding.Camera && current.Car == Binding.Car && current.State == Binding.State &&
                current.Render == Binding.Render && current.Parameters == Binding.Parameters && current.Exposure == Binding.Exposure;
        }
        private bool SceneIdentityStillPresent(bool requireCamera = true)
        {
            try
            {
                // Ignore only the camera's virtual-table fields here. This is used
                // to distinguish a released scene from a recoverable ownership error;
                // it never authorizes writes to an invalid scene.
                return Memory.U64(Binding.Component) == Memory.Base + Memory.Layout.CarComponent &&
                    Memory.U64(Binding.Component + 8) == Binding.Owner && Memory.U64(Binding.Component + 0x20) == Binding.Car &&
                    Memory.U64(Binding.Owner + 0x48) == Binding.Stage && Memory.U64(Binding.Stage) == Memory.Base + Memory.Layout.Stage &&
                    Memory.U64(Binding.Stage + 8) == Binding.Impl && (!requireCamera || Memory.U64(Binding.Impl + 0x198) == Binding.Camera) &&
                    Memory.U64(Binding.Car + 0x2228) == Binding.State && Memory.U64(Binding.Car + 0x60) == Binding.Render &&
                    Memory.U64(Binding.Render + 0x138) == Binding.Parameters;
            }
            catch (IOException) { if (OldSceneClearlyReleased()) return false; throw; }
            catch { return false; }
        }
        private bool OldSceneClearlyReleased()
        {
            foreach (ulong address in new ulong[] { Binding.Component, Binding.Owner, Binding.Stage, Binding.Impl,
                Binding.Car, Binding.State, Binding.Render, Binding.Parameters })
                if (Memory.OriginalAddressReleased(address, 8, cameraOwner)) return true;
            return false;
        }
        private void Guard() { if (!SceneValid()) throw new InvalidOperationException("车库或车辆已改变，已停止控制。请重新连接。"); }
        private Mutation Existing(string scope, string kind, ulong address, uint mask)
        { return changes.Find(delegate(Mutation m) { return m.Scope == scope && m.Kind == kind && m.Address == address && m.Mask == mask; }); }
        private void SetFloat(string scope, ulong address, float value)
        {
            if (!Vec3.Finite(value)) throw new InvalidOperationException("数值无效。");
            if (Existing(scope, "float", address, 0) == null) changes.Add(new Mutation { Scope = scope, Kind = "float", Address = address, OriginalBytes = Memory.Read(address, 4) });
            Memory.Write(address, BitConverter.GetBytes(value));
        }
        private void SetMask32(string scope, ulong address, uint mask, uint bits)
        {
            uint current = Memory.U32(address);
            if (Existing(scope, "u32", address, mask) == null) changes.Add(new Mutation { Scope = scope, Kind = "u32", Address = address, Mask = mask, OriginalBits = current & mask });
            Memory.Write(address, BitConverter.GetBytes((current & ~mask) | (bits & mask)));
        }
        private void SetWord(string scope, ulong address, ushort value)
        {
            if (Existing(scope, "u16", address, 0) == null)
                changes.Add(new Mutation { Scope = scope, Kind = "u16", Address = address, OriginalBytes = Memory.Read(address, 2) });
            Memory.Write(address, BitConverter.GetBytes(value));
        }
        private void SetMask8(string scope, ulong address, byte mask, byte bits)
        {
            byte current = Memory.U8(address);
            if (Existing(scope, "u8", address, mask) == null) changes.Add(new Mutation { Scope = scope, Kind = "u8", Address = address, Mask = mask, OriginalBits = (uint)(current & mask) });
            Memory.Write(address, new byte[] { (byte)((current & ~mask) | (bits & mask)) });
        }
        internal CameraPose ReadPose()
        { return new CameraPose { Position = Memory.V3(Binding.Camera + 0x38), Target = Memory.V3(Binding.Camera + 0x44), Up = Memory.V3(Binding.Camera + 0x50), Fov = Memory.F32(Binding.Camera + 0x28) }; }
        internal float Exposure { get { return Memory.F32(Binding.Exposure); } }
        internal int HeadlampMode { get { return (int)((Memory.U32(Binding.State + 0x1258) & 0x1C000) >> 14); } }
        internal int TurnMode { get { return (Memory.U32(Binding.State + 0x1258) & 0x100000) != 0 ? 3 : (int)((Memory.U32(Binding.State + 0x1258) & 0x60000) >> 17); } }
        internal bool FrontFogOn { get { return (Memory.U32(Binding.State + 0x1258) & 0x200000) != 0; } }
        internal bool RearFogOn { get { return (Memory.U32(Binding.State + 0x1258) & 0x400000) != 0; } }
        internal bool BrakeLightOn { get { return Memory.F32(Binding.State + 0x64) > 0.1f; } }
        internal bool ReverseLightOn { get { return (Memory.U32(Binding.State + 0x1254) & 0xF0) == 0; } }
        internal bool FlashLightOn { get { return (Memory.U32(Binding.State + 0x1258) & 0x02000000) != 0; } }
        internal bool SpecialLightOn { get { return Memory.F32(Binding.Parameters + 0x638) > 0; } }
        internal int RankingLightPosition
        {
            get
            {
                short position = BitConverter.ToInt16(Memory.Read(Binding.Car + Memory.Layout.Rank, 2), 0);
                return position < 0 ? 0 : position + 1;
            }
        }
        internal bool TailOn { get { return (Memory.U32(Binding.Impl + 0x175C) & 0x40) != 0; } }
        internal float LightScale { get { return Memory.F32(Binding.Parameters + Memory.Layout.LampScale); } }
        internal void SetActiveWingDeployment(float deployment)
        {
            if (!Vec3.Finite(deployment) || deployment < 0 || deployment > 1)
                throw new ArgumentOutOfRangeException("deployment", "可动空气部件端点必须在 0–1 范围内。");
            float[] deployments = new float[7];
            for (int channel = 0; channel < deployments.Length; ++channel) deployments[channel] = deployment;
            SetActiveWingDeployments(deployments);
        }
        internal void SetActiveWingDeployments(float[] deployments)
        {
            if (deployments == null) throw new ArgumentNullException("deployments");
            if (deployments.Length != 7) throw new ArgumentException("可动空气部件需要七个原生通道值。", "deployments");
            deployments = (float[])deployments.Clone();
            foreach (float value in deployments)
                if (!Vec3.Finite(value)) throw new ArgumentOutOfRangeException("deployments", "可动空气部件通道值必须有限。");
            if (!Feature.active_aero) throw new InvalidOperationException("可动空气部件接口尚未启用。");
            Guard();
            const string scope = "aero";
            ulong first = Binding.State + 0x184, flag = Binding.Car + Memory.Layout.MainOverride;
            // Native setCarActiveWing (21D3C40) accepts index0..6 and writes
            // exactly one float at184+4*index; override is6C50 bit8. Its seven
            // inputs are shared by the model's wing/wing1..wing6 expressions.
            // Preserve raw originals, including unused-channel NaN payloads.
            byte[] original = Memory.Read(first, 7 * 4);
            byte originalFlag = Memory.U8(flag);
            Guard();
            for (int channel = 0; channel < 7; ++channel)
            {
                ulong address = first + (ulong)channel * 4;
                if (Existing(scope, "float", address, 0) != null) continue;
                byte[] bytes = new byte[4]; Buffer.BlockCopy(original, channel * 4, bytes, 0, 4);
                changes.Add(new Mutation { Scope = scope, Kind = "float", Address = address, OriginalBytes = bytes });
            }
            if (Existing(scope, "u8", flag, 1) == null)
                changes.Add(new Mutation { Scope = scope, Kind = "u8", Address = flag, Mask = 1, OriginalBits = (uint)(originalFlag & 1) });
            // Pre-journal every owned field before the first write so a partial
            // write or lost access can always retry the original restoration.
            byte[] values = new byte[7 * 4];
            for (int channel = 0; channel < 7; ++channel)
                Buffer.BlockCopy(BitConverter.GetBytes(deployments[channel]), 0, values, channel * 4, 4);
            Memory.Write(first, values);
            byte current = Memory.U8(flag);
            if ((current & 1) == 0) Memory.Write(flag, new byte[] { (byte)(current | 1) });
        }
        internal string RestoreAero() { return RestoreScope("aero"); }
        internal void SetExposure(float value) { Guard(); if (!Feature.exposure || value < -3 || value > 3) throw new InvalidOperationException("曝光值超出已开放范围。"); SetFloat("exposure", Binding.Exposure, value); }
        internal void SetHeadlamp(int mode)
        {
            Guard(); if (!Feature.headlamps || mode < 0 || mode > 4) throw new InvalidOperationException("头灯控制尚未启用。");
            SetMask32("head", Binding.State + 0x1258, 0x1C000, (uint)mode << 14);
            SetMask8("head", Binding.Car + Memory.Layout.MainOverride, 0x40, 0x40);
        }
        // Compatibility for older panel callers. Native vehicle animation keeps
        // running while only the camera's CAM sequence is paused.
        internal void UpdateLights() { }
        internal void SetTail(bool on) { Guard(); if (!Feature.taillamps) throw new InvalidOperationException("尾灯控制尚未启用。"); SetMask32("tail", Binding.Impl + 0x175C, 0x40, on ? 0x40U : 0U); }
        internal void SetTurn(int mode)
        {
            Guard(); if (!Feature.turn_signals || mode < 0 || mode > 3) throw new InvalidOperationException("转向灯控制尚未启用。");
            SetMask32("turn", Binding.State + 0x1258, 0x160000, mode == 3 ? 0x100000U : (uint)mode << 17);
            SetMask8("turn", Binding.Car + Memory.Layout.SignalOverride, 0x14, 0x14);
        }
        internal void SetFrontFog(bool on)
        {
            Guard(); if (!Feature.front_fog) throw new InvalidOperationException("前雾灯尚未完成画面验证。");
            SetMask32("front_fog", Binding.State + 0x1258, 0x200000, on ? 0x200000U : 0U);
            SetMask8("front_fog", Binding.Car + Memory.Layout.SignalOverride, 0x20, on ? (byte)0x20 : (byte)0);
        }
        internal void SetRearFog(bool on)
        {
            Guard(); if (!Feature.rear_fog) throw new InvalidOperationException("后雾灯／赛车雨灯尚未完成画面验证。");
            SetMask32("rear_fog", Binding.State + 0x1258, 0x400000, on ? 0x400000U : 0U);
            SetMask8("rear_fog", Binding.Car + Memory.Layout.SignalOverride, 0x40, on ? (byte)0x40 : (byte)0);
        }
        internal void SetFlashLight(bool on)
        {
            Guard(); if (!Feature.flash_lights) throw new InvalidOperationException("闪灯／信号灯原生接口尚未启用。");
            // Native setCarLampMode("signallamp") owns state bit 57 and
            // override bit 49. This is independent of hazard and siren audio.
            SetMask32("flash", Binding.State + 0x1258, 0x02000000, on ? 0x02000000U : 0U);
            SetMask8("flash", Binding.Car + Memory.Layout.FlashOverride, 0x02, 0x02);
        }
        internal void SetSpecialLight(bool on)
        {
            Guard(); if (!Feature.special_lights) throw new InvalidOperationException("特殊光照原生接口尚未启用。");
            // Native setCarStageOptionLight(index=0) writes this per-car
            // parameter. Guard verifies the same Renderer/Parameters owner;
            // the journal preserves the first float bytes, including -1 auto.
            if (!Vec3.Finite(Memory.F32(Binding.Parameters + 0x638)))
                throw new InvalidOperationException("特殊光照状态无效，已拒绝写入。");
            SetFloat("special", Binding.Parameters + 0x638, on ? 1f : 0f);
        }
        internal void SetRankingLight(int position)
        {
            Guard(); if (!Feature.ranking_lights || position < 0 || position > 99)
                throw new InvalidOperationException("排名灯名次须为 1～99，或选择原生（取消名次覆盖）。");
            // Native setCarDummyRank / CarUpdate use a signed 16-bit,
            // zero-based render-only rank override. A negative word releases
            // the override; it does not promise to extinguish the position lamp.
            SetWord("rank", Binding.Car + Memory.Layout.Rank, position == 0 ? (ushort)0xFFFF : (ushort)(position - 1));
        }
        internal string RestoreLights()
        {
            List<string> warnings = new List<string>();
            foreach (string scope in new string[] { "head", "turn", "front_fog", "rear_fog", "brake", "reverse", "flash", "special", "rank" })
            {
                string warning = RestoreScope(scope);
                if (!String.IsNullOrEmpty(warning)) warnings.Add(warning);
            }
            return String.Join("；", warnings.ToArray());
        }
        internal void SetScale(float value) { Guard(); if (!Feature.light_scale || value < 0 || value > 5) throw new InvalidOperationException("车灯强度控制尚未启用。"); SetFloat("scale", Binding.Parameters + Memory.Layout.LampScale, value); }
        internal void SetBrakeLight(bool on)
        {
            Guard(); if (!Feature.brake_lights) throw new InvalidOperationException("刹车灯控制尚未启用。");
            // ICarStatus.tailLamp_ is a float at +0x64. The actual brakeInput_
            // is +0x68 and is deliberately never changed by this light control.
            SetFloat("brake", Binding.State + 0x64, on ? 1f : 0f);
            SetMask8("brake", Binding.Car + Memory.Layout.MainOverride, 0x80, 0x80);
        }
        internal void SetReverseLight(bool on)
        {
            Guard(); if (!Feature.reverse_lights) throw new InvalidOperationException("倒车灯控制尚未启用。");
            // The native reversegear property uses shiftPosition_: 0 = reverse,
            // 1 = neutral. Restrict writes to that nibble, in a verified garage.
            SetMask32("reverse", Binding.State + 0x1254, 0xF0, on ? 0U : 0x10U);
            // Keep the owned override for either explicit on/off; restoration
            // returns the original gear nibble and original override bit.
            SetMask8("reverse", Binding.Car + Memory.Layout.GearOverride, 0x10, 0x10);
        }
        internal void SetPlaybackRate(float rate)
        {
            Guard();
            if (!Vec3.Finite(rate) || rate < 0 || rate > 10) throw new InvalidOperationException("车库播放速度无效。");
            ulong address = Binding.Impl + 0xD80;
            if (Memory.F32(address) != rate) SetFloat("playback", address, rate);
        }
        private static bool TimelinePointer(ulong value)
        { return value >= 0x10000 && value <= 0x7FFFFFFEFFFFUL; }
        private string TimelineName(ulong address)
        {
            if (!TimelinePointer(address)) throw new InvalidOperationException("相机时间轴名称指针无效。");
            StringBuilder value = new StringBuilder();
            for (int i = 0; i < 128; ++i)
            {
                byte c = Memory.U8(address + (ulong)i);
                if (c == 0) return value.ToString();
                if (c > 127 || c < 32) throw new InvalidOperationException("相机时间轴名称不是有效 ASCII。");
                value.Append((char)c);
            }
            throw new InvalidOperationException("相机时间轴名称超过验证长度。");
        }
        private CameraTimelineToken ReadCameraTimelineToken()
        {
            ulong scheduler = Memory.U64(Binding.Impl + 0xC38);
            if (!TimelinePointer(scheduler) || Memory.U64(scheduler) != Memory.Base + Memory.Layout.Scheduler)
                throw new InvalidOperationException("车库相机时间轴调度器校验失败。");
            ulong array = Memory.U64(scheduler + 0xE0);
            ushort count = (ushort)(BitConverter.ToUInt16(Memory.Read(scheduler + 0xE8, 2), 0) & 0x7FFF);
            if (count == 0 || count > 128 || !TimelinePointer(array) || (array & 7) != 0 ||
                array > 0x7FFFFFFEFFFFUL - (ulong)count * 0x88)
                throw new InvalidOperationException("车库相机时间轴列表校验失败。");
            byte[] records = Memory.Read(array, count * 0x88);
            CameraTimelineToken found = null;
            for (int i = 0; i < count; ++i)
            {
                int at = i * 0x88;
                ulong target = BitConverter.ToUInt64(records, at + 0x48), name = BitConverter.ToUInt64(records, at + 0x50);
                if (TimelineName(target) != "CAM" || TimelineName(name) != "generic") continue;
                if (found != null) throw new InvalidOperationException("检测到多个 CAM/generic 相机时间轴，已拒绝暂停。");
                found = new CameraTimelineToken { Scheduler = scheduler, Array = array, Count = count,
                    Entry = array + (ulong)at, Accessor = BitConverter.ToUInt64(records, at + 8),
                    Handler = BitConverter.ToUInt64(records, at + 0x10), Target = target, Name = name,
                    Sequence = BitConverter.ToUInt16(records, at + 0x68) };
            }
            if (found == null) throw new InvalidOperationException("未找到唯一的 CAM/generic 相机时间轴。");
            return found;
        }
        private static bool SameCameraTimeline(CameraTimelineToken a, CameraTimelineToken b)
        {
            return a != null && b != null && a.Scheduler == b.Scheduler && a.Array == b.Array && a.Count == b.Count &&
                a.Entry == b.Entry && a.Accessor == b.Accessor && a.Handler == b.Handler &&
                a.Target == b.Target && a.Name == b.Name && a.Sequence == b.Sequence;
        }
        private bool CameraTimelineOwned(CameraTimelineToken owner)
        {
            try { return SameCameraTimeline(owner, ReadCameraTimelineToken()); }
            catch (InvalidOperationException) { return false; }
            // Process-memory read failures propagate, preserving the journal.
        }
        private CarYawToken ReadCarYawComponentToken()
        {
            if (Memory.U64(Binding.Component) != Memory.Base + Memory.Layout.CarComponent ||
                Memory.U64(Binding.Component + 8) != Binding.Owner || Memory.U64(Binding.Component + 0x20) != Binding.Car ||
                Memory.U64(Binding.Owner) != Memory.Base + Memory.Layout.CarEntity || Memory.U64(Binding.Owner + 0x48) != Binding.Stage ||
                Memory.U64(Binding.Stage) != Memory.Base + Memory.Layout.Stage || Memory.U64(Binding.Stage + 8) != Binding.Impl)
                throw new InvalidOperationException("展车姿态所属车辆或场景已改变。");
            // This is the same tag-4 component lookup used by the native
            // setRotationVelocityY API. The tag-15 component is unrelated.
            ulong node = Memory.U64(Binding.Owner + 0x80), posture = 0;
            HashSet<ulong> visited = new HashSet<ulong>();
            while (node != 0)
            {
                if (!TimelinePointer(node) || visited.Count >= 128 || !visited.Add(node) ||
                    Memory.U64(node + 8) != Binding.Owner)
                    throw new InvalidOperationException("展车姿态组件链校验失败。");
                bool tag = (Memory.U8(node + 0x18) & 0xFE) == 4;
                bool type = Memory.U64(node) == Memory.Base + Memory.Layout.Posture;
                if (tag || type)
                {
                    if (!tag || !type || posture != 0)
                        throw new InvalidOperationException("未找到唯一且匹配的展车姿态组件。");
                    posture = node;
                }
                node = Memory.U64(node + 0x10);
            }
            if (posture == 0) throw new InvalidOperationException("未找到展车姿态组件，已拒绝暂停。");
            ulong impl = Memory.U64(posture + 0x28);
            if (!TimelinePointer(impl) || !Vec3.Finite(Memory.F32(impl + 0x248)) ||
                !Vec3.Finite(Memory.F32(impl + 0x24C)) || !Vec3.Finite(Memory.F32(impl + 0x250)) ||
                !Vec3.Finite(Memory.F32(impl + 0x254)))
                throw new InvalidOperationException("展车旋转状态校验失败。");
            return new CarYawToken { Component = Binding.Component, Entity = Binding.Owner, Stage = Binding.Stage,
                StageImpl = Binding.Impl, Posture = posture, Impl = impl };
        }
        private CarYawToken ReadCarYawToken(CameraTimelineToken timeline)
        {
            CarYawToken result = ReadCarYawComponentToken();
            byte[] records = Memory.Read(timeline.Array, timeline.Count * 0x88);
            ulong handler = 0;
            for (int i = 0; i < timeline.Count; ++i)
            {
                int at = i * 0x88;
                if (TimelineName(BitConverter.ToUInt64(records, at + 0x48)) != "CAR" ||
                    TimelineName(BitConverter.ToUInt64(records, at + 0x50)) != "car0") continue;
                if (handler != 0) throw new InvalidOperationException("检测到多个 CAR/car0 展车时间轴，已拒绝暂停。");
                handler = BitConverter.ToUInt64(records, at + 0x10);
                if (!TimelinePointer(handler) || Memory.U64(handler) != Memory.Base + Memory.Layout.EventQueue ||
                    Memory.U64(handler + 8) != Binding.Stage || Memory.U64(handler + 0x10) != Binding.Owner)
                    throw new InvalidOperationException("展车时间轴与当前车辆不匹配。");
            }
            if (handler == 0) throw new InvalidOperationException("未找到唯一的 CAR/car0 展车时间轴。");
            return result;
        }
        private static bool SameCarYaw(CarYawToken a, CarYawToken b)
        {
            return a != null && b != null && a.Component == b.Component && a.Entity == b.Entity &&
                a.Stage == b.Stage && a.StageImpl == b.StageImpl && a.Posture == b.Posture && a.Impl == b.Impl;
        }
        private bool CarYawOwned(CarYawToken owner)
        {
            try { return SameCarYaw(owner, ReadCarYawComponentToken()); }
            catch (InvalidOperationException) { return false; }
            // An unreadable component may still belong to this session: keep
            // its restore record until a later retry can establish ownership.
        }
        internal string ReadCameraTimelineIdentity()
        {
            Guard(); CameraTimelineToken token = ReadCameraTimelineToken();
            return String.Join(":", new string[] { token.Scheduler.ToString("X"), token.Array.ToString("X"),
                token.Count.ToString("X"), token.Entry.ToString("X"), token.Accessor.ToString("X"),
                token.Handler.ToString("X"), token.Target.ToString("X"), token.Name.ToString("X"), token.Sequence.ToString("X") });
        }
        internal void SetCameraTimelineHeld(bool held)
        {
            const string scope = "camera_timeline";
            if (!held)
            {
                string warning = RestoreScope(scope);
                if (HasPendingScope(scope)) throw new InvalidOperationException(String.IsNullOrEmpty(warning) ? "相机时间轴还原未完成，请重试。" : warning);
                return;
            }
            Guard();
            CameraTimelineToken token = ReadCameraTimelineToken();
            CarYawToken yaw = ReadCarYawToken(token);
            Mutation pending = changes.Find(delegate(Mutation change) { return change.Scope == scope && change.Kind == "camseq"; });
            if (pending != null && !SameCameraTimeline(pending.TimelineOwner, token))
                throw new InvalidOperationException("相机时间轴序列已切换，请先还原后重新连接。");
            Mutation pendingYaw = changes.Find(delegate(Mutation change) { return change.Scope == scope && change.Kind == "caryaw"; });
            if (pendingYaw != null && !SameCarYaw(pendingYaw.YawOwner, yaw))
                throw new InvalidOperationException("展车姿态组件已切换，请先还原后重新连接。");
            byte flags = Memory.U8(token.Entry + 0x5A);
            uint motion = Memory.U32(Binding.Impl + 0x175C);
            byte yawFlags = Memory.U8(yaw.Impl + 0x245);
            // Recheck the full scene and exact dynamic sequence before either
            // write. No PC, local time, other track or global stage rate changes.
            Guard();
            if (!CameraTimelineOwned(token)) throw new InvalidOperationException("暂停前相机时间轴归属已改变。");
            if (!CarYawOwned(yaw)) throw new InvalidOperationException("暂停前展车姿态组件归属已改变。");
            if (pending == null)
                changes.Add(new Mutation { Scope = scope, Kind = "camseq", Address = token.Entry + 0x5A,
                    Mask = 2, OriginalBits = (uint)(flags & 2), TimelineOwner = token });
            if (Existing(scope, "u32", Binding.Impl + 0x175C, 0x80000) == null)
                changes.Add(new Mutation { Scope = scope, Kind = "u32", Address = Binding.Impl + 0x175C,
                    Mask = 0x80000, OriginalBits = motion & 0x80000 });
            if (pendingYaw == null)
                changes.Add(new Mutation { Scope = scope, Kind = "caryaw", Address = yaw.Impl + 0x245,
                    Mask = 1, OriginalBits = (uint)(yawFlags & 1), YawOwner = yaw });
            flags = Memory.U8(token.Entry + 0x5A);
            if ((flags & 2) != 0) Memory.Write(token.Entry + 0x5A, new byte[] { (byte)(flags & ~2) });
            motion = Memory.U32(Binding.Impl + 0x175C);
            if ((motion & 0x80000) == 0) Memory.Write(Binding.Impl + 0x175C, BitConverter.GetBytes(motion | 0x80000));
            // Only gate native yaw integration (20DDFA3 -> 20DE21C). Leave
            // angle, velocity, acceleration, pose, bones and renderer dt alone.
            if (!CarYawOwned(yaw)) throw new InvalidOperationException("暂停展车旋转前组件归属已改变。");
            yawFlags = Memory.U8(yaw.Impl + 0x245);
            if ((yawFlags & 1) != 0) Memory.Write(yaw.Impl + 0x245, new byte[] { (byte)(yawFlags & ~1) });
        }
        internal string RestoreScope(string scope)
        {
            // Restore attempts invalidate any old animation, including failed
            // attempts that leave original bytes pending for a later retry.
            if (scope == null || scope == "aero") Interlocked.Increment(ref aeroRestoreEpoch);
            // The active page can already be gone while our old objects are
            // still valid. Restore by exact object ownership, never by page
            // visibility; only new control writes require an active garage.
            bool scene = SceneStructureValid(); List<string> errors = new List<string>();
            for (int i = changes.Count - 1; i >= 0; --i)
            {
                Mutation change = changes[i]; if (scope != null && change.Scope != scope) continue;
                try
                {
                    if (change.Scope != "exposure" && garagePresence != null && !garagePresence.SameInstanceStillPresent(Memory))
                    {
                        errors.Add("车库界面实例已替换，跳过旧场景修改"); changes.RemoveAt(i); continue;
                    }
                    bool valid;
                    if (change.Scope == "exposure") valid = Memory.U64(Memory.Base + Memory.Layout.ExposureSettings) + 0x10C == change.Address;
                    else if (change.Scope == "playback" || (change.Scope == "camera_timeline" && change.Kind == "u32"))
                    {
                        // Camera replacement must not prevent releasing a held
                        // timeline. Read failures retain the mutation for retry;
                        // only an explicitly changed Stage/Impl skips the address.
                        ulong offset = change.Scope == "playback" ? 0xD80UL : 0x175CUL;
                        valid = Memory.U64(Binding.Stage) == Memory.Base + Memory.Layout.Stage &&
                            Memory.U64(Binding.Stage + 8) == Binding.Impl && change.Address == Binding.Impl + offset;
                    }
                    else if (change.Kind == "caryaw")
                    {
                        // Independently owned by the current car component,
                        // never by a CAM sequence that may already have ended.
                        if (change.YawOwner == null || change.Address != change.YawOwner.Impl + 0x245 ||
                            !CarYawOwned(change.YawOwner))
                        {
                            errors.Add("展车姿态组件已替换，跳过旧旋转地址"); changes.RemoveAt(i); continue;
                        }
                        valid = true;
                    }
                    else valid = scene || (cameraOwner != null && cameraOwner.SceneBindingReleased && SceneIdentityStillPresent(false));
                    if (valid && change.Kind == "camseq" && !CameraTimelineOwned(change.TimelineOwner))
                    {
                        errors.Add("相机时间轴序列已替换，跳过旧序列地址"); changes.RemoveAt(i); continue;
                    }
                    if (!valid)
                    {
                        // The component can remain cached while its state or
                        // renderer allocation has already been released. A
                        // matched live-process MEM_FREE proof is stronger than
                        // those stale links; never strand their old journals.
                        if (change.Scope != "exposure" && OldSceneClearlyReleased())
                        {
                            errors.Add("旧场景内存已释放，跳过旧地址"); changes.RemoveAt(i); continue;
                        }
                        if (change.Scope != "exposure" && change.Scope != "playback" &&
                            !(change.Scope == "camera_timeline" && change.Kind == "u32") && SceneIdentityStillPresent())
                        {
                            errors.Add("相机归属或场景校验尚未恢复，已保留灯光还原记录；请还原相机后重试");
                            continue;
                        }
                        errors.Add("旧场景已释放，跳过旧地址"); changes.RemoveAt(i); continue;
                    }
                    if (change.Kind == "float" || change.Kind == "u16") Memory.Write(change.Address, change.OriginalBytes);
                    else if (change.Kind == "u32") Memory.Write(change.Address, BitConverter.GetBytes((Memory.U32(change.Address) & ~change.Mask) | change.OriginalBits));
                    else Memory.Write(change.Address, new byte[] { (byte)((Memory.U8(change.Address) & ~change.Mask) | change.OriginalBits) });
                    changes.RemoveAt(i);
                }
                catch (Exception error)
                {
                    int length = change.Kind == "float" || change.Kind == "u32" ? 4 : change.Kind == "u16" ? 2 : 1;
                    if (Memory.OriginalAddressReleased(change.Address, length, cameraOwner) ||
                        (change.Scope != "exposure" && OldSceneClearlyReleased()))
                    {
                        errors.Add("旧场景内存已释放，跳过旧地址"); changes.RemoveAt(i);
                    }
                    else errors.Add(error.Message);
                }
            }
            return String.Join("；", errors.Distinct().ToArray());
        }
        internal string RestoreAll() { return RestoreScope(null); }
        internal bool CanDisposeAfterExit(GT7Freecam.CameraController camera)
        { return releasedAfterExit || Memory.OriginalExitMatches(camera); }
        internal void DisposeAfterExit(GT7Freecam.CameraController camera)
        {
            if (releasedAfterExit) return;
            if (!Memory.OriginalExitMatches(camera))
                throw new InvalidOperationException("尚未确认同一个原游戏进程退出，已保留曝光与灯光恢复记录。");
            changes.Clear(); cameraOwner = null; releasedAfterExit = disposed = true; Memory.Dispose();
        }
        public void Dispose()
        {
            if (disposed) return;
            if (cameraOwner != null && CanDisposeAfterExit(cameraOwner)) { DisposeAfterExit(cameraOwner); return; }
            string warning = RestoreAll();
            if (HasPendingChanges) throw new InvalidOperationException(String.IsNullOrEmpty(warning) ? "灯光或曝光尚未还原，请重试。" : warning);
            disposed = true; Memory.Dispose();
        }
    }
}
