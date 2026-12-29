using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Kiosk.Core;

namespace Kiosk.App;

/// <summary>Used only for development on systems other than Windows.</summary>
public sealed class BasicLauncher : IAppLauncher
{
    private sealed class Running(Process p) : IRunningApp
    {
        public bool HasExited => p.HasExited;
        public void Kill() { if (!p.HasExited) p.Kill(true); }
    }
    public IRunningApp Launch(KioskApp app) => new Running(Process.Start(app.Path, app.Arguments));
}

/// <summary>
/// Starts each app inside a Windows job object. The job covers every child process, so closing
/// the app closes all of it, and Windows closes it too if the kiosk itself goes down.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsLauncher : IAppLauncher
{
    public IRunningApp Launch(KioskApp app)
    {
        var path = Environment.ExpandEnvironmentVariables(app.Path);
        if (!File.Exists(path)) throw new FileNotFoundException("Program not found", path);

        var job = CreateJobObjectW(0, null);
        if (job == 0) throw new Win32Exception();
        try
        {
            var limits = new ExtendedLimits { Basic = { LimitFlags = 0x2000 } }; // KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedLimits>())) throw new Win32Exception();

            var si = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>() };
            var cmd = $"\"{path}\" {app.Arguments}\0".ToCharArray();
            // Suspended, so that it cannot start children before it joins the job.
            if (!CreateProcessW(path, cmd, 0, 0, false, 0x4, 0, Path.GetDirectoryName(path), ref si, out var pi)) throw new Win32Exception();
            try
            {
                if (!AssignProcessToJobObject(job, pi.Process))
                {
                    var error = new Win32Exception();
                    TerminateProcess(pi.Process, 1);
                    throw error;
                }
                ResumeThread(pi.Thread);
            }
            finally { CloseHandle(pi.Thread); CloseHandle(pi.Process); }
            return new JobApp(job);
        }
        catch { CloseHandle(job); throw; }
    }

    private sealed class JobApp(nint job) : IRunningApp
    {
        private bool _closed;

        public bool HasExited => _closed || Ids().Count == 0;

        public void Kill()
        {
            if (_closed) return;
            _closed = true;
            TerminateJobObject(job, 0);
            CloseHandle(job);
        }

        public void Activate()
        {
            if (_closed) return;
            foreach (var id in Ids())
            {
                try
                {
                    using var p = Process.GetProcessById(id);
                    if (p.MainWindowHandle == 0) continue;
                    if (IsIconic(p.MainWindowHandle)) ShowWindow(p.MainWindowHandle, 9); // SW_RESTORE
                    SetForegroundWindow(p.MainWindowHandle);
                    return;
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException) { } // exited meanwhile
            }
        }

        public IReadOnlyList<int> ProcessIds => Ids();

        private List<int> Ids()
        {
            const int max = 1024;
            var size = 8 + max * nint.Size;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!QueryInformationJobObject(job, 3, buffer, size, 0)) throw new Win32Exception();
                var ids = new List<int>();
                for (int i = 0, n = Marshal.ReadInt32(buffer, 4); i < n; i++) ids.Add((int)Marshal.ReadIntPtr(buffer, 8 + i * nint.Size));
                return ids;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessUserTime, PerJobUserTime;
        public uint LimitFlags;
        public nuint MinWorkingSet, MaxWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int cb;
        public nint Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XChars, YChars, Fill, Flags;
        public short ShowWindow, Reserved2Size;
        public nint Reserved2, StdIn, StdOut, StdErr;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public nint Process, Thread; public int ProcessId, ThreadId; }

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern nint CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int kind, ref ExtendedLimits info, int size);
    [DllImport("kernel32", SetLastError = true)] private static extern bool QueryInformationJobObject(nint job, int kind, nint info, int size, nint returned);
    [DllImport("kernel32", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32", SetLastError = true)] private static extern bool TerminateJobObject(nint job, uint code);
    [DllImport("kernel32", SetLastError = true)] private static extern bool TerminateProcess(nint process, uint code);
    [DllImport("kernel32", SetLastError = true)] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string app, [In, Out] char[] cmd, nint pa, nint ta, bool inherit, uint flags, nint env, string? dir, ref StartupInfo si, out ProcessInfo pi);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32")] private static extern bool SetForegroundWindow(nint window);
}
