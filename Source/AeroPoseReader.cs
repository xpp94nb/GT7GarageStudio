using System;
using System.IO;

namespace GT7GarageStudio
{
    // Matches the renderer's InterpolatedCarStatus::getActiveWing, without
    // executing game code or acquiring a mutation scope. It deliberately keeps
    // native negative values (including unused-channel -1) unchanged.
    internal static class AeroPoseReader
    {
        internal static float[] Read(GameBackend backend) { return Read(backend, null); }

        // The optional observation seam is used only by self-process race
        // regressions. Normal construction/reads have no callback or writes.
        internal static float[] Read(GameBackend backend, Action beforeValidation)
        {
            if (backend == null) throw new ArgumentNullException("backend");
            IOException last = null;
            for (int attempt = 0; attempt < 3; ++attempt)
            {
                try
                {
                    Identity first = Capture(backend);
                    ProcessMemory memory = backend.Memory;
                    byte[] previous = memory.Read(first.Previous + 0x184, 28);
                    byte[] current = first.Current == first.Previous ? previous : memory.Read(first.Current + 0x184, 28);
                    float[] result = Blend(previous, current, first.PreviousWeight, first.CurrentWeight);
                    if (beforeValidation != null) beforeValidation();
                    Identity after = Capture(backend);
                    if (!first.Same(after) || !SameBytes(previous, memory.Read(first.Previous + 0x184, 28)) ||
                        (first.Current != first.Previous && !SameBytes(current, memory.Read(first.Current + 0x184, 28))))
                        throw new IOException("车辆动画帧正在切换，尚未取得稳定的当前姿态。");
                    return result;
                }
                catch (IOException error) { last = error; }
            }
            throw new IOException("无法确认当前可见空气动力动画姿态，未开始过渡。" + (last == null ? "" : " " + last.Message), last);
        }

        private sealed class Identity
        {
            internal ulong Component, Owner, Stage, Impl, Car, State, Render, Parameters, Status;
            internal ulong Previous, Current;
            internal float PreviousWeight, CurrentWeight;
            internal uint WingCountBits;
            internal byte[] Header, Descriptor;
            internal bool Same(Identity other)
            {
                return Component == other.Component && Owner == other.Owner && Stage == other.Stage && Impl == other.Impl &&
                    Car == other.Car && State == other.State && Render == other.Render && Parameters == other.Parameters &&
                    Status == other.Status && Previous == other.Previous && Current == other.Current && WingCountBits == other.WingCountBits &&
                    SameBytes(Header, other.Header) && SameBytes(Descriptor, other.Descriptor);
            }
        }

        private static Identity Capture(GameBackend backend)
        {
            if (!backend.SceneValid()) throw new IOException("当前车库或车辆展示已改变。");
            Bindings binding = backend.Binding;
            ProcessMemory memory = backend.Memory;
            Identity value = new Identity { Component = binding.Component, Owner = binding.Owner, Stage = binding.Stage,
                Impl = binding.Impl, Car = binding.Car, State = binding.State, Render = binding.Render, Parameters = binding.Parameters };
            if (memory.U64(value.Component) != memory.Base + memory.Layout.CarComponent || memory.U64(value.Component + 8) != value.Owner ||
                memory.U64(value.Component + 0x20) != value.Car || memory.U64(value.Owner + 0x48) != value.Stage ||
                memory.U64(value.Stage) != memory.Base + memory.Layout.Stage || memory.U64(value.Stage + 8) != value.Impl ||
                memory.U64(value.Car + 0x2228) != value.State || memory.U64(value.Car + 0x60) != value.Render ||
                memory.U64(value.Render + 0x138) != value.Parameters)
                throw new IOException("当前车辆与渲染器归属尚未确认。");

            // Native CarImpl reset 20C6F73/20C6F7D constructs this precise
            // embedded status at Car+43A0, from descriptor Car+A0. Native
            // update 20C1B78 passes that same object to this car's renderer.
            value.Status = Pointer(memory.U64(value.Parameters + 0x698));
            if (value.Status != value.Car + 0x43A0 || memory.U64(value.Status) != memory.Base + memory.Layout.CarStatus ||
                memory.U64(memory.Base + memory.Layout.CarStatus + memory.Layout.WingSlot) != memory.Base + memory.Layout.WingReader ||
                memory.U64(memory.Base + memory.Layout.CarStatus + memory.Layout.WingSlotNext) != memory.Base + memory.Layout.WingReaderNext)
                throw new IOException("当前动画状态不是此车辆的已识别渲染接口。");
            value.Header = memory.Read(value.Status, 0x38);
            value.Descriptor = memory.Read(value.Car + 0xA0, 24);
            ulong staticData = Pointer(BitConverter.ToUInt64(value.Descriptor, 0));
            Pointer(BitConverter.ToUInt64(value.Descriptor, 8));
            if (BitConverter.ToUInt64(value.Header, 0x10) != staticData ||
                BitConverter.ToUInt64(value.Header, 0x18) != BitConverter.ToUInt64(value.Descriptor, 16))
                throw new IOException("动画状态已切换到其他车辆数据。");
            value.Previous = Pointer(BitConverter.ToUInt64(value.Header, 0x20));
            value.Current = Pointer(BitConverter.ToUInt64(value.Header, 0x28));
            value.PreviousWeight = BitConverter.ToSingle(value.Header, 0x30);
            value.CurrentWeight = BitConverter.ToSingle(value.Header, 0x34);
            // The native getter multiplies these raw weights directly. Its
            // constructor sets (1,0), but no universal clamp/sum invariant is
            // established for every caller. Preserve finite extrapolation.
            if (!Finite(value.PreviousWeight) || !Finite(value.CurrentWeight))
                throw new IOException("当前动画帧混合权重尚未稳定。");
            // Count is an ownership/coherence token only: shaders expose all
            // seven getters, so unused -1 channels must also remain exact.
            value.WingCountBits = memory.U32(staticData + 0x30) & 0x700000;
            return value;
        }

        private static float[] Blend(byte[] previous, byte[] current, float previousWeight, float currentWeight)
        {
            float[] result = new float[7], products = new float[2];
            for (int i = 0; i < result.Length; ++i)
            {
                float a = BitConverter.ToSingle(previous, i * 4), b = BitConverter.ToSingle(current, i * 4);
                // Native MULSS propagates NaN even when its weight is zero.
                if (!Finite(a) || !Finite(b)) throw new IOException("当前动画姿态包含非有限值。");
                products[0] = a * previousWeight; products[1] = b * currentWeight;
                result[i] = products[0] + products[1];
                if (!Finite(result[i])) throw new IOException("当前动画姿态混合结果无效。");
            }
            return result;
        }
        private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }
        private static ulong Pointer(ulong value)
        {
            if (value < 0x10000 || value > 0x00007FFFFFFEFFFFUL) throw new IOException("动画状态地址无效。");
            return value;
        }
        private static bool SameBytes(byte[] first, byte[] second)
        {
            if (first.Length != second.Length) return false;
            for (int i = 0; i < first.Length; ++i) if (first[i] != second[i]) return false;
            return true;
        }
    }
}
