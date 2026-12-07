using MySqlConnector;

internal sealed class ExamAttempts(string connectionString, ExamDatabase database)
{
    public async Task<bool> CloseUntimedExamAsync(long teacherId, long examId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("""
            UPDATE exams SET end_at=UTC_TIMESTAMP()
            WHERE id=@exam AND responsible_teacher_id=@teacher AND end_at IS NULL AND voided_at IS NULL
              AND (start_at IS NULL OR start_at <= UTC_TIMESTAMP())
            """, connection);
        command.Parameters.AddWithValue("@exam", examId);
        command.Parameters.AddWithValue("@teacher", teacherId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0) return false;
        await ExamSettlement.FinalizeAsync(connection, dueOnly: true, cancellationToken, examId: examId);
        return true;
    }

    public async Task<IReadOnlyList<TeacherAttemptRecord>> GetTeacherAttemptsAsync(long teacherId, long examId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<TeacherAttemptRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand($"""
            SELECT t.id, t.exam_id, u.username, t.status, COALESCE(t.published_score_override,t.total_score), t.submitted_at, COUNT(DISTINCT CASE WHEN ans.selected_option>0 OR ans.answer_text IS NOT NULL THEN ans.question_id END), COUNT(DISTINCT eq.question_id),
            t.status='Submitted' AND t.invalid_reason IS NULL AND ea.access_revoked_at IS NULL
                AND (t.total_score IS NULL OR EXISTS ({AttemptScore.PendingGrading})),
            t.invalid_reason, ea.access_revoked_at IS NOT NULL
            FROM exam_attempts t JOIN exams e ON e.id=t.exam_id JOIN app_users u ON u.id=t.user_id
            JOIN exam_questions eq ON eq.exam_id=t.exam_id
            LEFT JOIN exam_answers ans ON ans.attempt_id=t.id AND ans.question_id=eq.question_id
            LEFT JOIN exam_assignments ea ON ea.exam_id=t.exam_id AND ea.user_id=t.user_id
            WHERE e.id=@exam AND e.responsible_teacher_id=@teacher
            GROUP BY t.id, t.exam_id, u.username, t.status, t.total_score, t.published_score_override, t.submitted_at, t.invalid_reason, ea.access_revoked_at
            ORDER BY t.submitted_at IS NULL, t.submitted_at DESC, t.id DESC
            """, connection);
        command.Parameters.AddWithValue("@exam", examId);
        command.Parameters.AddWithValue("@teacher", teacherId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new TeacherAttemptRecord(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetDateTime(5),
                reader.GetInt32(6), reader.GetInt32(7), reader.GetBoolean(8), ExamDbValues.NullableText(reader, 9), reader.GetBoolean(10)));
        }
        return result;
    }

    public async Task<AttemptRecord?> StartAttemptAsync(long userId, long examId, string sessionHash, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await ExamSettlement.FinalizeAsync(connection, dueOnly: true, cancellationToken, userId: userId, examId: examId);
        await using var create = new MySqlCommand("""
            INSERT INTO exam_attempts(exam_id, user_id, write_session_hash)
            SELECT e.id, ea.user_id, @session FROM exams e JOIN exam_assignments ea ON ea.exam_id=e.id AND ea.user_id=@user
            WHERE e.id=@exam AND e.is_published=TRUE AND e.voided_at IS NULL AND ea.access_revoked_at IS NULL
              AND (e.start_at IS NULL OR UTC_TIMESTAMP(6) >= e.start_at) AND (e.end_at IS NULL OR UTC_TIMESTAMP(6) < e.end_at)
            ON DUPLICATE KEY UPDATE write_session_hash=IF(exam_attempts.status='InProgress', @session, exam_attempts.write_session_hash)
            """, connection);
        create.Parameters.AddWithValue("@exam", examId);
        create.Parameters.AddWithValue("@user", userId);
        create.Parameters.AddWithValue("@session", sessionHash);
        await create.ExecuteNonQueryAsync(cancellationToken);
        return await ReadAttemptAsync(connection, userId, sessionHash, cancellationToken, examId: examId);
    }

    public async Task<AttemptRecord?> GetAttemptAsync(long userId, long attemptId, string sessionHash, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await ExamSettlement.FinalizeAsync(connection, dueOnly: true, cancellationToken, userId, attemptId);
        return await ReadAttemptAsync(connection, userId, sessionHash, cancellationToken, attemptId: attemptId);
    }

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static async Task<AttemptRecord?> ReadAttemptAsync(MySqlConnection connection, long userId, string sessionHash,
        CancellationToken cancellationToken, long? attemptId = null, long? examId = null)
    {
        await using var read = new MySqlCommand("""
            SELECT a.id, a.exam_id, IF(e.voided_at IS NULL,a.status,'Voided'),
                   IF(e.voided_at IS NULL AND e.grades_published AND a.invalid_reason IS NULL, COALESCE(a.published_score_override,a.total_score), NULL),
                   e.end_at, UTC_TIMESTAMP(6),
                   e.voided_at IS NULL AND a.status='InProgress' AND COALESCE(a.write_session_hash=@session,FALSE)
                   AND (e.end_at IS NULL OR UTC_TIMESTAMP(6)<e.end_at)
            FROM exam_attempts a JOIN exams e ON e.id=a.exam_id
            LEFT JOIN exam_assignments ea ON ea.exam_id=a.exam_id AND ea.user_id=a.user_id
            WHERE a.user_id=@user AND e.is_published=TRUE AND ea.access_revoked_at IS NULL
              AND (@exam IS NULL OR e.voided_at IS NULL)
              AND (@attempt IS NULL OR a.id=@attempt) AND (@exam IS NULL OR a.exam_id=@exam)
            """, connection);
        read.Parameters.AddWithValue("@attempt", (object?)attemptId ?? DBNull.Value);
        read.Parameters.AddWithValue("@exam", (object?)examId ?? DBNull.Value);
        read.Parameters.AddWithValue("@user", userId);
        read.Parameters.AddWithValue("@session", sessionHash);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new AttemptRecord(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetInt32(3),
            reader.IsDBNull(4) ? null : AsUtc(reader.GetDateTime(4)),
            AsUtc(reader.GetDateTime(5)), reader.GetBoolean(6));
    }

    public async Task<IReadOnlyList<AttemptQuestionRecord>?> GetAttemptQuestionsAsync(long userId, long attemptId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<AttemptQuestionRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT eq.question_id, eq.stem, eq.option_a, eq.option_b, eq.option_c, eq.option_d, a.selected_option, COALESCE(a.revision,0), eq.question_type, a.answer_text FROM exam_attempts t JOIN exams e ON e.id=t.exam_id LEFT JOIN exam_assignments ea ON ea.exam_id=t.exam_id AND ea.user_id=t.user_id JOIN exam_questions eq ON eq.exam_id=t.exam_id LEFT JOIN exam_answers a ON a.attempt_id=t.id AND a.question_id=eq.question_id WHERE t.id=@attempt AND t.user_id=@user AND t.status='InProgress' AND e.voided_at IS NULL AND ea.access_revoked_at IS NULL AND (e.end_at IS NULL OR UTC_TIMESTAMP() < e.end_at) ORDER BY eq.sort_order", connection);
        command.Parameters.AddWithValue("@attempt", attemptId);
        command.Parameters.AddWithValue("@user", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new AttemptQuestionRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.GetInt64(7), reader.GetString(8), ExamDbValues.NullableText(reader, 9)));
        return result.Count == 0 ? null : result;
    }

    public async Task<ExamAnswerSave> SaveExamAnswerAsync(long userId, long attemptId, string sessionHash, ExamAnswerRequest request, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var lookup = new MySqlCommand("""
            SELECT eq.correct_option, eq.points, e.start_at, e.end_at, a.selected_option, COALESCE(a.revision,0), eq.question_type, eq.definition, a.answer_text, t.write_session_hash
            FROM exam_attempts t
            JOIN exams e ON e.id=t.exam_id
            LEFT JOIN exam_assignments ea ON ea.exam_id=t.exam_id AND ea.user_id=t.user_id
            JOIN exam_questions eq ON eq.exam_id=t.exam_id AND eq.question_id=@question
            LEFT JOIN exam_answers a ON a.attempt_id=t.id AND a.question_id=eq.question_id
            WHERE t.id=@attempt AND t.user_id=@user AND t.status='InProgress' AND e.voided_at IS NULL AND ea.access_revoked_at IS NULL
              AND EXISTS (SELECT 1 FROM app_users u WHERE u.id=t.user_id AND u.disabled_at IS NULL)
            FOR UPDATE
            """, connection, transaction);
        lookup.Parameters.AddWithValue("@question", request.QuestionId);
        lookup.Parameters.AddWithValue("@attempt", attemptId);
        lookup.Parameters.AddWithValue("@user", userId);
        await using var reader = await lookup.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return ExamAnswerSave.Unavailable;
        var correctOption = reader.GetInt32(0);
        var maximum = reader.GetInt32(1);
        DateTime? start = reader.IsDBNull(2) ? null : reader.GetDateTime(2);
        DateTime? end = reader.IsDBNull(3) ? null : reader.GetDateTime(3);
        var previousOption = reader.IsDBNull(4) ? 0 : reader.GetInt32(4);
        var previousRevision = reader.GetInt64(5);
        var type = reader.GetString(6);
        var definition = ExamDbValues.ReadJson<QuestionDefinition>(reader, 7);
        var previousText = ExamDbValues.NullableText(reader, 8);
        var activeSession = ExamDbValues.NullableText(reader, 9);
        await reader.DisposeAsync();

        // A request may have waited for the row lock across the deadline.
        await using var clock = new MySqlCommand("SELECT UTC_TIMESTAMP(6)", connection, transaction);
        var now = (DateTime)(await clock.ExecuteScalarAsync(cancellationToken))!;
        if (now < start || now >= end) return ExamAnswerSave.Unavailable;
        if (sessionHash != activeSession) return ExamAnswerSave.SessionChanged;
        var answerText = string.IsNullOrWhiteSpace(request.AnswerText) ? null : request.AnswerText;
        if (type == ExamQuestionTypes.SingleChoice ? request.SelectedOption is < 1 or > 4 || answerText is not null
            : request.SelectedOption != 0 || (type == ExamQuestionTypes.FillBlank && answerText?.Length > ExamQuestionTypes.MaxBlankCharacters))
            return ExamAnswerSave.Invalid;
        var correct = type == ExamQuestionTypes.SingleChoice ? correctOption == request.SelectedOption
            : type == ExamQuestionTypes.FillBlank && answerText is not null && ExamQuestionTypes.MatchesBlank(definition!, answerText);
        var points = correct ? maximum : 0;
        if (request.Revision is not long revision || revision <= 0) return ExamAnswerSave.Invalid;
        if (revision == previousRevision && request.SelectedOption == previousOption && answerText == previousText) return ExamAnswerSave.Saved;
        if (revision <= previousRevision) return ExamAnswerSave.Stale;

        await using var save = new MySqlCommand("""
            INSERT INTO exam_answers(attempt_id, question_id, selected_option, is_correct, points, revision, answer_text, judge_status)
            VALUES (@attempt,@question,@selected,@correct,@points,@revision,@text,@judge)
            ON DUPLICATE KEY UPDATE selected_option=@selected, is_correct=@correct, points=@points, revision=@revision,
                answer_text=@text, judge_status=@judge
            """, connection, transaction);
        save.Parameters.AddWithValue("@attempt", attemptId);
        save.Parameters.AddWithValue("@question", request.QuestionId);
        save.Parameters.AddWithValue("@selected", request.SelectedOption);
        save.Parameters.AddWithValue("@correct", correct);
        save.Parameters.AddWithValue("@points", points);
        save.Parameters.AddWithValue("@revision", revision);
        save.Parameters.AddWithValue("@text", answerText);
        save.Parameters.AddWithValue("@judge", type == ExamQuestionTypes.Program && answerText is not null
            ? definition?.ScoringMode == ExamQuestionTypes.Manual ? "AwaitingManual" : "Pending"
            : null);
        await save.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ExamAnswerSave.Saved;
    }

    public async Task<(AttemptResult? Result, bool SessionChanged)> SubmitAttemptAsync(long userId, long attemptId, string sessionHash, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await ExamSettlement.FinalizeAsync(connection, dueOnly: false, cancellationToken, userId, attemptId, sessionHash: sessionHash);
        var attempt = await ReadAttemptAsync(connection, userId, sessionHash, cancellationToken, attemptId: attemptId);
        return attempt?.Status == "Submitted"
            ? (new AttemptResult(attempt.Id, attempt.ExamId), false)
            : (null, attempt is { Status: "InProgress", CanWrite: false });
    }
}
