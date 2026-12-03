using MySqlConnector;

internal sealed class ExamEventRetention(ExamGovernance governance, IConfiguration configuration, ILogger<ExamEventRetention> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var days = Math.Max(1, configuration.GetValue("Exams:EventRetentionDays", 90));
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                await using var connection = await governance.OpenAsync(stoppingToken);
                using var command = new MySqlCommand("""
                    DELETE ev FROM exam_attempt_events ev
                    JOIN exam_attempts t ON t.id=ev.attempt_id JOIN exams e ON e.id=t.exam_id
                    WHERE e.end_at <= UTC_TIMESTAMP(6) - INTERVAL @days DAY AND NOT e.event_retention_hold
                      AND NOT EXISTS (SELECT 1 FROM exam_result_changes c WHERE c.exam_id=e.id AND c.status='Pending')
                    """, connection);
                command.Parameters.AddWithValue("@days", days);
                await command.ExecuteNonQueryAsync(stoppingToken);
            }
            catch (MySqlException error)
            {
                logger.LogWarning("Exam event retention will retry (MySQL {ErrorCode}).", error.ErrorCode);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
