using MySqlConnector;

internal sealed class GradeStore(string connectionString, ExamDatabase database)
{
    public async Task<GradeAnswerResult?> GradeTeacherAnswerAsync(long teacherId, long attemptId, long questionId, int points, string? feedback, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var lookup = new MySqlCommand("SELECT eq.points, a.status, e.grades_published, eq.question_type, ans.judge_status FROM exam_attempts a JOIN exams e ON e.id=a.exam_id JOIN exam_questions eq ON eq.exam_id=a.exam_id AND eq.question_id=@question LEFT JOIN exam_answers ans ON ans.attempt_id=a.id AND ans.question_id=eq.question_id WHERE a.id=@attempt AND e.created_by=@teacher FOR UPDATE", connection, transaction);
        lookup.Parameters.AddWithValue("@question", questionId);
        lookup.Parameters.AddWithValue("@attempt", attemptId);
        lookup.Parameters.AddWithValue("@teacher", teacherId);
        await using var reader = await lookup.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        var maxPoints = reader.GetInt32(0);
        var status = reader.GetString(1);
        var gradesPublished = reader.GetBoolean(2);
        var questionType = reader.GetString(3);
        var judgeStatus = ExamDbValues.NullableText(reader, 4);
        await reader.DisposeAsync();
        if (!string.Equals(status, "Submitted", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("只能批改已交卷答卷。");
        if (gradesPublished) throw new ArgumentException("成绩发布后不能继续批改。");
        if (points < 0 || points > maxPoints) throw new ArgumentException($"分值必须在 0 到 {maxPoints} 之间。");
        if (judgeStatus == "Pending") throw new ArgumentException("程序正在评测，请刷新后再批改。");
        if (feedback?.Length > ExamQuestionTypes.MaxFeedbackCharacters) throw new ArgumentException("评语不能超过 1000 字。");
        if (questionType == ExamQuestionTypes.SingleChoice && points != 0 && points != maxPoints) throw new ArgumentException("当前单选题只允许 0 分或满分。");
        await using var updateAnswer = new MySqlCommand("INSERT INTO exam_grade_overrides(attempt_id, question_id, points, feedback) VALUES (@attempt,@question,@points,@feedback) ON DUPLICATE KEY UPDATE points=@points, feedback=@feedback; INSERT INTO exam_grade_history(attempt_id,question_id,teacher_id,points,feedback) VALUES (@attempt,@question,@teacher,@points,@feedback)", connection, transaction);
        updateAnswer.Parameters.AddWithValue("@points", points);
        updateAnswer.Parameters.AddWithValue("@feedback", feedback?.Trim() ?? "");
        updateAnswer.Parameters.AddWithValue("@teacher", teacherId);
        updateAnswer.Parameters.AddWithValue("@attempt", attemptId);
        updateAnswer.Parameters.AddWithValue("@question", questionId);
        await updateAnswer.ExecuteNonQueryAsync(cancellationToken);
        await AttemptScore.RefreshAsync(connection, transaction, attemptId, cancellationToken);
        await using var readScore = new MySqlCommand("SELECT COALESCE(total_score,0) FROM exam_attempts WHERE id=@attempt", connection, transaction);
        readScore.Parameters.AddWithValue("@attempt", attemptId);
        var totalScore = Convert.ToInt32(await readScore.ExecuteScalarAsync(cancellationToken));
        await transaction.CommitAsync(cancellationToken);
        return new GradeAnswerResult(totalScore);
    }

    public async Task<bool?> PublishTeacherGradesAsync(long teacherId, long examId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var update = new MySqlCommand("""
            UPDATE exams SET grades_published=TRUE
            WHERE id=@exam AND created_by=@teacher AND end_at <= UTC_TIMESTAMP(6)
              AND NOT EXISTS (SELECT 1 FROM exam_attempts a WHERE a.exam_id=@exam AND a.status='InProgress')
              AND NOT EXISTS (
                  SELECT 1 FROM exam_attempts t JOIN exam_answers a ON a.attempt_id=t.id
                  LEFT JOIN exam_grade_overrides g ON g.attempt_id=t.id AND g.question_id=a.question_id
                  WHERE t.exam_id=@exam AND (a.judge_status='Pending' OR (a.judge_status='SystemError' AND g.attempt_id IS NULL)))
            """, connection);
        update.Parameters.AddWithValue("@exam", examId);
        update.Parameters.AddWithValue("@teacher", teacherId);
        if (await update.ExecuteNonQueryAsync(cancellationToken) > 0) return true;
        await using var check = new MySqlCommand("SELECT grades_published FROM exams WHERE id=@exam AND created_by=@teacher", connection);
        check.Parameters.AddWithValue("@exam", examId);
        check.Parameters.AddWithValue("@teacher", teacherId);
        return (await check.ExecuteScalarAsync(cancellationToken)) is { } published ? Convert.ToBoolean(published) : null;
    }

    public async Task<IReadOnlyList<ReviewAnswerRecord>?> GetReviewAnswersAsync(long userId, long attemptId, bool teacher, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<ReviewAnswerRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("""
            SELECT eq.question_id, eq.sort_order, eq.stem, eq.option_a, eq.option_b, eq.option_c, eq.option_d,
                   COALESCE(a.selected_option,0), eq.correct_option, COALESCE(g.points,a.points,0),
                   eq.points, g.attempt_id IS NOT NULL, eq.question_type, a.answer_text, a.points,
                   g.feedback, a.judge_status, a.judge_results, eq.definition
            FROM exam_attempts t
            JOIN exams e ON e.id=t.exam_id
            LEFT JOIN exam_assignments ea ON ea.exam_id=t.exam_id AND ea.user_id=t.user_id
            JOIN exam_questions eq ON eq.exam_id=t.exam_id
            LEFT JOIN exam_answers a ON a.attempt_id=t.id AND a.question_id=eq.question_id
            LEFT JOIN exam_grade_overrides g ON g.attempt_id=t.id AND g.question_id=eq.question_id
            WHERE t.id=@attempt AND t.status='Submitted'
              AND ((@teacher AND e.created_by=@user)
                   OR (NOT @teacher AND t.user_id=@user AND ea.access_revoked_at IS NULL AND e.grades_published AND e.end_at <= UTC_TIMESTAMP()))
            ORDER BY eq.sort_order
            """, connection);
        command.Parameters.AddWithValue("@attempt", attemptId);
        command.Parameters.AddWithValue("@user", userId);
        command.Parameters.AddWithValue("@teacher", teacher);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new ReviewAnswerRecord(reader.GetInt64(0), reader.GetInt32(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(10), reader.GetBoolean(11), reader.GetString(12), ExamDbValues.NullableText(reader, 13),
                ExamDbValues.NullableText(reader, 16) is "Pending" or "SystemError" || reader.IsDBNull(14) ? null : reader.GetInt32(14),
                ExamDbValues.NullableText(reader, 15), ExamDbValues.NullableText(reader, 16),
                ExamDbValues.ReadJson<ProgramCaseResult[]>(reader, 17),
                reader.GetString(12) == ExamQuestionTypes.FillBlank ? ExamDbValues.ReadJson<QuestionDefinition>(reader, 18)?.AcceptedAnswers : null));
        }
        return result.Count == 0 ? null : result;
    }

    public async Task<IReadOnlyList<GradeRecord>> GetGradesAsync(long studentId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<GradeRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT a.id,e.title,a.total_score,a.submitted_at FROM exam_attempts a JOIN exams e ON e.id=a.exam_id LEFT JOIN exam_assignments ea ON ea.exam_id=a.exam_id AND ea.user_id=a.user_id WHERE a.user_id=@student AND ea.access_revoked_at IS NULL AND a.status='Submitted' AND e.grades_published=TRUE AND e.end_at <= UTC_TIMESTAMP() ORDER BY a.submitted_at DESC", connection);
        command.Parameters.AddWithValue("@student", studentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new GradeRecord(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetDateTime(3)));
        return result;
    }
}
