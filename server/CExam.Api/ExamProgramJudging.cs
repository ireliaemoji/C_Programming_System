using MySqlConnector;

public sealed partial class ExamStore
{
    public async Task<ProgramJudgeJob?> ClaimProgramAsync(CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var candidate = new MySqlCommand("""
            SELECT a.attempt_id, a.question_id, a.answer_text, eq.points, eq.definition
            FROM exam_attempts t
            JOIN exam_answers a ON a.attempt_id=t.id
            JOIN exam_questions eq ON eq.exam_id=t.exam_id AND eq.question_id=a.question_id
            WHERE t.status='Submitted' AND a.judge_status='Pending'
              AND (a.judge_lease_until IS NULL OR a.judge_lease_until<=UTC_TIMESTAMP(6))
            ORDER BY a.attempt_id, a.question_id LIMIT 1
            """, connection);
        var lease = Guid.NewGuid().ToString("N");
        ProgramJudgeJob job;
        await using (var reader = await candidate.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return null;
            job = new ProgramJudgeJob(reader.GetInt64(0), reader.GetInt64(1), lease, reader.GetString(2),
                reader.GetInt32(3), ReadJson<QuestionDefinition>(reader, 4)!);
        }
        using var claim = new MySqlCommand("""
            UPDATE exam_answers SET judge_lease=@lease, judge_lease_until=UTC_TIMESTAMP(6)+INTERVAL 10 MINUTE
            WHERE attempt_id=@attempt AND question_id=@question AND judge_status='Pending'
              AND (judge_lease_until IS NULL OR judge_lease_until<=UTC_TIMESTAMP(6))
            """, connection);
        AddJobKey(claim, job);
        return await claim.ExecuteNonQueryAsync(ct) == 1 ? job : null;
    }

    public async Task CompleteProgramAsync(ProgramJudgeJob job, ProgramJudgment? result, CancellationToken ct)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        using var lockExam = new MySqlCommand("""
            SELECT e.id FROM exam_attempts t JOIN exams e ON e.id=t.exam_id
            WHERE t.id=@attempt AND t.status='Submitted' FOR UPDATE
            """, connection, transaction);
        lockExam.Parameters.AddWithValue("@attempt", job.AttemptId);
        if (await lockExam.ExecuteScalarAsync(ct) is null) return;

        var statement = result is null
            ? "UPDATE exam_answers SET judge_lease=NULL, judge_lease_until=NULL"
            : """
              UPDATE exam_answers SET judge_status=@status, judge_results=@results, points=@points,
                is_correct=@correct, judge_lease=NULL, judge_lease_until=NULL
              """;
        using var complete = new MySqlCommand(statement + """

             WHERE attempt_id=@attempt AND question_id=@question AND judge_lease=@lease AND judge_status='Pending'
             """, connection, transaction);
        AddJobKey(complete, job);
        if (result is not null)
        {
            complete.Parameters.AddWithValue("@status", result.Status);
            complete.Parameters.AddWithValue("@results", ExamQuestionTypes.Serialize(result.Cases));
            complete.Parameters.AddWithValue("@points", result.Points);
            complete.Parameters.AddWithValue("@correct", result.Status == "Accepted");
        }
        if (await complete.ExecuteNonQueryAsync(ct) == 1 && result is not null)
            await RefreshAttemptScoreAsync(connection, transaction, job.AttemptId, ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task RefreshAttemptScoreAsync(MySqlConnection connection, MySqlTransaction transaction, long attemptId, CancellationToken ct)
    {
        using var updateAttempt = new MySqlCommand("""
            UPDATE exam_attempts t SET total_score=(
                SELECT COALESCE(SUM(COALESCE(g.points, a.points, 0)),0)
                FROM exam_questions eq
                LEFT JOIN exam_answers a ON a.attempt_id=@attempt AND a.question_id=eq.question_id
                LEFT JOIN exam_grade_overrides g ON g.attempt_id=@attempt AND g.question_id=eq.question_id
                WHERE eq.exam_id=t.exam_id
            ) WHERE t.id=@attempt
            """, connection, transaction);
        updateAttempt.Parameters.AddWithValue("@attempt", attemptId);
        await updateAttempt.ExecuteNonQueryAsync(ct);
    }

    private static void AddJobKey(MySqlCommand command, ProgramJudgeJob job)
    {
        command.Parameters.AddWithValue("@attempt", job.AttemptId);
        command.Parameters.AddWithValue("@question", job.QuestionId);
        command.Parameters.AddWithValue("@lease", job.Lease);
    }

    private static string? NullableText(MySqlDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
    private static T? ReadJson<T>(MySqlDataReader reader, int column) => ExamQuestionTypes.Deserialize<T>(NullableText(reader, column));
}

public sealed class ProgramJudgeWorker(ExamStore store, DockerProgramJudge judge, IConfiguration configuration, ILogger<ProgramJudgeWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>("Judge:Enabled")) return;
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
