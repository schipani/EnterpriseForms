using AuthorizationAuthority.Application.Common.Ports;

namespace AuthorizationAuthority.Infrastructure.Faults;

public sealed class FaultInjectionOptions
{
    public const string SectionName = "FaultInjection";

    /// <summary>Only honoured in the Testing environment. Production/Staging always use <see cref="NoOpFaultInjector"/>.</summary>
    public bool Enabled { get; set; }
}

/// <summary>
/// The gate of the operator fault-injection routes: honoured only when the Testing-only crash injector is composed and the Authority host
/// runs in the Testing environment (Development, Staging and Production refuse), and only for a fault name of <see cref="AuthorizationAuthority.Contracts.V1.FaultNames.Accepted"/>.
/// </summary>
public static class FaultInjectionGate
{
    public static bool Enabled(bool injectorComposed, string environmentName) => injectorComposed && string.Equals(environmentName, "Testing", StringComparison.Ordinal);

    public static bool Accepts(string? faultName) => faultName is not null && AuthorizationAuthority.Contracts.V1.FaultNames.Accepted.Contains(faultName);
}

public sealed class NoOpFaultInjector : IFaultInjector
{
    public void CrashIfArmed(string faultName)
    {
    }
}

/// <summary>Testing only: one-shot process termination at the armed crash point (SEC-P09, CONS-25). The container restarts; recovery is reconciled by the processors.</summary>
public sealed class ProcessCrashFaultInjector : IFaultInjector
{
    private static readonly TimeSpan MaximumPause = TimeSpan.FromSeconds(60);
    private readonly object gate = new();
    private string armed = string.Empty;
    private TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int paused;

    public string Armed => armed;

    /// <summary>Operations currently held at a pause point.</summary>
    public int Paused => Volatile.Read(ref paused);

    /// <summary>Arms a fault; arming anything else (including None) releases every operation held at a pause point.</summary>
    public void Arm(string faultName)
    {
        lock (gate)
        {
            armed = faultName ?? string.Empty;
            release.TrySetResult();
            release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    public async Task PauseIfArmedAsync(string faultName, CancellationToken cancellationToken)
    {
        Task wait;
        lock (gate)
        {
            if (armed.Length == 0 || !string.Equals(armed, faultName, StringComparison.Ordinal))
            {
                return;
            }

            wait = release.Task;
        }

        Interlocked.Increment(ref paused);
        try
        {
            await wait.WaitAsync(MaximumPause, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Bounded: a forgotten pause point never holds an operation forever.
        }
        finally
        {
            Interlocked.Decrement(ref paused);
        }
    }

    public bool IsArmed(string faultName) => armed.Length > 0 && string.Equals(armed, faultName, StringComparison.Ordinal);

    public void CrashIfArmed(string faultName)
    {
        if (!IsArmed(faultName))
        {
            return;
        }

        armed = string.Empty;
        Console.Error.WriteLine($"FAULT-INJECTION: terminating process at '{faultName}' (Testing environment)");
        Console.Error.Flush();
        Environment.FailFast($"fault injection {faultName}");
    }
}
