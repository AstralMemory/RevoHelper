using System.Runtime.Intrinsics.X86;
using System.Text;

namespace RevoHelper.Hardware.Windows.Discovery;

public sealed class X86CpuIdReader : ICpuIdReader
{
    public CpuIdSignature? Read()
    {
        if (!X86Base.IsSupported) return null;

        var (_, ebx, ecx, edx) = X86Base.CpuId(0, 0);
        var vendorBytes = new byte[12];
        BitConverter.GetBytes(ebx).CopyTo(vendorBytes, 0);
        BitConverter.GetBytes(edx).CopyTo(vendorBytes, 4);
        BitConverter.GetBytes(ecx).CopyTo(vendorBytes, 8);
        var vendorId = Encoding.ASCII.GetString(vendorBytes).TrimEnd('\0');
        var (signature, _, _, _) = X86Base.CpuId(1, 0);
        var decoded = CpuIdDecoder.Decode(vendorId, signature);

        // Extended leaves: 8000_0001h EBX[31:28] is the AMD package type; 8000_0002h..4h hold the brand string.
        var (maxExtendedLeaf, _, _, _) = X86Base.CpuId(unchecked((int)0x80000000), 0);
        int? packageType = null;
        if (unchecked((uint)maxExtendedLeaf) >= 0x80000001u)
        {
            var (_, extendedEbx, _, _) = X86Base.CpuId(unchecked((int)0x80000001), 0);
            packageType = CpuIdDecoder.PackageType(extendedEbx);
        }

        string? brand = null;
        if (unchecked((uint)maxExtendedLeaf) >= 0x80000004u)
        {
            var brandBytes = new byte[48];
            for (var leaf = 0; leaf < 3; leaf++)
            {
                var (a, b, c, d) = X86Base.CpuId(unchecked((int)(0x80000002u + (uint)leaf)), 0);
                BitConverter.GetBytes(a).CopyTo(brandBytes, leaf * 16);
                BitConverter.GetBytes(b).CopyTo(brandBytes, (leaf * 16) + 4);
                BitConverter.GetBytes(c).CopyTo(brandBytes, (leaf * 16) + 8);
                BitConverter.GetBytes(d).CopyTo(brandBytes, (leaf * 16) + 12);
            }
            brand = Encoding.ASCII.GetString(brandBytes).TrimEnd('\0').Trim();
        }

        return new(vendorId, decoded.Family, decoded.Model, decoded.Stepping, packageType, brand);
    }
}
