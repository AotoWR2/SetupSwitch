using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

public sealed class NativeProcessAccess : IProcessAccess
{
    public int CurrentPid { get; } = Environment.ProcessId;
    public int CurrentSessionId { get; }
    public string CurrentUserSid { get; }

    public NativeProcessAccess()
    {
        using var current = Process.GetCurrentProcess();
        CurrentSessionId = current.SessionId;
        using var identity = WindowsIdentity.GetCurrent();
        CurrentUserSid = identity.User?.Value ?? throw new Win32Exception(5);
    }

    public IReadOnlyList<int> EnumerateProcessIds()
    {
        var processes = Process.GetProcesses();
        try { return processes.Select(p => p.Id).ToArray(); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public int ReadSessionId(int pid)
    {
        if (!Native.ProcessIdToSessionId(pid, out var session)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return (int)session;
    }

    public IProcessHandle Open(int pid, bool forPriorityWrite)
    {
        // Never request PROCESS_TERMINATE, all-access, or debug privileges.
        var handle = Native.OpenProcess(0x1000 | 0x100000u | (forPriorityWrite ? 0x200u : 0), false, pid);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error == 87 && pid > 0) throw new ProcessGoneException();
            throw new Win32Exception(error);
        }
        return new Handle(handle, pid);
    }

    private sealed class Handle(SafeProcessHandle handle, int pid) : IProcessHandle
    {
        public bool HasExited => Native.WaitForSingleObject(handle, 0) switch
        {
            0 => true,
            258 => false,
            _ => throw new Win32Exception(Marshal.GetLastWin32Error())
        };

        public ProcessDetails ReadDetails()
        {
            if (!Native.GetProcessTimes(handle, out var creation, out _, out _, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            var path = new StringBuilder(32768);
            var length = path.Capacity;
            if (!Native.QueryFullProcessImageName(handle, 0, path, ref length))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!Native.IsProcessCritical(handle, out var critical)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!Native.OpenProcessToken(handle, 0x8, out var token)) throw new Win32Exception(Marshal.GetLastWin32Error());
            using (token)
            using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            {
                if (!Native.GetTokenInformation(token, 12, out var session, sizeof(int), out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                return new(new(pid, creation), path.ToString(), identity.User?.Value ?? throw new Win32Exception(5), session, critical);
            }
        }

        public ProcessPriority ReadPriority() => Native.GetPriorityClass(handle) switch
        {
            0x40 => ProcessPriority.Idle,
            0x4000 => ProcessPriority.BelowNormal,
            0x20 => ProcessPriority.Normal,
            0x8000 => ProcessPriority.AboveNormal,
            0x80 => ProcessPriority.High,
            0 => throw new Win32Exception(Marshal.GetLastWin32Error()),
            // An unsupported original value cannot safely be restored; skip mutation.
            _ => throw new Win32Exception(50)
        };

        public void SetPriority(ProcessPriority priority)
        {
            uint value = priority switch
            {
                ProcessPriority.Idle => 0x40,
                ProcessPriority.BelowNormal => 0x4000,
                ProcessPriority.Normal => 0x20,
                ProcessPriority.AboveNormal => 0x8000,
                ProcessPriority.High => 0x80,
                _ => throw new ArgumentOutOfRangeException(nameof(priority))
            };
            if (!Native.SetPriorityClass(handle, value)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        public bool RequestMainWindowClose()
        {
            nint selected = 0;
            var ambiguous = false;
            Native.EnumWindows((window, _) =>
            {
                Native.GetWindowThreadProcessId(window, out var owner);
                if (owner == pid && Native.IsWindowVisible(window) && Native.GetWindow(window, 4) == 0)
                {
                    if (selected != 0) { ambiguous = true; return false; }
                    selected = window;
                }
                return true;
            }, 0);
            if (ambiguous || selected == 0 || !Native.IsWindowEnabled(selected) || HasExited) return false;
            // Holding the process handle and rechecking the window owner minimizes PID/HWND races.
            // Windows provides no atomic "post to this process handle" operation.
            Native.GetWindowThreadProcessId(selected, out var finalOwner);
            if (finalOwner != pid || HasExited) return false;
            if (!Native.PostMessage(selected, 0x0010, 0, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return true;
        }

        public void Dispose() => handle.Dispose();
    }

    private static class Native
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool ProcessIdToSessionId(int pid, out uint session);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern uint WaitForSingleObject(SafeProcessHandle handle, uint timeout);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetProcessTimes(SafeProcessHandle handle, out long creation, out long exit, out long kernel, out long user);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryFullProcessImageName(SafeProcessHandle handle, uint flags, StringBuilder path, ref int length);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsProcessCritical(SafeProcessHandle handle, [MarshalAs(UnmanagedType.Bool)] out bool critical);
        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool OpenProcessToken(SafeProcessHandle handle, uint access, out SafeAccessTokenHandle token);
        [DllImport("advapi32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, out int value, int size, out int returned);
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern uint GetPriorityClass(SafeProcessHandle handle);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool SetPriorityClass(SafeProcessHandle handle, uint priority);
        internal delegate bool EnumWindowCallback(nint window, nint parameter);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
        [DllImport("user32.dll")]
        internal static extern uint GetWindowThreadProcessId(nint window, out int pid);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindowVisible(nint window);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindowEnabled(nint window);
        [DllImport("user32.dll")]
        internal static extern nint GetWindow(nint window, uint command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    }
}
