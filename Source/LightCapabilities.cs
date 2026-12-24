using System;
using System.IO;

namespace GT7GarageStudio
{
    internal enum LightEquipment { Unknown, NotEquipped, Equipped }

    // Read-only DMS metadata. A missing/unloaded record is never evidence that
    // a model has no lamp. In particular, native GetLampInfo also returns zeros
    // on lookup failure, so its zero-filled result cannot be used directly.
    internal sealed class LightCapabilities
    {
        internal LightEquipment Fog { get; private set; }
        internal LightEquipment Rain { get; private set; }
        internal LightEquipment Rank { get; private set; }
        internal LightEquipment Flash { get; private set; }
        internal LightEquipment Reverse { get; private set; }
        internal LightEquipment VariableWing { get; private set; }
        // No native equipment field has been proved for a separate animated
        // diffuser. A missing VariableWing never establishes its absence.
        internal LightEquipment Diffuser { get { return LightEquipment.Unknown; } }
        internal LightEquipment Special { get { return LightEquipment.Unknown; } }
        internal int? CarCode { get; private set; }
        internal string Description { get; private set; }

        internal LightCapabilities(int? carCode, LightEquipment fog, LightEquipment rain,
            LightEquipment rank, LightEquipment flash, string detail)
            : this(carCode, fog, rain, rank, flash, LightEquipment.Unknown, detail) { }

        internal LightCapabilities(int? carCode, LightEquipment fog, LightEquipment rain,
            LightEquipment rank, LightEquipment flash, LightEquipment reverse, string detail)
            : this(carCode, fog, rain, rank, flash, reverse, LightEquipment.Unknown, detail) { }

        internal LightCapabilities(int? carCode, LightEquipment fog, LightEquipment rain,
            LightEquipment rank, LightEquipment flash, LightEquipment reverse, LightEquipment variableWing, string detail)
        {
            CarCode = carCode; Fog = fog; Rain = rain; Rank = rank; Flash = flash; Reverse = reverse; VariableWing = variableWing;
            Description = (carCode.HasValue ? "车型代码 " + carCode.Value + "：" : "") + detail;
        }

        internal static string Describe(LightEquipment value)
        {
            return value == LightEquipment.Equipped ? "已配备" :
                value == LightEquipment.NotEquipped ? "未配备" : "未知";
        }

        internal static LightCapabilities Unknown(string reason) { return Unknown(null, reason); }
        private static LightCapabilities Unknown(int? code, string reason)
        {
            return new LightCapabilities(code, LightEquipment.Unknown, LightEquipment.Unknown,
                LightEquipment.Unknown, LightEquipment.Unknown, reason);
        }

        private sealed class VehicleIdentity
        {
            internal ulong Stub, Buffer, Vehicle, Parameter, Header;
            internal int Index, Code;
            internal bool Same(VehicleIdentity other)
            {
                return Stub == other.Stub && Buffer == other.Buffer && Vehicle == other.Vehicle &&
                    Parameter == other.Parameter && Header == other.Header && Index == other.Index && Code == other.Code;
            }
        }

        private sealed class CacheIdentity
        {
            internal ulong Provider, Descriptors, Handle, Data, Control, Begin, End;
            internal bool Same(CacheIdentity other)
            {
                return Provider == other.Provider && Descriptors == other.Descriptors && Handle == other.Handle &&
                    Data == other.Data && Control == other.Control && Begin == other.Begin && End == other.End;
            }
        }

        private static ulong Pointer(ulong value)
        {
            if (value < 0x10000 || value > 0x00007FFFFFFEFFFFUL)
                throw new IOException("无效的车型元数据地址。");
            return value;
        }

        // Exact native route: 20BF040 -> VehicleBufferStub::slotF0 (21A8CE0)
        // -> CarObject::slot540 (5DE4F0) -> GTCarParameter::Car.getCarCode
        // (C96010). CarImpl+2220/+20 is deliberately not interpreted as a code.
        private static VehicleIdentity ReadVehicle(ProcessMemory memory, Bindings binding)
        {
            if (memory.U64(binding.Component) != memory.Base + memory.Layout.CarComponent ||
                memory.U64(binding.Component + 8) != binding.Owner ||
                memory.U64(binding.Component + 0x20) != binding.Car ||
                memory.U64(binding.Owner + 0x48) != binding.Stage ||
                memory.U64(binding.Stage) != memory.Base + memory.Layout.Stage ||
                memory.U64(binding.Stage + 8) != binding.Impl)
                throw new IOException("当前车辆已改变。");
            VehicleIdentity result = new VehicleIdentity();
            result.Stub = Pointer(memory.U64(binding.Impl + 0x4B8));
            if (memory.U64(result.Stub) != memory.Base + memory.Layout.VehicleBuffer ||
                memory.U64(memory.Base + memory.Layout.VehicleBuffer + 0xF0) != memory.Base + memory.Layout.BufferReader)
                throw new IOException("车辆参数接口尚未识别。");
            result.Index = unchecked((int)memory.U32(binding.Car + memory.Layout.VehicleIndex));
            if (result.Index < 0 || result.Index > 23) throw new IOException("车辆参数索引尚未就绪。");
            result.Buffer = Pointer(memory.U64(result.Stub + 8));
            result.Vehicle = Pointer(memory.U64(result.Buffer + (ulong)result.Index * 0x6C0 + 0x648));
            if (memory.U64(result.Vehicle) != memory.Base + memory.Layout.CarObject ||
                memory.U64(memory.Base + memory.Layout.CarObject + 0x540) != memory.Base + memory.Layout.ObjectReader)
                throw new IOException("当前车型参数类型尚未识别。");
            result.Parameter = Pointer(memory.U64(result.Vehicle + 0x10));
            result.Header = Pointer(memory.U64(result.Parameter));
            result.Code = unchecked((int)memory.U32(result.Header + 0x208));
            return result;
        }

