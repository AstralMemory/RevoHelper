namespace RevoHelper.Hardware.Windows.CpuPower;

public enum PciBusLockFailure
{
    None,
    Timeout,
    Abandoned,
    Unavailable
}

/// <summary>The shared PCI bus mutex. A holder must be disposed on the thread that acquired it.</summary>
public interface IPciBusLock
{
    PciBusLockFailure TryEnter(TimeSpan timeout, out IDisposable? holder);
}

/// <summary>
/// <c>Global\Access_PCI</c> (<c>\BaseNamedObjects\Access_PCI</c>), the name LibreHardwareMonitor and the PawnIO
/// modules use around SMN and SMU mailbox access. An abandoned mutex is released at once and treated as a failure.
/// </summary>
public sealed class WindowsPciBusLock : IPciBusLock
{
    public const string MutexName = @"Global\Access_PCI";

    public PciBusLockFailure TryEnter(TimeSpan timeout, out IDisposable? holder)
    {
        holder = null;
        Mutex? mutex = null;
        try
        {
            if (!Mutex.TryOpenExisting(MutexName, out mutex))
            {
                mutex = new Mutex(false, MutexName);
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            mutex?.Dispose();
            return PciBusLockFailure.Unavailable;
        }

        try
        {
            if (!mutex.WaitOne(timeout))
            {
                mutex.Dispose();
                return PciBusLockFailure.Timeout;
            }
        }
        catch (AbandonedMutexException)
        {
            // This thread now owns it. Release on this same thread and do not touch the bus.
            try
            {
                mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }

            mutex.Dispose();
            return PciBusLockFailure.Abandoned;
        }

        holder = new Holder(mutex);
        return PciBusLockFailure.None;
    }

    private sealed class Holder(Mutex mutex) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            try
            {
                mutex.ReleaseMutex();
            }
            finally
            {
                mutex.Dispose();
            }
        }
    }
}
