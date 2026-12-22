namespace NetworkMonitoring.Services;

public static class Memory
{
    // Cleans up and gives unused memory back to Windows. Takes a moment, so only call it
    // when something big was just let go or the window is hidden.
    public static void Trim() => GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
}
