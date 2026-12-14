using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RevoHelper.Hardware.Windows.CpuPower;

/// <summary>
/// Loads an already signed PawnIO module and executes its deliberately narrow entry points.
/// It neither installs nor changes the PawnIO driver.
/// </summary>
public sealed class WindowsPawnIoModule : IPawnIoModule
{
    private const uint DeviceType = 41394u << 16;
    private const uint IoctlLoadBinary = DeviceType | (0x821u << 2);
    private const uint IoctlExecute = DeviceType | (0x841u << 2);
    private const int FunctionNameLength = 32;
    private const string DevicePath = @"\\?\GLOBALROOT\Device\PawnIO";
    private const string IntelMsrResource = "RevoHelper.Resources.PawnIo.IntelMSR-0.2.10.bin";
    private const string IntelMchbarResource = "RevoHelper.Resources.PawnIo.IntelMCHBAR-0.2.10.bin";

    // PawnIO.Modules 0.2.2, signed, as shipped inside the LibreHardwareMonitorLib 0.9.6 runtime assembly.
    // Read from that assembly's own resource stream; never extracted to disk and never downloaded.
    public const string LibreHardwareMonitorRyzenSmuResource = "LibreHardwareMonitor.Resources.PawnIo.RyzenSMU.bin";
    public const string LibreHardwareMonitorAmdFamily17Resource = "LibreHardwareMonitor.Resources.PawnIo.AMDFamily17.bin";
    public static readonly Version ExpectedLibreHardwareMonitorVersion = new(0, 9, 6);

    private readonly SafeFileHandle? _handle;

    private WindowsPawnIoModule(SafeFileHandle? handle, string availabilityReason, string availabilityCode)
    {
        _handle = handle;
        AvailabilityReason = availabilityReason;
        AvailabilityCode = availabilityCode;
    }

    public bool IsAvailable => _handle is { IsInvalid: false, IsClosed: false };

    public string AvailabilityReason { get; }

    public string AvailabilityCode { get; }

    public int LastErrorCode { get; private set; }

    public static WindowsPawnIoModule LoadSignedIntelMsrModule() =>
        LoadSignedModule(typeof(WindowsPawnIoModule).Assembly, IntelMsrResource, "IntelMSR");

    public static WindowsPawnIoModule LoadSignedIntelMchbarModule() =>
        LoadSignedModule(typeof(WindowsPawnIoModule).Assembly, IntelMchbarResource, "IntelMCHBAR");

    /// <summary>Signed RyzenSMU 0.2.2 from LibreHardwareMonitorLib: SMU mailbox commands for the AMD curve Beta.</summary>
    public static WindowsPawnIoModule LoadSignedRyzenSmuModule() =>
        LoadLibreHardwareMonitorModule(LibreHardwareMonitorRyzenSmuResource, "RyzenSMU");

    /// <summary>Signed AMDFamily17 0.2.2 from LibreHardwareMonitorLib: read-only SMN access for the AMD core map.</summary>
    public static WindowsPawnIoModule LoadSignedAmdFamily17Module() =>
        LoadLibreHardwareMonitorModule(LibreHardwareMonitorAmdFamily17Resource, "AMDFamily17");

    /// <summary>The runtime (not reference) LibreHardwareMonitorLib assembly that carries the AMD modules.</summary>
    public static Assembly LibreHardwareMonitorAssembly => typeof(LibreHardwareMonitor.Hardware.Computer).Assembly;

    public static bool IsExpectedLibreHardwareMonitor(Assembly assembly)
    {
        var version = assembly.GetName().Version;
        return version is not null &&
            version.Major == ExpectedLibreHardwareMonitorVersion.Major &&
            version.Minor == ExpectedLibreHardwareMonitorVersion.Minor &&
            version.Build == ExpectedLibreHardwareMonitorVersion.Build;
    }

