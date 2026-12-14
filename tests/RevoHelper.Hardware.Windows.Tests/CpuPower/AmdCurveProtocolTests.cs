using System.Buffers.Binary;
using RevoHelper.Core.Control;
using RevoHelper.Hardware.Windows.CpuPower;
using RevoHelper.Hardware.Windows.Discovery;

namespace RevoHelper.Hardware.Windows.Tests.CpuPower;

public sealed class AmdCurveProtocolTests
{
    [Theory]
    [InlineData(0, 0x00000000u)]
    [InlineData(-1, 0x000FFFFFu)]
    [InlineData(-20, 0x000FFFECu)]
    [InlineData(-30, 0x000FFFE2u)]
    public void EncodeAllCoreSteps_Uses20BitNegativesAndSendsZeroAsZero(int steps, uint expected)
    {
        Assert.Equal(expected, AmdCurveProtocol.EncodeAllCoreSteps(steps));
    }

    [Theory]
    [InlineData(-31)]
    [InlineData(1)]
    [InlineData(5)]
    public void EncodeAllCoreSteps_RejectsValuesOutsideTheBetaRange(int steps)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AmdCurveProtocol.EncodeAllCoreSteps(steps));
    }

    [Fact]
    public void Requests_AreSevenSlotsWithOnlyCommandAndArg0()
    {
        Assert.Equal([0x07UL, 0x000FFFECUL, 0, 0, 0, 0, 0], AmdCurveProtocol.AllCoreRequest(-20));
        Assert.Equal([0x07UL, 0UL, 0, 0, 0, 0, 0], AmdCurveProtocol.AllCoreRequest(0));
        Assert.Equal([0xD5UL, 0x10500000UL, 0, 0, 0, 0, 0], AmdCurveProtocol.CoreReadRequest(0x10500000));
        Assert.Equal(7, AmdCurveProtocol.SendInputLength);
        Assert.Equal(6, AmdCurveProtocol.SendOutputLength);
    }

    [Theory]
    [InlineData(0, 0, 0x00000000u)]
    [InlineData(0, 7, 0x00700000u)]
    [InlineData(1, 0, 0x10000000u)]
    [InlineData(1, 5, 0x10500000u)]
    public void CoreSelector_PutsPhysicalCcdAndSlotInTheHighBits(int ccd, int slot, uint expected)
    {
        Assert.Equal(expected, AmdCurveProtocol.CoreSelector(ccd, slot));
    }

    [Fact]
    public void CoreSelector_OnlyKnowsTwoCcdsAndEightSlots()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => AmdCurveProtocol.CoreSelector(2, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => AmdCurveProtocol.CoreSelector(0, 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => AmdCurveProtocol.CoreSelector(-1, 0));
    }

    [Theory]
    [InlineData(0x0000_0000UL, 0x10500000u, 0)]
    [InlineData(0x0000_0005UL, 0x10500000u, 5)]
    [InlineData(0x0000_FFECUL, 0x10500000u, -20)]
    [InlineData(0x000F_FFECUL, 0x10500000u, -20)]
    [InlineData(0xFFFF_FFECUL, 0x10500000u, -20)]
    [InlineData(0xFFFF_FFFF_FFFF_FFECUL, 0x10500000u, -20)]
    [InlineData(0x0000_FFFFUL, 0x00000000u, -1)]
    [InlineData(0x000F_FFFFUL, 0x00000000u, -1)]
    [InlineData(0x0000_FFE2UL, 0x00100000u, -30)]
    public void DecodeCoreReading_AcceptsClean16_20Or32BitWords(ulong raw, uint selector, int expected)
    {
        Assert.Equal(AmdCurveReadProblem.None, AmdCurveProtocol.DecodeCoreReading(raw, selector, out var steps));
        Assert.Equal(expected, steps);
    }

    [Theory]
    [InlineData(0x0000_0001_0000_0000UL, 0x10500000u, AmdCurveReadProblem.HighBits)]
    [InlineData(0xFFFF_FFFF_0000_0005UL, 0x10500000u, AmdCurveReadProblem.HighBits)]
    [InlineData(0xFFFF_FFFFUL, 0x10500000u, AmdCurveReadProblem.AllOnes)]
    [InlineData(0xFFFF_FFFF_FFFF_FFFFUL, 0x10500000u, AmdCurveReadProblem.AllOnes)]
    [InlineData(0x1050_0000UL, 0x10500000u, AmdCurveReadProblem.Echo)]
    [InlineData(0x0070_0000UL, 0x00700000u, AmdCurveReadProblem.Echo)]
    [InlineData(0x1050_0000UL, 0x00000000u, AmdCurveReadProblem.NotRepresentable)]
    [InlineData(0x0010_FFECUL, 0x10500000u, AmdCurveReadProblem.NotRepresentable)]
    [InlineData(0x0001_FFECUL, 0x10500000u, AmdCurveReadProblem.NotRepresentable)]
    [InlineData(0x0000_0FFFUL, 0x10500000u, AmdCurveReadProblem.OutOfRange)]
    public void DecodeCoreReading_RejectsUnknownHighBitsEchoesAndAllOnes(ulong raw, uint selector, AmdCurveReadProblem expected)
    {
        Assert.Equal(expected, AmdCurveProtocol.DecodeCoreReading(raw, selector, out _));
    }

    [Theory]
    [InlineData(0x0000_0000UL, false)]
    [InlineData(0xFFFF_FFFFUL, false)]
    [InlineData(0x0000_0001_0054_4F00UL, false)]
    [InlineData(0x0054_4F00UL, true)]
    public void SmuVersion_MustBeANonEmpty32BitValue(ulong raw, bool valid)
    {
        Assert.Equal(valid, AmdCurveProtocol.TryValidateSmuVersion(raw, out _));
    }

    [Fact]
    public void SmuVersion_FormatsAsDottedBytes()
    {
        Assert.Equal("84.79.0", AmdCurveProtocol.FormatSmuVersion(0x00544F00));
        Assert.Equal("1.84.79.3", AmdCurveProtocol.FormatSmuVersion(0x01544F03));
    }

    [Fact]
    public void CoreDisableAddresses_UseThePlatformBaseAndCcdStride()
    {
        Assert.Equal(0x30081CD0u, AmdCurveProtocol.CoreDisableAddress(AmdCurvePlatform.DragonRange, 0));
        Assert.Equal(0x32081CD0u, AmdCurveProtocol.CoreDisableAddress(AmdCurvePlatform.DragonRange, 1));
        Assert.Equal(0x304A03DCu, AmdCurveProtocol.CoreDisableAddress(AmdCurvePlatform.FireRange, 0));
        Assert.Equal(0x324A03DCu, AmdCurveProtocol.CoreDisableAddress(AmdCurvePlatform.FireRange, 1));
        Assert.Equal(28, AmdCurveProtocol.ExpectedCodeName(AmdCurvePlatform.DragonRange));
        Assert.Equal(17, AmdCurveProtocol.ExpectedCodeName(AmdCurvePlatform.FireRange));
    }

    [Fact]
    public void Topology_TwelveCoresWithDifferentEmptySlotsIsNotZeroToEleven()
    {
        var masks = new uint?[] { 0x24, 0x81 };

        Assert.True(AmdCurveTopology.TryDecode(0x00C0_0000, 0, ccd => masks[ccd], out var topology, out var problem), problem);

        Assert.Equal(
            ["C0.0", "C0.1", "C0.3", "C0.4", "C0.6", "C0.7", "C1.1", "C1.2", "C1.3", "C1.4", "C1.5", "C1.6"],
            topology!.Cores.Select(core => core.Label));
        Assert.Equal([6, 6], topology.CoresPerCcd);
        Assert.DoesNotContain(topology.Cores, core => core.Selector == AmdCurveProtocol.CoreSelector(0, 2));
        Assert.Contains(topology.Cores, core => core.Selector == 0x10500000u);
        Assert.Equal("CCD0=0x24,CCD1=0x81", topology.Summary);
        Assert.Null(topology.Validate(AmdCurveCatalog.FindSku("7845HX")!, new ProcessorTopologySnapshot(12, [6, 6]), 12));
    }

    [Fact]
    public void Topology_FullSixteenAndSingleCcdEightMayHaveNoDisableBits()
    {
        Assert.True(AmdCurveTopology.TryDecode(0x00C0_0000, 0, _ => 0u, out var sixteen, out _));
        Assert.True(AmdCurveTopology.TryDecode(0x0040_0000, 0, _ => 0u, out var eight, out _));

        Assert.Equal(16, sixteen!.Cores.Count);
        Assert.Null(sixteen.Validate(AmdCurveCatalog.FindSku("9955HX3D")!, new ProcessorTopologySnapshot(16, [8, 8]), 16));
        Assert.Equal(["C0.0", "C0.1", "C0.2", "C0.3", "C0.4", "C0.5", "C0.6", "C0.7"], eight!.Cores.Select(core => core.Label));
        Assert.Null(eight.Validate(AmdCurveCatalog.FindSku("7745HX")!, new ProcessorTopologySnapshot(8, [8]), 8));
    }

    [Fact]
    public void Topology_DownFusesRemoveACcd()
    {
        // CCD0 and CCD1 present, CCD1 marked down in fuse1 bit 31.
        Assert.True(AmdCurveTopology.TryDecode(0x80C0_0000, 0, _ => 0u, out var topology, out _));

        Assert.Equal([0], topology!.Ccds.Select(ccd => ccd.Ccd));
    }

    [Theory]
    [InlineData(0x0000_0000u, 0u, "没有活动 CCD")]
    [InlineData(0xC0C0_0000u, 0u, "没有活动 CCD")]
    [InlineData(0xFFFF_FFFFu, 0u, "全 1")]
    [InlineData(0x00C0_0000u, 0xFFFF_FFFFu, "全 1")]
    public void Topology_RejectsMissingCcdsAndAllOnes(uint fuse1, uint fuse2, string problemText)
    {
        Assert.False(AmdCurveTopology.TryDecode(fuse1, fuse2, _ => 0u, out _, out var problem));
        Assert.Contains(problemText, problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x00C0_0000u, 0u)]
    [InlineData(0x01C0_0000u, 0u)]
    [InlineData(0x02C0_0000u, 0u)]
    [InlineData(0x3FC0_0000u, 0u)]
    [InlineData(0x00C0_0000u, 0x3Fu)]
    [InlineData(0x3FC0_0000u, 0x3Fu)]
    public void Topology_IgnoresFuseBitsBeyondCcd0And1(uint fuse1, uint fuse2)
    {
        Assert.True(AmdCurveTopology.TryDecode(fuse1, fuse2, ccd => ccd == 0 ? 0x24u : 0x81u, out var topology, out var problem), problem);

        Assert.Equal([0, 1], topology!.Ccds.Select(ccd => ccd.Ccd));
        Assert.Equal(12, topology.Cores.Count);
    }

    [Fact]
    public void Topology_FailedOrAllOnesCoreWordsStop()
    {
        Assert.False(AmdCurveTopology.TryDecode(0x00C0_0000, 0, ccd => ccd == 1 ? null : 0u, out _, out var failed));
        Assert.False(AmdCurveTopology.TryDecode(0x00C0_0000, 0, _ => uint.MaxValue, out _, out var ones));
        Assert.False(AmdCurveTopology.TryDecode(0x00C0_0000, 0, _ => 0xFFu, out _, out var empty));

        Assert.Contains("读取失败", failed, StringComparison.Ordinal);
        Assert.Contains("全 1", ones, StringComparison.Ordinal);
        Assert.Contains("没有可用核心", empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Topology_ValidateStopsOnAnyDisagreement()
    {
        Assert.True(AmdCurveTopology.TryDecode(0x00C0_0000, 0, ccd => ccd == 0 ? 0x24u : 0x81u, out var twelve, out _));
        var sixteenSku = AmdCurveCatalog.FindSku("7945HX")!;
        var twelveSku = AmdCurveCatalog.FindSku("7845HX")!;

        Assert.NotNull(twelve!.Validate(sixteenSku, new ProcessorTopologySnapshot(16, [8, 8]), 16));
        Assert.NotNull(twelve.Validate(twelveSku, new ProcessorTopologySnapshot(16, [6, 6]), 0));
        Assert.NotNull(twelve.Validate(twelveSku, new ProcessorTopologySnapshot(12, [12]), 0));
        Assert.NotNull(twelve.Validate(twelveSku, new ProcessorTopologySnapshot(12, [6, 6]), 16));
        Assert.NotNull(twelve.Validate(twelveSku, null, 0));
        Assert.Null(twelve.Validate(twelveSku, null, 12));
        Assert.Null(twelve.Validate(twelveSku, new ProcessorTopologySnapshot(12, []), 0));
    }

    [Fact]
    public void WindowsTopology_CountsPhysicalCoresAndCoresBehindEachL3()
    {
        var buffer = new List<byte>();
        for (var core = 0; core < 16; core++)
        {
            buffer.AddRange(CoreRecord(0b11UL << (core * 2)));
            buffer.AddRange(CacheRecord(2, 0b11UL << (core * 2)));
        }
        buffer.AddRange(CacheRecord(3, 0x0000_FFFFUL));
        buffer.AddRange(CacheRecord(3, 0xFFFF_0000UL));

        var snapshot = WindowsProcessorTopologyReader.Parse(buffer.ToArray());

        Assert.NotNull(snapshot);
        Assert.Equal(16, snapshot.PhysicalCores);
        Assert.Equal([8, 8], snapshot.CoresPerL3);
    }

    [Fact]
    public void WindowsTopology_RejectsATruncatedRecord()
    {
        var record = CoreRecord(0b11);

        Assert.Null(WindowsProcessorTopologyReader.Parse(record.AsSpan(0, record.Length - 4)));
        Assert.Null(WindowsProcessorTopologyReader.Parse([]));
    }

    private static byte[] CoreRecord(ulong mask)
    {
        var record = new byte[8 + 24 + 16];
        BinaryPrimitives.WriteInt32LittleEndian(record, 0);
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), record.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(8 + 22), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8 + 24), mask);
        return record;
    }

    private static byte[] CacheRecord(byte level, ulong mask)
    {
        var record = new byte[8 + 32 + 16];
        BinaryPrimitives.WriteInt32LittleEndian(record, 2);
        BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), record.Length);
        record[8] = level;
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(8 + 30), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8 + 32), mask);
        return record;
    }
}
