using System;

namespace GT7GarageStudio
{
    internal sealed class KeyRepeat
    {
        private bool held;
        private double next;
        internal bool Pulse(bool down, double now)
        {
            if (!down || Double.IsNaN(now) || Double.IsInfinity(now)) { Reset(); return false; }
            if (!held) { held = true; next = now + .4; return true; }
            if (now < next) return false;
            // Do not accumulate a burst of adjustments after a slow frame.
            next = now + .1; return true;
        }
        internal void Reset() { held = false; next = 0; }
    }
}
