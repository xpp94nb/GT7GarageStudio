using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using GT7GarageStudio;

// Reuses the existing capability suite's allocated self-process DMS objects.
// No GT7 process, global input, keyboard hook or remote execution is used.
internal static class AeroCapabilityRegression
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static readonly List<string> report = new List<string>();
    private static int checks;
    private static int Main()
    {
        object fixture = null;
        try
        {
            Type fixtureType = typeof(LightCapabilityRegression).GetNestedType("Fixture", BindingFlags.NonPublic);
            fixture = Activator.CreateInstance(fixtureType, Hidden, null, new object[0], null);
            GameBackend backend = Get<GameBackend>(fixture, "Backend");
            ProcessMemory memory = Get<ProcessMemory>(fixture, "Memory");
            ulong row = Get<ulong>(fixture, "Row"), image = Get<ulong>(fixture, "Image");
            ulong header = Get<ulong>(fixture, "Header"), entries = Get<ulong>(fixture, "Entries");
            Check(backend.SceneValid(), "self-process fixture has the strict current-car binding");
            for (int mask = 0; mask < 64; ++mask)
            {
                for (int i = 0; i < 6; ++i) U8(row + 0x70 + (ulong)i, (byte)((mask >> i) & 1));
                LightCapabilities caps = LightCapabilities.Read(backend);
                Check(caps.CarCode == 200 && Is(caps.Reverse, mask, 0) && Is(caps.Fog, mask, 1) &&
                    Is(caps.Rain, mask, 2) && Is(caps.Rank, mask, 3) && Is(caps.Flash, mask, 4) && Is(caps.VariableWing, mask, 5),
                    "independent native Back/Fog/Rain/Rank/Flash/VariableWing flags: " + mask);
                if ((mask & 32) == 0) Check(caps.Diffuser == LightEquipment.Unknown,
                    "missing VariableWing never classifies an independent diffuser: " + mask);
            }
            U8(row + 0x75, 1);
            Check(LightCapabilities.Read(backend).Diffuser == LightEquipment.Unknown, "equipped VariableWing also makes no separate diffuser claim");
            foreach (byte invalid in new byte[] { 2, 0xFF })
            {
                U8(row + 0x75, invalid);
                Check(Unknown(LightCapabilities.Read(backend)), "invalid raw VariableWing boolean remains unknown: " + invalid);
            }
            U8(row + 0x75, 1);
            U32(header + 0x208, 201);
            Check(Unknown(LightCapabilities.Read(backend)), "missing exact car-code row does not borrow another model's wing capability");
            U32(header + 0x208, 200);
            U8(image + 0x63CABD0, 0);
            Check(Unknown(LightCapabilities.Read(backend)), "uninitialized native cache is unknown even with populated wing bytes");
            U8(image + 0x63CABD0, 1);
            U64(image + 0x63CBFB0, entries);
            Check(Unknown(LightCapabilities.Read(backend)), "empty native cache is unknown, not a missing wing");
            U64(image + 0x63CBFB0, entries + 0x30);
            U64(entries + 0x18, 1);
            Check(Unknown(LightCapabilities.Read(backend)), "invalid row address is nonfatal and remains unknown");
            U64(entries + 0x18, row);
            Check(LightCapabilities.Read(backend).VariableWing == LightEquipment.Equipped,
                "a later successful read recovers equipped after optional metadata failures");
            LightCapabilities old = new LightCapabilities(200, LightEquipment.Equipped, LightEquipment.Equipped,
                LightEquipment.Equipped, LightEquipment.Equipped, "legacy fixture");
            Check(old.VariableWing == LightEquipment.Unknown && old.Diffuser == LightEquipment.Unknown,
                "legacy four-lamp constructor never invents wing or diffuser equipment");
            old = new LightCapabilities(200, LightEquipment.Equipped, LightEquipment.Equipped,
                LightEquipment.Equipped, LightEquipment.Equipped, LightEquipment.Equipped, "reverse fixture");
            Check(old.VariableWing == LightEquipment.Unknown && old.Reverse == LightEquipment.Equipped,
                "existing reverse-aware constructor preserves reverse and defaults wing to unknown");
            Check(Unknown(LightCapabilities.Read(null)) && Unknown(LightCapabilities.Unknown("not loaded")),
                "null session and unloaded cache expose both aero capabilities as unknown");
            for (int i = 0; i < 20; ++i) LightCapabilities.Read(backend);
            Check(memory.WriteCount == 0, "all capability reads, including malformed metadata and repeats, perform zero backend writes");
            Log("PASS " + checks + " aero-capability assertions; only this process's allocated fixture memory was used.");
            return 0;
        }
        catch (Exception error) { Log("FAIL " + error); return 1; }
        finally
        {
            if (fixture != null) ((IDisposable)fixture).Dispose();
            File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "aero-capability-regression-results.txt"), report.ToArray());
        }
    }
    private static bool Is(LightEquipment value, int mask, int bit)
    { return value == (((mask >> bit) & 1) == 1 ? LightEquipment.Equipped : LightEquipment.NotEquipped); }
    private static bool Unknown(LightCapabilities value)
    { return value.VariableWing == LightEquipment.Unknown && value.Diffuser == LightEquipment.Unknown; }
    private static T Get<T>(object target, string name)
    { return (T)target.GetType().GetField(name, Hidden).GetValue(target); }
    private static void U8(ulong address, byte value) { Marshal.WriteByte(new IntPtr(unchecked((long)address)), value); }
    private static void U32(ulong address, uint value) { Marshal.WriteInt32(new IntPtr(unchecked((long)address)), unchecked((int)value)); }
    private static void U64(ulong address, ulong value) { Marshal.WriteInt64(new IntPtr(unchecked((long)address)), unchecked((long)value)); }
    private static void Check(bool condition, string label)
    { ++checks; if (!condition) throw new InvalidOperationException(label); Log("PASS " + label); }
    private static void Log(string value) { report.Add(value); Console.WriteLine(value); }
}
