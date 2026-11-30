using System.Diagnostics;
using System.Text;

public sealed class DockerProgramJudge
{
    public const string Image = "gcc:14.2.0-bookworm@sha256:b99b86a28812b1e6453a231a947dc43d76fe192788a12f344a9b568bf9f5d24c";
    private const int Limit = 65_536;
    private const string Compile = """
        set -eu
        ulimit -c 0
        ulimit -f 256
        export TMPDIR=/work
        cat > /work/main.c
        timeout -k 1 8 /bin/bash -c '
            gcc -std=c17 -pedantic-errors -O0 /work/main.c -o /work/program >/dev/null 2>&1
            status=$?
            case "$status" in
                0|137|153) exit "$status";;
                *) exit 50;;
            esac
        ' || exit "$?"
        base64 -w0 /work/program
        """;

    private const string Run = """
        set -eu
        ulimit -c 0
        IFS= read -r binary
        IFS= read -r input
        printf '%s' "$binary" | base64 -d > /work/program
        printf '%s' "$input" | base64 -d > /work/input
        chmod 700 /work/program
        ulimit -f 64
        timeout -k 1 3 /bin/bash -c '
            /work/program < /work/input > /work/output 2>/dev/null
            status=$?
            case "$status" in
                0|137|153) exit "$status";;
                *) exit 70;;
            esac
        ' || exit "$?"
        cat /work/output
        """;

    public async Task<bool> CanRunAsync(CancellationToken ct)
    {
        try
        {
            var result = await ExecuteDockerAsync(["image", "inspect", "--format", "{{.Id}}", Image],
                null, 128, TimeSpan.FromSeconds(5), ct);
            return result.ExitCode == 0;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    public async Task<ProgramJudgment> EvaluateAsync(ProgramJudgeJob job, CancellationToken ct)
    {
        var tests = job.Definition.TestCases!;
        var compile = await RunContainerAsync(Compile, job.Source, 384_000, ct);
        if (compile.ExitCode != 0 || compile.Truncated || string.IsNullOrEmpty(compile.Output))
        {
            var failure = compile.ExitCode == 50 ? "CompileError"
                : compile.ExitCode is 124 or 137 ? compile.Failure
                : compile.ExitCode == 153 || compile.Truncated ? "OutputLimit" : "SystemError";
            return new ProgramJudgment(failure, 0, Enumerable.Range(1, tests.Count).Select(i => new ProgramCaseResult(i, failure, 0)).ToArray());
        }

        var cases = new List<ProgramCaseResult>(tests.Count);
        for (var index = 0; index < tests.Count; index++)
        {
            var input = Convert.ToBase64String(Encoding.UTF8.GetBytes(tests[index].Input));
            var run = await RunContainerAsync(Run, compile.Output + "\n" + input + "\n", Limit, ct);
            var status = run.Truncated || run.ExitCode == 153 ? "OutputLimit"
                : run.ExitCode != 0 ? run.Failure
                : NormalizeOutput(run.Output) == NormalizeOutput(tests[index].ExpectedOutput) ? "Accepted" : "WrongAnswer";
            if (status == "SystemError") return new ProgramJudgment(status, 0, []);
            var points = status == "Accepted" ? job.Points / tests.Count + (index < job.Points % tests.Count ? 1 : 0) : 0;
            cases.Add(new ProgramCaseResult(index + 1, status, points));
        }
        var passed = cases.Count(item => item.Status == "Accepted");
        var overall = passed == tests.Count ? "Accepted" : passed != 0 ? "Partial" : cases[0].Status;
        return new ProgramJudgment(overall, cases.Sum(item => item.Points), cases);
    }

    private static string NormalizeOutput(string output) =>
        string.Join('\n', output.Replace("\r\n", "\n").TrimEnd('\r', '\n').Split('\n').Select(line => line.TrimEnd(' ', '\t')));

    private static async Task<ContainerResult> RunContainerAsync(string script, string input, int outputLimit, CancellationToken ct)
    {
        var name = "cexam-judge-" + Guid.NewGuid().ToString("N");
        string[] args =
        [
            "run", "--name", name, "--label", "org.cexam.judge=true", "--pull", "never", "--interactive",
            "--network", "none", "--read-only", "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
            "--user", "65534:65534", "--pids-limit", "24", "--cpus", "0.5", "--memory", "128m",
            "--memory-swap", "128m", "--tmpfs", "/work:rw,exec,nosuid,nodev,size=24m,mode=1777",
            "--log-driver", "none", "--init", "--workdir", "/work", Image, "/bin/bash", "-c", script.Replace("\r\n", "\n", StringComparison.Ordinal)
        ];
        try
        {
            var result = await ExecuteDockerAsync(args, input, outputLimit, TimeSpan.FromSeconds(20), ct);
            var failure = result.ExitCode switch
            {
                124 => "TimeLimit",
                137 => "TimeLimit",
                70 => "RuntimeError",
                _ => "SystemError"
            };
            if (result.ExitCode == 137)
            {
                var inspection = await ExecuteDockerAsync(["inspect", "--format", "{{.State.OOMKilled}}", name], null, 128,
                    TimeSpan.FromSeconds(4), ct);
                if (inspection.ExitCode == 0 && inspection.Output.Trim() == "true") failure = "MemoryLimit";
            }
            return result with { Failure = failure };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ContainerResult(125, "", false, "SystemError");
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await ExecuteDockerAsync(["rm", "-f", name], null, 128, TimeSpan.FromSeconds(4), cleanup.Token); }
            catch (OperationCanceledException) { }
        }
    }

    private static async Task<ContainerResult> ExecuteDockerAsync(IEnumerable<string> args, string? input, int outputLimit,
        TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var token = limit.Token;
        var settings = new ProcessStartInfo("docker")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = input is null ? null : new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in args) settings.ArgumentList.Add(arg);
        using var process = Process.Start(settings) ?? throw new InvalidOperationException("Docker CLI could not start.");
        try
        {
            var output = ReadBoundedAsync(process.StandardOutput, outputLimit, token);
            var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            if (input is not null)
            {
                try { await process.StandardInput.WriteAsync(input.AsMemory(), token); }
                catch (IOException) { }
                finally { try { process.StandardInput.Close(); } catch (IOException) { } }
            }
            await Task.WhenAll(output, errors, process.WaitForExitAsync(token));
            var (saved, truncated) = await output;
            return new ContainerResult(process.ExitCode, saved, truncated, "SystemError");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
        }
    }

    private static async Task<(string Output, bool Truncated)> ReadBoundedAsync(StreamReader reader, int limit, CancellationToken ct)
    {
        var buffer = new char[4096];
        var output = new StringBuilder();
        var truncated = false;
        int size;
        while ((size = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
        {
            var keep = Math.Min(size, limit - output.Length);
            output.Append(buffer, 0, keep);
            truncated |= size > keep;
        }
        return (output.ToString(), truncated);
    }

    private sealed record ContainerResult(int ExitCode, string Output, bool Truncated, string Failure);
}
