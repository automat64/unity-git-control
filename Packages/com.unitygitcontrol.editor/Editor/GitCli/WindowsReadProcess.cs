using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace UnityGitControl.GitCli
{
    // Git for Windows can start a second git.exe before Process.Start returns.
    // Assign the entire read to a job at creation, before any child can escape cancellation.
    internal static class WindowsReadProcess
    {
        internal static (int, (string, string)) Run(ProcessStartInfo info, CancellationToken token, string input, string outputFile, bool preview)
        {
            using var job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid) throw new Win32Exception();
            var limits = new ExtendedJobLimits { Basic = new BasicJobLimits { Flags = 0x2000 } }; // KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<ExtendedJobLimits>()))
                throw new IOException("Could not contain the Git read process.", new Win32Exception());
            using var stdin = Pipe(PipeDirection.Out);
            using var stdout = Pipe(PipeDirection.In);
            using var stderr = Pipe(PipeDirection.In);
            using var process = Start(info, job, stdin, stdout, stderr);
            // The caller has no use for the child ends. EOF must track the child tree.
            stdin.DisposeLocalCopyOfClientHandle();
            stdout.DisposeLocalCopyOfClientHandle();
            stderr.DisposeLocalCopyOfClientHandle();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            using var registration = deadline.Token.Register(() => TerminateJobObject(job, 1));
            deadline.CancelAfter(TimeSpan.FromMinutes(1));
            using var output = new StreamReader(stdout, Encoding.UTF8);
            using var error = new StreamReader(stderr, Encoding.UTF8);
            try
            {
                var io = GitProcess.Exchange(stdin, output, error, input, outputFile, preview);
                if (WaitForSingleObject(process, uint.MaxValue) != 0 || !GetExitCodeProcess(process, out int code))
                    throw new Win32Exception();
                return (code, io.GetAwaiter().GetResult());
            }
            finally
            {
                token.ThrowIfCancellationRequested();
                if (deadline.IsCancellationRequested) throw new IOException("Git read timed out.");
            }
        }

        private static AnonymousPipeServerStream Pipe(PipeDirection direction) =>
            new AnonymousPipeServerStream(direction, HandleInheritability.Inheritable);

        private static SafeFileHandle Start(ProcessStartInfo info, SafeFileHandle job, AnonymousPipeServerStream input,
            AnonymousPipeServerStream output, AnonymousPipeServerStream error)
        {
            var handles = new[] { input.ClientSafePipeHandle.DangerousGetHandle(), output.ClientSafePipeHandle.DangerousGetHandle(),
                error.ClientSafePipeHandle.DangerousGetHandle() };
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
            if (size == IntPtr.Zero) throw new Win32Exception();
            IntPtr list = Marshal.AllocHGlobal(size);
            IntPtr values = Marshal.AllocHGlobal(4 * IntPtr.Size);
            bool initialized = false;
            IntPtr environmentBlock = IntPtr.Zero;
            try
            {
                initialized = InitializeProcThreadAttributeList(list, 2, 0, ref size);
                if (!initialized) throw new Win32Exception();
                Marshal.Copy(handles, 0, values, 3);
                IntPtr jobValue = IntPtr.Add(values, 3 * IntPtr.Size);
                Marshal.WriteIntPtr(jobValue, job.DangerousGetHandle());
                // Limit inheritance to these pipes; the job handle stays in the Editor.
                if (!SetAttribute(list, 0x20002, values, 3 * IntPtr.Size) || !SetAttribute(list, 0x2000D, jobValue, IntPtr.Size))
                    throw new Win32Exception();
                var startup = new Startup {
                    Size = Marshal.SizeOf<Startup>(), Flags = 0x100, // STARTF_USESTDHANDLES
                    Input = handles[0], Output = handles[1], Error = handles[2], Attributes = list
                };
                var environment = string.Join("\0", info.EnvironmentVariables.Keys.Cast<string>()
                    .OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Select(k => k + "=" + info.EnvironmentVariables[k])) + "\0\0";
                environmentBlock = Marshal.StringToHGlobalUni(environment);
                var command = new StringBuilder(GitProcess.Arg(info.FileName) + " " + info.Arguments);
                const int flags = 0x08000000 | 0x00080000 | 0x00000400; // No window, extended startup, Unicode environment
                if (!CreateProcess(null, command, IntPtr.Zero, IntPtr.Zero, true, flags, environmentBlock, info.WorkingDirectory, ref startup, out var created))
                    throw new Win32Exception();
                using var thread = new SafeFileHandle(created.Thread, true);
                return new SafeFileHandle(created.Process, true);
            }
            finally
            {
                if (initialized) DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(environmentBlock);
                Marshal.FreeHGlobal(values);
                Marshal.FreeHGlobal(list);
            }
        }

        private static bool SetAttribute(IntPtr list, int attribute, IntPtr value, int size) =>
            UpdateProcThreadAttribute(list, 0, (IntPtr)attribute, value, (IntPtr)size, IntPtr.Zero, IntPtr.Zero);

        [StructLayout(LayoutKind.Sequential)]
        private struct BasicJobLimits
        {
            public long ProcessTime, JobTime;
            public uint Flags;
            public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
            public uint ActiveProcesses;
            public UIntPtr Affinity;
            public uint Priority, Scheduling;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ExtendedJobLimits
        {
            public BasicJobLimits Basic;
            public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
            public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Startup
        {
            public int Size;
            public IntPtr Reserved, Desktop, Title;
            public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
            public short ShowWindow, ReservedLength;
            public IntPtr ReservedBytes, Input, Output, Error, Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessHandles { public IntPtr Process, Thread; public int ProcessId, ThreadId; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string name);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedJobLimits value, int size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
        [DllImport("kernel32.dll")]
        private static extern void DeleteProcThreadAttributeList(IntPtr list);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity,
            bool inherit, int flags, IntPtr environment, string directory, ref Startup startup, out ProcessHandles process);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(SafeFileHandle process, out int code);
    }
}
