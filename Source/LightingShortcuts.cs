using System;
using System.Collections.Generic;

namespace GT7GarageStudio
{
    internal enum LightingShortcutAction { Headlamp, TurnSignals, ExtraLamps }
    internal enum ExtraLampMode { AllOff, Brake, Reverse, FrontFog, Rain, Flash, Special }
    internal enum LightingChannel { Headlamp, TurnSignals, Brake, Reverse, FrontFog, Rain, Flash, Special }

    internal sealed class LightingShortcutResult
    {
        internal bool Applied { get; private set; }
        internal bool NeedsRecovery { get; private set; }
        internal string Message { get; private set; }
        internal LightingShortcutResult(bool applied, bool recovery, string message)
        { Applied = applied; NeedsRecovery = recovery; Message = message; }
    }

    internal struct LightingShortcutState
    {
        internal int Headlamp, TurnSignals;
        internal bool Brake, Reverse, FrontFog, Rain, Flash, Special;
        internal int Value(LightingChannel channel)
        {
            switch (channel)
            {
                case LightingChannel.Headlamp: return Headlamp;
                case LightingChannel.TurnSignals: return TurnSignals;
                case LightingChannel.Brake: return Brake ? 1 : 0;
                case LightingChannel.Reverse: return Reverse ? 1 : 0;
                case LightingChannel.FrontFog: return FrontFog ? 1 : 0;
                case LightingChannel.Rain: return Rain ? 1 : 0;
                case LightingChannel.Flash: return Flash ? 1 : 0;
                case LightingChannel.Special: return Special ? 1 : 0;
                default: throw new ArgumentOutOfRangeException("channel");
            }
        }
    }

    internal static class LightingCyclePolicy
    {
        internal static int NextHeadlamp(int current) { return current >= 1 && current < 4 ? current + 1 : 1; }
        internal static int NextTurn(int current) { return current >= 0 && current < 3 ? current + 1 : 0; }
        internal static bool Controllable(ExtraLampMode mode, Features feature)
        {
            if (feature == null) return false;
            switch (mode)
            {
                case ExtraLampMode.Brake: return feature.brake_lights;
                case ExtraLampMode.Reverse: return feature.reverse_lights;
                case ExtraLampMode.FrontFog: return feature.front_fog;
                case ExtraLampMode.Rain: return feature.rear_fog;
                case ExtraLampMode.Flash: return feature.flash_lights;
                case ExtraLampMode.Special: return feature.special_lights;
                default: return false;
            }
        }
        internal static bool Available(ExtraLampMode mode, Features feature, LightCapabilities capabilities)
        {
            if (mode == ExtraLampMode.AllOff) return true;
            if (!Controllable(mode, feature)) return false;
            if (capabilities == null) return true;
            if (mode == ExtraLampMode.Reverse) return capabilities.Reverse != LightEquipment.NotEquipped;
            if (mode == ExtraLampMode.FrontFog) return capabilities.Fog != LightEquipment.NotEquipped;
            if (mode == ExtraLampMode.Rain) return capabilities.Rain != LightEquipment.NotEquipped;
            if (mode == ExtraLampMode.Flash) return capabilities.Flash != LightEquipment.NotEquipped;
            // No reliable equipment metadata for Brake or stageOptionLight0.
            // In particular, Flash metadata says nothing about Special.
            return true;
        }
        internal static ExtraLampMode NextExtra(ExtraLampMode current, Features feature, LightCapabilities capabilities)
        {
            int first = (int)current;
            if (first < 0 || first > 6) first = 0;
            for (int step = 1; step <= 7; ++step)
            {
                ExtraLampMode candidate = (ExtraLampMode)((first + step) % 7);
                if (Available(candidate, feature, capabilities)) return candidate;
            }
            return ExtraLampMode.AllOff;
        }
        internal static LightingChannel Channel(ExtraLampMode mode)
        {
            if (mode < ExtraLampMode.Brake || mode > ExtraLampMode.Special) throw new ArgumentOutOfRangeException("mode");
            return (LightingChannel)((int)mode + 1);
        }
        internal static string Name(ExtraLampMode mode)
        {
            switch (mode)
            {
                case ExtraLampMode.Brake: return "刹车灯";
                case ExtraLampMode.Reverse: return "倒车灯";
                case ExtraLampMode.FrontFog: return "前雾灯";
                case ExtraLampMode.Rain: return "雨灯／后雾灯";
                case ExtraLampMode.Flash: return "闪灯／信号灯";
                case ExtraLampMode.Special: return "特殊光照（配备未知，可尝试）";
                default: return "其他灯全关";
            }
        }
    }

