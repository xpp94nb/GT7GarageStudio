using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace GT7GarageStudio
{
    internal enum StudioShortcutAction { Hud, Activate, Headlamp, Turn, Extra, Hints, Aero }

    // An observer only: every keyboard event continues through CallNextHookEx.
    internal sealed class StudioShortcutHook : IDisposable
    {
        private readonly Func<StudioShortcutAction,bool> permittedForeground;
        private readonly Native.HookProc callback;
        private readonly StudioShortcutEdgeBuffer edges = new StudioShortcutEdgeBuffer();
        private IntPtr hook;
        private volatile bool disposed;
        private static readonly List<StudioShortcutHook> pendingUnhook = new List<StudioShortcutHook>();

        internal StudioShortcutHook(Func<StudioShortcutAction,bool> permittedForeground)
        {
            if (permittedForeground == null) throw new ArgumentNullException("permittedForeground");
            this.permittedForeground = permittedForeground; callback = OnKeyboard;
            try { hook = Native.SetWindowsHookEx(13, callback, Native.GetModuleHandle(null), 0); }
            catch { hook = IntPtr.Zero; }
        }
        internal bool Active { get { return !disposed && hook != IntPtr.Zero; } }
        internal bool ConsumePressed(StudioShortcutAction action)
        { return Active && edges.Consume(action, permittedForeground); }
        internal void ClearPending() { edges.ClearPending(); }
        private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
        {
            try
            {
                if (!disposed && code >= 0 && data != IntPtr.Zero && StudioShortcutEdgeBuffer.IsKeyMessage(message.ToInt32()))
                    edges.Process(message.ToInt32(), Marshal.ReadInt32(data), permittedForeground);
            }
            catch { }
            return Native.CallNextHookEx(IntPtr.Zero, code, message, data);
        }
        public void Dispose()
        {
            disposed = true; edges.Reset();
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

    // Pure, independently held keys and queues. No keyboard-state reads or
    // message-pump timing are needed to test the observer's event semantics.
    internal sealed class StudioShortcutEdgeBuffer
    {
        private readonly object sync = new object();
        private readonly bool[] held = new bool[7];
        private readonly int[] pending = new int[7];
        internal static bool IsKeyMessage(int message)
        { return message == 0x100 || message == 0x101 || message == 0x104 || message == 0x105; }
        internal static bool TryGetAction(int key, out StudioShortcutAction action)
        {
            switch (key)
            {
                case 0x76: action = StudioShortcutAction.Hud; return true;
                case 0x77: action = StudioShortcutAction.Activate; return true;
                case 0x38: action = StudioShortcutAction.Headlamp; return true;
                case 0x39: action = StudioShortcutAction.Turn; return true;
                case 0x30: action = StudioShortcutAction.Extra; return true;
                case 0xBD: action = StudioShortcutAction.Hints; return true;
                case 0xBB: action = StudioShortcutAction.Aero; return true;
                default: action = StudioShortcutAction.Hud; return false;
            }
        }
        internal void Process(int message, int key, Func<StudioShortcutAction,bool> permitted)
        {
            StudioShortcutAction action;
            if (!IsKeyMessage(message) || !TryGetAction(key, out action)) return;
            int index = (int)action;
            lock (sync)
            {
                if (message == 0x101 || message == 0x105) { held[index] = false; return; }
                if (held[index]) return;
                held[index] = true;
                if (Allowed(permitted, action) && pending[index] < Int32.MaxValue) ++pending[index];
            }
        }
        internal bool Consume(StudioShortcutAction action, Func<StudioShortcutAction,bool> permitted)
        {
            int index = (int)action;
            if (index < 0 || index >= pending.Length) return false;
            lock (sync)
            {
                // In particular, an idle F8 queue must not resolve a process
                // name each time the panel's 16ms timer asks for an edge.
                if (pending[index] == 0) return false;
                if (!Allowed(permitted, action)) { pending[index] = 0; return false; }
                --pending[index]; return true;
            }
        }
        private static bool Allowed(Func<StudioShortcutAction,bool> predicate, StudioShortcutAction action)
        { try { return predicate != null && predicate(action); } catch { return false; } }
        internal void ClearPending() { lock (sync) { Array.Clear(pending, 0, pending.Length); } }
        internal void Reset()
        { lock (sync) { Array.Clear(held, 0, held.Length); Array.Clear(pending, 0, pending.Length); } }
    }
}
