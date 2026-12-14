using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GT7GarageStudio
{
    // Observe F7 only. Every key continues unchanged to the next hook;
    // host shortcuts and software settings are never intercepted or modified.
    internal sealed class HudShortcutHook : IDisposable
    {
        private readonly Func<bool> permittedForeground;
        private readonly Native.HookProc callback;
        private readonly HudShortcutEdgeBuffer edges = new HudShortcutEdgeBuffer();
        private IntPtr hook;
        private volatile bool disposed;
        // Keep a callback alive if Windows has not acknowledged its removal.
        private static readonly List<HudShortcutHook> pendingUnhook = new List<HudShortcutHook>();

        internal HudShortcutHook(Func<bool> permittedForeground)
        {
            if (permittedForeground == null) throw new ArgumentNullException("permittedForeground");
            this.permittedForeground = permittedForeground; callback = OnKeyboard;
            try { hook = Native.SetWindowsHookEx(13, callback, Native.GetModuleHandle(null), 0); }
            catch { hook = IntPtr.Zero; } // The HUD button remains available if this shortcut cannot be installed.
        }
        internal bool Active { get { return !disposed && hook != IntPtr.Zero; } }
        internal bool ConsumePressed()
        {
            if (!Active) return false;
            bool permitted = false; try { permitted = permittedForeground(); } catch { }
            return edges.Consume(permitted);
        }
        private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
        {
            try
            {
                int kind = message.ToInt32();
                if (!disposed && code >= 0 && data != IntPtr.Zero && HudShortcutEdgeBuffer.IsKeyMessage(kind))
                {
                    int key = Marshal.ReadInt32(data);
                    if (key == 0x76)
                    {
                        bool permitted = false; try { permitted = permittedForeground(); } catch { }
                        edges.Process(kind, key, permitted);
                    }
                }
            }
            catch { } // Unrecognized events continue unchanged.
            return Native.CallNextHookEx(IntPtr.Zero, code, message, data);
        }
        public void Dispose()
        {
            disposed = true; edges.Clear();
            lock (pendingUnhook)
            {
                if (hook == IntPtr.Zero) { pendingUnhook.Remove(this); return; }
                bool removed = false;
                try { removed = Native.UnhookWindowsHookEx(hook) || Marshal.GetLastWin32Error() == 1404; } catch { }
                if (removed) { hook = IntPtr.Zero; pendingUnhook.Remove(this); }
                else if (!pendingUnhook.Contains(this)) pendingUnhook.Add(this);
            }
            GC.KeepAlive(callback);
        }
        private static class Native
        {
            internal delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
            [DllImport("user32.dll", EntryPoint="SetWindowsHookExW", SetLastError=true)]
            internal static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint thread);
            [DllImport("user32.dll", SetLastError=true)] internal static extern bool UnhookWindowsHookEx(IntPtr hook);
            [DllImport("user32.dll")] internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
            [DllImport("kernel32.dll", EntryPoint="GetModuleHandleW", CharSet=CharSet.Unicode)]
            internal static extern IntPtr GetModuleHandle(string name);
        }
    }

    // Kept separate so fast taps and focus changes can be tested without a hook
    // installation, desktop key reads, synthesized input or a message pump.
    internal sealed class HudShortcutEdgeBuffer
    {
        private readonly object sync = new object();
        private bool held;
        private int pending;
        internal static bool IsKeyMessage(int message)
        { return message == 0x100 || message == 0x101 || message == 0x104 || message == 0x105; }
        internal void Process(int message, int virtualKey, bool permitted)
        {
            if (virtualKey != 0x76 || !IsKeyMessage(message)) return;
            lock (sync)
            {
                if (message == 0x101 || message == 0x105)
                {
                    held = false; return;
                }
                if (held) return;
                held = true;
                if (permitted && pending < Int32.MaxValue) ++pending;
            }
        }
        internal bool Consume(bool permitted)
        {
            lock (sync)
            {
                if (!permitted) { pending = 0; return false; }
                if (pending == 0) return false;
                --pending; return true;
            }
        }
        internal void Clear() { lock (sync) { held = false; pending = 0; } }
    }
}