    // The adapter is separable so cycle selection, transaction ordering and
    // recovery can be exercised without a process, keyboard hook or game input.
    internal interface ILightingShortcutTarget
    {
        Features Feature { get; }
        bool SceneValid { get; }
        LightingShortcutState Read();
        object Checkpoint();
        void Write(LightingChannel channel, int value);
        void Restore(LightingChannel channel, int previousValue, object checkpoint);
    }

    internal sealed class LightingShortcuts
    {
        private readonly ILightingShortcutTarget target;
        internal ExtraLampMode ExtraState { get; private set; }
        internal LightingShortcuts(GameBackend backend) : this(new BackendTarget(backend)) { }
        internal LightingShortcuts(ILightingShortcutTarget target)
        { if (target == null) throw new ArgumentNullException("target"); this.target = target; Reset(); }
        internal void Reset() { ExtraState = ExtraLampMode.AllOff; }
        private struct Change
        {
            internal LightingChannel Channel;
            internal int Value;
            internal Change(LightingChannel channel, int value) { Channel = channel; Value = value; }
        }

        internal LightingShortcutResult Apply(LightingShortcutAction action, bool gameForeground, LightCapabilities capabilities)
        {
            if (!gameForeground) return new LightingShortcutResult(false, false, String.Empty);
            Features feature = target.Feature;
            if (feature == null) return new LightingShortcutResult(false, false, "灯光功能尚未就绪。");
            if ((action == LightingShortcutAction.Headlamp && !feature.headlamps) ||
                (action == LightingShortcutAction.TurnSignals && !feature.turn_signals))
                return new LightingShortcutResult(false, false, "当前灯光控制未启用。");
            LightingShortcutState before;
            object checkpoint;
            try
            {
                if (!target.SceneValid) return new LightingShortcutResult(false, false, "当前车辆展示尚未就绪。");
                before = target.Read(); checkpoint = target.Checkpoint();
            }
            catch (Exception error) { return new LightingShortcutResult(false, false, "读取灯光状态失败，未切换：" + error.Message); }

            List<Change> plan = new List<Change>();
            ExtraLampMode nextExtra = ExtraState;
            string message;
            switch (action)
            {
                case LightingShortcutAction.Headlamp:
                    if (before.Headlamp < 0 || before.Headlamp > 4) return new LightingShortcutResult(false, false, "头灯状态无效，未切换。");
                    int nextHead = LightingCyclePolicy.NextHeadlamp(before.Headlamp);
                    plan.Add(new Change(LightingChannel.Headlamp, nextHead));
                    message = "大灯：" + new string[] { "自动", "关闭", "示宽灯", "近光灯", "远光灯" }[nextHead]; break;
                case LightingShortcutAction.TurnSignals:
                    if (before.TurnSignals < 0 || before.TurnSignals > 3) return new LightingShortcutResult(false, false, "转向灯状态无效，未切换。");
                    int nextTurn = LightingCyclePolicy.NextTurn(before.TurnSignals);
                    plan.Add(new Change(LightingChannel.TurnSignals, nextTurn));
                    message = "转向灯：" + new string[] { "关闭", "左转向灯", "右转向灯", "双闪警示灯" }[nextTurn]; break;
                case LightingShortcutAction.ExtraLamps:
                    int onCount = 0; ExtraLampMode current = ExtraLampMode.AllOff;
                    for (int i = 1; i <= 6; ++i)
                    {
                        ExtraLampMode mode = (ExtraLampMode)i;
                        if (LightingCyclePolicy.Controllable(mode, feature) && before.Value(LightingCyclePolicy.Channel(mode)) != 0)
                        { ++onCount; current = mode; }
                    }
                    nextExtra = onCount > 1 ? ExtraLampMode.AllOff : LightingCyclePolicy.NextExtra(current, feature, capabilities);
                    // Off commands also cover a previously controlled Unknown
                    // lamp that was subsequently identified as NotEquipped.
                    for (int i = 1; i <= 6; ++i)
                    {
                        ExtraLampMode mode = (ExtraLampMode)i;
                        if (mode != nextExtra && LightingCyclePolicy.Controllable(mode, feature) &&
                            (LightingCyclePolicy.Available(mode, feature, capabilities) || before.Value(LightingCyclePolicy.Channel(mode)) != 0))
                            plan.Add(new Change(LightingCyclePolicy.Channel(mode), 0));
                    }
                    if (nextExtra != ExtraLampMode.AllOff) plan.Add(new Change(LightingCyclePolicy.Channel(nextExtra), 1));
                    if (plan.Count == 0) return new LightingShortcutResult(false, false, "没有已启用的其他灯光控制。");
                    message = onCount > 1 ? "检测到多个其他灯，已先全部关闭；再按主键盘 0 从首个可用灯开始循环。" : "其他灯：" + LightingCyclePolicy.Name(nextExtra);
                    break;
                default: return new LightingShortcutResult(false, false, "未知灯光快捷键。");
            }

            List<Change> attempted = new List<Change>();
            try
            {
                foreach (Change change in plan) { attempted.Add(change); target.Write(change.Channel, change.Value); }
                LightingShortcutState after = target.Read();
                foreach (Change change in plan)
                    if (after.Value(change.Channel) != change.Value) throw new InvalidOperationException("灯光状态未确认。");
                if (action == LightingShortcutAction.ExtraLamps) ExtraState = nextExtra;
                return new LightingShortcutResult(true, false, message);
            }
            catch (Exception failure)
            {
                bool failedRecovery = false;
                for (int i = attempted.Count - 1; i >= 0; --i)
                {
                    Change change = attempted[i];
                    try { target.Restore(change.Channel, before.Value(change.Channel), checkpoint); }
                    catch { failedRecovery = true; }
                }
                try
                {
                    LightingShortcutState restored = target.Read();
                    foreach (Change change in attempted)
                        if (restored.Value(change.Channel) != before.Value(change.Channel)) failedRecovery = true;
                }
                catch { failedRecovery = true; }
                return new LightingShortcutResult(false, failedRecovery,
                    failedRecovery ? "灯光切换未完成，部分状态仍需还原，请使用还原灯光：" + failure.Message :
                        "灯光切换失败，已恢复切换前状态：" + failure.Message);
            }
        }

