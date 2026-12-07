using MySqlConnector;

internal sealed class ProgramJudgeStore(string connectionString, ExamDatabase database)
{
    internal async Task<IResult> RejudgeAsync(long teacher, long attempt, long question, string reason, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        using var exam = new MySqlCommand("""
            SELECT e.grades_published OR e.voided_at IS NOT NULL OR t.invalid_reason IS NOT NULL
              OR s.access_revoked_at IS NOT NULL OR t.status<>'Submitted'
              OR EXISTS (SELECT 1 FROM account_deletion_requests r WHERE r.user_id=t.user_id AND r.status IN ('Queued','Processing','Failed'))
            FROM exams e JOIN exam_attempts t ON t.exam_id=e.id
            JOIN exam_assignments s ON s.exam_id=e.id AND s.user_id=t.user_id
            WHERE e.responsible_teacher_id=@teacher AND t.id=@attempt
            FOR UPDATE
            """, connection, transaction);
        exam.Parameters.AddWithValue("@teacher", teacher);
        exam.Parameters.AddWithValue("@attempt", attempt);
        var restricted = await exam.ExecuteScalarAsync(ct);
        if (restricted is null) return Results.NotFound();
        if (Convert.ToBoolean(restricted)) return Results.Conflict(new { message = "只能重判成绩开放前的有效已交答卷。" });
        using var audit = new MySqlCommand("""
            INSERT INTO exam_program_rejudges(attempt_id,question_id,teacher_id,reason,previous_status,previous_points,previous_results,queued_at)
            SELECT a.attempt_id,a.question_id,@teacher,@reason,a.judge_status,a.points,a.judge_results,UTC_TIMESTAMP(6)
            FROM exam_answers a JOIN exam_attempts t ON t.id=a.attempt_id
            JOIN exam_questions q ON q.exam_id=t.exam_id AND q.question_id=a.question_id
            WHERE a.attempt_id=@attempt AND a.question_id=@question AND q.question_type='Program'
              AND a.answer_text IS NOT NULL AND a.judge_status NOT IN ('Pending','AwaitingManual')
              AND NOT EXISTS (SELECT 1 FROM exam_grade_overrides g WHERE g.attempt_id=a.attempt_id AND g.question_id=a.question_id)
            """, connection, transaction);
        audit.Parameters.AddWithValue("@teacher", teacher);
        audit.Parameters.AddWithValue("@reason", reason);
        audit.Parameters.AddWithValue("@attempt", attempt);
        audit.Parameters.AddWithValue("@question", question);
        if (await audit.ExecuteNonQueryAsync(ct) != 1)
            return Results.Conflict(new { message = "只可重判已有自动评测结果且尚未人工评分的程序答案。" });
        using var queue = new MySqlCommand("""
            UPDATE exam_answers SET judge_status='Pending', judge_results=NULL, points=0, is_correct=FALSE,
                judge_lease=NULL, judge_lease_until=NULL
            WHERE attempt_id=@attempt AND question_id=@question
            """, connection, transaction);
        queue.Parameters.AddWithValue("@attempt", attempt);
        queue.Parameters.AddWithValue("@question", question);
        await queue.ExecuteNonQueryAsync(ct);
        await AttemptScore.RefreshAsync(connection, transaction, attempt, ct);
        await transaction.CommitAsync(ct);
        return Results.Accepted();
    }

    internal async Task<IResult> ReadRejudgesAsync(long teacher, long attempt, long question, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var query = new MySqlCommand("""
            SELECT r.id,r.teacher_id,r.reason,r.previous_status,r.previous_points,r.queued_at,
                   r.next_status,r.next_points,r.completed_at
            FROM exam_attempts t JOIN exams e ON e.id=t.exam_id
            JOIN exam_answers a ON a.attempt_id=t.id AND a.question_id=@question
            LEFT JOIN exam_program_rejudges r ON r.attempt_id=t.id AND r.question_id=a.question_id
            WHERE t.id=@attempt AND e.responsible_teacher_id=@teacher
            ORDER BY r.id DESC LIMIT 100
            """, connection);
        query.Parameters.AddWithValue("@teacher", teacher);
        query.Parameters.AddWithValue("@attempt", attempt);
        query.Parameters.AddWithValue("@question", question);
        await using var reader = await query.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Results.NotFound();
        var rows = new List<RejudgeAudit>();
        do
        {
            if (!reader.IsDBNull(0))
                rows.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4),
                    reader.GetDateTime(5), ExamDbValues.NullableText(reader, 6), reader.IsDBNull(7) ? null : reader.GetInt32(7),
                    reader.IsDBNull(8) ? null : reader.GetDateTime(8)));
        } while (await reader.ReadAsync(ct));
        return Results.Ok(rows);
    }

    public async Task<ProgramJudgeJob?> ClaimProgramAsync(CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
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
            FOR UPDATE OF a SKIP LOCKED
            """, connection, transaction);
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
            """, connection, transaction);
        AddJobKey(claim, job);
        var claimed = await claim.ExecuteNonQueryAsync(ct) == 1;
        await transaction.CommitAsync(ct);
        return claimed ? job : null;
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
        {
            using var audit = new MySqlCommand("""
                UPDATE exam_program_rejudges SET next_status=@status,next_points=@points,next_results=@results,completed_at=UTC_TIMESTAMP(6)
                WHERE attempt_id=@attempt AND question_id=@question AND completed_at IS NULL
                """, connection, transaction);
            audit.Parameters.AddWithValue("@attempt", job.AttemptId);
            audit.Parameters.AddWithValue("@question", job.QuestionId);
            audit.Parameters.AddWithValue("@status", result.Status);
            audit.Parameters.AddWithValue("@points", result.Points);
            audit.Parameters.AddWithValue("@results", ExamQuestionTypes.Serialize(result.Cases));
            await audit.ExecuteNonQueryAsync(ct);
            await AttemptScore.RefreshAsync(connection, transaction, job.AttemptId, ct);
        }
        await transaction.CommitAsync(ct);
    }

    private static void AddJobKey(MySqlCommand command, ProgramJudgeJob job)
    {
        command.Parameters.AddWithValue("@attempt", job.AttemptId);
        command.Parameters.AddWithValue("@question", job.QuestionId);
        command.Parameters.AddWithValue("@lease", job.Lease);
    }

    private sealed record RejudgeAudit(long Id, long TeacherId, string Reason,
        string PreviousStatus, int PreviousPoints, DateTime QueuedAt, string? NextStatus, int? NextPoints, DateTime? CompletedAt);
}
