using TaskbarTimeline.Interop;

namespace TaskbarTimeline.Services;

public static class MemoryTrimHelper
{
    public static void TrimMemory(bool aggressive = false)
    {
        try
        {
            if (aggressive)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
            else
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false);
            }

            NativeMethods.SetProcessWorkingSetSize(
                NativeMethods.GetCurrentProcess(),
                new IntPtr(-1),
                new IntPtr(-1));
        }
        catch
        {
        }
    }
}
