namespace RevoHelper.Core.Dashboard;

public sealed record DeviceStatus(
    DeviceKind Kind,
    string Label,
    string Model,
    string Details,
    string Usage,
    string Temperature,
    string Power,
    string Frequency,
    HardwareVendor Vendor = HardwareVendor.Unknown,
    string Voltage = "")
{
    /// <summary>The temperature from which this device counts as hot. See <see cref="HomeDashboardFactory"/>.</summary>
    public double HotFromCelsius { get; init; } = 90;

    /// <summary>The frequency's first line: the only one, or the P cores.</summary>
    public string FrequencyFirstLine => Frequency.IndexOf('\n') is var end and >= 0 ? Frequency[..end] : Frequency;

    /// <summary>The second line, the E cores; empty when there is none.</summary>
    public string FrequencySecondLine => Frequency.IndexOf('\n') is var end and >= 0 ? Frequency[(end + 1)..] : "";
}
