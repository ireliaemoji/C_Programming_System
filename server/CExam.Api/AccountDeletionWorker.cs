using System.Text.Json;
using MySqlConnector;

internal sealed class AccountDeletionWorker(AccountDeletion deletion, ILogger<AccountDeletionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try
            {
                while (await deletion.FindWorkAsync(stoppingToken) is { } requestId)
                {
                    try { await deletion.ProcessAsync(requestId, stoppingToken); }
                    catch (MySqlException e) when (e.IsTransient) { throw; }
                    catch (Exception e) when (e is MySqlException or IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
                    {
                        logger.LogWarning("Account deletion request {RequestId} failed ({Type}).", requestId, e.GetType().Name);
                        await deletion.MarkFailedAsync(requestId, stoppingToken);
                    }
                }
            }
            catch (MySqlException e)
            {
                logger.LogWarning("Account deletion worker will retry (MySQL {Code}).", e.ErrorCode);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
