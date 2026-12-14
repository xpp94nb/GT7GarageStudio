using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using GT7GarageStudio;

// Uses only LightCapabilityRegression's synthetic current-car binding and an
// additional allocation in THIS process. No GT7 discovery/input/remote calls.
internal static class AeroPoseReaderRegression
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly List<string> report = new List<string>();
    private static int checks;
    [DllImport("kernel32.dll", SetLastError=true)] private static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr bytes, uint type, uint protection);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool VirtualFree(IntPtr at, UIntPtr bytes, uint type);
    [DllImport("kernel32.dll", SetLastError=true)] private static extern bool VirtualProtect(IntPtr at, UIntPtr bytes, uint protection, out uint previous);
    private static int Main()
    {
        try
        {
            using (Fixture f = new Fixture()) { TestValues(f); TestValidation(f); TestRaces(f); TestBounds(f); }
            bool rejected = false; try { AeroPoseReader.Read(null); } catch (ArgumentNullException) { rejected = true; }
            Check(rejected, "null backend is rejected without process access");
            Log("PASS " + checks + " aero-pose-reader assertions; only self-process fixture memory used."); return 0;
        }
        catch (Exception error) { Log("FAIL " + error); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "aero-pose-reader-regression-results.txt"), report.ToArray()); }
    }
    private static void TestValues(Fixture f)
    {
        f.Reset();
        float[] native = { -1, -.5f, -0f, 0, .33f, 1, 1.25f };
        f.Values(f.Previous, native); f.Values(f.Current, native);
        Equal(AeroPoseReader.Read(f.Backend), native, "native negatives, unused -1, and finite values above one are preserved");
        f.U32(f.Static + 0x30, 0);
        Equal(AeroPoseReader.Read(f.Backend), native, "native count does not erase seven shader channels or clamp unused values");
        f.Values(f.Previous, new float[] { -1, -.5f, 0, .5f, 1, 2, 4 });
        f.Values(f.Current, new float[] { -1, .5f, 1, .5f, 0, -2, -4 }); f.Weights(.25f, .75f);
        Equal(AeroPoseReader.Read(f.Backend), new float[] { -1, .25f, .75f, .5f, .25f, -1, -2 }, "visible pose uses native previous/current weighted interpolation");
        f.Weights(0, 1);
        Equal(AeroPoseReader.Read(f.Backend), new float[] { -1, .5f, 1, .5f, 0, -2, -4 }, "zero previous weight preserves the exact current frame");
        f.Values(f.Previous, Fill(1)); f.Values(f.Current, Fill(1)); f.Weights(.5002f, .4999f);
        float[] pose = AeroPoseReader.Read(f.Backend);
        Check(pose[0] > 1 && Math.Abs(pose[0] - 1.0001f) < 0.000001f, "approximately-unit weights are accepted without normalizing or clamping native output");
        pose[0] = 99;
        Check(AeroPoseReader.Read(f.Backend)[0] != 99, "returned pose is an independent owned array, not a writable native view");
        float[][] extrapolation = { new float[] { .8f, .8f, .8f }, new float[] { -.5f, 1.5f, 1 },
            new float[] { 2, -1, -.25f }, new float[] { 0, 0, 0 } };
        foreach (float[] sample in extrapolation)
        {
            f.Reset(); f.Weights(sample[0], sample[1]);
            Check(Math.Abs(AeroPoseReader.Read(f.Backend)[0] - sample[2]) < .000001f,
                "finite native weights preserve raw visible extrapolation: " + sample[0] + "," + sample[1]);
        }
        f.Reset(); f.Values(f.Source, Fill(Single.NaN));
        Equal(AeroPoseReader.Read(f.Backend), Fill(.25f), "stale override-state NaN is not used as the currently visible starting pose");
        Check(f.Memory.WriteCount == 0, "successful and repeated pose reads perform zero backend writes");
    }
    private static void TestValidation(Fixture f)
    {
        foreach (float[] weights in new float[][] { new float[] { Single.NaN, 1 },
            new float[] { 1, Single.PositiveInfinity }, new float[] { Single.NegativeInfinity, 0 } })
        { f.Reset(); f.Weights(weights[0], weights[1]); Reject(f, "invalid interpolation weights are rejected: " + weights[0] + "," + weights[1]); }
        for (int i = 0; i < 7; ++i)
        {
            f.Reset(); f.F32(f.Current + 0x184 + (ulong)i * 4, Single.NaN); Reject(f, "NaN current channel rejected at index " + i);
            f.Reset(); f.F32(f.Previous + 0x184 + (ulong)i * 4, Single.PositiveInfinity); f.Weights(0, 1);
            Reject(f, "nonfinite zero-weight previous channel still rejects native NaN multiplication at index " + i);
        }
        f.Reset(); f.Values(f.Previous, Fill(Single.MaxValue)); f.Values(f.Current, Fill(Single.MaxValue)); f.Weights(.5004f, .5004f);
        Reject(f, "finite inputs whose native weighted sum overflows are rejected");
        f.Reset(); f.U64(f.Parameters + 0x698, f.Status + 8); Reject(f, "another address in the same allocation cannot impersonate embedded renderer status");
        f.Reset(); f.U64(f.Status, f.Image + 0x544E550); Reject(f, "foreign status vtable is rejected");
        f.Reset(); f.U64(f.Image + 0x544E548 + 0x1E0, f.Image + 0x252B7F8); Reject(f, "replaced native wing getter signature is rejected");
        f.Reset(); f.U64(f.Image + 0x544E548 + 0x1E8, f.Image + 0x252B828); Reject(f, "replaced native count getter signature is rejected");
        f.Reset(); f.U64(f.Status + 0x10, f.Static + 8); Reject(f, "status static data must match the exact current-car descriptor");
        f.Reset(); f.U64(f.Status + 0x18, f.Static); Reject(f, "status auxiliary owner mismatch is rejected");
        f.Reset(); f.U64(f.Status + 0x20, 0); Reject(f, "missing previous frame is not silently replaced by override state");
        f.Reset(); f.U64(f.Car + 0x60, f.Parameters); Reject(f, "changed car-to-renderer ownership is rejected");
        f.Reset(); f.U64(f.Car + 0x2220, f.Static + 0x100);
        Equal(AeroPoseReader.Read(f.Backend), Fill(.25f), "unrelated override static-data descriptor is not confused with the visible status owner");
        Check(f.Memory.WriteCount == 0, "all invalid pose and identity paths have made zero backend writes");
    }
    private static void TestRaces(Fixture f)
    {
        f.Reset(); int calls = 0;
        float[] result = AeroPoseReader.Read(f.Backend, delegate { if (calls++ == 0) f.Weights(0, 1); });
        Equal(result, Fill(.75f), "a changing interpolation header is retried and only the stable new pose is returned");
        Check(calls == 2, "one changing header causes one bounded read-only retry");
        f.Reset(); calls = 0;
        result = AeroPoseReader.Read(f.Backend, delegate { if (calls++ == 0) f.Values(f.Previous, Fill(.5f)); });
        Equal(result, Fill(.5f), "in-place frame changes are caught even when frame pointers and weights stay identical");
        Check(calls == 2, "in-place frame race retries once before returning");
        f.Reset(); calls = 0;
        bool failed = false;
        try { AeroPoseReader.Read(f.Backend, delegate { ++calls; f.F32(f.Previous + 0x184, calls); }); } catch (IOException) { failed = true; }
        Check(failed && calls == 3, "continuously mutating visible pose exhausts exactly three attempts without guessing a start");
        f.Reset(); failed = false;
        try { AeroPoseReader.Read(f.Backend, delegate { f.U64(f.Parameters + 0x698, f.Status + 0x100); }); } catch (IOException) { failed = true; }
        Check(failed, "owner replacement after a pose read cannot return the old pose as current");
        Check(f.Memory.WriteCount == 0, "race retries and rejected owners perform zero backend writes");
    }
    private static void TestBounds(Fixture f)
    {
        f.Reset(); uint prior;
        Check(VirtualProtect(new IntPtr(unchecked((long)(f.Block + 0x8000))), new UIntPtr(0x1000), 1, out prior), "self-process guard page can bound a deliberately truncated pose");
        try
        {
            f.U64(f.Status + 0x20, f.Block + 0x8000 - 0x184 - 12);
            Reject(f, "a partially readable native seven-float pose is rejected rather than padded or guessed");
        }
        finally { uint ignored; VirtualProtect(new IntPtr(unchecked((long)(f.Block + 0x8000))), new UIntPtr(0x1000), prior, out ignored); f.Reset(); }
        Check(f.Memory.WriteCount == 0, "partial-read failures retain a zero-write reader");
    }
    private sealed class Fixture : IDisposable
    {
        private readonly object original;
        private readonly IntPtr allocation;
        internal readonly GameBackend Backend;
        internal readonly ProcessMemory Memory;
        internal readonly ulong Image, Car, Source, Parameters, Status, Block, Previous, Current, Static;
        internal Fixture()
        {
            Type type = typeof(LightCapabilityRegression).GetNestedType("Fixture", BindingFlags.NonPublic);
            original = Activator.CreateInstance(type, Hidden, null, new object[0], null);
            Backend = Get<GameBackend>(original, "Backend"); Memory = Get<ProcessMemory>(original, "Memory");
            Image = Get<ulong>(original, "Image"); Car = Get<ulong>(original, "Car");
            Source = Backend.Binding.State; Parameters = Backend.Binding.Parameters; Status = Car + 0x43A0;
            allocation = VirtualAlloc(IntPtr.Zero, new UIntPtr(0x10000), 0x3000, 4);
            if (allocation == IntPtr.Zero) throw new InvalidOperationException("Could not allocate self-process frame fixtures.");
            Block = unchecked((ulong)allocation.ToInt64()); Previous = Block; Current = Block + 0x3000; Static = Block + 0x6000; Reset();
        }
        internal void Reset()
        {
            U64(Car + 0x60, Backend.Binding.Render); U64(Car + 0xA0, Static); U64(Car + 0xA8, Current); U64(Car + 0xB0, 0);
            U64(Parameters + 0x698, Status); U64(Status, Image + 0x544E548);
            U64(Image + 0x544E548 + 0x1E0, Image + 0x252B7F0); U64(Image + 0x544E548 + 0x1E8, Image + 0x252B820);
            U64(Status + 0x10, Static); U64(Status + 0x18, 0); U64(Status + 0x20, Previous); U64(Status + 0x28, Current);
            Weights(1, 0); U32(Static + 0x30, 7U << 20); Values(Previous, Fill(.25f)); Values(Current, Fill(.75f));
        }
        internal void Values(ulong state, float[] values) { for (int i = 0; i < 7; ++i) F32(state + 0x184 + (ulong)i * 4, values[i]); }
        internal void Weights(float previous, float current) { F32(Status + 0x30, previous); F32(Status + 0x34, current); }
        internal void F32(ulong address, float value) { U32(address, BitConverter.ToUInt32(BitConverter.GetBytes(value), 0)); }
        internal void U32(ulong address, uint value) { Marshal.WriteInt32(new IntPtr(unchecked((long)address)), unchecked((int)value)); }
        internal void U64(ulong address, ulong value) { Marshal.WriteInt64(new IntPtr(unchecked((long)address)), unchecked((long)value)); }
        public void Dispose() { ((IDisposable)original).Dispose(); if (allocation != IntPtr.Zero) VirtualFree(allocation, UIntPtr.Zero, 0x8000); }
    }
    private static T Get<T>(object target, string name) { return (T)target.GetType().GetField(name, Hidden).GetValue(target); }
    private static float[] Fill(float value) { return new float[] { value, value, value, value, value, value, value }; }
    private static void Equal(float[] actual, float[] expected, string label)
    {
        bool same = actual != null && actual.Length == 7;
        if (same) for (int i = 0; i < 7; ++i) same &= BitConverter.ToInt32(BitConverter.GetBytes(actual[i]), 0) == BitConverter.ToInt32(BitConverter.GetBytes(expected[i]), 0);
        Check(same, label);
    }
    private static void Reject(Fixture f, string label)
    { bool rejected = false; try { AeroPoseReader.Read(f.Backend); } catch (IOException) { rejected = true; } Check(rejected && f.Memory.WriteCount == 0, label); }
    private static void Check(bool condition, string label) { ++checks; if (!condition) throw new InvalidOperationException(label); Log("PASS " + label); }
    private static void Log(string value) { report.Add(value); Console.WriteLine(value); }
}
