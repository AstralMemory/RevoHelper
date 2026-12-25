using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml.Linq;
using RevoHelper.Hardware.Windows.OemControl;

namespace RevoHelper.App.Tests.Packaging;

public sealed class ApplicationPackagingTests
{
    [Fact]
    public void Project_UsesCompactFrameworkDependentSingleFilePackaging()
    {
        var projectPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "RevoHelper.App", "RevoHelper.App.csproj"));
        var document = XDocument.Load(projectPath);
        var properties = document.Descendants("PropertyGroup")
            .SelectMany(group => group.Elements())
            .ToDictionary(element => element.Name.LocalName, element => element.Value);

        Assert.Equal("true", properties["PublishSingleFile"]);
        Assert.Equal("false", properties["SelfContained"]);
        Assert.Equal("true", properties["IncludeNativeLibrariesForSelfExtract"]);
        Assert.Equal("false", properties["EnableCompressionInSingleFile"]);
    }

    [Fact]
    public void Build_HasNoNativeFilesToUnpack()
    {
        // The build's own list of what goes into the EXE. One native file in it is enough for each start to unpack it to
        // a temp folder, which any program can write to and where system DLLs would then be looked for first.
        using var list = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "RevoHelper.deps.json")));
        var libraries = list.RootElement.GetProperty("targets").EnumerateObject().SelectMany(target => target.Value.EnumerateObject()).ToArray();
        Assert.Contains(libraries, library => library.Name.StartsWith("LibreHardwareMonitorLib/", StringComparison.Ordinal));
        Assert.DoesNotContain(libraries, library => library.Value.TryGetProperty("native", out _));
    }

    [Fact]
    public void WindowsFiles_AreNeverTakenFromBesideTheProgram()
    {
        foreach (var assembly in new[] { typeof(App).Assembly, typeof(NvidiaGpuPowerLimitReader).Assembly })
            Assert.Equal(DllImportSearchPath.System32, assembly.GetCustomAttribute<DefaultDllImportSearchPathsAttribute>()?.Paths);
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe"), NvidiaGpuPowerLimitReader.ExecutablePath);
    }

    [Fact]
    public void WebPages_AreNeverOpenedByThisAdministratorProcess()
    {
        var source = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src"));
        var separator = Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}", StringComparison.Ordinal)).ToArray();
        Assert.Contains(files, file => file.EndsWith("DesktopShell.cs", StringComparison.Ordinal));
        Assert.All(files, file => Assert.DoesNotContain("UseShellExecute = true", File.ReadAllText(file), StringComparison.Ordinal));
        Assert.Contains("DesktopShell.Open(url)", File.ReadAllText(files.Single(file => file.EndsWith("MainWindow.xaml.cs", StringComparison.Ordinal))), StringComparison.Ordinal);
    }
}
