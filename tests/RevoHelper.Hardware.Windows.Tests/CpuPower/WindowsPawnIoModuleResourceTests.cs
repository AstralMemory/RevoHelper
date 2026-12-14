using System.Text;
using RevoHelper.Hardware.Windows.CpuPower;

namespace RevoHelper.Hardware.Windows.Tests.CpuPower;

public sealed class WindowsPawnIoModuleResourceTests
{
    [Fact]
    public void EmbeddedIntelMchbarModule_ExposesReadOnlyMchbarEntryPoints()
    {
        const string resourceName = "RevoHelper.Resources.PawnIo.IntelMCHBAR-0.2.10.bin";
        using var stream = typeof(WindowsPawnIoModule).Assembly.GetManifestResourceStream(resourceName);

        Assert.NotNull(stream);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var moduleText = Encoding.ASCII.GetString(memory.ToArray());

        Assert.Contains("ioctl_get_mchbar_addr", moduleText, StringComparison.Ordinal);
        Assert.Contains("ioctl_read_qword", moduleText, StringComparison.Ordinal);
        Assert.DoesNotContain("ioctl_write", moduleText, StringComparison.Ordinal);
    }

    [Fact]
    public void AmdModules_ComeFromTheLibreHardwareMonitor096RuntimeAssembly()
    {
        var assembly = WindowsPawnIoModule.LibreHardwareMonitorAssembly;

        Assert.True(WindowsPawnIoModule.IsExpectedLibreHardwareMonitor(assembly), assembly.GetName().Version?.ToString());
        // The reference assembly carries no resources; finding them proves this is the runtime assembly.
        Assert.Contains(WindowsPawnIoModule.LibreHardwareMonitorRyzenSmuResource, assembly.GetManifestResourceNames());
        Assert.Contains(WindowsPawnIoModule.LibreHardwareMonitorAmdFamily17Resource, assembly.GetManifestResourceNames());
    }

    [Fact]
    public void LhmRyzenSmuModule_ExposesTheCodeNameVersionAndCommandEntryPoints()
    {
        var moduleText = ReadLhmModule(WindowsPawnIoModule.LibreHardwareMonitorRyzenSmuResource);

        Assert.Contains(AmdCurveProtocol.SendFunction, moduleText, StringComparison.Ordinal);
        Assert.Contains(AmdCurveProtocol.CodeNameFunction, moduleText, StringComparison.Ordinal);
        Assert.Contains(AmdCurveProtocol.SmuVersionFunction, moduleText, StringComparison.Ordinal);
    }

    [Fact]
    public void LhmAmdFamily17Module_ExposesTheSmnReadEntryPoint()
    {
        var moduleText = ReadLhmModule(WindowsPawnIoModule.LibreHardwareMonitorAmdFamily17Resource);

        Assert.Contains(AmdCurveProtocol.ReadSmnFunction, moduleText, StringComparison.Ordinal);
    }

    private static string ReadLhmModule(string resourceName)
    {
        using var stream = WindowsPawnIoModule.LibreHardwareMonitorAssembly.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return Encoding.ASCII.GetString(memory.ToArray());
    }

    [Fact]
    public void EmbeddedIntelMsrModule_ContainsReadAndWriteEntryPoints()
    {
        const string resourceName = "RevoHelper.Resources.PawnIo.IntelMSR-0.2.10.bin";
        using var stream = typeof(WindowsPawnIoModule).Assembly.GetManifestResourceStream(resourceName);

        Assert.NotNull(stream);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var moduleText = Encoding.ASCII.GetString(memory.ToArray());

        Assert.Contains("ioctl_read_msr", moduleText, StringComparison.Ordinal);
        Assert.Contains("ioctl_write_msr", moduleText, StringComparison.Ordinal);
    }
}
