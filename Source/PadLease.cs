using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace GT7Freecam
{
    // Owns only its short neutral-input command. No waiting, input injection,
    // game-file writes or automatic takeover of an active foreign command.
    internal sealed class PadLease : IDisposable
    {
        private const uint Magic = 0x50425447;
        private const uint ViewAccess = 0x0006;
        private const ulong LeaseMs = 1000;
        private const ulong RenewMs = 500;
        private IntPtr mapping, view;
        private readonly int pid;
        private ulong lastId, nextId, nextRenew;
        private bool owns, disposed;
        internal bool Active { get; private set; }
        internal string Message { get; private set; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr OpenFileMappingW(uint access, bool inherit, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint high, uint low, UIntPtr length);
        [DllImport("kernel32.dll")] private static extern bool UnmapViewOfFile(IntPtr address);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] private static extern ulong GetTickCount64();
        [DllImport("gt7pad_client.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern void GT7PadWrite(IntPtr destination, [In] byte[] source);

        private struct Command
        {
            internal uint Mode;
            internal ulong Deadline, Id;
        }
        private struct Status
        {
            internal ulong Id, Deadline;
            internal uint Mode, Error;
        }

        private PadLease(int gamePid)
        {
            pid = gamePid;
            nextId = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) & 0x7FFFFFFFFFFFFFFFUL;
            if (nextId == 0) nextId = 1;
        }

        internal static PadLease TryStart(int gamePid, out string message)
        {
            PadLease lease = new PadLease(gamePid);
            try
            {
                if (gamePid <= 0) throw new InvalidOperationException("游戏 PID 无效。");
                lease.mapping = OpenFileMappingW(ViewAccess, false, "Local\\GT7BackgroundPad_" + gamePid);
                if (lease.mapping == IntPtr.Zero) throw new InvalidOperationException("当前游戏未提供游戏按键接口。");
                lease.view = MapViewOfFile(lease.mapping, ViewAccess, 0, 0, new UIntPtr(128));
                if (lease.view == IntPtr.Zero) throw new InvalidOperationException("无法映射游戏按键接口。");
                Status state = lease.ReadStatus();
                Command current = lease.ReadCommand();
                ulong now = GetTickCount64();
                if ((current.Mode != 0 && current.Deadline > now) || (state.Mode != 0 && state.Deadline > now))
                    throw new InvalidOperationException("游戏按键正由其他工具控制，未接管。");
                if (state.Error != 0) throw new InvalidOperationException("游戏按键接口错误 " + state.Error + "。");
                // Recheck immediately before publishing. The existing helper
                // serializes snapshots; unrelated writers do not share a lock.
                Command latest = lease.ReadCommand();
                if (latest.Id != current.Id || latest.Mode != current.Mode || latest.Deadline != current.Deadline)
                    throw new InvalidOperationException("检测到其他输入写入，未接管。");
                lease.Publish(2, now);
                lease.Active = true;
                lease.nextRenew = now + RenewMs;
                lease.Message = "游戏按键暂停命令已发送 · 1 秒租期";
                message = lease.Message;
                return lease;
            }
            catch (Exception error)
            {
                message = "未暂停游戏按键：" + FriendlyError(error) + " 相机仍可使用。";
                lease.Dispose();
                return null;
            }
        }

        private static string FriendlyError(Exception error)
        {
            if (error is DllNotFoundException || error is EntryPointNotFoundException || error is BadImageFormatException)
                return "gt7pad_client.dll 缺失或不兼容。";
            return error.Message;
        }

        private byte[] StableBlock(int offset, int sequenceOffset)
        {
            for (int attempt = 0; attempt < 16; ++attempt)
            {
                int before = Marshal.ReadInt32(view, sequenceOffset);
                if ((before & 1) != 0) { Thread.SpinWait(10); continue; }
                Thread.MemoryBarrier();
                byte[] bytes = new byte[64];
                Marshal.Copy(IntPtr.Add(view, offset), bytes, 0, bytes.Length);
                Thread.MemoryBarrier();
                int after = Marshal.ReadInt32(view, sequenceOffset);
                if (before == after && (after & 1) == 0) return bytes;
            }
            throw new InvalidOperationException("游戏按键接口繁忙，停止续期。");
        }

        private Command ReadCommand()
        {
            byte[] data = StableBlock(0, 12);
            if (BitConverter.ToUInt32(data, 0) != Magic || BitConverter.ToUInt32(data, 4) != 1 || BitConverter.ToUInt32(data, 8) != 128)
                throw new InvalidOperationException("游戏按键接口版本不匹配。");
            return new Command { Mode = BitConverter.ToUInt32(data, 16), Deadline = BitConverter.ToUInt64(data, 40), Id = BitConverter.ToUInt64(data, 48) };
        }

        private Status ReadStatus()
        {
            byte[] data = StableBlock(64, 64);
            uint actualPid = BitConverter.ToUInt32(data, 4);
            ulong heartbeat = BitConverter.ToUInt64(data, 8), now = GetTickCount64();
            if (actualPid != (uint)pid) throw new InvalidOperationException("游戏按键接口 PID 不匹配。");
            if (heartbeat == 0 || heartbeat > now || now - heartbeat > 3000)
                throw new InvalidOperationException("游戏按键接口心跳已过期。");
            return new Status { Id = BitConverter.ToUInt64(data, 16), Mode = BitConverter.ToUInt32(data, 40), Error = BitConverter.ToUInt32(data, 44), Deadline = BitConverter.ToUInt64(data, 48) };
        }

        private static void Put(byte[] target, int at, byte[] value) { Buffer.BlockCopy(value, 0, target, at, value.Length); }

        private void Publish(uint mode, ulong now)
        {
            byte[] data = new byte[64];
            Put(data, 0, BitConverter.GetBytes(Magic));
            Put(data, 4, BitConverter.GetBytes((uint)1));
            Put(data, 8, BitConverter.GetBytes((uint)128));
            Put(data, 16, BitConverter.GetBytes(mode));
            Put(data, 24, BitConverter.GetBytes((uint)15));
            data[28] = data[29] = data[30] = data[31] = 128;
            Put(data, 40, BitConverter.GetBytes(now + LeaseMs));
            ulong id = ++nextId;
            Put(data, 48, BitConverter.GetBytes(id));
            // Buttons/triggers/touch are zero; slot is 0. The helper only
            // writes this local mapped view, never into the game executable.
            GT7PadWrite(view, data);
            lastId = id;
            owns = mode != 0;
            Command observed = ReadCommand();
            if (observed.Id != id)
            {
                owns = false;
                throw new InvalidOperationException("游戏按键已由其他工具接管，停止续期。");
            }
        }

        internal void Update()
        {
            if (disposed || !Active) return;
            ulong now = GetTickCount64();
            if (now < nextRenew) return;
            try
            {
                Status state = ReadStatus();
                Command current = ReadCommand();
                if (!owns || current.Id != lastId)
                {
                    owns = false;
                    throw new InvalidOperationException("游戏按键已由其他工具接管，未覆盖其命令。");
                }
                if (state.Id != lastId || state.Mode != 2 || state.Error != 0)
                    throw new InvalidOperationException("游戏按键未确认中和命令，停止续期。");
                Publish(2, now);
                nextRenew = now + RenewMs;
                Message = "游戏按键已暂停 · 1 秒租期，自动续期";
            }
            catch (Exception error)
            {
                Active = false;
                Message = "游戏按键暂停已停止：" + FriendlyError(error) + " 原租期最多 1 秒后失效。";
            }
        }

        internal void Release()
        {
            if (disposed || view == IntPtr.Zero) return;
            Active = false;
            try
            {
                if (!owns) return;
                ReadStatus();
                Command current = ReadCommand();
                if (current.Id != lastId)
                {
                    owns = false;
                    Message = "游戏按键已由其他工具接管，保留其命令。";
                    return;
                }
                Publish(0, GetTickCount64());
                owns = false;
                Message = "游戏按键已恢复。";
            }
            catch (Exception error)
            {
                Message = "输入释放未确认：" + FriendlyError(error) + " 原租期最多 1 秒后失效。";
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            try { Release(); }
            finally
            {
                disposed = true;
                if (view != IntPtr.Zero) { UnmapViewOfFile(view); view = IntPtr.Zero; }
                if (mapping != IntPtr.Zero) { CloseHandle(mapping); mapping = IntPtr.Zero; }
            }
        }
    }
}
