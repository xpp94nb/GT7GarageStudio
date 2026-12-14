using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using GT7Freecam;
using GT7GarageStudio;
using Microsoft.Win32.SafeHandles;

// Only this executable's private VirtualAlloc tree/handles are used. The UI
// fixture is reused without constructing a form or starting hooks/input/game.
internal static class AeroControlRegression
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly List<string> report = new List<string>();
    private static int checks;
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr handle, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr length, uint type, uint protection);
    [DllImport("kernel32.dll")] private static extern bool VirtualFree(IntPtr address, UIntPtr length, uint type);
    private static int Main()
    {
        try
        {
            TestEndpointsAndRestore(); TestExistingOverride(); TestInvalidInputs(); TestDeniedWritesAndRetry();
            TestReadFailure(); TestOwnershipChange(); TestDisconnect(); TestFreedState(); TestEntireSceneReleased();
            Log("PASS all " + checks + " aero assertions; private self-process memory only, no game or desktop input."); return 0;
        }
        catch (Exception error) { Log("FAIL " + error); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "aero-control-regression-results.txt"), report.ToArray()); }
    }
    private static LightCapabilities Unknown { get { return LightCapabilities.Unknown("synthetic unknown equipment"); } }
    private static void TestEndpointsAndRestore()
    {
        using (Fixture f = new Fixture())
        {
            byte[] original = f.Seed(0xC0); int reads = f.Memory.ReadAttempts, writes = f.Memory.WriteCount;
            AeroControlResult result = f.Controller.Toggle(false, Unknown);
            Check(!result.Applied && !result.NeedsRecovery && !f.Controller.HasPendingChanges, "non-foreground shortcut does not acquire aero ownership");
            Check(reads == f.Memory.ReadAttempts && writes == f.Memory.WriteCount, "non-foreground shortcut makes zero game reads and writes");
            result = f.Controller.Toggle(true, Unknown);
            Check(result.Applied && !result.NeedsRecovery && f.Controller.IsAnimating && !f.AllChannels(1), "first shortcut begins an animation without jumping straight to endpoint one");
            Check(f.Memory.WriteCount == writes + 2 && f.Flags == 0xC1, "one exact28-byte array write and mask01 override preserve head/brake bits");
            Check(f.CanariesIntact && Read(f.Car + 0x6C50, 3).SequenceEqual(new byte[] { 0xA6, 0xC1, 0x5A }), "array boundaries and both adjacent override bytes stay untouched");
            Check(!Single.IsNaN(f.Float(f.State + 0x190)) && !result.Message.Contains("完全"), "native values replace only requested channels and UI does not claim universal full deployment");
            f.Finish(); Check(f.Controller.IsDeployed && f.AllChannels(1), "controlled frame updates finish all seven channels at endpoint one");
            result = f.Controller.Toggle(true, Unknown);
            f.Finish();
            Check(result.Applied && !f.Controller.IsDeployed && f.AllChannels(0) && f.Flags == 0xC1, "second shortcut submits position0 and keeps explicit override enabled");
            result = f.Controller.Toggle(true, Unknown);
            f.Finish();
            Check(result.Applied && f.Controller.IsDeployed && f.AllChannels(1), "subsequent shortcuts alternate1 and0");
            f.Backend.SetHeadlamp(4); f.Backend.SetBrakeLight(true);
            Check(f.Backend.HeadlampMode == 4 && f.Backend.BrakeLightOn && f.Flags == 0xC1, "aero control coexists with independent headlamp and brake-light scopes");
            Check(String.IsNullOrEmpty(f.Backend.RestoreLights()) && f.Controller.HasPendingChanges && f.AllChannels(1), "RestoreLights leaves the independent aero scope active");
            Check(f.Flags == 0xC1 && f.Backend.HeadlampMode == 1 && !f.Backend.BrakeLightOn, "lamp restoration retains the owned aero bit and original shared lamp bits");
            f.Backend.SetCameraTimelineHeld(true); float rate = f.Float(f.Backend.Binding.Impl + 0xD80);
            f.Controller.Toggle(true, Unknown); f.Finish();
            Check(f.AllChannels(0) && f.Float(f.Backend.Binding.Impl + 0xD80) == rate && f.Backend.HasPendingScope("camera_timeline"), "aero updates leave the held native camera and global stage rate untouched");
            Check(String.IsNullOrEmpty(f.Backend.RestoreAero()) && !f.Controller.HasPendingChanges && f.Backend.HasPendingScope("camera_timeline"), "RestoreAero restores only its scope while camera timing remains held");
            Check(f.RawChannels.SequenceEqual(original) && f.Flags == 0xC0 && f.CanariesIntact, "aero restoration preserves original NaN payload negative-zero and all boundary bytes exactly");
            Check(!f.Controller.IsDeployed && f.Controller.StatusText == "原生", "controller derives released status from the backend journal");
            result=f.Controller.Toggle(true, Unknown); f.Finish();
            Check(result.Applied && f.AllChannels(1), "first shortcut after independent restore starts again at position1");
            Check(String.IsNullOrEmpty(f.Session.RestoreAll()) && !f.Backend.HasPendingChanges && f.RawChannels.SequenceEqual(original) && f.Flags == 0xC0, "shared RestoreAll restores aero lamps and timing originals");
        }
    }
    private static void TestExistingOverride()
    {
        using (Fixture f = new Fixture())
        {
            byte[] original = f.Seed(0xE1); f.Controller.Toggle(true, Unknown); Write8(f.Car + 0x6C51, (byte)(f.Flags | 8));
            f.Backend.RestoreAero();
            Check(f.RawChannels.SequenceEqual(original) && f.Flags == 0xE9, "pre-existing aero override and concurrent unrelated bits survive exact scope restoration");
            LightCapabilities absentWing = new LightCapabilities(null, LightEquipment.Unknown, LightEquipment.Unknown,
                LightEquipment.Unknown, LightEquipment.Unknown, LightEquipment.Unknown, LightEquipment.NotEquipped, "wing absent only");
            AeroControlResult result = f.Controller.Toggle(true, absentWing);
            f.Finish();
            Check(absentWing.Diffuser == LightEquipment.Unknown && result.Applied && f.AllChannels(1), "missing VariableWing metadata does not invent a missing separate diffuser");
            Check(result.Message.Contains("未报告") && result.Message.Contains("未知"), "metadata uncertainty stays explicit when attempting the native interface");
        }
    }
    private static void TestInvalidInputs()
    {
        using (Fixture f = new Fixture())
        {
            f.Seed(0xC0); int reads = f.Memory.ReadAttempts, writes = f.Memory.WriteCount;
            foreach (float invalid in new float[] { Single.NaN, Single.PositiveInfinity, Single.NegativeInfinity, -.01F, 1.01F })
                Reject(delegate { f.Backend.SetActiveWingDeployment(invalid); }, "non-finite or out-of-range native deployment is rejected");
            Check(f.Memory.ReadAttempts == reads && f.Memory.WriteCount == writes && !f.Controller.HasPendingChanges, "invalid values fail before remote reads writes or journals");
            f.Backend.Feature.active_aero = false; Reject(delegate { f.Backend.SetActiveWingDeployment(1); }, "disabled active_aero feature blocks native control");
            Check(f.Memory.ReadAttempts == reads && f.Memory.WriteCount == writes && !f.Backend.HasPendingChanges, "feature-disabled setter performs zero remote work");
        }
    }
    private static void TestDeniedWritesAndRetry()
    {
        using (Fixture f = new Fixture())
        {
            byte[] original = f.Seed(0xC0); AeroControlResult result = null;
            f.WithHandle(0x100410, delegate
            {
                result = f.Controller.Toggle(true, Unknown);
                Check(!result.Applied && result.NeedsRecovery && f.Controller.HasPendingChanges, "write failure retains all pre-journaled original aero fields");
                Check(f.RawChannels.SequenceEqual(original) && f.Flags == 0xC0, "denied writes do not alter channel bytes or shared override bits");
                int reads = f.Memory.ReadAttempts, writes = f.Memory.WriteAttempts;
                result = f.Controller.Toggle(true, Unknown);
                Check(!result.Applied && result.NeedsRecovery && reads == f.Memory.ReadAttempts && writes == f.Memory.WriteAttempts,
                    "a pending recovery blocks another shortcut without fighting the original journal");
            });
            Check(String.IsNullOrEmpty(f.Backend.RestoreAero()) && !f.Controller.HasPendingChanges && f.RawChannels.SequenceEqual(original), "restoring write access permits exact journal recovery");
            result=f.Controller.Toggle(true, Unknown);f.Finish();
            Check(result.Applied && f.AllChannels(1), "controller recovers from a completed external scope restore");
            f.WithHandle(0x100410, delegate
            {
                string warning = f.Backend.RestoreAll();
                Check(!String.IsNullOrEmpty(warning) && f.Controller.HasPendingChanges && f.AllChannels(1), "failed restoration of an applied position retains the first originals");
            });
            f.Backend.RestoreAll();
            Check(f.RawChannels.SequenceEqual(original) && f.Flags == 0xC0 && !f.Backend.HasPendingChanges, "all-scope restoration retries after access returns");
        }
    }
    private static void TestReadFailure()
    {
        using (Fixture f = new Fixture())
        {
            byte[] original = f.Seed(0xC0); int writes = f.Memory.WriteCount;
            f.WithHandle(0x100000, delegate
            {
                AeroControlResult result = f.Controller.Toggle(true, Unknown);
                Check(!result.Applied && !result.NeedsRecovery && !f.Controller.HasPendingChanges, "unreadable preflight fails without acquiring a partial journal");
            });
            Check(writes == f.Memory.WriteCount && f.RawChannels.SequenceEqual(original) && f.Flags == 0xC0, "read preflight failure performs zero native writes");
            f.Controller.Toggle(true, Unknown);
            f.WithHandle(0x100000, delegate
            {
                writes = f.Memory.WriteCount; string warning = f.Backend.RestoreAero();
                Check(!String.IsNullOrEmpty(warning) && f.Controller.HasPendingChanges && writes == f.Memory.WriteCount, "committed-but-unreadable recovery keeps the aero journal without stale writes");
            });
            f.Backend.RestoreAero(); Check(f.RawChannels.SequenceEqual(original) && !f.Controller.HasPendingChanges, "read-access recovery restores first original bytes");
        }
    }
    private static void TestOwnershipChange()
    {
        using (Fixture f = new Fixture())
        {
            byte[] original = f.Seed(0xC0); f.Controller.Toggle(true, Unknown); Write64(f.Camera.SourceAddress, 0x1454141E8);
            int writes = f.Memory.WriteCount; AeroControlResult result = f.Tick();
            Check(!result.Applied && result.NeedsRecovery && writes == f.Memory.WriteCount && f.Controller.HasPendingChanges, "foreign camera ownership prevents aero writes and preserves recovery");
            Write64(f.Camera.SourceAddress, f.Camera.CloneVtable); f.Backend.RestoreAero();
            Check(f.RawChannels.SequenceEqual(original) && !f.Controller.HasPendingChanges, "restoring exact camera ownership permits independent aero recovery");
            f.Controller.Toggle(true, Unknown); Write64(f.Backend.Binding.Component, 0x145414A78); writes = f.Memory.WriteCount;
            string warning = f.Backend.RestoreAero();
            Check(!String.IsNullOrEmpty(warning) && writes == f.Memory.WriteCount && !f.Controller.HasPendingChanges, "explicit scene replacement skips detached aero addresses without writing them");
            Write64(f.Backend.Binding.Component, 0x145414A70);
        }
    }
    private static void TestDisconnect()
    {
        using (Fixture f = new Fixture())
        {
            byte[] original = f.Seed(0xC0); f.Controller.Toggle(true, Unknown); string warning;
            Check(f.Session.TryDisconnect(out warning) && f.Session.IsDisposed && !f.Session.HasPendingRecovery, "normal lifecycle disconnect includes the backend aero journal");
            Check(f.RawChannels.SequenceEqual(original) && f.Flags == 0xC0 && !f.Controller.HasPendingChanges, "disconnect restores original channel bytes and original override before disposal");
        }
    }
    private static void TestFreedState()
    {
        using (Fixture f = new Fixture())
        {
            f.RelocateState(); f.Seed(0xC0); f.Controller.Toggle(true, Unknown); f.Backend.SetExposure(1);
            int writes = f.Memory.WriteCount; f.ReleaseState(); string warning;
            Check(!f.Session.SceneValid() && !f.Session.OriginalProcessExited, "released old state allocation is distinct from original process exit");
            Check(f.Session.TryDisconnect(out warning) && !f.Backend.HasPendingChanges, "proved state MEM_FREE clears aero records despite cached component links");
            Check(f.Memory.WriteCount == writes + 1 && f.Flags == 0xC1, "state MEM_FREE never writes old aero fields; only independently owned exposure restores");
        }
    }
    private static void TestEntireSceneReleased()
    {
        using (Fixture f = new Fixture())
        {
            f.Seed(0xC0); f.Controller.Toggle(true, Unknown); int writes = f.Memory.WriteCount, cameraWrites = f.Camera.MemoryWriteAttempts;
            f.ReleaseScene(); string warning;
            Check(f.Session.TryDisconnect(out warning) && f.Session.IsDisposed && !f.Controller.HasPendingChanges, "entire freed old scene safely releases the aero scope and session");
            Check(writes == f.Memory.WriteCount && cameraWrites == f.Camera.MemoryWriteAttempts, "whole-scene release produces zero writes to freed source channel or override addresses");
        }
    }
    private sealed class Fixture : IDisposable
    {
        private readonly object raw;
        private Region stateRegion, sceneRegion;
        private double now;
        private IntPtr statusTables;
        internal readonly GameBackend Backend;
        internal readonly CameraController Camera;
        internal readonly StudioSession Session;
        internal readonly AeroController Controller;
        internal ProcessMemory Memory { get { return Backend.Memory; } }
        internal ulong State { get { return Backend.Binding.State; } }
        internal ulong Car { get { return Backend.Binding.Car; } }
        internal byte Flags { get { return Marshal.ReadByte(P(Car + 0x6C51)); } }
        internal byte[] RawChannels { get { return Read(State + 0x184, 28); } }
        internal bool CanariesIntact { get { return Read32(State + 0x180) == 0xA13BCDEF && Read32(State + 0x1A0) == 0xC5B39201; } }
        internal Fixture()
        {
            raw = Activator.CreateInstance(typeof(UiRegression).GetNestedType("Fixture", BindingFlags.NonPublic), Hidden, null, new object[0], null);
            Backend = Get<GameBackend>(raw, "Lighting"); Camera = Get<CameraController>(raw, "Camera"); Session = Get<StudioSession>(raw, "Session");
            long created, exited, kernel, user;
            if (!GetProcessTimes(Get<IntPtr>(Camera, "reader"), out created, out exited, out kernel, out user)) throw new InvalidOperationException("self-process creation unavailable");
            Set(Camera, "creationTime", unchecked((ulong)created)); Backend.Feature.active_aero = true; Controller = new AeroController(Backend,delegate{return now;});
            InitializeVisibleStatus();
        }
        private void InitializeVisibleStatus()
        {
            statusTables=VirtualAlloc(P(0x145440000),new UIntPtr(0x10000),0x3000,4);
            if(statusTables!=P(0x145440000))throw new InvalidOperationException("self-process aero status table allocation failed");
            Write64(0x14544E548+0x1E0,0x14252B7F0);Write64(0x14544E548+0x1E8,0x14252B820);
            ulong staticData=unchecked((ulong)Get<IntPtr>(raw,"allocation").ToInt64())+0x3A000,active=Get<ulong>(raw,"activeState"),status=Car+0x43A0;
            Write64(Car+0xA0,staticData);Write64(Car+0xB0,0);Write32(staticData+0x30,7U<<20);Write64(Backend.Binding.Parameters+0x698,status);
            Write64(status,0x14544E548);Write64(status+0x10,staticData);Write64(status+0x18,0);Write64(status+0x20,active);Write64(status+0x28,active);
            Write32(status+0x30,0x3F800000);Write32(status+0x34,0);
            for(int i=0;i<7;i++)Write32(active+0x184+(ulong)i*4,0);
        }
        internal byte[] Seed(byte flags)
        {
            uint[] values = { 0x3E000000, 0x3E800000, 0x80000000, 0x7FC12345, 0xBF800000, 0x3F000000, 0x3F600000 };
            for (int i = 0; i < values.Length; ++i) Write32(State + 0x184 + (ulong)i * 4, values[i]);
            Write32(State + 0x180, 0xA13BCDEF); Write32(State + 0x1A0, 0xC5B39201);
            Write8(Car + 0x6C50, 0xA6); Write8(Car + 0x6C51, flags); Write8(Car + 0x6C52, 0x5A);
            return RawChannels;
        }
        internal bool AllChannels(float value)
        { for (int i = 0; i < 7; ++i) if (Float(State + 0x184 + (ulong)i * 4) != value) return false; return true; }
        internal AeroControlResult Tick(){now+=.05;return Controller.Update(true);}
        internal void Finish(){for(int i=0;i<40;i++)Tick();}
        internal float Float(ulong address) { return BitConverter.ToSingle(Read(address, 4), 0); }
        internal void WithHandle(uint access, Action action)
        {
            SafeFileHandle original = Get<SafeFileHandle>(Memory, "handle");
            using (SafeFileHandle limited = new SafeFileHandle(OpenProcess(access, false, Memory.Pid), true))
            {
                if (limited.IsInvalid) throw new InvalidOperationException("restricted self handle failed");
                Set(Memory, "handle", limited); try { action(); } finally { Set(Memory, "handle", original); }
            }
        }
        internal void RelocateState()
        {
            stateRegion = new Region(State, 0x2000, false); Backend.Binding.State = stateRegion.Address;
            Write64(Car + 0x2228, stateRegion.Address); Set(raw, "state", stateRegion.Address);
        }
        internal void ReleaseState() { stateRegion.Release(); }
        internal void ReleaseScene()
        {
            sceneRegion = new Region(unchecked((ulong)Get<IntPtr>(raw, "allocation").ToInt64()), 0x40000, true);
            Set(raw, "allocation", IntPtr.Zero); sceneRegion.Release();
        }
        public void Dispose()
        {
            try
            {
                if (!Session.IsDisposed)
                {
                    if (stateRegion != null) stateRegion.Restore(); if (sceneRegion != null) sceneRegion.Restore();
                    Write64(Camera.SourceAddress, Camera.Enabled ? Camera.CloneVtable : Camera.OriginalVtable);
                    Write64(Backend.Binding.Component, 0x145414A70); string warning; Session.TryDisconnect(out warning);
                }
                ((IDisposable)raw).Dispose();
            }
            finally { if (stateRegion != null) stateRegion.Dispose(); if (sceneRegion != null) sceneRegion.Dispose();if(statusTables!=IntPtr.Zero)VirtualFree(statusTables,UIntPtr.Zero,0x8000); }
        }
    }
    private sealed class Region : IDisposable
    {
        internal readonly ulong Address;
        private readonly int length;
        private byte[] bytes;
        private bool freed;
        internal Region(ulong source, int length, bool existing)
        {
            this.length = length; bytes = Read(source, length);
            IntPtr address = existing ? P(source) : VirtualAlloc(IntPtr.Zero, new UIntPtr((uint)length), 0x3000, 4);
            if (address == IntPtr.Zero) throw new InvalidOperationException("private region allocation failed"); Address = unchecked((ulong)address.ToInt64());
            if (!existing) Marshal.Copy(bytes, 0, address, length);
        }
        internal void Release() { bytes = Read(Address, length); if (!VirtualFree(P(Address), UIntPtr.Zero, 0x8000)) throw new InvalidOperationException("private release failed"); freed = true; }
        internal void Restore()
        { if (!freed) return; if (VirtualAlloc(P(Address), new UIntPtr((uint)length), 0x3000, 4) != P(Address)) throw new InvalidOperationException("private restore failed"); Marshal.Copy(bytes, 0, P(Address), length); freed = false; }
        public void Dispose() { if (!freed) { VirtualFree(P(Address), UIntPtr.Zero, 0x8000); freed = true; } }
    }
    private static void Check(bool passed, string message) { ++checks; if (!passed) throw new InvalidOperationException(message); Log("PASS " + message); }
    private static void Reject(Action action, string message) { bool rejected = false; try { action(); } catch { rejected = true; } Check(rejected, message); }
    private static void Log(string line) { report.Add(line); Console.WriteLine(line); }
    private static T Get<T>(object value, string name) { return (T)value.GetType().GetField(name, Hidden).GetValue(value); }
    private static void Set(object value, string name, object data) { value.GetType().GetField(name, Hidden).SetValue(value, data); }
    private static IntPtr P(ulong value) { return new IntPtr(unchecked((long)value)); }
    private static byte[] Read(ulong address, int length) { byte[] bytes = new byte[length]; Marshal.Copy(P(address), bytes, 0, length); return bytes; }
    private static uint Read32(ulong address) { return unchecked((uint)Marshal.ReadInt32(P(address))); }
    private static void Write8(ulong address, byte value) { Marshal.WriteByte(P(address), value); }
    private static void Write32(ulong address, uint value) { Marshal.WriteInt32(P(address), unchecked((int)value)); }
    private static void Write64(ulong address, ulong value) { Marshal.WriteInt64(P(address), unchecked((long)value)); }
}
