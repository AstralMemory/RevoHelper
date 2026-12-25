using System.Runtime.InteropServices;

// Every native import here is part of Windows. Without this .NET looks beside the program first, and RevoHelper runs as
// administrator, often from a folder any program can write to.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
