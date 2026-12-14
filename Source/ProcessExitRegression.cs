using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Threading.Tasks;
using System.Windows.Forms;
using GT7Freecam;
using GT7GarageStudio;
using Microsoft.Win32.SafeHandles;

// Only THIS executable and its self-created child process are used. No GT7
// lookup/connection, real keyboard hook, foreign window or system input occurs.
internal static class ProcessExitRegression
{
    private static int checks;
    private static readonly List<string> report = new List<string>();
    [STAThread] private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--exit-test-child")
        {
            // Keep actual committed camera/exposure pages alive until the
            // parent requests exit. The parent deliberately opens readers
            // without VM_READ, so read failure cannot be confused with FREE.
            IntPtr memory = NativeTest.VirtualAlloc(IntPtr.Zero, new UIntPtr(0x4000), 0x3000, 4);
            if (memory == IntPtr.Zero) return 2;
            try
            {
                Marshal.WriteInt64(memory, unchecked((long)0x700000001000UL));
                Marshal.WriteInt64(new IntPtr(memory.ToInt64() + 0x20), unchecked((long)0x700000002000UL));
                Console.WriteLine("READY " + unchecked((ulong)memory.ToInt64()).ToString("X", CultureInfo.InvariantCulture));
                Console.Out.Flush(); Console.ReadLine(); return 0;
            }
            finally { NativeTest.VirtualFree(memory, UIntPtr.Zero, 0x8000); }
        }
        try
        {
            Application.EnableVisualStyles();
            TestAliveFailureAndDeadCleanup();
            TestWaitFailure();
            TestMismatchedOriginalHandle();
            TestUiAutoDisconnectAndClose();
            Log("PASS " + checks + " process-exit assertions; self-created child processes/windows only."); return 0;
        }
        catch (Exception error) { Log("FAIL " + error); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "process-exit-regression-results.txt"), report.ToArray()); }
    }

    private static void TestAliveFailureAndDeadCleanup()
    {
        using (Fixture fixture = new Fixture())
        {
            Check(!fixture.Camera.OriginalProcessExited && !fixture.Session.OriginalProcessExited,
                "a live original process is never classified as exited");
            Reject(delegate { fixture.Camera.DisposeAfterExit(); }, "camera death-only cleanup rejects live process");
            Reject(delegate { fixture.Backend.DisposeAfterExit(fixture.Camera); }, "lighting death-only cleanup rejects live process");
            Reject(delegate { fixture.Camera.Disable(); }, "unreadable camera pointers in a live child retain recovery state");
            Check(fixture.Camera.Enabled && fixture.Journal.State == "recovery-required", "camera journal survives ordinary read failure");
            Reject(delegate { fixture.Session.Dispose(); }, "ordinary live read failure prevents disposal until recovery can retry");
            Check(fixture.Camera.Enabled && fixture.Backend.HasPendingChanges && !Field<bool>(fixture.Session, "disposed"),
                "live failure retains both backends and the integrated session");
            Check(fixture.Memory.WriteAttempts == 0 && fixture.Camera.MemoryWriteAttempts == 0,
                "committed child addresses unreadable through restricted handles never reach a memory write");
            fixture.ExitChild();
            Check(fixture.Camera.OriginalProcessExited && fixture.Session.OriginalProcessExited,
                "original SYNCHRONIZE handle proves child exit even while old handles remain open");
            Set(fixture.Session.Hud, "<Enabled>k__BackingField", true);
            Set(fixture.Session.ShotTiming, "<Enabled>k__BackingField", true);
            int reads = fixture.Memory.ReadAttempts, writes = fixture.Memory.WriteAttempts;
            int cameraReads = fixture.Camera.MemoryReadAttempts, cameraWrites = fixture.Camera.MemoryWriteAttempts;
            Set(fixture.Camera, "journalPath", Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "uncreated-exit-test-" + Guid.NewGuid().ToString("N"), "camera.xml"));
            Check(fixture.Session.RestoreAll() == String.Empty, "confirmed exit bypasses all restore paths, including unavailable journal storage");
            fixture.Session.Dispose(); fixture.Session.Dispose();
            Check(!fixture.Camera.Enabled && !fixture.Backend.HasPendingChanges && Field<bool>(fixture.Session, "disposed"),
                "confirmed exit releases camera/light ownership and marks session disposed");
            Check(fixture.Memory.ReadAttempts == reads && fixture.Memory.WriteAttempts == writes &&
                fixture.Camera.MemoryReadAttempts == cameraReads && fixture.Camera.MemoryWriteAttempts == cameraWrites,
                "exit cleanup performs zero game-memory read/write attempts");
            Check(Field<IntPtr>(fixture.Camera, "reader") == IntPtr.Zero && Field<IntPtr>(fixture.Camera, "writer") == IntPtr.Zero &&
                Field<SafeFileHandle>(fixture.Memory, "handle").IsClosed, "all original camera and lighting handles are closed");
            Check(fixture.Session.Hud.Enabled && fixture.Session.ShotTiming.Enabled,
                "managed HUD/timing records are discarded with session rather than restored against dead memory");
            Check(fixture.Camera.OriginalProcessExited && fixture.Session.OriginalProcessExited && fixture.Journal.State == "process-exited",
                "proven original exit remains known after handles close and journal is resolved");
        }
    }

    private static void TestWaitFailure()
    {
        using (Fixture fixture = new Fixture())
        {
            fixture.ReplaceReaderWithoutSynchronization();
            Check(!fixture.Camera.OriginalProcessExited, "WAIT_FAILED on a handle without SYNCHRONIZE is not proof of exit");
            Reject(delegate { fixture.Camera.Disable(); }, "unknown wait state preserves enabled camera");
            Check(fixture.Camera.Enabled && fixture.Backend.HasPendingChanges, "wait failure retains both recovery records");
            fixture.ExitChild();
            Check(!fixture.Camera.OriginalProcessExited && !fixture.Session.OriginalProcessExited,
                "even an actually exited child needs a valid original exit signal");
            Reject(delegate { fixture.Backend.DisposeAfterExit(fixture.Camera); }, "query-only lighting handle never supplies an unverified wait result");
            fixture.UseOriginalRecoveryReader();
            Check(fixture.Session.OriginalProcessExited, "another retained original SYNCHRONIZE handle establishes valid exit proof");
            fixture.Session.Dispose();
        }
    }

    private static void TestMismatchedOriginalHandle()
    {
        using (Fixture fixture = new Fixture())
        {
            fixture.ExitChild();
            Check(fixture.Camera.OriginalProcessExited, "mismatch test holds valid camera exit proof");
            int selfPid; using (Process self = Process.GetCurrentProcess()) selfPid = self.Id;
            ProcessMemory unrelated = MakeMemory(selfPid, NativeTest.OpenProcess(0x438, false, selfPid));
            // Simulate a stale/reused integer PID label: actual kernel identity
            // and creation time still belong to our live parent, not the child.
            Set(unrelated, "Pid", fixture.Pid);
            GameBackend other = MakeBackend(unrelated);
            try
            {
                Check(!other.CanDisposeAfterExit(fixture.Camera), "matching PID label cannot substitute a different original process handle");
                Reject(delegate { other.DisposeAfterExit(fixture.Camera); }, "lighting refuses to discard another process's journal");
                Check(other.HasPendingChanges && unrelated.ReadAttempts == 0 && unrelated.WriteAttempts == 0,
                    "identity mismatch retains journal without touching process memory");
            }
            finally { unrelated.Dispose(); }
            Set(fixture.Camera, "creationTime", fixture.Creation + 1);
            Check(!fixture.Memory.OriginalExitMatches(fixture.Camera), "creation-time mismatch rejects cleanup even after camera cached an exit signal");
            Set(fixture.Camera, "creationTime", fixture.Creation);
            fixture.Session.Dispose();
        }
    }

    private static void TestUiAutoDisconnectAndClose()
    {
        using (Fixture fixture = new Fixture())
        using (SafeMainForm form = new SafeMainForm(false))
        {
            Set(form, "session", fixture.Session);
            HudShortcutHook hook = (HudShortcutHook)FormatterServices.GetUninitializedObject(typeof(HudShortcutHook));
            Set(hook, "edges", new HudShortcutEdgeBuffer()); // No native hook installation.
            Set(form, "hudShortcutHook", hook);
            PadLease lease = (PadLease)FormatterServices.GetUninitializedObject(typeof(PadLease));
            Set(form, "padLease", lease); // No mapped view or input command.
            ShortcutOverlay overlay = new ShortcutOverlay(); Set(form, "shortcutOverlay", overlay);
            IntPtr formWindow = form.Handle;
            fixture.ExitChild();
            int reads = fixture.Memory.ReadAttempts, writes = fixture.Memory.WriteAttempts;
            Call(form, "PollKeys");
            Check(Field<StudioSession>(form, "session") == null && Field<PadLease>(form, "padLease") == null &&
                Field<HudShortcutHook>(form, "hudShortcutHook") == null, "poll automatically disconnects exited game and clears input/hook ownership");
            Check(Field<bool>(hook, "disposed") && Field<bool>(lease, "disposed") && !overlay.Visible,
                "auto-disconnect retires hook/pad lease and hides overlay");
            Check(Field<Label>(form, "status").Text.Contains("GT7 已退出"), "automatic release reports game exit rather than permanent restoration failure");
            Check(fixture.Memory.ReadAttempts == reads && fixture.Memory.WriteAttempts == writes,
                "UI exit polling does not attempt dead-process memory access");
            FormClosingEventArgs closing = new FormClosingEventArgs(CloseReason.UserClosing, false);
            Call(form, "OnClosing", form, closing);
            Check(!closing.Cancel && overlay.IsDisposed, "tool closes normally after game-first exit and disposes its overlay");
        }
        using (Fixture fixture = new Fixture())
        using (SafeMainForm form = new SafeMainForm(false))
        {
            Set(form, "session", fixture.Session);
            fixture.ExitChild();
            FormClosingEventArgs closing = new FormClosingEventArgs(CloseReason.UserClosing, false);
            Call(form, "OnClosing", form, closing);
            Check(!closing.Cancel && Field<StudioSession>(form, "session") == null,
                "close before the next polling tick also releases confirmed-exited process");
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly Process child;
        private IntPtr recoveryReader;
        private readonly string journalFile;
        internal readonly int Pid;
        internal readonly ulong Creation;
        internal readonly CameraController Camera;
        internal readonly CameraController.CameraJournal Journal;
        internal readonly ProcessMemory Memory;
        internal readonly GameBackend Backend;
        internal readonly StudioSession Session;
        internal Fixture()
        {
            child = new Process { StartInfo = new ProcessStartInfo { FileName = Assembly.GetExecutingAssembly().Location,
                Arguments = "--exit-test-child", UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true, RedirectStandardOutput = true } };
            child.Start();
            Task<string> ready = Task.Factory.StartNew(delegate { return child.StandardOutput.ReadLine(); });
            if (!ready.Wait(5000) || ready.Result == null || !ready.Result.StartsWith("READY ", StringComparison.Ordinal)) throw new InvalidOperationException("Owned child did not initialize.");
            ulong source = UInt64.Parse(ready.Result.Substring(6), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Pid = child.Id;
            IntPtr reader = NativeTest.OpenProcess(0x100400, false, Pid);
            recoveryReader = NativeTest.OpenProcess(0x100410, false, Pid);
            IntPtr writer = NativeTest.OpenProcess(0x100438, false, Pid), memory = NativeTest.OpenProcess(0x100400, false, Pid);
            if (reader == IntPtr.Zero || recoveryReader == IntPtr.Zero || writer == IntPtr.Zero || memory == IntPtr.Zero)
                throw new InvalidOperationException("Could not open own child handles.");
            Creation = CreationTime(reader);
            Camera = (CameraController)FormatterServices.GetUninitializedObject(typeof(CameraController));
            Set(Camera, "sync", new object()); Set(Camera, "reader", reader); Set(Camera, "writer", writer);
            Set(Camera, "creationTime", Creation); Set(Camera, "<Pid>k__BackingField", Pid); Set(Camera, "enabled", true);
            Set(Camera, "source", source); Set(Camera, "cloneVtable", 0x700000001000UL); Set(Camera, "cloneSecondaryVtable", 0x700000002000UL);
            Journal = new CameraController.CameraJournal { Schema = 2, Kind = "GT7GarageCamera", Pid = Pid, CreationTime = Creation, State = "enabled" };
            journalFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "owned-exit-camera-" + Guid.NewGuid().ToString("N") + ".xml");
            Set(Camera, "journal", Journal); Set(Camera, "journalPath", journalFile);
            Memory = MakeMemory(Pid, memory); Backend = MakeBackend(Memory); Set(Backend, "cameraOwner", Camera);
            Field<List<Mutation>>(Backend, "changes")[0].Address = source + 0x3000;
            Session = (StudioSession)FormatterServices.GetUninitializedObject(typeof(StudioSession));
            Set(Session, "Lighting", Backend); Set(Session, "Camera", Camera);
            Set(Session, "ShotTiming", new ShotTimingController(Backend)); Set(Session, "Hud", new HudVisibilityController(Backend));
        }
        internal void ExitChild()
        {
            if (child.HasExited) return;
            child.StandardInput.WriteLine("exit"); child.StandardInput.Flush();
            if (!child.WaitForExit(5000)) throw new InvalidOperationException("Own child exit timed out.");
        }
        internal void ReplaceReaderWithoutSynchronization()
        {
            IntPtr query = NativeTest.OpenProcess(0x410, false, Pid);
            if (query == IntPtr.Zero) throw new InvalidOperationException("Own child query handle unavailable.");
            NativeTest.CloseHandle(Field<IntPtr>(Camera, "reader")); Set(Camera, "reader", query);
        }
        internal void UseOriginalRecoveryReader()
        {
            if (recoveryReader == IntPtr.Zero) return;
            IntPtr previous = Field<IntPtr>(Camera, "reader"); if (previous != IntPtr.Zero) NativeTest.CloseHandle(previous);
            Set(Camera, "reader", recoveryReader); recoveryReader = IntPtr.Zero;
        }
        public void Dispose()
        {
            try
            {
                ExitChild();
                Set(Camera, "creationTime", Creation);
                if (!Field<bool>(Camera, "disposed")) UseOriginalRecoveryReader();
                Session.Dispose();
            }
            finally
            {
                if (recoveryReader != IntPtr.Zero) NativeTest.CloseHandle(recoveryReader);
                Memory.Dispose(); child.Dispose();
                if (File.Exists(journalFile)) File.Delete(journalFile);
            }
        }
    }

    private static ProcessMemory MakeMemory(int pid, IntPtr handle)
    {
        if (handle == IntPtr.Zero) throw new InvalidOperationException("Own process handle unavailable.");
        ProcessMemory result = (ProcessMemory)FormatterServices.GetUninitializedObject(typeof(ProcessMemory));
        Set(result, "handle", new SafeFileHandle(handle, true)); Set(result, "Pid", pid); Set(result, "Base", 0x140000000UL); return result;
    }
    private static GameBackend MakeBackend(ProcessMemory memory)
    {
        GameBackend result = (GameBackend)Activator.CreateInstance(typeof(GameBackend), BindingFlags.Instance | BindingFlags.NonPublic,
            null, new object[] { memory, new Bindings(), new Features() }, null);
        Field<List<Mutation>>(result, "changes").Add(new Mutation { Scope = "exposure", Kind = "float", Address = 0x700000003000UL, OriginalBytes = BitConverter.GetBytes(.25F) });
        return result;
    }
    private static ulong CreationTime(IntPtr process)
    {
        NativeTest.FileTime created, exited, kernel, user;
        if (!NativeTest.GetProcessTimes(process, out created, out exited, out kernel, out user)) throw new InvalidOperationException("GetProcessTimes failed.");
        return ((ulong)created.High << 32) | created.Low;
    }
    private static object Call(object instance, string method, params object[] args)
    {
        MethodInfo selected = null;
        foreach (MethodInfo candidate in instance.GetType().GetMethods(BindingFlags.Instance | BindingFlags.NonPublic))
            if (candidate.Name == method && candidate.GetParameters().Length == args.Length) { selected = candidate; break; }
        if (selected == null) throw new MissingMethodException(method);
        try { return selected.Invoke(instance, args); }
        catch (TargetInvocationException error) { throw error.InnerException; }
    }
    private static T Field<T>(object instance, string name)
    { return (T)instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(instance); }
    private static void Set(object instance, string name, object value)
    { instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(instance, value); }
    private static void Reject(Action action, string message)
    { bool rejected = false; try { action(); } catch (InvalidOperationException) { rejected = true; } Check(rejected, message); }
    private static void Check(bool condition, string message) { ++checks; if (!condition) throw new InvalidOperationException(message); Log("PASS " + message); }
    private static void Log(string message) { report.Add(message); Console.WriteLine(message); }
    private static class NativeTest
    {
        [StructLayout(LayoutKind.Sequential)] internal struct FileTime { internal uint Low, High; }
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr OpenProcess(uint rights, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr bytes, uint allocation, uint protection);
        [DllImport("kernel32.dll")] internal static extern bool VirtualFree(IntPtr address, UIntPtr bytes, uint type);
        [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] internal static extern bool GetProcessTimes(IntPtr handle, out FileTime creation, out FileTime exited, out FileTime kernel, out FileTime user);
    }
}
