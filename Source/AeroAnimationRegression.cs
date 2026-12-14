using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using GT7GarageStudio;

// Reuses AeroControlRegression's private self-process fixture. No form,
// keyboard hook, process lookup, real GT7 access, input or sleeping occurs.
internal static class AeroAnimationRegression
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly List<string> report = new List<string>();
    private static int checks;
    private static int Main()
    {
        try
        {
            StandardTravel(); NativeStartAndExtremes(); ReverseInPlace(); PauseAndLongFrame();
            ClockFaults(); RestoreEpoch(); WriteFaultAndCancel(); Disconnect(); VectorGuards();
            Log("PASS all " + checks + " smooth aero assertions; fake clock and self-process memory only."); return 0;
        }
        catch (Exception error) { Log("FAIL " + error); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "aero-animation-regression-results.txt"), report.ToArray()); }
    }
    private static void StandardTravel()
    {
        using (F f = new F())
        {
            int reads = f.Memory.ReadAttempts, writes = f.Memory.WriteCount;
            Check(!f.Controller.Toggle(false, null).Applied && reads == f.Memory.ReadAttempts && writes == f.Memory.WriteCount, "background toggle performs zero remote work");
            Check(f.Start().Applied && f.Controller.IsAnimating && f.All(0), "first toggle acquires exact visible zero pose rather than jumping to one");
            int intermediate = 0, completion = 0;
            for (int frame = 1; frame <= 72; ++frame)
            {
                AeroControlResult result = f.At(frame / 60.0, true);
                if (f.Value > 0 && f.Value < 1) ++intermediate;
                if (!String.IsNullOrEmpty(result.Message)) ++completion;
                if (frame == 36) Check(Math.Abs(f.Value - .5F) < .00001, "60Hz full stroke passes through midpoint after0.6 seconds");
            }
            Check(intermediate >= 65 && f.All(1) && !f.Controller.IsAnimating, "full0-to1 travel produces many intermediate frames and finishes at1.2 seconds");
            Check(completion == 1 && f.Controller.IsDeployed, "endpoint completion is reported exactly once and retains requested direction");
            writes = f.Memory.WriteCount; reads = f.Memory.ReadAttempts; f.Advance(5);
            Check(writes == f.Memory.WriteCount && reads == f.Memory.ReadAttempts && f.All(1), "completed endpoint stays idle without automatically reversing or rereading game memory");
            f.Start(); f.Advance(1.2);
            Check(f.All(0) && !f.Controller.IsAnimating && !f.Controller.IsDeployed, "next toggle traverses back to zero once and then stops");
        }
    }
    private static void NativeStartAndExtremes()
    {
        using (F f = new F())
        {
            float[] visible = { -.5F, 1.25F, -1, .3F, .8F, 0, 1 }; f.Visible(visible);
            Check(f.Start().Applied && f.Channels.SequenceEqual(Bytes(visible)), "initial publication exactly preserves negative sentinel and over-one native values");
            float[] copy = f.Controller.CurrentDeployments; copy[0] = 99;
            Check(f.Controller.CurrentDeployments[0] == -.5F, "published pose property returns a defensive copy");
            f.Advance(.6); float[] current = f.Controller.CurrentDeployments;
            Check(current.All(Finite) && Math.Abs(current[0] - .25F) < .00001 && Math.Abs(current[1] - 1.125F) < .00001, "each native channel interpolates continuously in its own finite range");
            f.Advance(.6); Check(f.All(1) && !f.Controller.IsAnimating, "heterogeneous native values converge to exact endpoint one");
            f.Backend.RestoreAero();
            Check(f.Channels.SequenceEqual(f.Original), "smooth writes retain first raw originals including NaN payload and negative zero for restoration");
            f.Visible(new float[] { Single.MaxValue, -Single.MaxValue, 0, -1, 1.25F, .5F, 1 }); f.Start(); f.Advance(.6);
            Check(f.Controller.CurrentDeployments.All(Finite) && f.Value > 0 && f.Controller.CurrentDeployments[1] < 0, "double interpolation avoids overflow between finite native extremes and endpoints");
            f.Advance(.6); Check(f.All(1) && !f.Controller.IsAnimating, "endpoint assignment is exact even after extreme-value interpolation");
        }
    }
    private static void ReverseInPlace()
    {
        using (F f = new F())
        {
            f.Start(); f.Advance(.4); float before = f.Value; byte[] position = f.Channels; int writes = f.Memory.WriteCount;
            Check(f.Start().Applied && !f.Controller.IsDeployed && f.Controller.IsAnimating && writes == f.Memory.WriteCount && position.SequenceEqual(f.Channels), "mid-stroke reversal changes intent without writing or jumping position");
            f.Advance(.1); Check(f.Value < before && Math.Abs(f.Value - .25F) < .00001, "reverse consumes only remaining distance at the normal full-stroke speed");
            before = f.Value; position = f.Channels; writes = f.Memory.WriteCount;
            f.Start(); f.Start(); f.Start();
            Check(f.Controller.IsDeployed && position.SequenceEqual(f.Channels) && writes == f.Memory.WriteCount, "rapid repeated reversals preserve current progress without endpoint snaps");
            f.Advance(.1); Check(f.Value > before && f.Value < 1, "next foreground frame follows the latest direction smoothly");
            f.Advance(1); Check(f.All(1) && !f.Controller.IsAnimating, "reversed segment finishes once without a return loop");
        }
    }
    private static void PauseAndLongFrame()
    {
        using (F f = new F())
        {
            f.Start(); f.Advance(.3); byte[] pose = f.Channels; int writes = f.Memory.WriteCount, reads = f.Memory.ReadAttempts;
            f.At(10, false); f.At(1000, false);
            Check(f.Controller.IsPaused && pose.SequenceEqual(f.Channels) && writes == f.Memory.WriteCount && reads == f.Memory.ReadAttempts, "background updates pause pose and perform no remote reads or writes");
            f.At(1001, true);
            Check(!f.Controller.IsPaused && pose.SequenceEqual(f.Channels) && writes == f.Memory.WriteCount, "first foreground frame discards the entire paused interval");
            float value = f.Value; f.At(1001 + 1.0 / 60, true);
            Check(f.Value > value && Math.Abs(f.Value - value - (1.0 / 60 / 1.2)) < .00001, "foreground motion continues from the paused position at the normal rate");
            value = f.Value; AeroControlResult late = f.At(10000, true);
            Check(f.Value > value && f.Value - value <= .05 / 1.2 + .00001 && f.Value < 1 && late.Message == String.Empty, "long scheduling delay advances at most50ms rather than jumping to endpoint");
        }
    }
    private static void ClockFaults()
    {
        foreach (double bad in new double[] { Double.NaN, Double.PositiveInfinity, -1 })
        using (F f = new F())
        {
            f.Start(); f.Advance(.1); AeroControlResult result = f.At(bad, true);
            Check(!result.Applied && !f.Controller.IsAnimating && !f.Controller.HasPendingChanges && f.Channels.SequenceEqual(f.Original), "invalid or backward clock stops and restores the animation");
            int reads = f.Memory.ReadAttempts, writes = f.Memory.WriteAttempts; f.At(100, true);
            Check(reads == f.Memory.ReadAttempts && writes == f.Memory.WriteAttempts, "clock fault cannot implicitly restart the old animation");
        }
    }
    private static void RestoreEpoch()
    {
        using (F f = new F())
        {
            f.Start(); f.Advance(.2); long epoch = f.Backend.AeroRestoreEpoch; f.Backend.RestoreLights();
            Check(f.Controller.IsAnimating && epoch == f.Backend.AeroRestoreEpoch, "independent light restoration does not cancel the aero animation");
            f.Limited(delegate { Check(!String.IsNullOrEmpty(f.Backend.RestoreAero()) && f.Controller.HasPendingChanges, "failed scope restoration preserves first originals while invalidating its animation epoch"); });
            int reads = f.Memory.ReadAttempts, writes = f.Memory.WriteAttempts; f.At(100, true);
            Check(!f.Controller.IsAnimating && reads == f.Memory.ReadAttempts && writes == f.Memory.WriteAttempts, "stale update after a failed restore makes zero new memory accesses");
            Check(f.Start().NeedsRecovery, "pending failed restoration must finish before another animation can start");
            f.Backend.RestoreAero(); f.At(101, true);
            Check(f.Channels.SequenceEqual(f.Original) && !f.Controller.IsAnimating, "successful retry restores originals without automatically resuming");
            Check(f.Start().Applied && f.Controller.IsAnimating && f.Controller.IsDeployed && f.All(0), "explicit later toggle starts a fresh first-one request from visible pose");
            f.Backend.RestoreAll(); reads = f.Memory.ReadAttempts; writes = f.Memory.WriteAttempts; f.At(102, true);
            Check(!f.Controller.IsAnimating && reads == f.Memory.ReadAttempts && writes == f.Memory.WriteAttempts, "restore-all permanently cancels the old timer before any later write");
        }
    }
    private static void WriteFaultAndCancel()
    {
        using (F f = new F())
        {
            f.Start(); f.Advance(.1);
            f.Limited(delegate
            {
                AeroControlResult failed = f.Pulse();
                Check(!failed.Applied && failed.NeedsRecovery && !f.Controller.IsAnimating && f.Controller.HasPendingChanges, "frame write failure stops animation and retains failed-rollback records");
                int reads = f.Memory.ReadAttempts, writes = f.Memory.WriteAttempts; f.At(10, true);
                Check(reads == f.Memory.ReadAttempts && writes == f.Memory.WriteAttempts, "faulted animation cannot keep retrying frame writes");
            });
            f.Backend.RestoreAero(); Check(f.Channels.SequenceEqual(f.Original), "recovery after a frame fault restores exact initial override bytes");
            f.Start(); f.Advance(.1); f.Controller.Cancel(); int count = f.Memory.WriteAttempts; f.Advance(2);
            Check(!f.Controller.IsAnimating && count == f.Memory.WriteAttempts && f.Controller.HasPendingChanges, "explicit fault cancellation stops writes while retaining independent recovery ownership");
        }
    }
    private static void Disconnect()
    {
        using (F f = new F())
        {
            f.Start(); f.Advance(.2); string warning; Check(f.Session.TryDisconnect(out warning), "session disconnect restores and disposes a partially animated scope");
            int reads = f.Memory.ReadAttempts, writes = f.Memory.WriteAttempts; f.At(100, true);
            Check(!f.Controller.IsAnimating && reads == f.Memory.ReadAttempts && writes == f.Memory.WriteAttempts && f.Channels.SequenceEqual(f.Original), "disconnected animation performs zero disposed-process reads or writes");
        }
    }
    private static void VectorGuards()
    {
        using (F f = new F())
        {
            int reads = f.Memory.ReadAttempts, writes = f.Memory.WriteAttempts;
            foreach (float[] invalid in new float[][] { null, new float[6], new float[8], new float[] { 0, 0, 0, Single.NaN, 0, 0, 0 }, new float[] { 0, 0, 0, Single.PositiveInfinity, 0, 0, 0 } })
                Reject(delegate { f.Backend.SetActiveWingDeployments(invalid); });
            Check(reads == f.Memory.ReadAttempts && writes == f.Memory.WriteAttempts && !f.Controller.HasPendingChanges, "invalid vector lengths and nonfinite values fail before remote work");
            float[] native = { -1, 1.25F, -.5F, 0, .2F, .6F, 1 }; f.Backend.SetActiveWingDeployments(native);
            Check(f.Channels.SequenceEqual(Bytes(native)), "native finite vector setter preserves signed and over-one values exactly");
            reads = f.Memory.ReadAttempts; writes = f.Memory.WriteAttempts; Reject(delegate { f.Backend.SetActiveWingDeployment(1.25F); });
            Check(reads == f.Memory.ReadAttempts && writes == f.Memory.WriteAttempts, "legacy scalar endpoint interface retains its strict0-to1 boundary");
        }
    }
    private sealed class F : IDisposable
    {
        private readonly object fixture;
        internal readonly GameBackend Backend; internal readonly StudioSession Session; internal readonly AeroController Controller;
        internal readonly byte[] Original;
        private double time;
        internal ProcessMemory Memory { get { return Backend.Memory; } }
        internal byte[] Channels { get { byte[] bytes = new byte[28]; Marshal.Copy(P(Backend.Binding.State + 0x184), bytes, 0, 28); return bytes; } }
        internal float Value { get { return BitConverter.ToSingle(Channels, 0); } }
        internal F()
        {
            fixture = Activator.CreateInstance(typeof(AeroControlRegression).GetNestedType("Fixture", BindingFlags.NonPublic), Hidden, null, new object[0], null);
            Backend = Get<GameBackend>(fixture, "Backend"); Session = Get<StudioSession>(fixture, "Session"); Controller = Get<AeroController>(fixture, "Controller");
            Original = (byte[])Call(fixture, "Seed", (byte)0xC0);
        }
        internal void Visible(float[] values)
        {
            ulong status = Backend.Binding.Car + 0x43A0;
            ulong first = unchecked((ulong)Marshal.ReadInt64(P(status + 0x20))), second = unchecked((ulong)Marshal.ReadInt64(P(status + 0x28)));
            byte[] bytes = Bytes(values); Marshal.Copy(bytes, 0, P(first + 0x184), 28); if (second != first) Marshal.Copy(bytes, 0, P(second + 0x184), 28);
        }
        internal bool All(float value) { byte[] bytes = Channels; for (int i = 0; i < 7; ++i) if (BitConverter.ToSingle(bytes, i * 4) != value) return false; return true; }
        internal AeroControlResult Start() { return Controller.Toggle(true, null); }
        internal AeroControlResult At(double next, bool foreground) { time = next; Set(fixture, "now", next); return Controller.Update(foreground); }
        internal AeroControlResult Pulse() { return At(time + 1.0 / 60, true); }
        internal void Advance(double seconds)
        {
            double end = time + seconds;
            while (time + 1e-9 < end) At(Math.Min(end, time + 1.0 / 60), true);
        }
        internal void Limited(Action action) { Call(fixture, "WithHandle", 0x100410U, action); }
        public void Dispose() { ((IDisposable)fixture).Dispose(); }
    }
    private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
    private static byte[] Bytes(float[] values) { byte[] bytes = new byte[values.Length * 4]; Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length); return bytes; }
    private static IntPtr P(ulong address) { return new IntPtr(unchecked((long)address)); }
    private static T Get<T>(object value, string name) { return (T)value.GetType().GetField(name, Hidden).GetValue(value); }
    private static void Set(object value, string name, object data) { value.GetType().GetField(name, Hidden).SetValue(value, data); }
    private static object Call(object value, string name, params object[] args) { try { return value.GetType().GetMethod(name, Hidden).Invoke(value, args); } catch (TargetInvocationException error) { throw error.InnerException; } }
    private static void Reject(Action action) { bool rejected = false; try { action(); } catch { rejected = true; } if (!rejected) throw new InvalidOperationException("expected argument rejection"); }
    private static void Check(bool passed, string line) { ++checks; if (!passed) throw new InvalidOperationException(line); Log("PASS " + line); }
    private static void Log(string line) { report.Add(line); Console.WriteLine(line); }
}
