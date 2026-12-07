using MySqlConnector;

internal sealed class ProgramJudgeStore(string connectionString, ExamDatabase database)
{
    public async Task<ProgramJudgeJob?> ClaimProgramAsync(CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var candidate = new MySqlCommand("""
            SELECT a.attempt_id, a.question_id, a.answer_text, eq.points, eq.definition
            FROM exam_attempts t
            JOIN exams e ON e.id=t.exam_id AND e.voided_at IS NULL
            JOIN exam_answers a ON a.attempt_id=t.id
            JOIN exam_questions eq ON eq.exam_id=t.exam_id AND eq.question_id=a.question_id
            WHERE t.status='Submitted' AND a.judge_status='Pending'
              AND NOT EXISTS (SELECT 1 FROM account_deletion_requests r WHERE r.user_id=t.user_id AND r.status IN ('Queued','Processing','Failed'))
              AND (a.judge_lease_until IS NULL OR a.judge_lease_until<=UTC_TIMESTAMP(6))
            ORDER BY a.attempt_id, a.question_id LIMIT 1
            """, connection);
        var lease = Guid.NewGuid().ToString("N");
        ProgramJudgeJob job;
        await using (var reader = await candidate.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return null;
            job = new ProgramJudgeJob(reader.GetInt64(0), reader.GetInt64(1), lease, reader.GetString(2),
                reader.GetInt32(3), ExamDbValues.ReadJson<QuestionDefinition>(reader, 4)!);
        }
        using var claim = new MySqlCommand("""
            UPDATE exam_answers a JOIN exam_attempts t ON t.id=a.attempt_id
            SET a.judge_lease=@lease, a.judge_lease_until=UTC_TIMESTAMP(6)+INTERVAL 10 MINUTE
            WHERE a.attempt_id=@attempt AND a.question_id=@question AND a.judge_status='Pending'
              AND (a.judge_lease_until IS NULL OR a.judge_lease_until<=UTC_TIMESTAMP(6))
              AND NOT EXISTS (SELECT 1 FROM account_deletion_requests r WHERE r.user_id=t.user_id AND r.status IN ('Queued','Processing','Failed'))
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
            WHERE t.id=@attempt AND t.status='Submitted' AND e.voided_at IS NULL FOR UPDATE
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
            await AttemptScore.RefreshAsync(connection, transaction, job.AttemptId, ct);
        await transaction.CommitAsync(ct);
    }

    private static void AddJobKey(MySqlCommand command, ProgramJudgeJob job)
    {
        command.Parameters.AddWithValue("@attempt", job.AttemptId);
        command.Parameters.AddWithValue("@question", job.QuestionId);
        command.Parameters.AddWithValue("@lease", job.Lease);
    }
}
