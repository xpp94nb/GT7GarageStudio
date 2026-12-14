using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using GT7GarageStudio;
using Microsoft.Win32.SafeHandles;

// Synthetic UI trees and handles always belong to THIS executable.
internal static class HudVisibilityRegression
{
    private const ulong Base = 0x140000000;
    private const uint Visible = 0x40000000;
    private static int checks;
    private static readonly List<string> report = new List<string>();
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll")] private static extern bool VirtualFree(IntPtr at, UIntPtr size, uint type);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    private static int Main()
    {
        try { using (Fixture f = new Fixture()) Run(f); Log("PASS " + checks + " HUD assertions; self-process memory only."); return 0; }
        catch (Exception error) { Log("FAIL " + error); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hud-visibility-regression-results.txt"), report.ToArray()); }
    }
    private sealed class Fixture : IDisposable
    {
        internal IntPtr Allocation, SettingsPage, UiPage;
        internal ulong Block, Component, Source, Parameters, Manager, Update, Context, Root, Scene, Panel, Text, Pie, Cursor, CursorImage, ExtraScene;
        internal ulong Resident, ResidentText, Loading, LoadingImage, CameraPoints, MarkerImage, EmptyContainer;
        internal GameBackend Backend; internal ProcessMemory Memory; internal HudVisibilityController Hud; internal double Time;
        internal Fixture()
        {
            Allocation = VirtualAlloc(IntPtr.Zero, new UIntPtr(0x100000), 0x3000, 4);
            SettingsPage = VirtualAlloc(P(0x145910000), new UIntPtr(0x10000), 0x3000, 4);
            UiPage = VirtualAlloc(P(0x1462F0000), new UIntPtr(0x10000), 0x3000, 4);
            Check(Allocation != IntPtr.Zero && SettingsPage == P(0x145910000) && UiPage == P(0x1462F0000), "allocated self-process UI and scene fixtures");
            Block = A(Allocation); Component = Block; Source = Block + 0x4000; Parameters = Block + 0x14000;
            ulong entity = Block + 0x100, stage = Block + 0x200, impl = Block + 0x1000, car = Block + 0x8000, state = Block + 0x10000, render = Block + 0x13000, settings = Block + 0x1A000;
            U64(Component, Base + 0x5414A70); U64(Component + 8, entity); U64(Component + 0x20, car);
            U64(entity + 0x48, stage); U64(stage, Base + 0x5419688); U64(stage + 8, impl); U64(impl + 0x198, Source);
            U64(Source, Base + 0x54141E0); F(Source + 0x28, 60); V3(Source + 0x38, 1, 2, 3); V3(Source + 0x44, 1, 2, 2); V3(Source + 0x50, 0, 1, 0);
            U64(car + 0x2228, state); U64(car + 0x60, render); U64(render + 0x138, Parameters); F(Parameters + 0x4DE0, 1); U32(state + 0x1258, 1U << 14);
            U64(Base + 0x5916D40, settings); F(settings + 0x10C, .25F);
            int pid; using (Process p = Process.GetCurrentProcess()) pid = p.Id;
            Memory = (ProcessMemory)FormatterServices.GetUninitializedObject(typeof(ProcessMemory));
            Set(Memory, "handle", new SafeFileHandle(OpenProcess(0x100438, false, pid), true)); Set(Memory, "Base", Base); Set(Memory, "Pid", pid);
            Bindings binding = new Bindings { Component = Component, Owner = entity, Stage = stage, Impl = impl, Camera = Source, Car = car, State = state, Render = render, Parameters = Parameters, Exposure = settings + 0x10C };
            Backend = (GameBackend)Activator.CreateInstance(typeof(GameBackend), BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { Memory, binding, new Features() }, null);
            Manager = Block + 0x30000; Update = Block + 0x31000; Context = Block + 0x50000; Root = Block + 0x60000; Scene = Block + 0x61000;
            Panel = Block + 0x62000; Text = Block + 0x63000; Pie = Block + 0x64000; Cursor = Block + 0x65000; CursorImage = Block + 0x66000; ExtraScene = Block + 0x67000;
            Resident = Block + 0x68000; ResidentText = Block + 0x69000; Loading = Block + 0x6A000; LoadingImage = Block + 0x6B000;
            CameraPoints = Block + 0x6C000; MarkerImage = Block + 0x6D000; EmptyContainer = Block + 0x6E000;
            U64(Base + 0x62F7970, Manager); U64(Manager, Base + 0x534C0B0); U64(Manager + 0xA8, Update);
            U64(Update, Base + 0x5358BE8); U64(Update + 0x20, Manager); U32(Update + 0x6D8, 1); U64(Update + 0x6A8, Context);
            U64(Context, Base + 0x5388740); U64(Context + 0x20, Update); U32(Context + 0x50, 0); U64(Context + 0x200, Block + 0x72000); U64(Context + 0x208, Block + 0x72010); U64(Block + 0x72000, Root); U64(Block + 0x72008, Resident); U64(Context + 0x708, Cursor);
            Widget(Root, 0x53509B0, 1); Widget(Scene, 0x512B468, 2); Widget(Panel, 0x53519E0, 3); Widget(Text, 0x53533C8, 4);
            Widget(Pie, 0x537A3C8, 5); Widget(Cursor, 0x53509B0, 6); Widget(CursorImage, 0x534A2D0, 7); Widget(ExtraScene, 0x512B468, 8);
            Widget(Resident, 0x53509B0, 9); Widget(ResidentText, 0x53533C8, 10); Widget(Loading, 0x53519E0, 11); Widget(LoadingImage, 0x534A2D0, 12);
            Widget(CameraPoints, 0x536CE78, 13); Widget(MarkerImage, 0x534A2D0, 14); Widget(EmptyContainer, 0x536CE78, 15);
            Children(Root, Block + 0x70000, Scene, Panel, Loading, CameraPoints, EmptyContainer); Children(Panel, Block + 0x70040, Text, Pie); Children(Cursor, Block + 0x70080, CursorImage);
            Children(Resident, Block + 0x70140, ResidentText); Children(Loading, Block + 0x70180, LoadingImage); Children(CameraPoints, Block + 0x701C0, MarkerImage);
            U64(Pie + 0x178, Block + 0x70100); U64(Block + 0x70100, Base + 0x537A9B8); U64(Block + 0x70108, Pie); U64(Block + 0x70110, Block + 0x6F000); U64(Block + 0x70118, Block + 0x6F000);
            U64(Block + 0x6F000, 0x1234); // PieSeries payload must never be read as mWidget.
            Hud = new HudVisibilityController(Backend, delegate { return Time; });
        }
        internal void Widget(ulong address, ulong vt, uint identity)
        {
            U64(address, Base + vt); U64(address + 0x20, identity); U64(address + 0x28, Block + 0x74000 + identity * 0x10);
            U64(address + 0x30, Block + 0x73000); U64(address + 0x80, Context); U32(address + 0x24C, Visible | 0x01000001); U32(address + 0x250, 0xA55A1234);
        }
        internal void Children(ulong parent, ulong list, params ulong[] children)
        {
            U64(parent + 0x178, list); U64(list, Base + 0x5348538); U64(list + 8, parent); U64(list + 0x10, children.Length == 0 ? 0 : children[0]); U64(list + 0x18, children.Length == 0 ? 0 : children[children.Length - 1]);
            for (int i = 0; i < children.Length; ++i)
            { ulong child = children[i]; U64(child + 0xA0, list); U64(child + 0xA8, parent); U64(child + 0xB0, i == 0 ? 0 : children[i - 1]); U64(child + 0xB8, i + 1 == children.Length ? 0 : children[i + 1]); }
        }
        public void Dispose()
        {
            try { if (Hud != null) Hud.Restore(); } catch { }
            if (Memory != null) Memory.Dispose();
            if (Allocation != IntPtr.Zero) VirtualFree(Allocation, UIntPtr.Zero, 0x8000);
            if (SettingsPage != IntPtr.Zero) VirtualFree(SettingsPage, UIntPtr.Zero, 0x8000);
            if (UiPage != IntPtr.Zero) VirtualFree(UiPage, UIntPtr.Zero, 0x8000);
        }
    }
    private static void Run(Fixture f)
    {
        Check(f.Backend.SceneValid() && f.Memory.WriteCount == 0 && !f.Hud.Enabled && !f.Hud.HasPendingChanges, "HUD starts inactive without modifying the scene");
        f.Hud.Enable();
        Check(f.Hud.Enabled && f.Hud.HasPendingChanges && !On(f.Text) && !On(f.Pie) && !On(f.CursorImage), "verified drawable leaves hide in main UI and CursorProject");
        Check(On(f.Root) && On(f.Scene) && On(f.Panel) && On(f.Cursor), "all root windows including CursorRoot and all 3D ancestors remain visible");
        Check(On(f.Resident) && On(f.Loading) && On(f.CameraPoints) && On(f.EmptyContainer), "ResidentRoot, LoadingScreens, CameraPoints and empty layout containers stay visible");
        Check(!On(f.ResidentText) && !On(f.LoadingImage) && !On(f.MarkerImage), "service-container graphics hide at their leaves without disabling service owners");
        Check(R32(f.Text + 0x250) == 0xA55A1234 && f.Memory.WriteCount == 6 && !f.Backend.HasPendingChanges, "only six owned visibility bytes change and lighting journal stays independent");
        U32(f.Text + 0x24C, R32(f.Text + 0x24C) | Visible | 0x20); f.Time = .1; f.Hud.Update();
        Check(On(f.Text), "camera ticks within 250 ms do not rescan or rewrite the leaf set");
        f.Time = .25; f.Hud.Update();
        Check(!On(f.Text) && (R32(f.Text + 0x24C) & 0x20) != 0, "bounded enforcement clears only the owned visible bit");
        f.Hud.Enable(); Check(!On(f.Text), "repeated Enable preserves original restore masks");
        U64(f.Source, Base + 0x54141E8); Check(!f.Backend.SceneValid(), "synthetic camera ownership can independently fail");
        Check(String.IsNullOrEmpty(f.Hud.Restore()) && On(f.Text) && On(f.CursorImage) && !f.Hud.HasPendingChanges, "HUD restores by its own UI owner even when camera validation fails"); U64(f.Source, Base + 0x54141E0);
        Check((R32(f.Text + 0x24C) & 0x20) != 0, "HUD restore preserves concurrent unrelated style flags");
        U32(f.Text + 0x24C, R32(f.Text + 0x24C) & ~Visible); f.Hud.Enable(); U32(f.Text + 0x24C, R32(f.Text + 0x24C) | Visible); f.Time += .25; f.Hud.Update(); f.Hud.Restore();
        Check(!On(f.Text) && On(f.CursorImage), "initially hidden leaves retain their first invisible original"); U32(f.Text + 0x24C, R32(f.Text + 0x24C) | Visible);
        f.Hud.Enable(); f.Children(f.Text, f.Block + 0x70200, f.ExtraScene); f.Time += .25; f.Hud.Update();
        Check(On(f.Panel) && On(f.Text) && On(f.ExtraScene) && !On(f.Pie), "a former drawable leaf acquiring a scene is restored before further hiding"); f.Hud.Restore();
        Check(On(f.Text) && On(f.Pie), "changed leaf journals restore their first originals"); U64(f.Text + 0x178, 0);
        int writes = f.Memory.WriteCount; U64(f.Text, Base + 0x534A2D8); Reject(delegate { f.Hud.Enable(); }, "unknown widget vtable rejects the entire discovery"); Check(f.Memory.WriteCount == writes && !f.Hud.HasPendingChanges, "unverified widget topology causes zero partial writes"); U64(f.Text, Base + 0x53533C8);
        U64(f.Panel + 0xB0, 0); Reject(delegate { f.Hud.Enable(); }, "broken sibling backlinks reject discovery"); Check(f.Memory.WriteCount == writes, "broken sibling chain writes nothing"); U64(f.Panel + 0xB0, f.Scene);
        U64(f.Scene, Base + 0x534A2D0); Reject(delegate { f.Hud.Enable(); }, "a scene without a proved 3D face cannot be hidden"); Check(f.Memory.WriteCount == writes, "missing 3D protection is a zero-write failure"); U64(f.Scene, Base + 0x512B468);
        SafeFileHandle full = Field<SafeFileHandle>(f.Memory, "handle");
        using (SafeFileHandle readOnly = new SafeFileHandle(OpenProcess(0x100410, false, f.Memory.Pid), true))
        {
            Set(f.Memory, "handle", readOnly); try { Reject(delegate { f.Hud.Enable(); }, "write denial interrupts HUD activation"); Check(f.Hud.HasPendingChanges, "activation write failure retains first originals"); } finally { Set(f.Memory, "handle", full); }
        }
        Check(String.IsNullOrEmpty(f.Hud.Restore()) && !f.Hud.HasPendingChanges && On(f.Text) && On(f.CursorImage), "failed activation can be restored and retried");
        f.Hud.Enable();
        using (SafeFileHandle unreadable = new SafeFileHandle(OpenProcess(0x100000, false, f.Memory.Pid), true))
        {
            Set(f.Memory, "handle", unreadable); try { writes = f.Memory.WriteCount; Check(!String.IsNullOrEmpty(f.Hud.Restore()) && f.Hud.HasPendingChanges && f.Memory.WriteCount == writes, "read failure keeps HUD journal without stale writes"); } finally { Set(f.Memory, "handle", full); }
        }
        Check(String.IsNullOrEmpty(f.Hud.Restore()) && On(f.Text) && On(f.CursorImage), "read-access recovery restores pending UI masks");
        f.Hud.Enable();
        using (SafeFileHandle readOnly = new SafeFileHandle(OpenProcess(0x100410, false, f.Memory.Pid), true))
        { Set(f.Memory, "handle", readOnly); try { Check(!String.IsNullOrEmpty(f.Hud.Restore()) && f.Hud.HasPendingChanges, "restore write denial preserves independent UI journal"); } finally { Set(f.Memory, "handle", full); } }
        Check(String.IsNullOrEmpty(f.Hud.Restore()) && !f.Hud.HasPendingChanges, "HUD restoration retries after write access returns");
        f.Hud.Enable(); U64(f.Panel + 0x20, 0x999); writes = f.Memory.WriteCount; string replacement = f.Hud.Restore();
        Check(!String.IsNullOrEmpty(replacement) && On(f.Panel) && !On(f.Text) && !On(f.Pie) && On(f.CursorImage) && f.Memory.WriteCount == writes + 4 && !f.Hud.HasPendingChanges, "replaced ancestor tokens skip its detached leaves while independent UI restores"); U64(f.Panel + 0x20, 3); U32(f.Text + 0x24C, R32(f.Text + 0x24C) | Visible); U32(f.Pie + 0x24C, R32(f.Pie + 0x24C) | Visible);
        f.Hud.Enable(); U64(Base + 0x62F7970, f.Manager + 8); writes = f.Memory.WriteCount; f.Hud.Restore();
        Check(f.Memory.WriteCount == writes && !f.Hud.HasPendingChanges, "replaced UI manager skips all detached widget addresses"); U64(Base + 0x62F7970, f.Manager);
        foreach (ulong address in new ulong[] { f.Text, f.Pie, f.ResidentText, f.LoadingImage, f.MarkerImage, f.CursorImage }) U32(address + 0x24C, R32(address + 0x24C) | Visible);
        f.Hud.Enable(); writes = f.Memory.WriteCount; f.Hud.Update(); f.Hud.Restore();
        Check(On(f.Text) && On(f.CursorImage) && On(f.Cursor) && On(f.Scene) && On(f.Resident) && On(f.Panel) && !f.Backend.HasPendingChanges && f.Memory.WriteCount == writes + 6, "unchanged enforcement writes nothing and final restore returns all independent masks");
    }
    private static bool On(ulong a) { return (R32(a + 0x24C) & Visible) != 0; }
    private static void Check(bool condition, string text) { ++checks; if (!condition) throw new InvalidOperationException(text); Log("PASS " + text); }
    private static void Reject(Action action, string text) { bool rejected = false; try { action(); } catch { rejected = true; } Check(rejected, text); }
    private static void Log(string text) { report.Add(text); Console.WriteLine(text); }
    private static void Set(object value, string name, object data) { value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(value, data); }
    private static T Field<T>(object value, string name) { return (T)value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(value); }
    private static IntPtr P(ulong a) { return new IntPtr(unchecked((long)a)); }
    private static ulong A(IntPtr p) { return unchecked((ulong)p.ToInt64()); }
    private static void U64(ulong a, ulong x) { Marshal.WriteInt64(P(a), unchecked((long)x)); }
    private static void U32(ulong a, uint x) { Marshal.WriteInt32(P(a), unchecked((int)x)); }
    private static uint R32(ulong a) { return unchecked((uint)Marshal.ReadInt32(P(a))); }
    private static void F(ulong a, float x) { byte[] b = BitConverter.GetBytes(x); Marshal.Copy(b, 0, P(a), 4); }
    private static void V3(ulong a, float x, float y, float z) { F(a, x); F(a + 4, y); F(a + 8, z); }
}
