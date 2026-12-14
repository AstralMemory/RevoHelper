namespace RevoHelper.Hardware.Windows.Discovery;

public sealed record CpuIdSignature(
    string VendorId,
    int Family,
    int Model,
    int Stepping,
    int? PackageType = null,
    string? BrandString = null);

public interface ICpuIdReader
{
    CpuIdSignature? Read();
}