    private static WindowsPawnIoModule LoadLibreHardwareMonitorModule(string resourceName, string moduleName)
    {
        Assembly assembly;
        try
        {
            assembly = LibreHardwareMonitorAssembly;
        }
        catch (Exception exception) when (exception is FileNotFoundException or FileLoadException or BadImageFormatException)
        {
            return new WindowsPawnIoModule(null, $"无法载入 LibreHardwareMonitorLib，未加载 {moduleName}：{exception.Message}",
                ExceptionCode("lhm-unavailable", exception));
        }

        if (!IsExpectedLibreHardwareMonitor(assembly))
        {
            return new WindowsPawnIoModule(
                null,
                $"LibreHardwareMonitorLib 版本为 {assembly.GetName().Version}，不是预期的 {ExpectedLibreHardwareMonitorVersion}，未加载 {moduleName}。",
                FormattableString.Invariant($"lhm-version:{assembly.GetName().Version}"));
        }

        return LoadSignedModule(assembly, resourceName, moduleName);
    }

    private static WindowsPawnIoModule LoadSignedModule(Assembly resourceAssembly, string resourceName, string moduleName)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new WindowsPawnIoModule(null, "PawnIO 仅可在 Windows 上使用。", "not-windows");
        }

        var handle = CreateFileW(
            DevicePath,
            0xC0000000,
            0x00000001 | 0x00000002,
            IntPtr.Zero,
            3,
            0x80,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            return new WindowsPawnIoModule(
                null,
                $"无法打开 PawnIO 设备：{new Win32Exception(error).Message} ({error})",
                FormattableString.Invariant($"device-open-failed:{error}"));
        }

        try
        {
            using var stream = resourceAssembly.GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                handle.Dispose();
                return new WindowsPawnIoModule(null, $"RevoHelper 中未找到签名 {moduleName} 模块。", "resource-missing");
            }

            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var module = memory.ToArray();
            if (!DeviceIoControl(
                    handle,
                    IoctlLoadBinary,
                    module,
                    module.Length,
                    null,
                    0,
                    out _,
                    IntPtr.Zero))
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                return new WindowsPawnIoModule(
                    null,
                    $"PawnIO 拒绝加载签名 {moduleName} 模块：{new Win32Exception(error).Message} ({error})",
                    FormattableString.Invariant($"load-rejected:{error}"));
            }

            return new WindowsPawnIoModule(handle, $"PawnIO {moduleName} 已加载。", "loaded");
        }
        catch (Exception exception)
        {
            handle.Dispose();
            return new WindowsPawnIoModule(null, $"加载 PawnIO {moduleName} 失败：{exception.Message}",
                ExceptionCode("load-exception", exception));
        }
    }

    private static string ExceptionCode(string reason, Exception exception) =>
        FormattableString.Invariant($"{reason}:{exception.GetType().Name}:0x{exception.HResult:X8}");

    public bool TryExecute(
        string function,
        IReadOnlyList<ulong> input,
        int outputLength,
        out ulong[] output)
    {
        output = [];
        LastErrorCode = 0;
        if (!IsAvailable || string.IsNullOrWhiteSpace(function) || outputLength < 0)
        {
            return false;
        }

        var inputBytes = new byte[FunctionNameLength + (input.Count * sizeof(ulong))];
        var functionBytes = Encoding.ASCII.GetBytes(function);
        Buffer.BlockCopy(functionBytes, 0, inputBytes, 0, Math.Min(FunctionNameLength - 1, functionBytes.Length));
        for (var index = 0; index < input.Count; index++)
        {
            BitConverter.TryWriteBytes(
                inputBytes.AsSpan(FunctionNameLength + (index * sizeof(ulong)), sizeof(ulong)),
                input[index]);
        }

        var outputBytes = new byte[outputLength * sizeof(ulong)];
        if (!DeviceIoControl(
                _handle!,
                IoctlExecute,
                inputBytes,
                inputBytes.Length,
                outputBytes,
                outputBytes.Length,
                out var bytesReturned,
                IntPtr.Zero))
        {
            LastErrorCode = Marshal.GetLastWin32Error();
            return false;
        }

        if (bytesReturned % sizeof(ulong) != 0)
        {
            return false;
        }

        output = new ulong[bytesReturned / sizeof(ulong)];
        Buffer.BlockCopy(outputBytes, 0, output, 0, bytesReturned);
        return output.Length == outputLength;
    }

    public void Dispose() => _handle?.Dispose();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint controlCode,
        byte[]? inputBuffer,
        int inputBufferSize,
        byte[]? outputBuffer,
        int outputBufferSize,
        out int bytesReturned,
        IntPtr overlapped);
}
