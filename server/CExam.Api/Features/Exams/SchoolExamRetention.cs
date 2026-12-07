using MySqlConnector;

internal sealed class SchoolExamRetention(ExamGovernance governance, IConfiguration configuration,
    ILogger<SchoolExamRetention> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var schools = configuration.GetSection("SchoolRetention:SchoolIds").Get<long[]>() ?? [];
        if (schools.Length == 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            foreach (var school in schools.Where(id => id > 0).Distinct())
            {
                try
                {
                    await using var connection = await governance.OpenAsync(stoppingToken);
                    while (await CleanNextAsync(connection, school, stoppingToken)) { }
                }
                catch (MySqlException error)
                {
                    logger.LogWarning("School exam retention will retry (MySQL {ErrorCode}).", error.ErrorCode);
                }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private static async Task<bool> CleanNextAsync(MySqlConnection connection, long school, CancellationToken ct)
    {
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        using var select = new MySqlCommand("""
            SELECT e.id,e.grades_published_at<=UTC_TIMESTAMP(6)-INTERVAL 1 YEAR
            FROM exams e
            WHERE e.school_id=@school AND e.grades_published AND e.results_expired_at IS NULL AND
                (e.grades_published_at<=UTC_TIMESTAMP(6)-INTERVAL 1 YEAR OR
                 (e.answers_expired_at IS NULL AND e.grades_published_at<=UTC_TIMESTAMP(6)-INTERVAL 90 DAY))
              AND NOT EXISTS (SELECT 1 FROM exam_result_changes c WHERE c.exam_id=e.id AND c.status='Pending')
            ORDER BY e.id LIMIT 1 FOR UPDATE OF e SKIP LOCKED
            """, connection, tx);
        select.Parameters.AddWithValue("@school", school);
        long examId;
        bool expireResults;
        await using (var row = await select.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return false;
            examId = row.GetInt64(0);
            expireResults = row.GetBoolean(1);
        }

        using var purge = new MySqlCommand("""
            DELETE h FROM exam_grade_history h JOIN exam_attempts t ON t.id=h.attempt_id WHERE t.exam_id=@exam;
            DELETE g FROM exam_grade_overrides g JOIN exam_attempts t ON t.id=g.attempt_id WHERE t.exam_id=@exam;
            DELETE a FROM exam_answers a JOIN exam_attempts t ON t.id=a.attempt_id WHERE t.exam_id=@exam;
            UPDATE exams SET answers_expired_at=COALESCE(answers_expired_at,UTC_TIMESTAMP(6)) WHERE id=@exam;
            """ + (expireResults ? """
            INSERT INTO grade_export_notices(export_id,user_id,action,event_id,created_at)
            SELECT r.export_id,r.user_id,'Expire',@exam,UTC_TIMESTAMP(6)
            FROM grade_exports e JOIN grade_export_recipients r ON r.export_id=e.id
            WHERE e.exam_id=@exam AND EXISTS (SELECT 1 FROM grade_export_students s WHERE s.export_id=e.id)
            ON DUPLICATE KEY UPDATE read_at=grade_export_notices.read_at;
            DELETE s FROM grade_export_students s JOIN grade_exports e ON e.id=s.export_id WHERE e.exam_id=@exam;
            DELETE FROM exam_result_changes WHERE exam_id=@exam AND attempt_id IS NOT NULL;
            DELETE h FROM exam_attempt_validity_history h JOIN exam_attempts t ON t.id=h.attempt_id WHERE t.exam_id=@exam;
            DELETE ev FROM exam_attempt_events ev JOIN exam_attempts t ON t.id=ev.attempt_id WHERE t.exam_id=@exam;
            DELETE FROM exam_attempts WHERE exam_id=@exam;
            DELETE FROM exam_assignments WHERE exam_id=@exam;
            UPDATE exams SET results_expired_at=UTC_TIMESTAMP(6) WHERE id=@exam;
            """ : ""), connection, tx);
        purge.Parameters.AddWithValue("@exam", examId);
        await purge.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
