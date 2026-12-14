using RevoHelper.Core.Control;

namespace RevoHelper.Hardware.Windows.CpuPower;

public enum AmdCurveReadProblem
{
    None,
    CallFailed,
    HighBits,
    AllOnes,
    Echo,
    NotRepresentable,
    OutOfRange
}

/// <summary>
/// The fixed RSMU vectors used by the AMD curve Beta on Dragon Range and Fire Range. Only these are sent:
/// 0x07 (all-core set, 20-bit negative encoding) once per user click, and 0xD5 (per-core read).
/// 0x06 (per-core set) is deliberately absent. Nothing here comes from user input or a saved file.
/// </summary>
public static class AmdCurveProtocol
{
    public const string SendFunction = "ioctl_send_smu_command";
    public const string CodeNameFunction = "ioctl_get_code_name";
    public const string SmuVersionFunction = "ioctl_get_smu_version";
    public const string ReadSmnFunction = "ioctl_read_smn";
    public const int SendInputLength = 7;
    public const int SendOutputLength = 6;

    public const ulong SetAllCoreCommand = 0x07;
    public const ulong ReadCoreCommand = 0xD5;

    /// <summary>PawnIO.Modules 0.2.2 RyzenSMU CodeName values.</summary>
    public const int GraniteRidgeCodeName = 17;
    public const int DragonRangeCodeName = 28;

    // Core-map locations (SMN): CCD present/down fuses, then each CCD's core-disable word.
    public const uint CcdFuseWord1 = 0x5D3BC;
    public const uint CcdFuseWord2 = 0x5D3C0;
    public const uint DragonRangeCoreDisableBase = 0x30081CD0;
    public const uint FireRangeCoreDisableBase = 0x304A03DC;
    public const uint CcdStride = 0x02000000;

    /// <summary>Readings outside this window are treated as not recognizable.</summary>
    public const int PlausibleStepLimit = 100;

    public static int ExpectedCodeName(AmdCurvePlatform platform) =>
        platform == AmdCurvePlatform.DragonRange ? DragonRangeCodeName : GraniteRidgeCodeName;

    public static uint CoreDisableAddress(AmdCurvePlatform platform, int ccd)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ccd);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ccd, 1);
        var baseAddress = platform == AmdCurvePlatform.DragonRange
            ? DragonRangeCoreDisableBase
            : FireRangeCoreDisableBase;
        return baseAddress + ((uint)ccd * CcdStride);
    }

    /// <summary>0 is sent as 0; −n is sent as 0x100000 − n (20-bit two's complement).</summary>
    public static uint EncodeAllCoreSteps(int steps)
    {
        if (!AmdCurveRules.IsValidSteps(steps))
            throw new ArgumentOutOfRangeException(nameof(steps), steps, "The AMD curve Beta accepts −30…0 steps.");
        return steps == 0 ? 0u : (uint)(0x100000 + steps);
    }

    /// <summary>Per-core read selector: physical CCD in bits 31..28, physical core slot in bits 22..20 (one CCX).</summary>
    public static uint CoreSelector(int ccd, int slot)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ccd);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ccd, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slot, 7);
        return ((uint)ccd << 28) | ((uint)slot << 20);
    }

    public static ulong[] AllCoreRequest(int steps) =>
        [SetAllCoreCommand, EncodeAllCoreSteps(steps), 0, 0, 0, 0, 0];

    public static ulong[] CoreReadRequest(uint selector) =>
        [ReadCoreCommand, selector, 0, 0, 0, 0, 0];

    /// <summary>
    /// Reads the signed 16-bit step count from Arg0, accepting the word only if it is a clean 16-, 20- or 32-bit
    /// representation of that count. Unknown high bits, the selector echoed back, and all-ones are rejected.
    /// </summary>
    public static AmdCurveReadProblem DecodeCoreReading(ulong raw, uint selector, out int steps)
    {
        steps = 0;
        var high = (uint)(raw >> 32);
        var word = (uint)raw;
        if (high != 0 && !(high == uint.MaxValue && (word & 0x8000_0000u) != 0)) return AmdCurveReadProblem.HighBits;
        if (word == uint.MaxValue) return AmdCurveReadProblem.AllOnes;
        if (selector != 0 && word == selector) return AmdCurveReadProblem.Echo;

        int value = unchecked((short)(word & 0xFFFF));
        var clean = word == (uint)(value & 0xFFFF) ||
            word == (uint)(value & 0xFFFFF) ||
            word == unchecked((uint)value);
        if (!clean) return AmdCurveReadProblem.NotRepresentable;
        if (value is < -PlausibleStepLimit or > PlausibleStepLimit) return AmdCurveReadProblem.OutOfRange;
        steps = value;
        return AmdCurveReadProblem.None;
    }

    public static string Describe(AmdCurveReadProblem problem) => problem switch
    {
        AmdCurveReadProblem.CallFailed => "读取失败",
        AmdCurveReadProblem.HighBits => "高位异常",
        AmdCurveReadProblem.AllOnes => "全 1",
        AmdCurveReadProblem.Echo => "回显",
        AmdCurveReadProblem.NotRepresentable => "格式不明",
        AmdCurveReadProblem.OutOfRange => "超出范围",
        _ => string.Empty
    };

    public static bool TryValidateSmuVersion(ulong raw, out uint version)
    {
        version = (uint)raw;
        return (raw >> 32) == 0 && version != 0 && version != uint.MaxValue;
    }

    public static string FormatSmuVersion(uint version) =>
        (version >> 24) == 0
            ? $"{(version >> 16) & 0xFF}.{(version >> 8) & 0xFF}.{version & 0xFF}"
            : $"{version >> 24}.{(version >> 16) & 0xFF}.{(version >> 8) & 0xFF}.{version & 0xFF}";
}
