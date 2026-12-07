using MySqlConnector;

internal sealed class ProgramJudgeWorker(ProgramJudgeStore store, DockerProgramJudge judge, IConfiguration configuration, ILogger<ProgramJudgeWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>("Judge:Enabled")) return Task.CompletedTask;
        var parallelism = Math.Clamp(configuration.GetValue("Judge:Parallelism", 1), 1, 8);
        return Task.WhenAll(Enumerable.Range(0, parallelism).Select(_ => RunSlotAsync(stoppingToken)));
    }

    private async Task RunSlotAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            ProgramJudgeJob? job = null;
            try
            {
                job = await store.ClaimProgramAsync(stoppingToken);
                if (job is not null)
                {
                    var result = await judge.EvaluateAsync(job, stoppingToken);
                    await store.CompleteProgramAsync(job, result, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                if (job is not null)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    try { await store.CompleteProgramAsync(job, null, cleanup.Token); }
                    catch (Exception exception) { logger.LogWarning("Program job lease release will expire ({ExceptionType}).", exception.GetType().Name); }
                }
                return;
            }
            catch (MySqlException exception)
            {
                logger.LogWarning("Program judging will retry (MySQL {ErrorCode}).", exception.ErrorCode);
            }
            catch (Exception exception)
            {
                logger.LogError("Program judge infrastructure failed ({ExceptionType}).", exception.GetType().Name);
                if (job is not null)
                {
                    try { await store.CompleteProgramAsync(job, new ProgramJudgment("SystemError", 0, []), stoppingToken); }
                    catch (Exception completionError) { logger.LogWarning("Program job completion will retry after lease expiry ({ExceptionType}).", completionError.GetType().Name); }
                }
            }
        }
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken));
    }
}
