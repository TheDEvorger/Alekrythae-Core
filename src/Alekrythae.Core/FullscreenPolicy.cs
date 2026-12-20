namespace AlekrythaeCore;

internal static class FullscreenPolicy
{
    public static bool ShouldRestore(bool startupFullscreen, bool fullscreen, bool active,
        bool visible, bool minimized, bool closing) =>
        (startupFullscreen || fullscreen) && active && visible && !minimized && !closing;
}
