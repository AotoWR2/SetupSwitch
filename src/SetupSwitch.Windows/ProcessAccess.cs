using SetupSwitch.Core;

namespace SetupSwitch.Windows;

// Native boundary: one lease owns one process handle for verification and operation.
public sealed record ProcessDetails(ProcessIdentity Identity, string ExecutablePath,
    string UserSid, int SessionId, bool IsCritical, bool IsSystemProcess = false);

// Only OpenProcess's missing-PID result can retire an identity; query failures cannot.
public sealed class ProcessGoneException : IOException
{
    public ProcessGoneException() : base("Process no longer exists.") { }
}

public interface IProcessHandle : IDisposable
{
    ProcessDetails ReadDetails();
    bool HasExited { get; }
    ProcessPriority ReadPriority();
    void SetPriority(ProcessPriority priority);
    bool RequestMainWindowClose();
}

public interface IProcessAccess
{
    int CurrentPid { get; }
    int CurrentSessionId { get; }
    string CurrentUserSid { get; }
    IReadOnlyList<int> EnumerateProcessIds();
    int ReadSessionId(int pid);
    IProcessHandle Open(int pid, bool forPriorityWrite);
}
