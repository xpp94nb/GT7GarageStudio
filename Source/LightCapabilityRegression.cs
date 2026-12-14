using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using GT7GarageStudio;
using Microsoft.Win32.SafeHandles;

// Only synthetic objects and a read-only handle to THIS executable are used.
// No game discovery, GT7 connection, remote thread, or game write is performed.
internal static class LightCapabilityRegression
{
    private static int checks;
    private static readonly List<string> report = new List<string>();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr size, uint allocation, uint protection);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFree(IntPtr at, UIntPtr size, uint type);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    private static int Main()
    {
        try
        {
            using (Fixture fixture = new Fixture()) Test(fixture);
            Check(LightCapabilities.Read(null).Fog == LightEquipment.Unknown, "no session is unknown");
            Check(LightCapabilities.Unknown("not loaded").Special == LightEquipment.Unknown, "unknown special remains unknown");
            Check(LightCapabilities.Describe(LightEquipment.Equipped) == "已配备" &&
                LightCapabilities.Describe(LightEquipment.NotEquipped) == "未配备" &&
                LightCapabilities.Describe(LightEquipment.Unknown) == "未知", "three distinct readable labels");
            Log("PASS " + checks + " capability assertions; only self-process memory used.");
            return 0;
        }
        catch (Exception error) { Log("FAIL " + error); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "light-capability-regression-results.txt"), report.ToArray()); }
    }

    private static void Test(Fixture f)
    {
        Check(f.Backend.SceneValid(), "synthetic current vehicle is a valid scene");
        LightCapabilities result = LightCapabilities.Read(f.Backend);
        Check(result.CarCode == 200 && result.Fog == LightEquipment.Equipped && result.Rain == LightEquipment.NotEquipped &&
            result.Rank == LightEquipment.Equipped && result.Flash == LightEquipment.NotEquipped, "exact current-car lookup preserves four independent flags");
        Check(result.Special == LightEquipment.Unknown && result.Description.Contains("200"), "unproven special capability stays unknown and description identifies code");
        f.Flags(0, 0, 0, 0); result = LightCapabilities.Read(f.Backend);
        Check(result.Fog == LightEquipment.NotEquipped && result.Rain == LightEquipment.NotEquipped &&
            result.Rank == LightEquipment.NotEquipped && result.Flash == LightEquipment.NotEquipped, "successful zero-valued record is authoritative not-equipped");
        f.U8(f.Image + 0x63CABD0, 0); Unknown(f, "uninitialized cache does not turn zero-filled records into not-equipped");
        f.U8(f.Image + 0x63CABD0, 1); f.Flags(1, 0, 1, 0);
        f.U64(f.Handle, 0); Unknown(f, "unloaded native table handle ignores populated row vector"); f.U64(f.Handle, f.Block + 0xF000);
        f.U64(f.Provider + 0x10, f.Image + 0x23F9048); Unknown(f, "foreign database provider is unknown"); f.U64(f.Provider + 0x10, f.Image + 0x23F9040);
        f.U32(f.Header + 0x208, 201); Unknown(f, "nearby but absent code never inherits previous model flags"); f.U32(f.Header + 0x208, 200);
        f.U32(f.Entries + 0x20, 150); Unknown(f, "unsorted vector is not accepted"); f.U32(f.Entries + 0x20, 300);
        f.U32(f.Entries + 0x20, 200); Unknown(f, "duplicate code is ambiguous"); f.U32(f.Entries + 0x20, 300);
        f.U64(f.Image + 0x63CBFB0, f.Entries); Unknown(f, "empty cache is unknown"); f.End();
        f.U64(f.Image + 0x63CBFB0, f.Entries - 0x10); Unknown(f, "reversed cache bounds are unknown"); f.End();
        f.U64(f.Image + 0x63CBFB0, f.Entries + 0x31); Unknown(f, "non-entry cache range is unknown"); f.End();
        f.U64(f.Image + 0x63CBFB0, f.Entries + 65537UL * 0x10); Unknown(f, "oversized cache is bounded"); f.End();
        for (int i = 0; i < 4; ++i)
        {
            f.U8(f.Row + 0x71 + (ulong)i, 2); Unknown(f, "invalid boolean " + i + " is unknown"); f.Flags(1, 0, 1, 0);
        }
        f.U64(f.Entries + 0x18, 0); Unknown(f, "missing matched row is unknown"); f.U64(f.Entries + 0x18, f.Row);
        f.U32(f.Car + 0x6D54, UInt32.MaxValue); Unknown(f, "negative native vehicle index is unknown"); f.U32(f.Car + 0x6D54, 0);
        f.U32(f.Car + 0x6D54, 24); Unknown(f, "vehicle index 24 is outside native buffer"); f.U32(f.Car + 0x6D54, 0);
        f.U64(f.Stub, f.Image + 0x541C460); Unknown(f, "foreign vehicle-buffer class is unknown"); f.U64(f.Stub, f.Image + 0x541C458);
        f.U64(f.Image + 0x541C458 + 0xF0, f.Image + 0x21A8CE8); Unknown(f, "replaced buffer getter is unknown"); f.U64(f.Image + 0x541C458 + 0xF0, f.Image + 0x21A8CE0);
        f.U64(f.Vehicle, f.Image + 0x54525C0); Unknown(f, "a different status class cannot impersonate CarObject"); f.U64(f.Vehicle, f.Image + 0x544D510);
        f.U64(f.Image + 0x544D510 + 0x540, f.Image + 0x5DE4F8); Unknown(f, "replaced parameter getter is unknown"); f.U64(f.Image + 0x544D510 + 0x540, f.Image + 0x5DE4F0);
        f.U64(f.Parameter, 0); Unknown(f, "unreadable current parameter header is non-fatal"); f.U64(f.Parameter, f.Header);
        f.U64(f.Component + 0x20, f.Car + 8); Unknown(f, "changed scene is unknown"); f.U64(f.Component + 0x20, f.Car);
        // An attractive but unproved staticData+20 value must have no influence.
        f.U64(f.Car + 0x2220, f.Block + 0x11000); f.U32(f.Block + 0x11020, 300);
        result = LightCapabilities.Read(f.Backend);
        Check(result.CarCode == 200 && result.Fog == LightEquipment.Equipped, "unproved static-data field does not override native car-parameter identity");
        for (int i = 0; i < 25; ++i) LightCapabilities.Read(f.Backend);
        Check(f.Memory.WriteCount == 0, "all successful, unavailable, malformed, and repeated capability reads perform zero writes");
    }

    private static void Unknown(Fixture f, string message)
    {
        LightCapabilities value = LightCapabilities.Read(f.Backend);
        Check(value.Fog == LightEquipment.Unknown && value.Rain == LightEquipment.Unknown &&
            value.Rank == LightEquipment.Unknown && value.Flash == LightEquipment.Unknown && value.Special == LightEquipment.Unknown, message);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly IntPtr imageAllocation, objectAllocation;
        internal readonly ulong Image, Block, Component, Car, Stub, Vehicle, Parameter, Header, Provider, Handle, Entries, Row;
        internal readonly ProcessMemory Memory;
        internal readonly GameBackend Backend;

        internal Fixture()
        {
            imageAllocation = VirtualAlloc(IntPtr.Zero, new UIntPtr(0x6400000), 0x3000, 4);
            objectAllocation = VirtualAlloc(IntPtr.Zero, new UIntPtr(0x20000), 0x3000, 4);
            if (imageAllocation == IntPtr.Zero || objectAllocation == IntPtr.Zero) throw new InvalidOperationException("Could not allocate self-process fixtures.");
            Image = Address(imageAllocation); Block = Address(objectAllocation);
            Component = Block; ulong owner = Block + 0x100, stage = Block + 0x200, impl = Block + 0x1000;
            ulong camera = Block + 0x3000; Car = Block + 0x4000;
            ulong state = Block + 0xB000, render = Block + 0xD000, parameters = Block + 0x12000, settings = Block + 0x18000;
            Stub = Block + 0x19000; ulong buffer = Block + 0x1A000; Vehicle = Block + 0x1B000;
            Parameter = Block + 0x1C000; Header = Block + 0x1D000;
            U64(Component, Image + 0x5414A70); U64(Component + 8, owner); U64(Component + 0x20, Car);
            U64(owner + 0x48, stage); U64(stage, Image + 0x5419688); U64(stage + 8, impl); U64(impl + 0x198, camera);
            U64(camera, Image + 0x54141E0); F32(camera + 0x28, 60);
            F32(camera + 0x38, 1); F32(camera + 0x3C, 2); F32(camera + 0x40, 3);
            F32(camera + 0x44, 1); F32(camera + 0x48, 2); F32(camera + 0x4C, 2); F32(camera + 0x54, 1);
            U64(Car + 0x2228, state); U64(Car + 0x60, render); U64(render + 0x138, parameters); F32(parameters + 0x4DE0, 1);
            U64(Image + 0x5916D40, settings); F32(settings + 0x10C, .25F);
            U64(impl + 0x4B8, Stub); U64(Stub, Image + 0x541C458); U64(Stub + 8, buffer);
            U64(Image + 0x541C458 + 0xF0, Image + 0x21A8CE0); U32(Car + 0x6D54, 0); U64(buffer + 0x648, Vehicle);
            U64(Vehicle, Image + 0x544D510); U64(Image + 0x544D510 + 0x540, Image + 0x5DE4F0);
            U64(Vehicle + 0x10, Parameter); U64(Parameter, Header); U32(Header + 0x208, 200);
            Provider = Block + 0xE000; Handle = Block + 0xE100; ulong descriptors = Block + 0x7000;
            Entries = Block + 0xE200; Row = Block + 0xF101; // Raw DMS rows may be packed, not aligned to a qword.
            U8(Image + 0x63CABD0, 1); U64(Image + 0x63CABB8, Provider); U64(Provider + 0x10, Image + 0x23F9040);
            U64(Image + 0x63CABC0, descriptors); U64(descriptors + 0x122 * 0x20 + 8, Handle);
            U64(Handle, Block + 0xF000); U64(Handle + 8, 0);
            U64(Image + 0x63CBFA8, Entries); End();
            U32(Entries, 100); U64(Entries + 8, Block + 0xF500);
            U32(Entries + 0x10, 200); U64(Entries + 0x18, Row);
            U32(Entries + 0x20, 300); U64(Entries + 0x28, Block + 0xF800); Flags(1, 0, 1, 0);
            int pid; using (Process self = Process.GetCurrentProcess()) pid = self.Id;
            IntPtr reader = OpenProcess(0x100410, false, pid);
            if (reader == IntPtr.Zero) throw new InvalidOperationException("Could not open read-only self-process handle.");
            Memory = (ProcessMemory)FormatterServices.GetUninitializedObject(typeof(ProcessMemory));
            Set(Memory, "handle", new SafeFileHandle(reader, true)); Set(Memory, "Pid", pid); Set(Memory, "Base", Image);
            Bindings binding = new Bindings { Component = Component, Owner = owner, Stage = stage, Impl = impl, Camera = camera,
                Car = Car, State = state, Render = render, Parameters = parameters, Exposure = settings + 0x10C };
            Backend = (GameBackend)Activator.CreateInstance(typeof(GameBackend), BindingFlags.NonPublic | BindingFlags.Instance, null,
                new object[] { Memory, binding, new Features() }, null);
        }
        internal void End() { U64(Image + 0x63CBFB0, Entries + 0x30); }
        internal void Flags(byte fog, byte rain, byte rank, byte flash)
        { U8(Row + 0x71, fog); U8(Row + 0x72, rain); U8(Row + 0x73, rank); U8(Row + 0x74, flash); }
        internal void U8(ulong address, byte value) { Marshal.WriteByte(Pointer(address), value); }
        internal void U32(ulong address, uint value) { Marshal.WriteInt32(Pointer(address), unchecked((int)value)); }
        internal void U64(ulong address, ulong value) { Marshal.WriteInt64(Pointer(address), unchecked((long)value)); }
        private void F32(ulong address, float value) { Marshal.Copy(BitConverter.GetBytes(value), 0, Pointer(address), 4); }
        public void Dispose()
        {
            if (Memory != null) Memory.Dispose();
            if (objectAllocation != IntPtr.Zero) VirtualFree(objectAllocation, UIntPtr.Zero, 0x8000);
            if (imageAllocation != IntPtr.Zero) VirtualFree(imageAllocation, UIntPtr.Zero, 0x8000);
        }
    }

    private static IntPtr Pointer(ulong address) { return new IntPtr(unchecked((long)address)); }
    private static ulong Address(IntPtr value) { return unchecked((ulong)value.ToInt64()); }
    private static void Set(object target, string name, object value)
    { target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).SetValue(target, value); }
    private static void Check(bool passed, string message) { ++checks; if (!passed) throw new InvalidOperationException(message); Log("PASS " + message); }
    private static void Log(string message) { report.Add(message); Console.WriteLine(message); }
}
