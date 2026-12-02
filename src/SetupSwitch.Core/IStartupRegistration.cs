namespace SetupSwitch.Core;

public sealed record StartupRegistrationState(bool CanEnable, bool IsRegistered, bool MatchesExecutable, string Detail);

public interface IStartupRegistration
{
    Task<StartupRegistrationState> ReadAsync(CancellationToken cancellationToken);
    Task<OperationResult> SetEnabledAsync(bool enabled, CancellationToken cancellationToken);
}