        private sealed class BackendTarget : ILightingShortcutTarget
        {
            private readonly GameBackend backend;
            private static readonly string[] Scopes = { "head", "turn", "brake", "reverse", "front_fog", "rear_fog", "flash", "special" };
            internal BackendTarget(GameBackend backend)
            { if (backend == null) throw new ArgumentNullException("backend"); this.backend = backend; }
            public Features Feature { get { return backend.Feature; } }
            public bool SceneValid { get { return backend.SceneValid(); } }
            public LightingShortcutState Read()
            {
                if (!backend.SceneValid()) throw new InvalidOperationException("车辆展示已改变。");
                return new LightingShortcutState { Headlamp = backend.HeadlampMode, TurnSignals = backend.TurnMode,
                    Brake = backend.BrakeLightOn, Reverse = backend.ReverseLightOn, FrontFog = backend.FrontFogOn, Rain = backend.RearFogOn,
                    Flash = backend.FlashLightOn, Special = backend.SpecialLightOn };
            }
            public object Checkpoint()
            {
                bool[] owned = new bool[Scopes.Length];
                for (int i = 0; i < owned.Length; ++i) owned[i] = backend.HasPendingScope(Scopes[i]);
                return owned;
            }
            public void Write(LightingChannel channel, int value)
            {
                switch (channel)
                {
                    case LightingChannel.Headlamp: backend.SetHeadlamp(value); break;
                    case LightingChannel.TurnSignals: backend.SetTurn(value); break;
                    case LightingChannel.Brake: backend.SetBrakeLight(value != 0); break;
                    case LightingChannel.Reverse: backend.SetReverseLight(value != 0); break;
                    case LightingChannel.FrontFog: backend.SetFrontFog(value != 0); break;
                    case LightingChannel.Rain: backend.SetRearFog(value != 0); break;
                    case LightingChannel.Flash: backend.SetFlashLight(value != 0); break;
                    case LightingChannel.Special: backend.SetSpecialLight(value != 0); break;
                    default: throw new ArgumentOutOfRangeException("channel");
                }
            }
            public void Restore(LightingChannel channel, int previousValue, object checkpoint)
            {
                bool[] owned = (bool[])checkpoint;
                if (owned[(int)channel]) { Write(channel, previousValue); return; }
                // If this action first acquired the scope, restore the exact
                // original native masks/bytes rather than merely toggling off.
                string scope = Scopes[(int)channel];
                if (!backend.HasPendingScope(scope)) return;
                string warning = backend.RestoreScope(scope);
                if (!String.IsNullOrEmpty(warning) || backend.HasPendingScope(scope))
                    throw new InvalidOperationException(String.IsNullOrEmpty(warning) ? "灯光还原记录仍待处理。" : warning);
            }
        }
    }
}