        // Native CarInfo lookup 14EDAB0: table id 2AB, catalog index 122h.
        // The handle must be loaded before its sorted raw-row cache is used.
        private static CacheIdentity ReadCache(ProcessMemory memory)
        {
            if (memory.U8(memory.Base + memory.Layout.CatalogReady) != 1)
                throw new IOException("车型数据库尚未初始化。");
            CacheIdentity result = new CacheIdentity();
            result.Provider = Pointer(memory.U64(memory.Base + memory.Layout.CatalogProvider));
            if (memory.U64(result.Provider + 0x10) != memory.Base + memory.Layout.CatalogReader)
                throw new IOException("车型数据库提供程序尚未识别。");
            result.Descriptors = Pointer(memory.U64(memory.Base + memory.Layout.CatalogDescriptors));
            result.Handle = Pointer(memory.U64(result.Descriptors + 0x122 * 0x20 + 8));
            result.Data = Pointer(memory.U64(result.Handle));
            result.Control = memory.U64(result.Handle + 8);
            result.Begin = Pointer(memory.U64(memory.Base + memory.Layout.CatalogBegin));
            result.End = memory.U64(memory.Base + memory.Layout.CatalogEnd);
            if (result.End <= result.Begin || result.End > 0x00007FFFFFFFFFFFUL ||
                (result.End - result.Begin) % 0x10 != 0 || (result.End - result.Begin) / 0x10 > 65536)
                throw new IOException("车型数据库缓存尚未就绪。");
            return result;
        }

        internal static LightCapabilities Read(GameBackend backend)
        {
            int? code = null;
            try
            {
                if (backend == null || !backend.SceneValid()) return Unknown("配备未知：当前车库尚未就绪，可尝试开关。");
                ProcessMemory memory = backend.Memory;
                VehicleIdentity vehicle = ReadVehicle(memory, backend.Binding); code = vehicle.Code;
                CacheIdentity cache = ReadCache(memory);
                int count = checked((int)((cache.End - cache.Begin) / 0x10));
                byte[] entries = memory.Read(cache.Begin, checked(count * 0x10));
                // The native lower_bound assumes this ordering. Validate it
                // before treating an exact match as authoritative metadata.
                for (int i = 1; i < count; ++i)
                    if (BitConverter.ToInt32(entries, (i - 1) * 0x10) >= BitConverter.ToInt32(entries, i * 0x10))
                        return Unknown(code, "配备未知：车型缓存排序异常，可尝试开关。");
                int low = 0, high = count;
                while (low < high)
                {
                    int middle = low + (high - low) / 2;
                    if (BitConverter.ToInt32(entries, middle * 0x10) < vehicle.Code) low = middle + 1; else high = middle;
                }
                if (low == count || BitConverter.ToInt32(entries, low * 0x10) != vehicle.Code)
                    return Unknown(code, "配备未知：当前车型没有已加载的配备记录，可尝试开关。");
                ulong row = Pointer(BitConverter.ToUInt64(entries, low * 0x10 + 8));
                // Native GetLampInfo (1540A40) packs LampExt_Back/Fog/Rain/
                // Rank/Flash/VariableWing from raw CarInfo+70..75. Back is the
                // reverse-lamp equipment flag, independent of current gear.
                // VariableWing_ registration DE4A62 explicitly names offset75;
                // native 1540B31 packs it into LampInfo output byte9.
                byte[] flags = memory.Read(row + 0x70, 6);
                for (int i = 0; i < flags.Length; ++i)
                    if (flags[i] > 1) return Unknown(code, "配备未知：车型配备值异常，可尝试开关。");
                if (!cache.Same(ReadCache(memory)) || !vehicle.Same(ReadVehicle(memory, backend.Binding)) ||
                    !backend.SceneValid() || memory.U32(cache.Begin + (ulong)low * 0x10) != unchecked((uint)vehicle.Code) ||
                    memory.U64(cache.Begin + (ulong)low * 0x10 + 8) != row ||
                    !SameBytes(flags, memory.Read(row + 0x70, 6)))
                    return Unknown("配备未知：车辆或车型缓存正在切换，可尝试开关。");
                return new LightCapabilities(code, Flag(flags[1]), Flag(flags[2]), Flag(flags[3]), Flag(flags[4]), Flag(flags[0]), Flag(flags[5]),
                    "已读取原生车型配备；特殊光照及独立扩散器配备未知。");
            }
            catch
            {
                // Capability hints must never stop camera/light control or
                // trigger a restore merely because optional metadata is absent.
                return Unknown(code, "配备未知：车型数据尚不可用，可尝试开关。");
            }
        }

        private static LightEquipment Flag(byte value) { return value == 1 ? LightEquipment.Equipped : LightEquipment.NotEquipped; }
        private static bool SameBytes(byte[] first, byte[] second)
        {
            if (first.Length != second.Length) return false;
            for (int i = 0; i < first.Length; ++i) if (first[i] != second[i]) return false;
            return true;
        }
    }
}
