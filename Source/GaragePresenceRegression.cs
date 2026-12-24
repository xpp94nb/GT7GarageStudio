using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Text;
using GT7GarageStudio;
using GT7Freecam;
using Microsoft.Win32.SafeHandles;

internal static class GaragePresenceRegression
{
    private const ulong Image = 0x140000000;
    private static int checks;
    private static readonly List<string> report = new List<string>();
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")] private static extern bool VirtualFree(IntPtr at, UIntPtr size, uint type);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    private static int Main()
    {
        try { foreach (bool second in new bool[] { false, true }) using (Fixture f = new Fixture(second)) Run(f); Log("PASS " + checks + " garage presence assertions; self-process memory only."); return 0; }
        catch (Exception error) { Log("FAIL " + error); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "garage-presence-regression-results.txt"), report.ToArray()); }
    }
    private sealed class Fixture : IDisposable
    {
        internal IntPtr Allocation, SettingsPage, UiPage;
        internal ulong Block, Component, Stage, Impl, Car, State, Source, Manager, Update, Context, Root, Panel, Face, FaceImpl, StageManager, StageList, StageEntries, RootEntries;
        internal GameBackend Backend; internal ProcessMemory Memory;
        internal readonly GarageLayout L;
        internal Fixture(bool second)
        {
            L = new GarageLayout(second);
            ulong settingsPage = (Image + L.ExposureSettings) & ~0xFFFFUL, uiPage = (Image + L.MenuInstance) & ~0xFFFFUL;
            Allocation = VirtualAlloc(IntPtr.Zero, new UIntPtr(0x100000), 0x3000, 4);
            SettingsPage = VirtualAlloc(P(settingsPage), new UIntPtr(0x10000), 0x3000, 4);
            UiPage = VirtualAlloc(P(uiPage), new UIntPtr(0x10000), 0x3000, 4);
            Check(Allocation != IntPtr.Zero && SettingsPage == P(settingsPage) && UiPage == P(uiPage), "allocated private fixture and fixed-address native globals");
            Block = A(Allocation); Component = Block; Stage = Block + 0x200; Impl = Block + 0x1000; Source = Block + 0x4000;
            Car = Block + 0x8000; State = Block + 0x10000; ulong owner = Block + 0x100, render = Block + 0x13000, parameters = Block + 0x14000, settings = Block + 0x1A000;
            U64(Component, Image + L.CarComponent); U64(Component + 8, owner); U64(Component + 0x20, Car); U64(owner + 0x48, Stage);
            U64(Stage, Image + L.Stage); U64(Stage + 8, Impl); U64(Impl + 0x198, Source); U64(Source, Image + L.Camera);
            F(Source + 0x28, 60); V3(Source + 0x38, 1, 2, 3); V3(Source + 0x44, 1, 2, 2); V3(Source + 0x50, 0, 1, 0);
            U64(Car + 0x2228, State); U64(Car + 0x60, render); U64(render + 0x138, parameters); F(parameters + L.LampScale, 1); U32(State + 0x1258, 1U << 14); U8(Car + L.MainOverride, 0x80);
            U64(Image + L.ExposureSettings, settings); F(settings + 0x10C, .25F);
            int pid; using (Process process = Process.GetCurrentProcess()) pid = process.Id;
            Memory = (ProcessMemory)FormatterServices.GetUninitializedObject(typeof(ProcessMemory));
            Set(Memory, "handle", new SafeFileHandle(OpenProcess(0x100438, false, pid), true)); Set(Memory, "Pid", pid); Set(Memory, "Base", Image); Set(Memory, "Layout", L);
            Bindings binding = new Bindings { Component = Component, Owner = owner, Stage = Stage, Impl = Impl, Camera = Source, Car = Car, State = State, Render = render, Parameters = parameters, Exposure = settings + 0x10C };
            Backend = (GameBackend)Activator.CreateInstance(typeof(GameBackend), BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { Memory, binding, new Features { headlamps = true } }, null);
            StageManager = Block + 0x20000; FaceImpl = Block + 0x22000; StageList = Block + 0x24000; StageEntries = Block + 0x25000;
            ulong path = Block + 0x26000, project = Block + 0x27000;
            byte[] text = Encoding.ASCII.GetBytes("/stage/Menu/Home_Garage_01/Home_Garage_01.evs"); Marshal.Copy(text, 0, P(path), text.Length);
            U64(Impl + 0xC70, path); U64(Impl + 0xC80, (ulong)text.Length); U64(Impl + 0xC88, 128);
            U64(Impl + 0xCD8, FaceImpl + 0x28); U64(Impl + 0xFF0, StageManager);
            U64(StageManager, Image + L.StageManager); U8(StageManager + 0xC31, 1); U64(StageManager + 0x238, StageList);
            U64(StageList + 0x10, StageEntries); U64(StageList + 0x18, StageEntries + 0x48); U64(StageEntries, Stage);
            Manager = Block + 0x30000; Update = Block + 0x31000; Context = Block + 0x50000;
            Root = Block + 0x60000; Panel = Block + 0x61000; Face = Block + 0x62000; RootEntries = Block + 0x71000;
            U64(Image + L.MenuInstance, Manager); U64(Manager, Image + L.MenuManager); U64(Manager + 0xA8, Update);
            U64(Update, Image + L.MenuUpdate); U64(Update + 0x20, Manager); U32(Update + 0x6D8, 1); U64(Update + 0x6A8, Context);
            U64(Context, Image + L.RenderContext); U64(Context + 0x20, Update); U32(Context + 0x50, 0); U8(Context + 0x366, 1);
            U64(Context + 0x200, RootEntries); U64(Context + 0x208, RootEntries + 8); U64(RootEntries, Root);
            Widget(Root, L.RootWindow, 1, project); Widget(Panel, second ? 0x57517A0UL : 0x53519E0UL, 2, project); Widget(Face, L.SceneFace, 3, project);
            if (second) { U64(project, Image + 0x574DBA0); Child(project, Block + 0x70200, Root); }
            Child(Root, Block + 0x70000, Panel); Child(Panel, Block + 0x70100, Face);
            U64(FaceImpl, Image + L.FaceImpl); U64(FaceImpl + 0x10, StageManager); U64(FaceImpl + 0x280, Root); U64(FaceImpl + 0x288, Face); U64(Face + L.SceneLink, FaceImpl);
            Set(Backend, "garagePresence", GaragePresence.Capture(Memory, binding));
        }
        private void Widget(ulong at, ulong table, ulong id, ulong project)
        { U64(at, Image + table); U64(at + 0x20, id); U64(at + (ulong)L.WidgetProject, project); U64(at + (ulong)L.WidgetContext, Context); U32(at + L.VisibilityFlags, 0x40000000); }
        private void Child(ulong parent, ulong list, ulong child)
        { U64(parent + (ulong)L.WidgetChildren, list); U64(list, Image + L.ChildList); U64(list + 8, parent); U64(list + 0x10, child); U64(list + 0x18, child); U64(child + (ulong)L.WidgetList, list); U64(child + (ulong)L.WidgetParent, parent); }
        public void Dispose()
        { if (Backend != null) Backend.Dispose(); if (Allocation != IntPtr.Zero) VirtualFree(Allocation, UIntPtr.Zero, 0x8000); if (SettingsPage != IntPtr.Zero) VirtualFree(SettingsPage, UIntPtr.Zero, 0x8000); if (UiPage != IntPtr.Zero) VirtualFree(UiPage, UIntPtr.Zero, 0x8000); }
    }
    private static void Run(Fixture f)
    {
        Check(f.Backend.SceneValid() && f.Memory.WriteCount == 0, "native Stage/SceneFace/UI ownership closes without writes");
        if (f.L.Is20)
        {
            U64(f.Block + 0x27000, 0);
            Check(!f.Backend.SceneValid(), "2.0 requires an intact outer project");
            U64(f.Block + 0x27000, Image + 0x574DBA0);
            U32(f.Panel + 0x24C, 0x40000000);
            U32(f.Panel + 0x240, 0);
            Check(!f.Backend.SceneValid(), "legacy visibility cannot activate a hidden 2.0 garage");
            U32(f.Panel + 0x240, 0x40000000);
        }
        U64(f.Face + f.L.SceneLink, 0); GaragePresence token; bool known;
        Check(GaragePresence.TryCapture(f.Memory, f.Backend.Binding, out token, out known) && !known && token == null,
            "an unrecognized optional native layout is explicit unknown, not a hard connection rejection");
        Set(f.Backend, "garagePresence", null); Set(f.Backend, "garageActivityKnown", false);
        Check(f.Backend.SceneValid() && !f.Backend.GarageActivityKnown, "unknown layout retains original verified structural controls");
        U64(f.Face + f.L.SceneLink, f.FaceImpl);
        Check(f.Backend.SceneValid() && f.Backend.GarageActivityKnown, "a later recognized active chain latches strict presence validation");
        U64(f.Face + f.L.SceneLink, 0);
        Check(!f.Backend.SceneValid() && f.Backend.GarageActivityKnown, "a formerly recognized chain never silently degrades back to unknown");
        U64(f.Face + f.L.SceneLink, f.FaceImpl);
        U32(f.Panel + f.L.VisibilityFlags, 0); Check(!f.Backend.SceneValid(), "hidden garage ancestor invalidates a structurally cached scene");
        Check(!GaragePresence.TryCapture(f.Memory, f.Backend.Binding, out token, out known) && known,
            "a proved inactive page remains distinct from unknown layout");
        int writes = f.Memory.WriteCount; Reject(delegate { f.Backend.SetHeadlamp(4); }, "inactive garage rejects new lamp control"); Check(f.Memory.WriteCount == writes && !f.Backend.HasPendingChanges, "inactive control creates no journal and writes nothing");
        U32(f.Panel + f.L.VisibilityFlags, 0x40000000); f.Backend.SetHeadlamp(4); U32(f.Panel + f.L.VisibilityFlags, 0);
        Check(!f.Backend.SceneValid() && f.Backend.HasPendingChanges, "leaving a page retains original mutations for recovery");
        Check(String.IsNullOrEmpty(f.Backend.RestoreAll()) && !f.Backend.HasPendingChanges && f.Backend.HeadlampMode == 1, "inactive page still restores owned old car state");
        Check(f.Memory.U8(f.Car + f.L.MainOverride) == 0x80, "independent recovery preserves shared brake override bit"); U32(f.Panel + f.L.VisibilityFlags, 0x40000000);
        U64(f.Context + 0x208, f.RootEntries); Check(!f.Backend.SceneValid(), "root removed from current active vector is inactive"); U64(f.Context + 0x208, f.RootEntries + 8);
        U8(f.Context + 0x366, 0); Check(!f.Backend.SceneValid(), "disabled native context is inactive"); U8(f.Context + 0x366, 1);
        U8(f.StageManager + 0xC31, 0); Check(!f.Backend.SceneValid(), "stage manager not ready is inactive"); U8(f.StageManager + 0xC31, 1);
        U64(f.StageEntries, 0); Check(!f.Backend.SceneValid(), "cached Stage absent from owner stage vector is inactive"); U64(f.StageEntries, f.Stage);
        U64(f.StageList + 0x18, f.StageEntries + 0x90); U64(f.StageEntries + 0x48, f.Stage); Check(!f.Backend.SceneValid(), "duplicate native stage ownership is rejected"); U64(f.StageList + 0x18, f.StageEntries + 0x48);
        U64(f.Face + 0x20, 99); Check(!f.Backend.SceneValid(), "SceneFace instance replacement invalidates the captured presence token"); U64(f.Face + 0x20, 3);
        U64(f.Face + f.L.SceneLink, 0); Check(!f.Backend.SceneValid(), "broken SceneFace back-reference is rejected"); U64(f.Face + f.L.SceneLink, f.FaceImpl);
        U64(f.Panel + (ulong)f.L.WidgetChildren, 0); Check(!f.Backend.SceneValid(), "detached widget parent list cannot keep a cached face active"); U64(f.Panel + (ulong)f.L.WidgetChildren, f.Block + 0x70100);
        Check(f.Backend.SceneValid(), "same intact garage can become active again after page return");
        f.Backend.SetHeadlamp(3); SafeFileHandle full = Field<SafeFileHandle>(f.Memory, "handle");
        using (SafeFileHandle unreadable = new SafeFileHandle(OpenProcess(0x100000, false, f.Memory.Pid), true))
        {
            Set(f.Memory, "handle", unreadable);
            try { writes = f.Memory.WriteCount; Check(!f.Backend.SceneValid(), "unreadable active game reports unavailable"); Check(!String.IsNullOrEmpty(f.Backend.RestoreAll()) && f.Backend.HasPendingChanges && f.Memory.WriteCount == writes, "transient read failure preserves pending recovery without writes"); }
            finally { Set(f.Memory, "handle", full); }
        }
        Check(String.IsNullOrEmpty(f.Backend.RestoreAll()) && !f.Backend.HasPendingChanges && f.Backend.HeadlampMode == 1, "restoration retries once original handle access returns");
        f.Backend.SetHeadlamp(2); f.Backend.SetExposure(1); U64(f.Face + 0x20, 99); writes = f.Memory.WriteCount; f.Backend.RestoreAll();
        Check(f.Memory.WriteCount == writes + 1 && !f.Backend.HasPendingChanges && f.Backend.HeadlampMode == 2 && Math.Abs(f.Backend.Exposure - .25F) < .0001F,
            "SceneFace ABA replacement skips old car mutations while independently restoring global exposure");
        U64(f.Face + 0x20, 3); U32(f.State + 0x1258, 1U << 14); U8(f.Car + f.L.MainOverride, 0x80);
        f.Backend.SetHeadlamp(3); U64(f.Root + 0x20, 99); writes = f.Memory.WriteCount; f.Backend.RestoreAll();
        Check(f.Memory.WriteCount == writes && !f.Backend.HasPendingChanges && f.Backend.HeadlampMode == 3,
            "root ABA replacement skips obsolete scene journals even when all car pointers still match");
        U64(f.Root + 0x20, 1); U32(f.State + 0x1258, 1U << 14); U8(f.Car + f.L.MainOverride, 0x80);
        f.Backend.SetHeadlamp(4); U64(f.Component, Image + 0x5414A78); writes = f.Memory.WriteCount; f.Backend.RestoreAll();
        Check(f.Memory.WriteCount == writes && !f.Backend.HasPendingChanges, "explicitly replaced old component skips its obsolete mutation addresses"); U64(f.Component, Image + f.L.CarComponent);
    }
    private static void Check(bool condition, string text) { ++checks; if (!condition) throw new InvalidOperationException(text); Log("PASS " + text); }
    private static void Reject(Action action, string text) { bool rejected = false; try { action(); } catch { rejected = true; } Check(rejected, text); }
    private static void Log(string text) { report.Add(text); Console.WriteLine(text); }
    private static void Set(object value, string name, object data) { value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(value, data); }
    private static T Field<T>(object value, string name) { return (T)value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(value); }
    private static IntPtr P(ulong value) { return new IntPtr(unchecked((long)value)); }
    private static ulong A(IntPtr value) { return unchecked((ulong)value.ToInt64()); }
    private static void U64(ulong address, ulong value) { Marshal.WriteInt64(P(address), unchecked((long)value)); }
    private static void U32(ulong address, uint value) { Marshal.WriteInt32(P(address), unchecked((int)value)); }
    private static void U8(ulong address, byte value) { Marshal.WriteByte(P(address), value); }
    private static void F(ulong address, float value) { byte[] data = BitConverter.GetBytes(value); Marshal.Copy(data, 0, P(address), 4); }
    private static void V3(ulong address, float x, float y, float z) { F(address, x); F(address + 4, y); F(address + 8, z); }
}
