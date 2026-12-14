using RevoHelper.Core.Control;
using RevoHelper.Hardware.Windows.Discovery;

namespace RevoHelper.Hardware.Windows.CpuPower;

public sealed record AmdCurveCorePosition(int Ccd, int Slot)
{
    public uint Selector => AmdCurveProtocol.CoreSelector(Ccd, Slot);

    public string Label => $"C{Ccd}.{Slot}";
}

/// <summary>
/// Active physical cores, from the CCD fuses and each CCD's core-disable bits. Positions are never filled in by
/// counting: a 12-core part may have empty slots anywhere, so 0–11 cannot be read in sequence.
/// </summary>
public sealed record AmdCurveTopology(
    uint FuseWord1,
    uint FuseWord2,
    IReadOnlyList<(int Ccd, byte DisableMask)> Ccds,
    IReadOnlyList<AmdCurveCorePosition> Cores)
{
    public IReadOnlyList<(int Ccd, int Slot)> Positions => Cores.Select(core => (core.Ccd, core.Slot)).ToList();

    public IReadOnlyList<int> CoresPerCcd => Ccds.Select(ccd => Cores.Count(core => core.Ccd == ccd.Ccd)).ToList();

    public string Summary => string.Join(",", Ccds.Select(ccd => $"CCD{ccd.Ccd}=0x{ccd.DisableMask:X2}"));

    public bool SameAs(AmdCurveTopology other) =>
        FuseWord1 == other.FuseWord1 &&
        FuseWord2 == other.FuseWord2 &&
        Ccds.SequenceEqual(other.Ccds);

    /// <summary>
    /// On Dragon Range and Fire Range only physical CCD 0 and 1 exist: fuse1 bits 23..22 mark them present and
    /// fuse1 bits 31..30 mark them down. Higher fuse1 bits and fuse2 do not describe these two CCDs and are ignored
    /// (ZenStates-Core does not build their CCD map from the down fuses). In each core-disable word, bits 7..0 set
    /// to 1 disable a slot.
    /// </summary>
    public static bool TryDecode(
        uint fuseWord1,
        uint fuseWord2,
        Func<int, uint?> readCoreDisableWord,
        out AmdCurveTopology? topology,
        out string problem)
    {
        ArgumentNullException.ThrowIfNull(readCoreDisableWord);
        topology = null;
        if (fuseWord1 == uint.MaxValue || fuseWord2 == uint.MaxValue)
        {
            problem = "CCD 熔丝读数为全 1";
            return false;
        }

        var present = (fuseWord1 >> 22) & 0x3u;
        var down = (fuseWord1 >> 30) & 0x3u;
        var active = present & ~down & 0x3u;
        if (active == 0)
        {
            problem = "没有活动 CCD";
            return false;
        }

        var ccds = new List<(int, byte)>();
        var cores = new List<AmdCurveCorePosition>();
        for (var ccd = 0; ccd < 2; ccd++)
        {
            if (((active >> ccd) & 1) == 0) continue;
            if (readCoreDisableWord(ccd) is not { } word)
            {
                problem = $"CCD{ccd} 核心禁用位读取失败";
                return false;
            }
            if (word == uint.MaxValue)
            {
                problem = $"CCD{ccd} 核心禁用位为全 1";
                return false;
            }

            var mask = (byte)(word & 0xFF);
            var slots = Enumerable.Range(0, 8).Where(slot => ((mask >> slot) & 1) == 0).ToList();
            if (slots.Count == 0)
            {
                problem = $"CCD{ccd} 没有可用核心";
                return false;
            }
            ccds.Add((ccd, mask));
            cores.AddRange(slots.Select(slot => new AmdCurveCorePosition(ccd, slot)));
        }

        topology = new AmdCurveTopology(fuseWord1, fuseWord2, ccds, cores);
        problem = string.Empty;
        return true;
    }

    /// <summary>
    /// The map must agree with the SKU (8 = 1×8, 12 = 2×6, 16 = 2×8), the Windows physical core count and,
    /// when Windows reports them, the L3 groups. Any disagreement stops the operation.
    /// </summary>
    public string? Validate(AmdCurveSku sku, ProcessorTopologySnapshot? windows, int wmiCoreCount)
    {
        ArgumentNullException.ThrowIfNull(sku);
        var expected = sku.ExpectedCoresPerCcd.Order().ToList();
        var actual = CoresPerCcd.Order().ToList();
        if (Cores.Count != sku.PhysicalCores || !expected.SequenceEqual(actual))
            return $"核心映射（{string.Join("+", CoresPerCcd)}）与 {sku.Name} 的 {sku.PhysicalCores} 核不符";

        if (wmiCoreCount > 0 && wmiCoreCount != sku.PhysicalCores)
            return $"Windows 报告 {wmiCoreCount} 个物理核心，与 {sku.Name} 不符";
        if (windows is null)
        {
            return wmiCoreCount > 0 ? null : "无法读取 Windows 物理核心数";
        }
        if (windows.PhysicalCores != sku.PhysicalCores)
            return $"Windows 报告 {windows.PhysicalCores} 个物理核心，与 {sku.Name} 不符";
        if (windows.CoresPerL3.Count > 0 && !windows.CoresPerL3.Order().SequenceEqual(actual))
            return $"Windows 的 L3 分组（{string.Join("+", windows.CoresPerL3)}）与核心映射不符";
        return null;
    }
}
