namespace GT7GarageStudio
{
    // Hint visibility is independent of camera, shot timing and native HUD state.
    internal static class OverlayPresentationPolicy
    {
        internal static bool ShouldShow(bool linked, bool gameForeground, bool busy, bool faulted, bool closing)
        {
            return linked && gameForeground && !busy && !faulted && !closing;
        }
    }
}
