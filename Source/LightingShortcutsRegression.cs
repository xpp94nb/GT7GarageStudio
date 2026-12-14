using System;
using System.Collections.Generic;
using System.IO;
using GT7GarageStudio;

// Pure policy and a fake lighting target. No processes, native input, hooks,
// UI windows, GT7 connection, or game memory APIs are invoked.
internal static class LightingShortcutsRegression
{
    private static int checks;
    private static readonly List<string> report = new List<string>();
    private static int Main()
    {
        try
        {
            TestPolicy(); TestCycles(); TestFrontFog(); TestRecovery(); TestFrontFogRecovery(); TestGates();
            Log("PASS " + checks + " lighting-shortcut assertions; pure fake-target tests only."); return 0;
        }
        catch (Exception error) { Log("FAIL " + error); return 1; }
        finally { File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "lighting-shortcuts-regression-results.txt"), report.ToArray()); }
    }
    private static Features All()
    { return new Features { headlamps = true, turn_signals = true, brake_lights = true, reverse_lights = true, front_fog = true, rear_fog = true, flash_lights = true, special_lights = true }; }
    private static LightCapabilities Cap(LightEquipment reverse, LightEquipment rain, LightEquipment flash, LightEquipment fog=LightEquipment.Unknown)
    { return new LightCapabilities(123, fog, rain, LightEquipment.Unknown, flash, reverse, "fixture"); }
    private static void TestPolicy()
    {
        int head = 0;
        for (int i = 0; i < 40; ++i) { head = LightingCyclePolicy.NextHeadlamp(head); Check(head == 1 + i % 4, "head cycle excludes automatic mode " + i); }
        int turn = 0;
        for (int i = 0; i < 16; ++i) { turn = LightingCyclePolicy.NextTurn(turn); Check(turn == (i + 1) % 4, "turn cycle wraps " + i); }
        Check(LightingCyclePolicy.NextHeadlamp(-1) == 1 && LightingCyclePolicy.NextHeadlamp(99) == 1,
            "head policy normalizes invalid values to off");
        Check(LightingCyclePolicy.NextTurn(-1) == 0 && LightingCyclePolicy.NextTurn(99) == 0,
            "turn policy normalizes invalid values to off");
        int combinations = 0;
        for (int featureBits = 0; featureBits < 64; ++featureBits)
        for (int metadata = 0; metadata < 81; ++metadata)
        {
            Features feature = new Features { brake_lights = (featureBits & 1) != 0, reverse_lights = (featureBits & 2) != 0,
                front_fog = (featureBits & 4) != 0, rear_fog = (featureBits & 8) != 0, flash_lights = (featureBits & 16) != 0, special_lights = (featureBits & 32) != 0 };
            LightCapabilities cap = Cap((LightEquipment)(metadata % 3), (LightEquipment)(metadata / 3 % 3), (LightEquipment)(metadata / 9 % 3), (LightEquipment)(metadata / 27));
            for (int start = 0; start <= 6; ++start)
            {
                ExtraLampMode expected = ExtraLampMode.AllOff;
                for (int distance = 1; distance <= 7; ++distance)
                {
                    int candidate = (start + distance) % 7;
                    bool available = candidate == 0 || candidate == 1 && feature.brake_lights ||
                        candidate == 2 && feature.reverse_lights && cap.Reverse != LightEquipment.NotEquipped ||
                        candidate == 3 && feature.front_fog && cap.Fog != LightEquipment.NotEquipped ||
                        candidate == 4 && feature.rear_fog && cap.Rain != LightEquipment.NotEquipped ||
                        candidate == 5 && feature.flash_lights && cap.Flash != LightEquipment.NotEquipped ||
                        candidate == 6 && feature.special_lights;
                    if (available) { expected = (ExtraLampMode)candidate; break; }
                }
                if (LightingCyclePolicy.NextExtra((ExtraLampMode)start, feature, cap) != expected)
                    throw new InvalidOperationException("Feature/equipment combination produced wrong ordered next lamp.");
                ++combinations;
            }
        }
        Check(combinations == 36288, "all 36288 feature/equipment/start combinations skip unavailable lamps in order including front fog");
        Check(LightingCyclePolicy.Available(ExtraLampMode.Special, All(), Cap(LightEquipment.NotEquipped, LightEquipment.NotEquipped, LightEquipment.NotEquipped)),
            "missing Flash equipment cannot imply missing Special equipment");
        Check(Cap(LightEquipment.NotEquipped, LightEquipment.Unknown, LightEquipment.Unknown).Reverse == LightEquipment.NotEquipped &&
            new LightCapabilities(null, LightEquipment.Unknown, LightEquipment.Unknown, LightEquipment.Unknown, LightEquipment.Unknown, "old fixture").Reverse == LightEquipment.Unknown,
            "reverse tri-state is independent and old constructor remains unknown");
    }
    private static void TestCycles()
    {
        Fake target = new Fake(All()); target.State.Headlamp = 0; target.State.TurnSignals = 2;
        LightingShortcuts keys = new LightingShortcuts(target);
        for (int i = 0; i < 9; ++i)
        {
            LightingShortcutResult result = keys.Apply(LightingShortcutAction.Headlamp, true, null);
            Check(result.Applied && !result.NeedsRecovery && target.State.Headlamp == 1 + i % 4 && target.State.TurnSignals == 2,
                "head action changes only head selection " + i);
        }
        int head = target.State.Headlamp;
        for (int i = 0; i < 8; ++i)
        {
            int previous = target.State.TurnSignals;
            Check(keys.Apply(LightingShortcutAction.TurnSignals, true, null).Applied && target.State.TurnSignals == (previous + 1) % 4 && target.State.Headlamp == head,
                "turn action changes only turn selection " + i);
        }
        int turn = target.State.TurnSignals;
        for (int i = 0; i < 14; ++i)
        {
            ExtraLampMode expected = (ExtraLampMode)((i + 1) % 7);
            LightingShortcutResult result = keys.Apply(LightingShortcutAction.ExtraLamps, true, null);
            Check(result.Applied && keys.ExtraState == expected && target.OnCount() == (expected == ExtraLampMode.AllOff ? 0 : 1) &&
                (expected == ExtraLampMode.AllOff || target.State.Value(LightingCyclePolicy.Channel(expected)) == 1),
                "extra action remains mutually exclusive and wraps through all off " + i);
            Check(target.State.Headlamp == head && target.State.TurnSignals == turn && target.Rank == 17,
                "extra cycle preserves independent head turn and ranking " + i);
        }
        target.State.Brake = target.State.Rain = true;
        LightingShortcutResult multiple = keys.Apply(LightingShortcutAction.ExtraLamps, true, null);
        Check(multiple.Applied && target.OnCount() == 0 && multiple.Message.Contains("多个"), "manual multiple lights first cycle to all off");
        Check(keys.Apply(LightingShortcutAction.ExtraLamps, true, null).Applied && target.State.Brake,
            "next action after clearing multiple lamps starts at Brake");
        target.State = new LightingShortcutState { Headlamp = head, TurnSignals = turn, Flash = true };
        Check(keys.Apply(LightingShortcutAction.ExtraLamps, true, null).Applied && target.State.Special,
            "fresh UI/native selection synchronizes cycle instead of using stale cached state");
        int writes = target.Writes; keys.Reset();
        Check(keys.ExtraState == ExtraLampMode.AllOff && target.Writes == writes && target.State.Special,
            "binding reset clears cycle bookkeeping without touching lamps");
        target = new Fake(All()); keys = new LightingShortcuts(target);
        LightCapabilities missing = Cap(LightEquipment.NotEquipped, LightEquipment.NotEquipped, LightEquipment.NotEquipped, LightEquipment.NotEquipped);
        keys.Apply(LightingShortcutAction.ExtraLamps, true, missing);
        Check(target.State.Brake, "Brake remains available through validated Feature");
        Check(target.NativeMarker[LightingChannel.Reverse] == 17 && target.NativeMarker[LightingChannel.FrontFog] == 17 && target.NativeMarker[LightingChannel.Rain] == 17 &&
            target.NativeMarker[LightingChannel.Flash] == 17 && !target.Owned[LightingChannel.Reverse] &&
            !target.Owned[LightingChannel.FrontFog] && !target.Owned[LightingChannel.Rain] && !target.Owned[LightingChannel.Flash],
            "known-missing inactive lamps are skipped without acquiring or writing their scopes");
        keys.Apply(LightingShortcutAction.ExtraLamps, true, missing);
        Check(target.State.Special && target.OnCount() == 1, "known missing reverse front fog rain and flash are skipped but unknown Special can be tried");
        keys.Apply(LightingShortcutAction.ExtraLamps, true, missing);
        Check(target.OnCount() == 0, "filtered cycle returns to all off");
        target.State = new LightingShortcutState { Reverse = true };
        keys.Apply(LightingShortcutAction.ExtraLamps, true, missing);
        Check(!target.State.Reverse && target.State.Special, "previously controlled lamp can be turned off after equipment resolves to missing");
    }
    private static void TestFrontFog()
    {
        Fake target=new Fake(All());target.State.Reverse=true;LightingShortcuts keys=new LightingShortcuts(target);
        LightingShortcutResult result=keys.Apply(LightingShortcutAction.ExtraLamps,true,null);
        Check(result.Applied && keys.ExtraState==ExtraLampMode.FrontFog && target.State.FrontFog && target.OnCount()==1 && result.Message.Contains("前雾"),"front fog follows reverse and is named in the extra-lamp cycle");
        result=keys.Apply(LightingShortcutAction.ExtraLamps,true,null);
        Check(result.Applied && target.State.Rain && !target.State.FrontFog && target.OnCount()==1,"rain follows front fog and clears its selection mutually exclusively");
        target.State=new LightingShortcutState{FrontFog=true};keys.Reset();
        Check(keys.Apply(LightingShortcutAction.ExtraLamps,true,null).Applied && target.State.Rain && !target.State.FrontFog,"manual or native front-fog selection synchronizes the next step to rain");
        target=new Fake(All());target.State.FrontFog=target.State.Brake=true;keys=new LightingShortcuts(target);
        result=keys.Apply(LightingShortcutAction.ExtraLamps,true,null);
        Check(result.Applied && target.OnCount()==0 && result.Message.Contains("多个"),"front fog participates in multiple-lamp detection and first clears to all off");
        target=new Fake(All());target.State.Reverse=true;keys=new LightingShortcuts(target);
        LightCapabilities absent=Cap(LightEquipment.Unknown,LightEquipment.Unknown,LightEquipment.Unknown,LightEquipment.NotEquipped);
        Check(keys.Apply(LightingShortcutAction.ExtraLamps,true,absent).Applied && target.State.Rain && !target.State.FrontFog && target.OnCount()==1,"known missing front fog is skipped between reverse and rain");
        Check(!target.Owned[LightingChannel.FrontFog] && target.NativeMarker[LightingChannel.FrontFog]==17,"known missing inactive front fog acquires no scope and receives no write");
        target=new Fake(All());target.State.Reverse=true;target.Feature.front_fog=false;keys=new LightingShortcuts(target);
        Check(keys.Apply(LightingShortcutAction.ExtraLamps,true,null).Applied && target.State.Rain && !target.Owned[LightingChannel.FrontFog] && target.NativeMarker[LightingChannel.FrontFog]==17,"disabled front-fog feature skips its turn and native scope entirely");
        target=new Fake(All());target.State.Reverse=true;keys=new LightingShortcuts(target);
        Check(keys.Apply(LightingShortcutAction.ExtraLamps,true,Cap(LightEquipment.Unknown,LightEquipment.Unknown,LightEquipment.Unknown)).Applied && target.State.FrontFog && target.OnCount()==1,"unknown fog equipment retains front fog as a native control to try");
        target=new Fake(All());target.State.FrontFog=true;keys=new LightingShortcuts(target);
        Check(keys.Apply(LightingShortcutAction.ExtraLamps,true,absent).Applied && !target.State.FrontFog && target.State.Rain && target.OnCount()==1,"already active front fog can be cleared even after metadata resolves to missing");
    }
    private static void TestRecovery()
    {
        Fake target = new Fake(All()); target.State.Brake = true;
        target.FailChannel = LightingChannel.Rain; target.FailAfterWrite = true;
        LightingShortcuts keys = new LightingShortcuts(target);
        LightingShortcutResult failed = keys.Apply(LightingShortcutAction.ExtraLamps, true, null);
        Check(!failed.Applied && !failed.NeedsRecovery && target.State.Brake && target.OnCount() == 1,
            "failure after partial extra writes restores prior mutually exclusive selection");
        Check(target.NativeMarker[LightingChannel.Brake] == 17 && target.NativeMarker[LightingChannel.Rain] == 17 &&
            !target.Owned[LightingChannel.Brake] && !target.Owned[LightingChannel.Rain],
            "rollback releases newly acquired scopes with exact pre-action native metadata");
        Check(keys.ExtraState == ExtraLampMode.AllOff, "failed transaction does not advance cycle bookkeeping");
        target.FailChannel = null;
        Check(keys.Apply(LightingShortcutAction.ExtraLamps, true, null).Applied && target.State.Reverse,
            "retry resumes from restored state rather than skipping next lamp");
        target = new Fake(All()); target.State.Headlamp = 0; target.FailChannel = LightingChannel.Headlamp; target.FailAfterWrite = true;
        failed = new LightingShortcuts(target).Apply(LightingShortcutAction.Headlamp, true, null);
        Check(!failed.Applied && !failed.NeedsRecovery && target.State.Headlamp == 0,
            "failed head cycle may restore original automatic mode although cycle never selects it");
        target = new Fake(All()); target.State.TurnSignals = 3; target.FailChannel = LightingChannel.TurnSignals; target.FailAfterWrite = true;
        failed = new LightingShortcuts(target).Apply(LightingShortcutAction.TurnSignals, true, null);
        Check(!failed.Applied && !failed.NeedsRecovery && target.State.TurnSignals == 3, "turn failure restores original hazard mode");
        target = new Fake(All()); target.State.Brake = true; target.FailChannel = LightingChannel.Rain; target.FailAfterWrite = true; target.FailRestore = LightingChannel.Brake;
        failed = new LightingShortcuts(target).Apply(LightingShortcutAction.ExtraLamps, true, null);
        Check(!failed.Applied && failed.NeedsRecovery && target.Owned[LightingChannel.Brake],
            "failed rollback reports recovery requirement and keeps pending ownership");
        target = new Fake(All()); target.IgnoreChannel = LightingChannel.Brake;
        failed = new LightingShortcuts(target).Apply(LightingShortcutAction.ExtraLamps, true, null);
        Check(!failed.Applied && !failed.NeedsRecovery && target.OnCount() == 0,
            "write that did not stick is detected by read-back and rolled back");
        target = new Fake(All()); target.FailRead = true;
        failed = new LightingShortcuts(target).Apply(LightingShortcutAction.ExtraLamps, true, null);
        Check(!failed.Applied && !failed.NeedsRecovery && target.Writes == 0, "unreadable initial state causes zero mutations");
    }
    private static void TestFrontFogRecovery()
    {
        Fake target=new Fake(All());target.State.Reverse=true;target.FailChannel=LightingChannel.FrontFog;target.FailAfterWrite=true;
        LightingShortcuts keys=new LightingShortcuts(target);LightingShortcutResult failed=keys.Apply(LightingShortcutAction.ExtraLamps,true,null);
        Check(!failed.Applied && !failed.NeedsRecovery && target.State.Reverse && !target.State.FrontFog && target.OnCount()==1,"failed front-fog activation rolls back to the preceding reverse selection");
        Check(target.NativeMarker[LightingChannel.FrontFog]==17 && !target.Owned[LightingChannel.FrontFog] && target.NativeMarker[LightingChannel.Reverse]==17 && !target.Owned[LightingChannel.Reverse],"front-fog rollback restores exact per-channel native metadata and scope ownership");
        Check(keys.ExtraState==ExtraLampMode.AllOff,"failed front-fog transaction never advances cycle bookkeeping");target.FailChannel=null;
        Check(keys.Apply(LightingShortcutAction.ExtraLamps,true,null).Applied && target.State.FrontFog && !target.State.Reverse && target.OnCount()==1,"retry after front-fog failure reaches the original next selection");
        bool rainOwned=target.Owned[LightingChannel.Rain];int rainMarker=target.NativeMarker[LightingChannel.Rain];target.FailChannel=LightingChannel.Rain;target.FailAfterWrite=true;
        failed=keys.Apply(LightingShortcutAction.ExtraLamps,true,null);
        Check(!failed.Applied && !failed.NeedsRecovery && target.State.FrontFog && !target.State.Rain && target.OnCount()==1,"failed rain activation restores an already owned front-fog selection");
        Check(target.Owned[LightingChannel.FrontFog] && target.NativeMarker[LightingChannel.FrontFog]==0x81 && target.Owned[LightingChannel.Rain]==rainOwned && target.NativeMarker[LightingChannel.Rain]==rainMarker,"rollback retains front-fog ownership and restores the exact prior rain scope checkpoint");
        target=new Fake(All());target.State.FrontFog=true;target.FailChannel=LightingChannel.Rain;target.FailAfterWrite=true;target.FailRestore=LightingChannel.FrontFog;
        failed=new LightingShortcuts(target).Apply(LightingShortcutAction.ExtraLamps,true,null);
        Check(!failed.Applied && failed.NeedsRecovery && target.Owned[LightingChannel.FrontFog],"failed front-fog rollback reports pending recovery instead of dropping native ownership");
        target=new Fake(All());target.State.Reverse=true;target.IgnoreChannel=LightingChannel.FrontFog;
        failed=new LightingShortcuts(target).Apply(LightingShortcutAction.ExtraLamps,true,null);
        Check(!failed.Applied && !failed.NeedsRecovery && target.State.Reverse && !target.State.FrontFog,"front-fog readback that does not stick restores the previous selection");
    }
    private static void TestGates()
    {
        Fake target = new Fake(All()); LightingShortcuts keys = new LightingShortcuts(target);
        foreach (LightingShortcutAction action in Enum.GetValues(typeof(LightingShortcutAction)))
            Check(!keys.Apply(action, false, null).Applied && target.Reads == 0 && target.SceneReads == 0 && target.Writes == 0,
                "outside-app action has no target reads or writes: " + action);
        target.Ready = false;
        Check(!keys.Apply(LightingShortcutAction.ExtraLamps, true, null).Applied && target.Reads == 0 && target.Writes == 0,
            "inactive scene cannot run a lamp cycle");
        target = new Fake(new Features()); keys = new LightingShortcuts(target);
        foreach (LightingShortcutAction action in Enum.GetValues(typeof(LightingShortcutAction))) keys.Apply(action, true, null);
        Check(target.Writes == 0, "disabled Features prevent all lamp writes");
        target = new Fake(All()); target.State.Headlamp = 9;
        Check(!new LightingShortcuts(target).Apply(LightingShortcutAction.Headlamp, true, null).Applied && target.Writes == 0,
            "corrupt mode is rejected before its first write");
    }

    private sealed class Fake : ILightingShortcutTarget
    {
        internal LightingShortcutState State;
        internal readonly Dictionary<LightingChannel, int> NativeMarker = new Dictionary<LightingChannel, int>();
        internal readonly Dictionary<LightingChannel, bool> Owned = new Dictionary<LightingChannel, bool>();
        internal int Reads, SceneReads, Writes;
        internal bool Ready = true, FailRead, FailAfterWrite;
        internal LightingChannel? FailChannel, FailRestore, IgnoreChannel;
        internal int Rank = 17;
        public Features Feature { get; private set; }
        public bool SceneValid { get { ++SceneReads; return Ready; } }
        internal Fake(Features feature)
        {
            Feature = feature;
            foreach (LightingChannel channel in Enum.GetValues(typeof(LightingChannel))) { NativeMarker[channel] = 17; Owned[channel] = false; }
        }
        public LightingShortcutState Read() { ++Reads; if (FailRead) throw new IOException("simulated read failure"); return State; }
        private sealed class Saved
        {
            internal LightingShortcutState State;
            internal Dictionary<LightingChannel, int> Marker;
            internal Dictionary<LightingChannel, bool> Owned;
        }
        public object Checkpoint()
        { return new Saved { State = State, Marker = new Dictionary<LightingChannel, int>(NativeMarker), Owned = new Dictionary<LightingChannel, bool>(Owned) }; }
        public void Write(LightingChannel channel, int value)
        {
            ++Writes;
            if (FailChannel == channel && !FailAfterWrite) throw new IOException("simulated write failure");
            Owned[channel] = true; NativeMarker[channel] = 0x80 | value;
            if (IgnoreChannel != channel) Assign(channel, value);
            if (FailChannel == channel && FailAfterWrite) throw new IOException("simulated partial write failure");
        }
        public void Restore(LightingChannel channel, int previousValue, object checkpoint)
        {
            if (FailRestore == channel) throw new IOException("simulated restore failure");
            Saved saved = (Saved)checkpoint;
            Assign(channel, previousValue); NativeMarker[channel] = saved.Marker[channel]; Owned[channel] = saved.Owned[channel];
        }
        private void Assign(LightingChannel channel, int value)
        {
            switch (channel)
            {
                case LightingChannel.Headlamp: State.Headlamp = value; break;
                case LightingChannel.TurnSignals: State.TurnSignals = value; break;
                case LightingChannel.Brake: State.Brake = value != 0; break;
                case LightingChannel.Reverse: State.Reverse = value != 0; break;
                case LightingChannel.FrontFog: State.FrontFog = value != 0; break;
                case LightingChannel.Rain: State.Rain = value != 0; break;
                case LightingChannel.Flash: State.Flash = value != 0; break;
                case LightingChannel.Special: State.Special = value != 0; break;
            }
        }
        internal int OnCount()
        { return (State.Brake ? 1 : 0) + (State.Reverse ? 1 : 0) + (State.FrontFog ? 1 : 0) + (State.Rain ? 1 : 0) + (State.Flash ? 1 : 0) + (State.Special ? 1 : 0); }
    }
    private static void Check(bool condition, string message) { ++checks; if (!condition) throw new InvalidOperationException(message); Log("PASS " + message); }
    private static void Log(string message) { report.Add(message); Console.WriteLine(message); }
}
