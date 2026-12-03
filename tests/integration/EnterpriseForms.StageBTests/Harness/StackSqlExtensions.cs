using System.Diagnostics;
using EnterpriseForms.SecurityTests.Harness;

namespace EnterpriseForms.StageBTests.Harness;

/// <summary>
/// Hostile BusinessDb SQL for Stage B tests, passed through the STDIN of the <c>docker compose exec -T attacker-sql psql</c>
/// process instead of a base64 argument on the command line, so the statement size is never bounded by the Windows command-line
/// limit. Semantics and error handling are identical to <see cref="ComposeStack.AttackerSql"/>.
/// </summary>
public static class StackSqlExtensions
{
    public static string AttackerSqlStdin(this ComposeStack stack, string sql, bool throwOnError = true)
    {
        var envFile = File.Exists(Path.Combine(ComposeStack.DockerDirectory, ".env")) ? ".env" : "env.example";
        var overlay = Environment.GetEnvironmentVariable("SECTEST_EXTRA_COMPOSE_FILE") is { Length: > 0 } extra ? $" -f \"{extra}\"" : string.Empty;
        var arguments = $"compose -f compose.yaml -f compose.security-test.yaml{overlay} --env-file {envFile} exec -T attacker-sql psql -v ON_ERROR_STOP=1 -qAt";
        var psi = new ProcessStartInfo("docker", arguments)
        {
            WorkingDirectory = ComposeStack.DockerDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("failed to start docker");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            process.StandardInput.Write(sql);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The process exited before reading its input; its exit code and stderr below report why.
        }

        if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"docker {arguments} timed out after 60s");
        }

        var output = stdout.GetAwaiter().GetResult();
        var error = stderr.GetAwaiter().GetResult();
        if (process.ExitCode != 0 && throwOnError)
        {
            throw new InvalidOperationException($"docker {arguments} failed ({process.ExitCode}): {error}\n{output}");
        }

        return output + (process.ExitCode != 0 ? "\n[stderr] " + error : string.Empty);
    }
}
