namespace AirpodController.Engine.Transport;

/// <summary>
/// Runs driver calls that can hang inside the kernel. A thread of its own means a hang can never starve the pool,
/// and a background thread cannot keep the process alive.
/// </summary>
internal static class DedicatedThread
{
    public static void Start(string name, Action work) =>
        new Thread(() => work()) { IsBackground = true, Name = name }.UnsafeStart();
}
