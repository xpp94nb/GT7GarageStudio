using System;
using System.Windows.Forms;

namespace GT7GarageStudio
{
    internal sealed partial class SafeMainForm
    {
        private readonly KeyRepeat exposureUpKey = new KeyRepeat(), exposureDownKey = new KeyRepeat();
        private readonly KeyRepeat fovDownKey = new KeyRepeat(), fovUpKey = new KeyRepeat();
        private void StepExposure(int exposureSteps)
        {
            if (exposureSteps != 0 && backend.Feature.exposure)
            {
                float current = backend.Exposure;
                float adjusted = Math.Max(-3f, Math.Min(3f, current + exposureSteps * .5f));
                if (adjusted != current) backend.SetExposure(adjusted);
                bool previous = updating; updating = true;
                try
                {
                    exposure.Value = Math.Max(exposure.Minimum, Math.Min(exposure.Maximum, (int)Math.Round(adjusted * 10)));
                    value.Text = adjusted.ToString("+0.0;-0.0;0.0") + " EV";
                }
                finally { updating = previous; }
            }
        }
        private void ApplyAdjustmentShortcuts(bool gameFront, bool up, bool down, bool comma, bool period, double now)
        {
            if (!gameFront || session == null || faulted || closing)
            {
                exposureUpKey.Reset(); exposureDownKey.Reset(); fovDownKey.Reset(); fovUpKey.Reset(); return;
            }
            int exposureSteps = (exposureUpKey.Pulse(up, now) ? 1 : 0) - (exposureDownKey.Pulse(down, now) ? 1 : 0);
            StepExposure(exposureSteps);
            if (!camera.Enabled) { fovDownKey.Reset(); fovUpKey.Reset(); return; }
            int fovSteps = (fovUpKey.Pulse(period, now) ? 1 : 0) - (fovDownKey.Pulse(comma, now) ? 1 : 0);
            if (fovSteps != 0)
            {
                float current = camera.Fov;
                float adjusted = Math.Max(1f, Math.Min(150f, current + fovSteps * 5f));
                if (adjusted != current) camera.Fov = adjusted;
                SyncFov();
            }
        }
    }
}
