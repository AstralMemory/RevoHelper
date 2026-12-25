using RevoHelper.Core.Monitoring;
using RevoHelper.Hardware.Windows.Monitoring;

namespace RevoHelper.Hardware.Windows.Tests.Monitoring;

public sealed class WindowsFrameRateSourceTests
{
    [Fact]
    public void StartInfo_CapturesReadOnlyWithPrivateSession_WithoutInstallingOrInjecting()
    {
        var info = WindowsFrameRateSource.CreateStartInfo("C:\\RevoHelper\\PresentMon.exe", "RevoHelper.FPS.test");

        Assert.False(info.UseShellExecute);
        Assert.True(info.CreateNoWindow);
        Assert.True(info.RedirectStandardOutput);
        Assert.True(info.RedirectStandardError);
        Assert.Contains("--output_stdout", info.ArgumentList);
        Assert.Contains("--v1_metrics", info.ArgumentList);
        Assert.Contains("--no_track_gpu", info.ArgumentList);
        Assert.Contains("--no_track_input", info.ArgumentList);
        Assert.Contains("RevoHelper.FPS.test", info.ArgumentList);
        Assert.DoesNotContain("--no_track_display", info.ArgumentList);
        Assert.DoesNotContain("--stop_existing_session", info.ArgumentList);
        Assert.DoesNotContain("--terminate_existing_session", info.ArgumentList);
        Assert.DoesNotContain("--restart_as_admin", info.ArgumentList);
        Assert.DoesNotContain("--output_file", info.ArgumentList);
    }

    [Fact]
    public async Task ConstructingOrStoppingSource_DoesNotStartCollector()
    {
        await using var source = new WindowsFrameRateSource(new FakeTargets());
        Assert.Equal(FrameRateStatus.Stopped, source.GetSnapshot().Status);
        Assert.Null(source.GetSnapshot().FramesPerSecond);

        await source.StopAsync();

        Assert.Equal(FrameRateStatus.Stopped, source.GetSnapshot().Status);
    }

    [Fact]
    public async Task EmbeddedCollector_IsPresentInHardwareAssembly()
    {
        await using var resource = typeof(PresentMonExecutable).Assembly.GetManifestResourceStream(PresentMonExecutable.ResourceName);
        Assert.NotNull(resource);
        Assert.True(resource.Length > 100000);
        var prefix = new byte[2];
        Assert.Equal(2, await resource.ReadAsync(prefix));
        Assert.Equal(new byte[] { (byte)'M', (byte)'Z' }, prefix);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("changed")]
    [InlineData("longer")]
    [InlineData("intact")]
    public async Task Collector_IsTheBundledOneAndStaysSoWhileItIsHeld(string found)
    {
        var folder = Path.Combine(Path.GetTempPath(), "RevoHelper.tests." + Guid.NewGuid().ToString("N"));
        var cache = Path.Combine(folder, "cache");
        var collector = Path.Combine(cache, PresentMonExecutable.FileName);
        var other = Path.Combine(folder, "other.exe");
        try
        {
            using var bundled = new MemoryStream();
            await using (var resource = typeof(PresentMonExecutable).Assembly.GetManifestResourceStream(PresentMonExecutable.ResourceName)!)
                await resource.CopyToAsync(bundled);
            var expected = bundled.ToArray();
            Directory.CreateDirectory(cache);
            await File.WriteAllBytesAsync(other, [1, 2, 3]);
            if (found != "missing")
                await File.WriteAllBytesAsync(collector, found switch
                {
                    "changed" => [.. expected[..^1], (byte)(expected[^1] ^ 1)],
                    "longer" => [.. expected, 0],
                    _ => expected
                });

            await using (var held = await PresentMonExecutable.OpenVerifiedAsync(cache))
            {
                Assert.Equal(collector, held.Name);
                Assert.Equal(expected, await File.ReadAllBytesAsync(collector));
                // From the comparison to the end of the capture nobody can put another program in its place.
                Assert.ThrowsAny<IOException>(() => File.WriteAllBytes(collector, [1]));
                Assert.NotNull(Record.Exception(() => File.Move(other, collector, overwrite: true)));
                Assert.NotNull(Record.Exception(() => File.Move(collector, collector + ".moved")));
                Assert.NotNull(Record.Exception(() => Directory.Move(cache, cache + ".moved")));
                Assert.Equal(expected, await File.ReadAllBytesAsync(collector));
            }
            Assert.Equal([collector], Directory.GetFiles(cache));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private sealed class FakeTargets : IProcessTargetProvider
    {
        public ProcessTarget? GetForegroundTarget() => null;
        public bool IsAlive(ProcessTarget target) => false;
        public IReadOnlyList<ProcessTarget> GetWindowTargets() => [];
    }
}
