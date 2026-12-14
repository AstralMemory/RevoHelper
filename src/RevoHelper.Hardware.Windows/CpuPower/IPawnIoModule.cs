namespace RevoHelper.Hardware.Windows.CpuPower;

public interface IPawnIoModule : IDisposable
{
    bool IsAvailable { get; }

    string AvailabilityReason { get; }

    /// <summary>
    /// A fixed code for logs: a reason name, an exception type or a numeric error, never a message that could
    /// carry a local path.
    /// </summary>
    string AvailabilityCode => IsAvailable ? "available" : "unavailable";

    /// <summary>The Windows error of the last failed call, or 0. For logs only.</summary>
    int LastErrorCode => 0;

    bool TryExecute(
        string function,
        IReadOnlyList<ulong> input,
        int outputLength,
        out ulong[] output);
}
