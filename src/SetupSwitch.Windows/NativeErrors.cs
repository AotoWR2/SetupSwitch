using System.ComponentModel;
using System.Security;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

internal static class NativeErrors
{
    internal static bool IsExpected(Exception ex) =>
        ex is Win32Exception or IOException or UnauthorizedAccessException or SecurityException;

    internal static OperationResult Result(string action, string target, Exception ex) =>
        new(OperationOutcome.Warning, action, target, ex is Win32Exception native
            ? $"Windows operation refused or unavailable (error {native.NativeErrorCode})."
            : $"Target unavailable ({ex.GetType().Name}).");
}
