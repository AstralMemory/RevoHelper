using System.Buffers;

namespace RevoHelper.Hardware.Windows.Monitoring;

public static class PresentMonExecutable
{
    public const string Version = "2.6.0";
    public const string FileName = "PresentMon-2.6.0-x64.exe";
    public const string ResourceName = "RevoHelper.Resources.PresentMon.PresentMon-2.6.0-x64.exe";

    public static string DefaultCacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RevoHelper", "Components", "PresentMon", Version);

    /// <summary>
    /// Extracts the bundled upstream CLI into a versioned private cache, not beside the portable EXE, and returns it
    /// open. Any program can write to that cache, and RevoHelper starts this file as administrator: it is locked before
    /// it is compared, and stays what it was compared to until the caller closes it.
    /// </summary>
    public static async Task<FileStream> OpenVerifiedAsync(string cacheDirectory, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(cacheDirectory);
        var executablePath = Path.Combine(cacheDirectory, FileName);
        await using var resource = typeof(PresentMonExecutable).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new FileNotFoundException("未找到内嵌的 FPS 采集组件。");
        // Do not overwrite a component that is currently executing in another RevoHelper instance.
        if (await OpenIfMatchingAsync(executablePath, resource, cancellationToken).ConfigureAwait(false) is { } current)
        {
            return current;
        }
        resource.Position = 0;

        var temporaryPath = executablePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await resource.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            }
            File.Move(temporaryPath, executablePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
        resource.Position = 0;
        return await OpenIfMatchingAsync(executablePath, resource, cancellationToken).ConfigureAwait(false)
            ?? throw new IOException("FPS 采集组件与内嵌内容不一致。");
    }

    private static async Task<FileStream?> OpenIfMatchingAsync(string path, Stream resource, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        // Shared for reading only: nobody can write to, replace or rename the file while this is open.
        var existing = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var matches = false;
        var expectedBuffer = ArrayPool<byte>.Shared.Rent(65536);
        var existingBuffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            // Compare to the trusted embedded bytes, not just file size; a replaced cache must never execute.
            if (existing.Length != resource.Length) return null;
            int count;
            while ((count = await resource.ReadAsync(expectedBuffer, cancellationToken).ConfigureAwait(false)) != 0)
            {
                var read = await existing.ReadAtLeastAsync(existingBuffer.AsMemory(0, count), count, false, cancellationToken).ConfigureAwait(false);
                if (read != count || !expectedBuffer.AsSpan(0, count).SequenceEqual(existingBuffer.AsSpan(0, count))) return null;
            }
            matches = true;
            return existing;
        }
        finally
        {
            if (!matches) await existing.DisposeAsync().ConfigureAwait(false);
            ArrayPool<byte>.Shared.Return(expectedBuffer);
            ArrayPool<byte>.Shared.Return(existingBuffer);
        }
    }
}
