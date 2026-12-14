using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading;

namespace GT7Freecam
{
    // Offline only: every allocation and native pointer belongs to this test
    // process. No Connect/Enable, process search, game mapping or desktop APIs.
    internal static class GarageStubSelfTest
    {
        private static readonly string ReportPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "garage-selftest-results.txt");
        private static readonly List<string> Lines = new List<string>();
        private static readonly ManualResetEvent Done = new ManualResetEvent(false);
        private static readonly ulong[] Canaries = { 0x1122334455667788UL, 0x2233445566778899UL, 0x33445566778899AAUL, 0x445566778899AABBUL, 0x5566778899AABBCCUL, 0x66778899AABBCCDDUL };
        private static int checks;
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate IntPtr OutputGetter(IntPtr output, IntPtr ignoredThis);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr size, uint allocation, uint protection);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualProtect(IntPtr at, UIntPtr size, uint protection, out uint old);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFree(IntPtr at, UIntPtr size, uint type);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FlushInstructionCache(IntPtr process, IntPtr at, UIntPtr length);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

        private static int Main()
        {
            Thread watchdog = new Thread(delegate()
            {
                if (!Done.WaitOne(15000))
                {
                    File.AppendAllText(ReportPath, "FAIL: self-process native test timed out.\r\n");
                    Environment.Exit(3);
                }
            });
            watchdog.IsBackground = true;
            watchdog.Start();
            try
            {
                Check(IntPtr.Size == 8, "x64 test process required");
                TestForwarders();
                TestNativeSnapshot();
                TestPublicGeometry();
                Log("PASS all " + checks + " offline assertions. Only this test process's private memory was used.");
                return 0;
            }
            catch (Exception error) { Log("FAIL " + error); return 1; }
            finally
            {
                Done.Set();
                File.WriteAllLines(ReportPath, Lines.ToArray());
            }
        }

        private static void TestPublicGeometry()
        {
            IntPtr memory = Allocate(0x10000);
            CameraController camera = null;
            try
            {
                ulong remote = Address(memory), component = remote + 0x5000, owner = remote + 0x5100, stage = remote + 0x5200;
                ulong stageImpl = remote + 0x5300, source = remote + 0x6000, nativeImpl = remote + 0x7000, car = remote + 0x9000;
                ulong clone = remote + 0x110, cloneSecondary = remote + 0x210;
                WriteU64(component, 0x145414A70UL); WriteU64(component + 8, owner); WriteU64(component + 0x20, car);
                WriteU64(owner + 0x48, stage); WriteU64(stage, 0x145419688UL); WriteU64(stage + 8, stageImpl); WriteU64(stageImpl + 0x198, source);
                byte[] template = Payload(60, new V3(-12, 3, 7), new V3(-12, 3, 6), new V3(0, 1, 0), 0);
                PutU64(template, 0, 0x1454141E0UL); PutU64(template, 0x20, 0x145414290UL); PutU64(template, 0x80, 0x145414310UL); PutU64(template, 0x88, nativeImpl);
                Copy(source, template); WriteU64(source, clone); WriteU64(source + 0x20, cloneSecondary);
                camera = (CameraController)FormatterServices.GetUninitializedObject(typeof(CameraController));
                Set(camera, "sync", new object());
                int ownPid; using (Process self = Process.GetCurrentProcess()) ownPid = self.Id;
                IntPtr reader = OpenProcess(0x100410, false, ownPid), writer = OpenProcess(0x100438, false, ownPid);
                Check(reader != IntPtr.Zero && writer != IntPtr.Zero, "geometry handles refer only to this test process");
                Set(camera, "reader", reader); Set(camera, "writer", writer);
                Set(camera, "component", component); Set(camera, "owner", owner); Set(camera, "car", car); Set(camera, "stage", stage); Set(camera, "stageImpl", stageImpl);
                Set(camera, "source", source); Set(camera, "nativeImpl", nativeImpl); Set(camera, "remoteBase", remote); Set(camera, "cloneVtable", clone); Set(camera, "cloneSecondaryVtable", cloneSecondary);
                byte[] cameraTemplate = new byte[0x100]; Buffer.BlockCopy(template, 0, cameraTemplate, 0, cameraTemplate.Length); Set(camera, "cameraTemplate", cameraTemplate);
                Pose initial = new Pose { Eye = new V3(-12, 3, 7), Target = new V3(-12, 3, 6), Up = new V3(0, 1, 0), Fov = 60 };
                Set(camera, "pose", initial); Set(camera, "initialPose", initial); Set(camera, "enabled", true);
                camera.Speed = 0.05F; Near(camera.Speed, 0.05F, 0, "garage minimum speed accepted");
                camera.Speed = 30; Near(camera.Speed, 30, 0, "garage maximum speed accepted");
                camera.Speed = 0.5F;
                camera.Translate(2, 3, 4);
                NearV(camera.CurrentPose.Eye, new V3(-9, 7, 5), 0.00001F, "camera-local translation");
                camera.Rotate((float)Math.PI / 2, 0);
                Pose turned = camera.CurrentPose;
                NearV((turned.Target - turned.Eye).Normalized, new V3(1, 0, 0), 0.00001F, "positive yaw turns right");
                camera.Translate(2, 0, 0); NearV(camera.CurrentPose.Eye, new V3(-7, 7, 5), 0.00001F, "forward follows new heading");
                camera.Rotate(0, 0.5F);
                Pose pitched = camera.CurrentPose; V3 forward = (pitched.Target - pitched.Eye).Normalized;
                Near(forward.Y, (float)Math.Sin(0.5), 0.00001F, "positive pitch looks upward"); AssertBasis(pitched);
                camera.Rotate(0.4F, 0); camera.Rotate(-0.4F, 0);
                NearV((camera.CurrentPose.Target - camera.CurrentPose.Eye).Normalized, forward, 0.00001F, "inverse yaw restores heading");
                for (int i = 0; i < 25; ++i) camera.Rotate(0, 0.1F);
                Pose high = camera.CurrentPose; AssertBasis(high);
                float highY = (high.Target - high.Eye).Normalized.Y;
                Check(highY < 1 && highY > 0.999F, "pitch clamps below vertical");
                camera.Fov = 77.5F;
                ulong published = ReadU64(remote + 0x1000);
                Near(BitConverter.ToSingle(Read(published + 0x28, 4), 0), 77.5F, 0, "garage FOV publishes degrees");
                Check(ReadU64(published + 0x88) == remote + 0x3000, "publication selects private native parent snapshot");
                Check(ReadU64(source + 0x88) == nativeImpl, "publication preserves real source implementation pointer");
                Check((ReadU64(published + 0x100) & 1) == 0, "publication sequence is even");
                Reject(delegate { camera.Fov = 0; }, "low FOV rejected"); Reject(delegate { camera.Fov = 151; }, "high FOV rejected"); Reject(delegate { camera.Fov = Single.NaN; }, "nonfinite FOV rejected");
                Reject(delegate { camera.Speed = 0.049F; }, "speed below garage minimum rejected"); Reject(delegate { camera.Speed = 30.1F; }, "speed above garage maximum rejected"); Reject(delegate { camera.Speed = Single.NaN; }, "nonfinite speed rejected");
                Reject(delegate { camera.Translate(Single.NaN, 0, 0); }, "nonfinite movement rejected"); Reject(delegate { camera.Rotate(0, Single.PositiveInfinity); }, "nonfinite rotation rejected");
                camera.Recenter();
                NearV(camera.CurrentPose.Eye, initial.Eye, 0, "recenter restores eye"); NearV(camera.CurrentPose.Target, initial.Target, 0, "recenter restores target"); NearV(camera.CurrentPose.Up, initial.Up, 0, "recenter restores up"); Near(camera.Fov, 60, 0, "recenter restores FOV");
                ulong beforePublication = ReadU64(remote + 0x1000), beforeSequence = ReadU64(beforePublication + 0x100);
                WriteU64(component + 0x20, car + 8);
                RejectState(delegate { camera.Translate(1, 0, 0); }, "car switch rejects movement before publication");
                Check(ReadU64(remote + 0x1000) == beforePublication && ReadU64(beforePublication + 0x100) == beforeSequence, "car switch leaves publication untouched");
                WriteU64(component + 0x20, car); NearV(camera.CurrentPose.Eye, initial.Eye, 0, "car switch leaves local pose unchanged");
                WriteU64(stageImpl + 0x198, source + 0x100);
                RejectState(delegate { camera.Translate(1, 0, 0); }, "stage camera switch rejects movement");
                Check(ReadU64(remote + 0x1000) == beforePublication, "stage camera switch leaves publication untouched");
                WriteU64(stageImpl + 0x198, source);
                WriteU64(source, clone + 8);
                RejectState(delegate { camera.Fov = 75; }, "foreign primary interface rejects FOV change");
                WriteU64(source, clone); Near(camera.Fov, initial.Fov, 0, "ownership rejection leaves FOV unchanged");
                WriteU64(source + 0x20, cloneSecondary + 8);
                RejectState(delegate { camera.Rotate(0.1F, 0); }, "foreign secondary interface rejects rotation");
                WriteU64(source + 0x20, cloneSecondary);
                uint previous;
                Check(VirtualProtect(Pointer(nativeImpl), new UIntPtr(0x1000), 0x01, out previous), "test native implementation temporarily unreadable");
                try { RejectState(delegate { camera.Translate(1, 0, 0); }, "unreadable native implementation rejects publication"); }
                finally { uint ignored; Check(VirtualProtect(Pointer(nativeImpl), new UIntPtr(0x1000), previous, out ignored), "test native implementation access restored"); }
                Check(ReadU64(remote + 0x1000) == beforePublication, "all invalid bindings leave publication untouched");
                NearV(camera.CurrentPose.Eye, initial.Eye, 0, "all invalid bindings leave local position unchanged");
                Log("PASS public garage geometry, yaw/pitch/clamp, FOV degrees, recenter, input limits and scene/ownership/native-memory rejection before publication.");
            }
            finally
            {
                if (camera != null) camera.Dispose();
                VirtualFree(memory, UIntPtr.Zero, 0x8000);
            }
        }

        private static void AssertBasis(Pose pose)
        {
            V3 forward = (pose.Target - pose.Eye).Normalized;
            Near(forward.Length, 1, 0.00001F, "forward normalized"); Near(pose.Up.Length, 1, 0.00001F, "up normalized");
            Near(V3.Dot(forward, pose.Up), 0, 0.00001F, "forward/up orthogonal"); Near(V3.Cross(forward, pose.Up).Length, 1, 0.00001F, "right normalized");
        }

        private static void Set(CameraController value, string name, object field) { typeof(CameraController).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(value, field); }
        private static void Near(float actual, float expected, float tolerance, string message) { Check(!Single.IsNaN(actual) && Math.Abs(actual - expected) <= tolerance, message + " actual=" + actual + " expected=" + expected); }
        private static void NearV(V3 actual, V3 expected, float tolerance, string message) { Near(actual.X, expected.X, tolerance, message + " X"); Near(actual.Y, expected.Y, tolerance, message + " Y"); Near(actual.Z, expected.Z, tolerance, message + " Z"); }
        private static void Reject(Action action, string message) { bool rejected = false; try { action(); } catch (ArgumentOutOfRangeException) { rejected = true; } Check(rejected, message); }
        private static void RejectState(Action action, string message) { bool rejected = false; try { action(); } catch (InvalidOperationException) { rejected = true; } Check(rejected, message); }

        private static byte[] CaptureNativeSnapshot(CameraController camera)
        {
            try { return (byte[])typeof(CameraController).GetMethod("ReadNativeSnapshot", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(camera, null); }
            catch (TargetInvocationException error)
            {
                if (error.InnerException is InvalidOperationException) throw error.InnerException;
                throw;
            }
        }

        private static void TestNativeSnapshot()
        {
            IntPtr data = Allocate(0x8000), code = Allocate(0x9000);
            CameraController camera = null;
            try
            {
                ulong remote = Address(data), source = remote + 0x4000, native = remote + 0x5000;
                ulong snapshotAddress = remote + 0x3000, output = remote + 0x6000, probe = remote + 0x7000;
                byte[] implementation = new byte[0x1000];
                for (int i = 0; i < implementation.Length; ++i) implementation[i] = 0xCD;
                Buffer.BlockCopy(BitConverter.GetBytes(6U), 0, implementation, 0xD40, 4);
                for (int i = 0; i < 16; ++i) PutFloat(implementation, 0xF10 + i * 4, i % 5 == 0 ? 1 : 0);
                PutFloat(implementation, 0xF40, 2.5F); Copy(native, implementation);
                byte[] template = Payload(60, new V3(1, 2, 3), new V3(1, 2, 2), new V3(0, 1, 0), 0);
                PutU64(template, 0x88, native); PutFloat(template, 0x2C, 1.75F); Copy(source, template);
                camera = (CameraController)FormatterServices.GetUninitializedObject(typeof(CameraController));
                Set(camera, "sync", new object());
                int pid; using (Process self = Process.GetCurrentProcess()) pid = self.Id;
                IntPtr reader = OpenProcess(0x100410, false, pid), writer = OpenProcess(0x100438, false, pid);
                Check(reader != IntPtr.Zero && writer != IntPtr.Zero, "snapshot handles refer only to this test process");
                Set(camera, "reader", reader); Set(camera, "writer", writer); Set(camera, "nativeImpl", native); Set(camera, "remoteBase", remote);
                byte[] cameraTemplate = new byte[0x100]; Buffer.BlockCopy(template, 0, cameraTemplate, 0, cameraTemplate.Length); Set(camera, "cameraTemplate", cameraTemplate);
                Set(camera, "pose", new Pose { Fov = 60, Eye = new V3(1, 2, 3), Target = new V3(1, 2, 2), Up = new V3(0, 1, 0) });
                byte[] captured = CaptureNativeSnapshot(camera);
                Check(captured.Length == 0x1000, "native snapshot includes complete D40 and F10..F4F dependency range");
                bool exact = true; for (int i = 0; i < captured.Length; ++i) if (captured[i] != implementation[i]) { exact = false; break; }
                Check(exact, "native snapshot preserves every other implementation byte");
                Copy(snapshotAddress, captured);
                uint old; Check(VirtualProtect(Pointer(snapshotAddress), new UIntPtr(0x1000), 2, out old), "private native snapshot page is read-only");
                MethodInfo publish = typeof(CameraController).GetMethod("PublishPose", BindingFlags.Instance | BindingFlags.NonPublic);
                publish.Invoke(camera, null);
                ulong published = ReadU64(remote + 0x1000);
                Check(ReadU64(published + 0x88) == snapshotAddress && ReadU64(source + 0x88) == native, "synthetic implementation points at +3000 while true source +88 stays unchanged");
                Check(BitConverter.ToUInt32(Read(snapshotAddress + 0xD40, 4), 0) == 6 && BitConverter.ToSingle(Read(snapshotAddress + 0xF40, 4), 0) == 2.5F, "private snapshot retains native parent flags and matrix");

                MethodInfo builder = typeof(CameraController).GetMethod("BuildForwarder", BindingFlags.Static | BindingFlags.NonPublic);
                OutputGetter[] getters = new OutputGetter[3];
                for (int index = 0; index < getters.Length; ++index)
                {
                    int offset = index == 0 ? 0 : 0x20; ulong getter = Address(code) + (ulong)index * 0x3000;
                    Copy(getter, BuildParentDependencyGetter(offset, index == 2));
                    Copy(getter + 0x1000, (byte[])builder.Invoke(null, new object[] { remote + 0x1000, getter, offset }));
                    Copy(getter + 0x1800, BuildWinAbiBridge(getter + 0x1000, probe));
                    getters[index] = (OutputGetter)Marshal.GetDelegateForFunctionPointer(Pointer(getter + 0x1800), typeof(OutputGetter));
                }
                Check(VirtualProtect(code, new UIntPtr(0x9000), 0x20, out old), "snapshot dependency test code made RX");
                Check(FlushInstructionCache(GetCurrentProcess(), code, new UIntPtr(0x9000)), "snapshot dependency test instruction cache flushed");
                for (int index = 0; index < getters.Length; ++index)
                {
                    getters[index](Pointer(output), IntPtr.Zero);
                    Near(BitConverter.ToSingle(Read(output + 4, 4), 0), index == 2 ? 1.75F : 2.5F, 0, "stable parent/projection input through getter " + index);
                }
                Copy(native + 0xF40, BitConverter.GetBytes(27.5F));
                for (int index = 0; index < getters.Length; ++index)
                {
                    getters[index](Pointer(output), IntPtr.Zero);
                    Near(BitConverter.ToSingle(Read(output + 4, 4), 0), index == 2 ? 1.75F : 2.5F, 0, "real parent movement cannot alter forwarded output " + index);
                }
                // Positive control: these same view-dependency stubs do observe
                // the changed live parent when explicitly given its pointer.
                WriteU64(published + 0x88, native);
                for (int index = 0; index < 2; ++index)
                {
                    getters[index](Pointer(output), IntPtr.Zero);
                    Near(BitConverter.ToSingle(Read(output + 4, 4), 0), 27.5F, 0, "live-parent positive control reaches view getter " + index);
                }
                publish.Invoke(camera, null); published = ReadU64(remote + 0x1000);
                Check(ReadU64(published + 0x88) == snapshotAddress, "later pose publication keeps the fixed native snapshot pointer");
                Copy(native + 0xD40, BitConverter.GetBytes(0U));
                getters[0](Pointer(output), IntPtr.Zero); Near(BitConverter.ToSingle(Read(output + 4, 4), 0), 2.5F, 0, "real parent flag changes cannot change captured view mode");
                Check(ReadU64(source + 0x88) == native, "snapshot capture and publication never replace true source +88");

                Copy(native + 0xD40, BitConverter.GetBytes(6U)); Copy(native + 0xF40, BitConverter.GetBytes(Single.NaN));
                RejectState(delegate { CaptureNativeSnapshot(camera); }, "active parent rejects NaN matrix before publication");
                Copy(native + 0xF40, BitConverter.GetBytes(Single.PositiveInfinity));
                RejectState(delegate { CaptureNativeSnapshot(camera); }, "active parent rejects infinite matrix before publication");
                Copy(native + 0xD40, BitConverter.GetBytes(0U));
                Check(CaptureNativeSnapshot(camera).Length == 0x1000, "inactive parent branch does not consume an unused matrix");
                GC.KeepAlive(getters);
                Log("PASS private native parent snapshot, real binding isolation, finite matrix checks and primary/secondary/projection dependency-stub outputs. Original game maths were not executed.");
            }
            finally
            {
                if (camera != null) camera.Dispose();
                VirtualFree(code, UIntPtr.Zero, 0x8000); VirtualFree(data, UIntPtr.Zero, 0x8000);
            }
        }

        // A self-process SysV stub models the exact audited native dependency:
        // view getters read (native+D40)&6, then F10 matrix; projection does not.
        // It exposes one matrix element in output+4 to make pointer isolation
        // observable without copying or executing any game's native code.
        private static byte[] BuildParentDependencyGetter(int thisOffset, bool projection)
        {
            List<byte> bytes = new List<byte>();
            Emit(bytes, 0x8B, 0x46, (byte)(0x28 - thisOffset), 0x89, 0x07);
            Emit(bytes, 0x31, 0xC0, 0x89, 0x47, 0x04);
            if (projection)
                Emit(bytes, 0x8B, 0x46, (byte)(0x2C - thisOffset), 0x89, 0x47, 0x04);
            else
            {
                Emit(bytes, 0x48, 0x8B, 0x96); I32(bytes, 0x88 - thisOffset);
                Emit(bytes, 0x8B, 0x8A); I32(bytes, 0xD40);
                Emit(bytes, 0x83, 0xE1, 0x06, 0x83, 0xF9, 0x06, 0x75, 0x09);
                Emit(bytes, 0x8B, 0x82); I32(bytes, 0xF40); Emit(bytes, 0x89, 0x47, 0x04);
            }
            Emit(bytes, 0x48, 0x89, 0xF8, 0xC3); return bytes.ToArray();
        }

        private static void TestForwarders()
        {
            IntPtr data = Allocate(0x8000), code = Allocate(0x8000);
            try
            {
                ulong control = Address(data), slot0 = control + 0x1000, slot1 = control + 0x2000;
                ulong guarded = control + 0x3000, output = guarded + 32, probe = control + 0x4000;
                byte[] first = Payload(45, new V3(1, 2, 3), new V3(4, 5, 6), new V3(0, 1, 0), 2);
                byte[] second = Payload(77.5F, new V3(-12, 0.75F, 98), new V3(10, 11, 12), new V3(0.1F, 0.9F, 0.2F), 4);
                Copy(slot0, first); Copy(slot1, second); WriteU64(control, slot0);
                MethodInfo builder = typeof(CameraController).GetMethod("BuildForwarder", BindingFlags.NonPublic | BindingFlags.Static);
                Check(builder != null, "backend BuildForwarder exists");
                OutputGetter[] invoke = new OutputGetter[2];
                for (int index = 0; index < 2; ++index)
                {
                    int thisOffset = index * 0x20;
                    ulong getter = Address(code) + (ulong)(index * 0x3000);
                    ulong wrapper = getter + 0x1000, bridge = getter + 0x1800;
                    byte[] original = BuildOriginalGetter(probe, thisOffset);
                    byte[] forwarder = (byte[])builder.Invoke(null, new object[] { control, getter, thisOffset });
                    byte[] bridgeBytes = BuildWinAbiBridge(wrapper, probe);
                    Check(original.Length < 0x1000 && forwarder.Length < 0x800 && bridgeBytes.Length < 0x800, "native code fits independent local slots");
                    Copy(getter, original); Copy(wrapper, forwarder); Copy(bridge, bridgeBytes);
                    invoke[index] = (OutputGetter)Marshal.GetDelegateForFunctionPointer(Pointer(bridge), typeof(OutputGetter));
                }
                uint previous;
                Check(VirtualProtect(code, new UIntPtr(0x8000), 0x20, out previous), "test code pages made RX");
                Check(FlushInstructionCache(GetCurrentProcess(), code, new UIntPtr(0x8000)), "test instruction cache flushed");

                for (int getterIndex = 0; getterIndex < invoke.Length; ++getterIndex)
                {
                    for (int slotIndex = 0; slotIndex < 2; ++slotIndex)
                    {
                        ulong slot = slotIndex == 0 ? slot0 : slot1;
                        byte[] expected = slotIndex == 0 ? first : second;
                        WriteU64(control, slot); Fill(guarded, 128, 0xA5); Fill(probe, 128, 0);
                        IntPtr result = invoke[getterIndex](Pointer(output), IntPtr.Zero);
                        Check(result == Pointer(output), "forwarder returns output pointer in RAX");
                        AssertOutput(guarded, Expected(expected));
                        AssertAbi(probe, slot + (ulong)(getterIndex * 0x20));
                        Check(ReadU64(probe + 72) == 1, "stable snapshot calls original getter once");
                    }
                }
                Log("PASS primary/secondary this offsets, both active slots, exact 64-byte output, return pointer, SysV callee-saved registers and stack alignment.");

                for (int getterIndex = 0; getterIndex < invoke.Length; ++getterIndex)
                {
                    WriteU64(control, slot0); Copy(slot0, first); WriteU64(slot0 + 0x100, 3);
                    Fill(guarded, 128, 0xA5); Fill(probe, 128, 0);
                    Thread publish = new Thread(delegate()
                    {
                        Thread.Sleep(30);
                        byte[] updated = Payload(66, new V3(101, 102, 103), new V3(104, 105, 106), new V3(0, 1, 0), 3);
                        Copy(slot0, updated); Thread.MemoryBarrier(); WriteU64(slot0 + 0x100, 4);
                    });
                    publish.IsBackground = true; publish.Start();
                    IntPtr result = invoke[getterIndex](Pointer(output), IntPtr.Zero);
                    Check(publish.Join(2000), "odd-sequence publication thread joined");
                    Check(result == Pointer(output), "odd-sequence call returns output pointer");
                    AssertOutput(guarded, Expected(Payload(66, new V3(101, 102, 103), new V3(104, 105, 106), new V3(0, 1, 0), 4)));
                    AssertAbi(probe, slot0 + (ulong)(getterIndex * 0x20));
                    Check(ReadU64(probe + 72) == 1, "odd sequence waits before calling original getter");
                }
                Log("PASS odd sequence waits for a completed publication for both this offsets.");

                for (int getterIndex = 0; getterIndex < invoke.Length; ++getterIndex)
                {
                    WriteU64(control, slot0); Copy(slot0, first);
                    Fill(guarded, 128, 0xA5); Fill(probe, 128, 0); WriteU64(probe + 96, 1);
                    IntPtr result = invoke[getterIndex](Pointer(output), IntPtr.Zero);
                    byte[] changed = (byte[])first.Clone(); PutFloat(changed, 0x38, 12345.5F); PutU64(changed, 0x100, 4);
                    Check(result == Pointer(output), "changed-sequence retry returns output pointer");
                    AssertOutput(guarded, Expected(changed));
                    AssertAbi(probe, slot0 + (ulong)(getterIndex * 0x20));
                    Check(ReadU64(probe + 72) == 2, "sequence change during original call forces a second getter call");
                    Check(ReadU64(slot0 + 0x100) == 4, "simulated publication finishes at an even sequence");
                }
                Log("PASS sequence changes inside the original getter trigger retry and replace the torn first output.");
                GC.KeepAlive(invoke);
            }
            finally { VirtualFree(code, UIntPtr.Zero, 0x8000); VirtualFree(data, UIntPtr.Zero, 0x8000); }
        }

        private static void AssertAbi(ulong probe, ulong expectedThis)
        {
            for (int i = 0; i < Canaries.Length; ++i) Check(ReadU64(probe + (ulong)i * 8) == Canaries[i], "SysV nonvolatile register " + i + " preserved");
            Check(ReadU64(probe + 48) == ReadU64(probe + 56), "wrapper restores stack pointer exactly");
            Check((ReadU64(probe + 56) & 15) == 0, "bridge aligns stack before calling wrapper");
            Check(ReadU64(probe + 64) == 8, "original SysV getter sees RSP modulo 16 equal to 8");
            Check(ReadU64(probe + 80) == expectedThis, "original getter receives correct fake-camera this offset");
        }

        private static void AssertOutput(ulong guarded, byte[] expected)
        {
            byte[] bytes = Read(guarded, 128);
            for (int i = 0; i < 32; ++i) Check(bytes[i] == 0xA5, "output prefix guard @" + i);
            for (int i = 0; i < 64; ++i) Check(bytes[32 + i] == expected[i], "exact output byte @" + i);
            for (int i = 96; i < 128; ++i) Check(bytes[i] == 0xA5, "output suffix guard @" + i);
        }

        private static byte[] Payload(float fov, V3 eye, V3 target, V3 up, ulong sequence)
        {
            byte[] bytes = new byte[0x108];
            PutFloat(bytes, 0x28, fov); PutFloat(bytes, 0x38, eye.X); PutFloat(bytes, 0x3C, eye.Y); PutFloat(bytes, 0x40, eye.Z);
            PutFloat(bytes, 0x44, target.X); PutFloat(bytes, 0x48, target.Y); PutFloat(bytes, 0x4C, target.Z);
            PutFloat(bytes, 0x50, up.X); PutFloat(bytes, 0x54, up.Y); PutFloat(bytes, 0x58, up.Z); PutU64(bytes, 0x100, sequence);
            return bytes;
        }

        private static byte[] Expected(byte[] camera)
        {
            byte[] output = new byte[64];
            Buffer.BlockCopy(camera, 0x28, output, 0, 4); Buffer.BlockCopy(camera, 0x38, output, 4, 36);
            PutU64(output, 40, 0x0102030405060708UL); PutU64(output, 48, 0x1112131415161718UL); PutU64(output, 56, 0x2122232425262728UL);
            return output;
        }

        private static byte[] BuildOriginalGetter(ulong probe, int thisOffset)
        {
            List<byte> bytes = new List<byte>();
            Emit(bytes, 0x49, 0xBA); U64(bytes, probe); // mov r10, probe
            Emit(bytes, 0x49, 0x89, 0x72, 0x50, 0x49, 0xFF, 0x42, 0x48); // this/call count
            Emit(bytes, 0x48, 0x89, 0xE0, 0x83, 0xE0, 0x0F, 0x49, 0x89, 0x42, 0x40); // entry RSP % 16
            int[] source = { 0x28, 0x38, 0x3C, 0x40, 0x44, 0x48, 0x4C, 0x50, 0x54, 0x58 };
            for (int i = 0; i < source.Length; ++i)
                Emit(bytes, 0x8B, 0x46, (byte)(source[i] - thisOffset), 0x89, 0x47, (byte)(i * 4));
            ulong[] trailers = { 0x0102030405060708UL, 0x1112131415161718UL, 0x2122232425262728UL };
            for (int i = 0; i < trailers.Length; ++i) { Emit(bytes, 0x48, 0xB8); U64(bytes, trailers[i]); Emit(bytes, 0x48, 0x89, 0x47, (byte)(40 + i * 8)); }
            Emit(bytes, 0x49, 0x83, 0x7A, 0x60, 0x00, 0x0F, 0x84); int skipAt = bytes.Count; I32(bytes, 0);
            Emit(bytes, 0x49, 0xC7, 0x42, 0x60, 0, 0, 0, 0); // mutate once
            Emit(bytes, 0x48, 0x83, 0x86); I32(bytes, 0x100 - thisOffset); Emit(bytes, 1); // seq odd
            Emit(bytes, 0xC7, 0x46, (byte)(0x38 - thisOffset)); bytes.AddRange(BitConverter.GetBytes(12345.5F));
            Emit(bytes, 0x48, 0x83, 0x86); I32(bytes, 0x100 - thisOffset); Emit(bytes, 1); // seq even
            PatchI32(bytes, skipAt, bytes.Count - skipAt - 4);
            // Deliberately clobber SysV volatile integer/SIMD registers. The
            // wrapper must retain all state needed for retry in nonvolatiles.
            Emit(bytes, 0x48, 0x89, 0xF8); // original getter returns output in RAX
            byte[] lowRegisters = { 0xB9, 0xBA, 0xBF, 0xBE };
            foreach (byte opcode in lowRegisters) { Emit(bytes, 0x48, opcode); U64(bytes, 0xBBBBBBBBCCCCCCCCUL); }
            byte[] highRegisters = { 0xB8, 0xB9, 0xBA, 0xBB };
            foreach (byte opcode in highRegisters) { Emit(bytes, 0x49, opcode); U64(bytes, 0xDDDDDDDDEEEEEEEEUL); }
            for (int xmm = 6; xmm < 16; ++xmm)
            {
                Emit(bytes, 0x66); if (xmm >= 8) Emit(bytes, 0x45);
                Emit(bytes, 0x0F, 0xEF, (byte)(0xC0 + ((xmm & 7) << 3) + (xmm & 7)));
            }
            Emit(bytes, 0xC3);
            return bytes.ToArray();
        }

        private static byte[] BuildWinAbiBridge(ulong target, ulong probe)
        {
            List<byte> bytes = new List<byte>();
            Emit(bytes, 0x55, 0x53, 0x56, 0x57, 0x41, 0x54, 0x41, 0x55, 0x41, 0x56, 0x41, 0x57);
            Emit(bytes, 0x48, 0x81, 0xEC); I32(bytes, 0xD8); // aligned stack, shadow + XMM saves + result
            for (int xmm = 6; xmm < 16; ++xmm) XmmStack(bytes, xmm, true, 0x20 + (xmm - 6) * 16);
            Emit(bytes, 0x48, 0x89, 0xCF, 0x48, 0x89, 0xD6); // Windows RCX/RDX -> SysV RDI/RSI
            Emit(bytes, 0x48, 0xBB); U64(bytes, Canaries[0]); Emit(bytes, 0x48, 0xBD); U64(bytes, Canaries[1]);
            for (int i = 0; i < 4; ++i) { Emit(bytes, 0x49, (byte)(0xBC + i)); U64(bytes, Canaries[i + 2]); }
            Emit(bytes, 0x49, 0xBA); U64(bytes, probe); Emit(bytes, 0x49, 0x89, 0x62, 0x38); // pre-call RSP
            Emit(bytes, 0x48, 0xB8); U64(bytes, target); Emit(bytes, 0xFF, 0xD0);
            Emit(bytes, 0x48, 0x89, 0x84, 0x24); I32(bytes, 0xC0); // returned output pointer
            Emit(bytes, 0x49, 0xBA); U64(bytes, probe);
            Emit(bytes, 0x49, 0x89, 0x1A, 0x49, 0x89, 0x6A, 0x08, 0x4D, 0x89, 0x62, 0x10, 0x4D, 0x89, 0x6A, 0x18, 0x4D, 0x89, 0x72, 0x20, 0x4D, 0x89, 0x7A, 0x28, 0x49, 0x89, 0x62, 0x30);
            for (int xmm = 6; xmm < 16; ++xmm) XmmStack(bytes, xmm, false, 0x20 + (xmm - 6) * 16);
            Emit(bytes, 0x48, 0x8B, 0x84, 0x24); I32(bytes, 0xC0);
            Emit(bytes, 0x48, 0x81, 0xC4); I32(bytes, 0xD8);
            Emit(bytes, 0x41, 0x5F, 0x41, 0x5E, 0x41, 0x5D, 0x41, 0x5C, 0x5F, 0x5E, 0x5B, 0x5D, 0xC3);
            return bytes.ToArray();
        }

        private static void XmmStack(List<byte> bytes, int xmm, bool store, int displacement)
        {
            Emit(bytes, 0xF3); if (xmm >= 8) Emit(bytes, 0x44);
            Emit(bytes, 0x0F, store ? (byte)0x7F : (byte)0x6F, (byte)(0x84 + ((xmm & 7) << 3)), 0x24); I32(bytes, displacement);
        }
        private static void Emit(List<byte> bytes, params byte[] value) { bytes.AddRange(value); }
        private static void U64(List<byte> bytes, ulong value) { bytes.AddRange(BitConverter.GetBytes(value)); }
        private static void I32(List<byte> bytes, int value) { bytes.AddRange(BitConverter.GetBytes(value)); }
        private static void PatchI32(List<byte> bytes, int offset, int value) { byte[] encoded = BitConverter.GetBytes(value); for (int i = 0; i < encoded.Length; ++i) bytes[offset + i] = encoded[i]; }
        private static IntPtr Allocate(uint size) { IntPtr pointer = VirtualAlloc(IntPtr.Zero, new UIntPtr(size), 0x3000, 0x04); Check(pointer != IntPtr.Zero, "allocate self-process test memory"); return pointer; }
        private static ulong Address(IntPtr value) { return unchecked((ulong)value.ToInt64()); }
        private static IntPtr Pointer(ulong value) { return new IntPtr(unchecked((long)value)); }
        private static void Copy(ulong address, byte[] bytes) { Marshal.Copy(bytes, 0, Pointer(address), bytes.Length); }
        private static byte[] Read(ulong address, int count) { byte[] bytes = new byte[count]; Marshal.Copy(Pointer(address), bytes, 0, count); return bytes; }
        private static void Fill(ulong address, int count, byte value) { byte[] bytes = new byte[count]; for (int i = 0; i < count; ++i) bytes[i] = value; Copy(address, bytes); }
        private static ulong ReadU64(ulong address) { return unchecked((ulong)Marshal.ReadInt64(Pointer(address))); }
        private static void WriteU64(ulong address, ulong value) { Marshal.WriteInt64(Pointer(address), unchecked((long)value)); }
        private static void PutFloat(byte[] bytes, int at, float value) { Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, at, 4); }
        private static void PutU64(byte[] bytes, int at, ulong value) { Buffer.BlockCopy(BitConverter.GetBytes(value), 0, bytes, at, 8); }
        private static void Check(bool condition, string message) { checks++; if (!condition) throw new InvalidOperationException(message); }
        private static void Log(string line) { Lines.Add(line); Console.WriteLine(line); }
    }
}
