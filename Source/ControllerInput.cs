using System;
using System.Runtime.InteropServices;

namespace GT7GarageStudio
{
    // Read-only physical XInput state. This does not inject game input or own
    // the game's neutral-input lease; a disconnected/unavailable pad is neutral.
    internal struct ControllerInput
    {
        internal bool Connected, IsDualSense;
        internal ushort Shoulders;
        internal float MoveX, MoveY, LookX, LookY, Vertical;
        private static bool unavailable;

        internal static ControllerInput Read()
        {
            if (unavailable) return new ControllerInput();
            try
            {
                for (uint index = 0; index < 4; ++index)
                {
                    XInputState state;
                    if (XInputGetState(index, out state) != 0) continue;
                    return FromRaw(state.Buttons, state.LeftTrigger, state.RightTrigger,
                        state.LeftX, state.LeftY, state.RightX, state.RightY);
                }
            }
            catch (DllNotFoundException) { unavailable = true; }
            catch (EntryPointNotFoundException) { unavailable = true; }
            catch (BadImageFormatException) { unavailable = true; }
            // The native input provider is optional. Its failure must not enter
            // the camera/lighting operation-failure and restoration path.
            catch (Exception) { }
            return new ControllerInput();
        }

        internal static ControllerInput FromRaw(ushort buttons, byte leftTrigger, byte rightTrigger,
            short leftX, short leftY, short rightX, short rightY)
        {
            ControllerInput input = new ControllerInput
            {
                Connected = true,
                Shoulders = (ushort)(buttons & 0x300), // L1/LB=0x100, R1/RB=0x200.
                Vertical = Clamp(Trigger(rightTrigger) - Trigger(leftTrigger), -1f, 1f)
            };
            Normalize(leftX, leftY, out input.MoveX, out input.MoveY);
            Normalize(rightX, rightY, out input.LookX, out input.LookY);
            return input;
        }

        // Same radial dead zone and response curve as Gt7GarageCamera v2.4.
        // Clamp the radial magnitude, preserving direction for diagonal inputs.
        internal static void Normalize(short rawX, short rawY, out float x, out float y)
        {
            const float deadZone = .15f;
            x = rawX / 32768f;
            y = rawY / 32768f;
            float length = (float)Math.Sqrt(x * x + y * y);
            if (!Finite(length) || length <= deadZone) { x = y = 0f; return; }
            float response = Clamp((Math.Min(1f, length) - deadZone) / (1f - deadZone), 0f, 1f);
            float scale = (float)Math.Pow(response, 1.3) / length;
            x = Clamp(x * scale, -1f, 1f);
            y = Clamp(y * scale, -1f, 1f);
            if (!Finite(x) || !Finite(y)) x = y = 0f;
        }

        private static float Trigger(byte value) { return Clamp((value - 30f) / 225f, 0f, 1f); }
        private static float Clamp(float value, float min, float max) { return Math.Max(min, Math.Min(max, value)); }
        private static bool Finite(float value) { return !Single.IsNaN(value) && !Single.IsInfinity(value); }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct XInputState
        {
            internal uint Packet;
            internal ushort Buttons;
            internal byte LeftTrigger, RightTrigger;
            internal short LeftX, LeftY, RightX, RightY;
        }

        [DllImport("xinput1_4.dll", ExactSpelling = true, CallingConvention = CallingConvention.Winapi)]
        private static extern uint XInputGetState(uint index, out XInputState state);
    }
}
