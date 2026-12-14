using System;

namespace GT7GarageStudio
{
    internal sealed partial class SafeMainForm
    {
        private AeroController aeroController;

        private void ApplyAeroShortcut()
        {
            if (session == null || faulted || closing || connecting != null) return;
            if (CheckGarageLifecycle(clock.Elapsed.TotalSeconds)) return;
            Act(delegate
            {
                if (aeroController == null) aeroController = new AeroController(backend);
                lightCapabilities = LightCapabilities.Read(backend);
                AeroControlResult result = aeroController.Toggle(true, lightCapabilities);
                if (result.NeedsRecovery) throw new InvalidOperationException(result.Message);
                status.Text = result.Message;
            });
        }

        private void UpdateAeroAnimation(bool gameFront)
        {
            if (aeroController == null || session == null || faulted || handlingFailure || closing || connecting != null) return;
            AeroControlResult result = aeroController.Update(gameFront);
            if (result.NeedsRecovery) throw new InvalidOperationException(result.Message);
            if (!aeroController.IsAnimating && !String.IsNullOrEmpty(result.Message)) status.Text = result.Message;
        }
    }
}
