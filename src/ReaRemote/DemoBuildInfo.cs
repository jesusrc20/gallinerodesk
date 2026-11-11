namespace ReaRemote;

internal static class DemoBuildInfo
{
    public static bool AutoStart =>
#if DEMO_BUILD
        true;
#else
        false;
#endif
}
