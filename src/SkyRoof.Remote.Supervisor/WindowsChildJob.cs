using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SkyRoof.Remote.Supervisor;

// The last non-inherited job handle closes even on abrupt Supervisor exit.
// Normal shutdown still releases PTT and stops the rotator first.
internal sealed class WindowsChildJob : IDisposable
{
    private const uint KillOnJobClose = 0x00002000;
    private const int ExtendedLimitInformationClass = 9;
    private readonly SafeFileHandle handle;

    private WindowsChildJob(SafeFileHandle handle) => this.handle = handle;

    internal static WindowsChildJob? Create()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            int error = Marshal.GetLastWin32Error();
            job.Dispose();
            throw new Win32Exception(error, "Cannot create Supervisor child job.");
        }

        var limits = new ExtendedLimitInformation
        {
            BasicLimit = new BasicLimitInformation { LimitFlags = KillOnJobClose }
        };
        if (SetInformationJobObject(job, ExtendedLimitInformationClass, ref limits,
            (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
            return new WindowsChildJob(job);

        int failure = Marshal.GetLastWin32Error();
        job.Dispose();
        throw new Win32Exception(failure, "Cannot configure Supervisor child job.");
    }

    internal void Attach(Process process)
    {
        if (AssignProcessToJobObject(handle, process.SafeHandle)) return;
        int error = Marshal.GetLastWin32Error();
        if (process.HasExited) return;
        throw new Win32Exception(error, "Cannot attach managed child to Supervisor job.");
    }

    public void Dispose() => handle.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation BasicLimit;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass,
        ref ExtendedLimitInformation information, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
