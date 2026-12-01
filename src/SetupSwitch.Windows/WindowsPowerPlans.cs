using System.Collections.Immutable;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using SetupSwitch.Core;

namespace SetupSwitch.Windows;

public interface IPowerPlanAccess
{
    IReadOnlyList<PowerPlan> Enumerate();
    Guid ReadActive();
    void SetActive(Guid id);
}

public sealed class WindowsPowerPlans(IPowerPlanAccess access) : IPowerPlans
{
    public WindowsPowerPlans() : this(new NativePowerPlanAccess()) { }

    public Task<PowerPlanListResult> EnumerateAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        try { return new PowerPlanListResult(access.Enumerate().ToImmutableArray(), new(OperationOutcome.Succeeded, "List power plans", "Power plans", "Existing plans enumerated.")); }
        catch (Exception ex) when (NativeErrors.IsExpected(ex)) { return new PowerPlanListResult([], NativeErrors.Result("List power plans", "Power plans", ex)); }
    }, cancellationToken);

    public Task<PowerPlanReadResult> ReadActiveAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        try { return new PowerPlanReadResult(access.ReadActive(), new(OperationOutcome.Succeeded, "Read power plan", "Power plan", "Active plan captured.")); }
        catch (Exception ex) when (NativeErrors.IsExpected(ex)) { return new PowerPlanReadResult(null, NativeErrors.Result("Read power plan", "Power plan", ex)); }
    }, cancellationToken);

    public Task<OperationResult> SetActiveAsync(Guid planId, CancellationToken cancellationToken) => Task.Run(() =>
    {
        try
        {
            if (planId == Guid.Empty || !access.Enumerate().Any(p => p.Id == planId))
                return new OperationResult(OperationOutcome.Warning, "Set power plan", planId.ToString(), "Requested plan is unavailable; no fallback was created.");
            cancellationToken.ThrowIfCancellationRequested();
            access.SetActive(planId);
            return new OperationResult(OperationOutcome.Succeeded, "Set power plan", planId.ToString(), "Plan selected.");
        }
        catch (Exception ex) when (NativeErrors.IsExpected(ex)) { return NativeErrors.Result("Set power plan", planId.ToString(), ex); }
    }, cancellationToken);
}

internal sealed class NativePowerPlanAccess : IPowerPlanAccess
{
    public IReadOnlyList<PowerPlan> Enumerate()
    {
        var plans = new List<PowerPlan>();
        for (uint index = 0; index < 4096; index++)
        {
            uint size = 16;
            var status = PowerEnumerate(0, 0, 0, 16, index, out var id, ref size);
            if (status == 259) return plans;
            Check(status);
            uint nameSize = 0;
            status = PowerReadFriendlyName(0, ref id, 0, 0, null, ref nameSize);
            if (status is not (0 or 234)) Check(status);
            if (nameSize > 65536) throw new Win32Exception(13);
            var bytes = new byte[nameSize];
            Check(PowerReadFriendlyName(0, ref id, 0, 0, bytes, ref nameSize));
            plans.Add(new(id, Encoding.Unicode.GetString(bytes).TrimEnd('\0')));
        }
        throw new Win32Exception(234);
    }

    public Guid ReadActive()
    {
        var status = PowerGetActiveScheme(0, out var pointer);
        try
        {
            Check(status);
            if (pointer == 0) throw new Win32Exception(13);
            var id = Marshal.PtrToStructure<Guid>(pointer);
            return id != Guid.Empty ? id : throw new Win32Exception(13);
        }
        finally { if (pointer != 0) LocalFree(pointer); }
    }

    public void SetActive(Guid id) => Check(PowerSetActiveScheme(0, ref id));
    private static void Check(uint status) { if (status != 0) throw new Win32Exception((int)status); }

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(nint root, nint scheme, nint subgroup, uint access, uint index, out Guid buffer, ref uint size);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(nint root, ref Guid scheme, nint subgroup, nint setting, [Out] byte[]? buffer, ref uint size);
    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint root, out nint scheme);
    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(nint root, ref Guid scheme);
    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
