namespace RevoHelper.Core.Control.ProcessCores;

/// <summary>One run of a program. Windows uses process numbers again, so a number alone may name another program later.</summary>
/// <param name="StartedAt">When it started, in 100 ns steps since 1601, exactly as Windows keeps it.</param>
public readonly record struct ProcessInstance(int Id, long StartedAt);

/// <param name="Program">The program's file name, such as "msedge.exe".</param>
/// <param name="ProcessorTime">How long it has kept processors busy so far, in 100 ns steps.</param>
/// <param name="Path">Its file; null when Windows does not tell.</param>
/// <param name="IsPartOfWindows">
/// Its file lies in the Windows folder. Such a program is never changed: the desktop itself is among them, and protection
/// software takes a change to one for an attack.
/// </param>
public sealed record ProcessEntry(ProcessInstance Instance, int ParentId, string Program, long ProcessorTime = 0,
    string? Path = null, bool IsPartOfWindows = false);

public enum CoreAccess
{
    Done,
    /// <summary>The process has ended.</summary>
    Gone,
    /// <summary>Windows, or a protection of the program itself, does not allow it.</summary>
    Refused
}

/// <summary>
/// The cores a process could use before and after a call, both as read from Windows. When they differ, they were written;
/// 0 after that means that they could not be read back.
/// </summary>
public readonly record struct CoreChange(CoreAccess Access, ulong Before = 0, ulong After = 0);

/// <summary>Which cores the processes of the signed-in user may use.</summary>
public interface IProcessCoreApi
{
    /// <summary>Every logical processor a program can use here. 0 when Windows splits them into groups, which one set cannot name.</summary>
    ulong AllCores { get; }

    /// <summary>The user's running programs, without RevoHelper itself.</summary>
    IReadOnlyList<ProcessEntry> List();

    CoreChange Read(ProcessInstance process);

    /// <summary>
    /// Keeps the process on these cores and reads the result back. Writes nothing when it has them already or, with
    /// <paramref name="onlyFrom"/>, when it has any other cores than those. Refuses for a program of Windows itself.
    /// </summary>
    CoreChange Set(ProcessInstance process, ulong cores, ulong? onlyFrom = null);
}

/// <summary>How a program with chosen cores stands now.</summary>
/// <param name="Running">Its processes.</param>
/// <param name="Placed">Those that may use exactly the chosen cores, as read back.</param>
/// <param name="Refused">Those that could not be changed.</param>
public sealed record CoreOutcome(int Running, int Placed, int Refused)
{
    public static CoreOutcome NotRunning { get; } = new(0, 0, 0);
}
