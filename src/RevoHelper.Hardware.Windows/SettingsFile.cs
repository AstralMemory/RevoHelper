namespace RevoHelper.Hardware.Windows;

public static class SettingsFile
{
    private const int SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);

    /// <summary>
    /// Puts a finished file in the place of the one before. Protection software often reads that one just then, and
    /// Windows refuses the change for this moment, so it is tried again for up to 0.3 seconds. Any other failure is
    /// passed on at once.
    /// </summary>
    public static void Replace(string finished, string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(finished, path, overwrite: true);
                return;
            }
            // An open file is reported as "access denied", which can also mean that the user has no right to it.
            catch (Exception exception) when (attempt < 6 &&
                exception is UnauthorizedAccessException or IOException { HResult: SharingViolation or LockViolation })
            {
                Thread.Sleep(20 * attempt);
            }
        }
    }
}
