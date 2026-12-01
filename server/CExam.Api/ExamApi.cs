using MySqlConnector;

public sealed partial class ExamStore
{
    private readonly string connectionString;
    private readonly ExamDatabase database;

    private readonly bool allowDemoClasses;

    public ExamStore(string connectionString, ExamDatabase database, bool allowDemoClasses)
    {
        this.connectionString = connectionString;
        this.database = database;
        this.allowDemoClasses = allowDemoClasses;
    }

    public async Task<IReadOnlyList<QuestionRecord>> GetQuestionsAsync(CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<QuestionRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT id, stem, option_a, option_b, option_c, option_d FROM questions WHERE is_published = TRUE AND visibility = 'PublicPractice' AND question_type='SingleChoice' ORDER BY id", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new QuestionRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
        return result;
    }

    public async Task<PracticeResult?> SaveAnswerAsync(long userId, long questionId, int selectedOption, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new MySqlCommand("""
            SELECT correct_option, practice_explanation FROM questions
            WHERE id=@id AND is_published=TRUE AND visibility='PublicPractice' AND question_type='SingleChoice'
            FOR SHARE
            """, connection, transaction);
        command.Parameters.AddWithValue("@id", questionId);
        int correct;
        string? explanation;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return null;
            correct = reader.GetInt32(0);
            explanation = reader.IsDBNull(1) ? null : reader.GetString(1);
        }
        var isCorrect = correct == selectedOption;
        await using var save = new MySqlCommand("INSERT INTO question_answers(user_id, question_id, selected_option, is_correct) VALUES (@user, @question, @selected, @correct) ON DUPLICATE KEY UPDATE selected_option = VALUES(selected_option), is_correct = VALUES(is_correct), created_at = CURRENT_TIMESTAMP", connection, transaction);
        save.Parameters.AddWithValue("@user", userId);
        save.Parameters.AddWithValue("@question", questionId);
        save.Parameters.AddWithValue("@selected", selectedOption);
        save.Parameters.AddWithValue("@correct", isCorrect);
        await save.ExecuteNonQueryAsync(cancellationToken);
        var reviewSql = isCorrect
            ? "UPDATE practice_review SET corrected_at=UTC_TIMESTAMP(6), updated_at=UTC_TIMESTAMP(6) WHERE user_id=@user AND question_id=@question AND corrected_at IS NULL"
            : """
                INSERT INTO practice_review(user_id, question_id, updated_at) VALUES (@user, @question, UTC_TIMESTAMP(6))
                ON DUPLICATE KEY UPDATE corrected_at=NULL, updated_at=UTC_TIMESTAMP(6)
                """;
        await using var review = new MySqlCommand(reviewSql, connection, transaction);
        review.Parameters.AddWithValue("@user", userId);
        review.Parameters.AddWithValue("@question", questionId);
        await review.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PracticeResult(questionId, isCorrect, correct, explanation);
    }

    public async Task<IReadOnlyList<TeacherQuestionRecord>> GetTeacherQuestionsAsync(long ownerId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<TeacherQuestionRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT id, stem, option_a, option_b, option_c, option_d, correct_option, is_published, visibility, points, question_type, definition, owner_id=@owner FROM questions WHERE owner_id=@owner OR owner_id IS NULL ORDER BY id", connection);
        command.Parameters.AddWithValue("@owner", ownerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new TeacherQuestionRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetInt32(6), reader.GetBoolean(7), reader.GetString(8), reader.GetInt32(9), reader.GetString(10), ReadJson<QuestionDefinition>(reader, 11), !reader.IsDBNull(12) && reader.GetBoolean(12)));
        return result;
    }

    public async Task<long> CreateQuestionAsync(long ownerId, QuestionInput input, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("INSERT INTO questions(owner_id, stem, option_a, option_b, option_c, option_d, correct_option, is_published, visibility, points, question_type, definition, practice_explanation) VALUES (@owner, @stem, @a, @b, @c, @d, @correct, @published, @visibility, COALESCE(@points,1), @type, @definition, @explanation); SELECT LAST_INSERT_ID();", connection);
        command.Parameters.AddWithValue("@owner", ownerId);
        AddQuestionParameters(command, input);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<int> CreateQuestionsAsync(long ownerId, IReadOnlyList<QuestionInput> inputs, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            foreach (var input in inputs)
            {
                await using var command = new MySqlCommand("INSERT INTO questions(owner_id, stem, option_a, option_b, option_c, option_d, correct_option, is_published, visibility, points, question_type, definition, practice_explanation) VALUES (@owner, @stem, @a, @b, @c, @d, @correct, @published, @visibility, COALESCE(@points,1), @type, @definition, @explanation)", connection, transaction);
                command.Parameters.AddWithValue("@owner", ownerId); AddQuestionParameters(command, input);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken); return inputs.Count;
        }
        catch { await transaction.RollbackAsync(cancellationToken); throw; }
    }

    public async Task<bool> UpdateQuestionAsync(long ownerId, long id, QuestionInput input, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("UPDATE questions SET stem=@stem, option_a=@a, option_b=@b, option_c=@c, option_d=@d, correct_option=@correct, is_published=@published, visibility=@visibility, points=COALESCE(@points,points), question_type=@type, definition=@definition, practice_explanation=COALESCE(@explanation,practice_explanation) WHERE id=@id AND owner_id=@owner", connection);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@owner", ownerId);
        AddQuestionParameters(command, input);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<long> CreateExamAsync(long teacherId, ExamCreateRequest request, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        if (request.QuestionIds is null || request.QuestionIds.Count == 0) throw new ArgumentException("考试至少需要一道题目。");
        if (request.QuestionIds.Distinct().Count() != request.QuestionIds.Count) throw new ArgumentException("考试题目不能重复。");
        if (request.StartAt.HasValue && request.EndAt.HasValue && request.EndAt <= request.StartAt)
            throw new ArgumentException("考试结束时间必须晚于开始时间。");
        if (request.StartDelayMinutes is < 0 || request.DurationMinutes is < 0 ||
            ((request.StartDelayMinutes.HasValue || request.DurationMinutes.HasValue) && (request.StartAt.HasValue || request.EndAt.HasValue)))
            throw new ArgumentException("请使用有效的延迟和时长，或直接指定考试起止时间。");
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        var startAt = request.StartAt?.UtcDateTime;
        var endAt = request.EndAt?.UtcDateTime;
        if (request.StartDelayMinutes.HasValue || request.DurationMinutes.HasValue)
        {
            await using var clock = new MySqlCommand("SELECT UTC_TIMESTAMP()", connection);
            var now = (DateTime)(await clock.ExecuteScalarAsync(cancellationToken))!;
            startAt = now.AddMinutes(request.StartDelayMinutes ?? 0);
            if (request.DurationMinutes is > 0) endAt = startAt.Value.AddMinutes(request.DurationMinutes.Value);
        }
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        try
        {
            await ClassAdministration.LockAsync(connection, transaction, cancellationToken);
            await using var create = new MySqlCommand("INSERT INTO exams(title, created_by, is_published, start_at, end_at) VALUES (@title, @teacher, TRUE, @start, @end); SELECT LAST_INSERT_ID();", connection, transaction);
            create.Parameters.AddWithValue("@title", request.Title.Trim());
            create.Parameters.AddWithValue("@teacher", teacherId);
            create.Parameters.AddWithValue("@start", (object?)startAt ?? DBNull.Value);
            create.Parameters.AddWithValue("@end", (object?)endAt ?? DBNull.Value);
            var examId = Convert.ToInt64(await create.ExecuteScalarAsync(cancellationToken));
            for (var index = 0; index < request.QuestionIds.Count; index++)
            {
                await using var add = new MySqlCommand("INSERT INTO exam_questions(exam_id, question_id, sort_order, points, stem, option_a, option_b, option_c, option_d, correct_option, question_type, definition) SELECT @exam, id, @order, points, stem, option_a, option_b, option_c, option_d, correct_option, question_type, definition FROM questions WHERE id=@question AND is_published=TRUE AND (owner_id=@teacher OR owner_id IS NULL)", connection, transaction);
                add.Parameters.AddWithValue("@exam", examId);
                add.Parameters.AddWithValue("@teacher", teacherId);
                add.Parameters.AddWithValue("@question", request.QuestionIds[index]);
                add.Parameters.AddWithValue("@order", index + 1);
                if (await add.ExecuteNonQueryAsync(cancellationToken) != 1) throw new ArgumentException("考试包含不存在或未发布的题目。");
            }
            await using var maxScore = new MySqlCommand("SELECT SUM(points) FROM exam_questions WHERE exam_id=@exam", connection, transaction);
            maxScore.Parameters.AddWithValue("@exam", examId);
            if (Convert.ToInt64(await maxScore.ExecuteScalarAsync(cancellationToken)) > int.MaxValue)
                throw new ArgumentException("整份试卷的总分过大。");
            var studentIds = new HashSet<long>(request.StudentIds ?? []);
            if (request.ClassIds is not null)
            {
                foreach (var classId in request.ClassIds.Distinct())
                {
                    await using var open = new MySqlCommand(
                        "SELECT 1 FROM classes WHERE id=@class AND teacher_id=@teacher AND is_open=TRUE", connection, transaction);
                    open.Parameters.AddWithValue("@class", classId);
                    open.Parameters.AddWithValue("@teacher", teacherId);
                    if (await open.ExecuteScalarAsync(cancellationToken) is null)
                        throw new ArgumentException("考试包含不存在、已关闭或不属于当前教师的班级。");

                    await using var members = new MySqlCommand("SELECT cm.user_id FROM class_members cm JOIN classes c ON c.id=cm.class_id LEFT JOIN school_students r ON r.user_id=cm.user_id AND r.school_id=c.school_id WHERE c.id=@class AND c.teacher_id=@teacher AND c.is_open=TRUE AND (c.school_id IS NULL OR r.user_id IS NOT NULL)", connection, transaction);
                    members.Parameters.AddWithValue("@class", classId); members.Parameters.AddWithValue("@teacher", teacherId);
                    await using var memberReader = await members.ExecuteReaderAsync(cancellationToken);
                    while (await memberReader.ReadAsync(cancellationToken)) studentIds.Add(memberReader.GetInt64(0));
                    await memberReader.DisposeAsync();
                }
            }
            if (studentIds.Count == 0) throw new ArgumentException("考试必须指定至少一个学生或班级，避免题目意外公开。");
            foreach (var studentId in studentIds)
            {
                await using var assign = new MySqlCommand("INSERT INTO exam_assignments(exam_id,user_id)                     SELECT @exam,u.id FROM app_users u                     LEFT JOIN teacher_school_grants g ON g.user_id=@teacher AND g.redeemed_at IS NOT NULL                     WHERE u.id=@student AND u.role='Student' AND                         (g.user_id IS NULL OR EXISTS (                             SELECT 1 FROM class_members cm                             JOIN classes c ON c.id=cm.class_id                             JOIN school_students r ON r.user_id=cm.user_id AND r.school_id=c.school_id                             WHERE cm.user_id=u.id AND c.teacher_id=@teacher AND c.school_id=g.school_id AND c.is_open=TRUE                         ))", connection, transaction);
                assign.Parameters.AddWithValue("@exam", examId); assign.Parameters.AddWithValue("@student", studentId);
                assign.Parameters.AddWithValue("@teacher", teacherId);
                if (await assign.ExecuteNonQueryAsync(cancellationToken) != 1) throw new ArgumentException("考试包含不存在或不在当前教师授权范围内的学生。");
            }
            await transaction.CommitAsync(cancellationToken);
            return examId;
        }
        catch { await transaction.RollbackAsync(cancellationToken); throw; }
    }

    public async Task<IReadOnlyList<ExamSummary>> GetExamsAsync(long studentId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<ExamSummary>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT e.id, e.title, COUNT(eq.question_id), e.start_at, e.end_at, MAX(a.status), UTC_TIMESTAMP(6), MAX(a.id) FROM exams e JOIN exam_assignments ea ON ea.exam_id=e.id LEFT JOIN exam_questions eq ON eq.exam_id=e.id LEFT JOIN exam_attempts a ON a.exam_id=e.id AND a.user_id=ea.user_id WHERE e.is_published=TRUE AND ea.user_id=@student GROUP BY e.id, e.title, e.start_at, e.end_at ORDER BY e.id DESC", connection);
        command.Parameters.AddWithValue("@student", studentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new ExamSummary(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetDateTime(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4), reader.IsDBNull(5) ? null : reader.GetString(5), AsUtc(reader.GetDateTime(6)), reader.IsDBNull(7) ? null : reader.GetInt64(7)));
        return result;
    }

    public async Task<IReadOnlyList<TeacherExamRecord>> GetTeacherExamsAsync(long teacherId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<TeacherExamRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT e.id, e.title, COUNT(DISTINCT eq.question_id), COUNT(DISTINCT ea.user_id), e.start_at, e.end_at, e.grades_published, COALESCE(e.end_at <= UTC_TIMESTAMP(), FALSE) FROM exams e LEFT JOIN exam_questions eq ON eq.exam_id=e.id LEFT JOIN exam_assignments ea ON ea.exam_id=e.id WHERE e.created_by=@teacher GROUP BY e.id, e.title, e.start_at, e.end_at, e.grades_published ORDER BY e.id DESC", connection);
        command.Parameters.AddWithValue("@teacher", teacherId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new TeacherExamRecord(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4), reader.IsDBNull(5) ? null : reader.GetDateTime(5), reader.GetBoolean(6), reader.GetBoolean(7)));
        return result;
    }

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
        var judgeStatus = NullableText(reader, 4);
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
        await RefreshAttemptScoreAsync(connection, transaction, attemptId, cancellationToken);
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

    public async Task<bool> CloseUntimedExamAsync(long teacherId, long examId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("""
            UPDATE exams SET end_at=UTC_TIMESTAMP()
            WHERE id=@exam AND created_by=@teacher AND end_at IS NULL
              AND (start_at IS NULL OR start_at <= UTC_TIMESTAMP())
            """, connection);
        command.Parameters.AddWithValue("@exam", examId);
        command.Parameters.AddWithValue("@teacher", teacherId);
        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0) return false;
        await FinalizeAttemptsAsync(connection, dueOnly: true, cancellationToken, examId: examId);
        return true;
    }

    public async Task<IReadOnlyList<TeacherAttemptRecord>> GetTeacherAttemptsAsync(long teacherId, long examId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<TeacherAttemptRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("""
            SELECT a.id, a.exam_id, u.username, a.status, a.total_score, a.submitted_at, COUNT(DISTINCT CASE WHEN ans.selected_option>0 OR ans.answer_text IS NOT NULL THEN ans.question_id END), COUNT(DISTINCT eq.question_id),
            EXISTS (SELECT 1 FROM exam_answers pa
                    LEFT JOIN exam_grade_overrides pg ON pg.attempt_id=pa.attempt_id AND pg.question_id=pa.question_id
                    WHERE pa.attempt_id=a.id AND (pa.judge_status='Pending' OR (pa.judge_status='SystemError' AND pg.attempt_id IS NULL)))
            FROM exam_attempts a JOIN exams e ON e.id=a.exam_id JOIN app_users u ON u.id=a.user_id JOIN exam_questions eq ON eq.exam_id=a.exam_id LEFT JOIN exam_answers ans ON ans.attempt_id=a.id AND ans.question_id=eq.question_id WHERE e.id=@exam AND e.created_by=@teacher GROUP BY a.id, a.exam_id, u.username, a.status, a.total_score, a.submitted_at ORDER BY a.submitted_at IS NULL, a.submitted_at DESC, a.id DESC
            """, connection);
        command.Parameters.AddWithValue("@exam", examId);
        command.Parameters.AddWithValue("@teacher", teacherId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new TeacherAttemptRecord(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetDateTime(5), reader.GetInt32(6), reader.GetInt32(7), reader.GetBoolean(8)));
        }
        return result;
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
            JOIN exam_questions eq ON eq.exam_id=t.exam_id
            LEFT JOIN exam_answers a ON a.attempt_id=t.id AND a.question_id=eq.question_id
            LEFT JOIN exam_grade_overrides g ON g.attempt_id=t.id AND g.question_id=eq.question_id
            WHERE t.id=@attempt AND t.status='Submitted'
              AND ((@teacher AND e.created_by=@user)
                   OR (NOT @teacher AND t.user_id=@user AND e.grades_published AND e.end_at <= UTC_TIMESTAMP()))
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
                reader.GetInt32(7), reader.GetInt32(8), reader.GetInt32(9), reader.GetInt32(10), reader.GetBoolean(11), reader.GetString(12), NullableText(reader, 13),
                NullableText(reader, 16) is "Pending" or "SystemError" || reader.IsDBNull(14) ? null : reader.GetInt32(14),
                NullableText(reader, 15), NullableText(reader, 16),
                ReadJson<ProgramCaseResult[]>(reader, 17),
                reader.GetString(12) == ExamQuestionTypes.FillBlank ? ReadJson<QuestionDefinition>(reader, 18)?.AcceptedAnswers : null));
        }
        return result.Count == 0 ? null : result;
    }

    public async Task<AttemptRecord?> StartAttemptAsync(long userId, long examId, string sessionHash, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await FinalizeAttemptsAsync(connection, dueOnly: true, cancellationToken, userId: userId, examId: examId);
        await using var create = new MySqlCommand("""
            INSERT INTO exam_attempts(exam_id, user_id, write_session_hash)
            SELECT e.id, ea.user_id, @session FROM exams e JOIN exam_assignments ea ON ea.exam_id=e.id AND ea.user_id=@user
            WHERE e.id=@exam AND e.is_published=TRUE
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
        await FinalizeAttemptsAsync(connection, dueOnly: true, cancellationToken, userId, attemptId);
        return await ReadAttemptAsync(connection, userId, sessionHash, cancellationToken, attemptId: attemptId);
    }

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static async Task<AttemptRecord?> ReadAttemptAsync(MySqlConnection connection, long userId, string sessionHash,
        CancellationToken cancellationToken, long? attemptId = null, long? examId = null)
    {
        await using var read = new MySqlCommand("""
            SELECT a.id, a.exam_id, a.status, IF(e.grades_published, a.total_score, NULL), e.end_at, UTC_TIMESTAMP(6),
                   a.status='InProgress' AND COALESCE(a.write_session_hash=@session,FALSE)
                   AND (e.end_at IS NULL OR UTC_TIMESTAMP(6)<e.end_at)
            FROM exam_attempts a JOIN exams e ON e.id=a.exam_id
            WHERE a.user_id=@user AND e.is_published=TRUE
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
        await using var command = new MySqlCommand("SELECT eq.question_id, eq.stem, eq.option_a, eq.option_b, eq.option_c, eq.option_d, a.selected_option, COALESCE(a.revision,0), eq.question_type, a.answer_text FROM exam_attempts t JOIN exams e ON e.id=t.exam_id JOIN exam_questions eq ON eq.exam_id=t.exam_id LEFT JOIN exam_answers a ON a.attempt_id=t.id AND a.question_id=eq.question_id WHERE t.id=@attempt AND t.user_id=@user AND t.status='InProgress' AND (e.end_at IS NULL OR UTC_TIMESTAMP() < e.end_at) ORDER BY eq.sort_order", connection);
        command.Parameters.AddWithValue("@attempt", attemptId);
        command.Parameters.AddWithValue("@user", userId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new AttemptQuestionRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetInt32(6), reader.GetInt64(7), reader.GetString(8), NullableText(reader, 9)));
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
            JOIN exam_questions eq ON eq.exam_id=t.exam_id AND eq.question_id=@question
            LEFT JOIN exam_answers a ON a.attempt_id=t.id AND a.question_id=eq.question_id
            WHERE t.id=@attempt AND t.user_id=@user AND t.status='InProgress'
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
        var definition = ReadJson<QuestionDefinition>(reader, 7);
        var previousText = NullableText(reader, 8);
        var activeSession = NullableText(reader, 9);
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
        save.Parameters.AddWithValue("@judge", type == ExamQuestionTypes.Program && answerText is not null ? "Pending" : null);
        await save.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return ExamAnswerSave.Saved;
    }

    public async Task<(AttemptResult? Result, bool SessionChanged)> SubmitAttemptAsync(long userId, long attemptId, string sessionHash, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await FinalizeAttemptsAsync(connection, dueOnly: false, cancellationToken, userId, attemptId, sessionHash: sessionHash);
        var attempt = await ReadAttemptAsync(connection, userId, sessionHash, cancellationToken, attemptId: attemptId);
        return attempt?.Status == "Submitted"
            ? (new AttemptResult(attempt.Id, attempt.ExamId), false)
            : (null, attempt is { Status: "InProgress", CanWrite: false });
    }

    public async Task FinalizeExpiredAttemptsAsync(CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await FinalizeAttemptsAsync(connection, dueOnly: true, cancellationToken);
    }

    private static async Task FinalizeAttemptsAsync(MySqlConnection connection, bool dueOnly,
        CancellationToken cancellationToken, long? userId = null, long? attemptId = null, long? examId = null, string? sessionHash = null)
    {
        await using var update = new MySqlCommand("""
            UPDATE exam_attempts a
            JOIN exams e ON e.id=a.exam_id
            SET a.status='Submitted', a.submitted_at=CASE WHEN e.end_at <= UTC_TIMESTAMP(6) THEN e.end_at ELSE CURRENT_TIMESTAMP END,
                a.total_score=(SELECT COALESCE(SUM(points),0) FROM exam_answers WHERE attempt_id=a.id)
            WHERE a.status='InProgress'
              AND (@attempt IS NULL OR a.id=@attempt) AND (@user IS NULL OR a.user_id=@user)
              AND (@exam IS NULL OR e.id=@exam)
              AND ((e.end_at <= UTC_TIMESTAMP(6)) OR (NOT @dueOnly AND a.write_session_hash=@session AND (e.start_at IS NULL OR e.start_at <= UTC_TIMESTAMP(6))))
            """, connection);
        update.Parameters.AddWithValue("@attempt", (object?)attemptId ?? DBNull.Value);
        update.Parameters.AddWithValue("@user", (object?)userId ?? DBNull.Value);
        update.Parameters.AddWithValue("@exam", (object?)examId ?? DBNull.Value);
        update.Parameters.AddWithValue("@dueOnly", dueOnly);
        update.Parameters.AddWithValue("@session", sessionHash);
        await update.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<long?> CreateClassAsync(long teacherId, string name, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("""
            INSERT INTO classes(name, join_code, teacher_id, school_id)
            SELECT @name, UPPER(SUBSTRING(REPLACE(UUID(),'-',''),1,8)), u.id, g.school_id
            FROM app_users u LEFT JOIN teacher_school_grants g ON g.user_id=u.id AND g.redeemed_at IS NOT NULL
            WHERE u.id=@teacher AND u.role='Teacher' AND (g.school_id IS NOT NULL OR (@allowDemo AND u.username='teacher'))
            """, connection);
        command.Parameters.AddWithValue("@name", name.Trim());
        command.Parameters.AddWithValue("@teacher", teacherId);
        command.Parameters.AddWithValue("@allowDemo", allowDemoClasses);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1 ? command.LastInsertedId : null;
    }

    public async Task<IReadOnlyList<ClassRecord>> GetTeacherClassesAsync(long teacherId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<ClassRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT c.id, c.name, c.join_code, c.is_open, COUNT(cm.user_id), s.name FROM classes c LEFT JOIN class_members cm ON cm.class_id=c.id LEFT JOIN schools s ON s.id=c.school_id WHERE c.teacher_id=@teacher GROUP BY c.id,c.name,c.join_code,c.is_open,s.name ORDER BY c.id DESC", connection);
        command.Parameters.AddWithValue("@teacher", teacherId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new ClassRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetBoolean(3), reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetString(5)));
        return result;
    }

    public async Task<int> AddClassMembersAsync(long teacherId, long classId, IReadOnlyList<string> usernames, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);
        try
        {
            await using var owner = new MySqlCommand(
                "SELECT school_id FROM classes WHERE id=@class AND teacher_id=@teacher AND is_open=TRUE FOR SHARE", connection, transaction);
            owner.Parameters.AddWithValue("@class", classId);
            owner.Parameters.AddWithValue("@teacher", teacherId);
            var scope = await owner.ExecuteScalarAsync(cancellationToken);
            if (scope is null) throw new ArgumentException("班级不存在、已关闭或不属于当前教师。");

            var studentIds = new SortedSet<long>();
            foreach (var username in usernames.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                await using var student = new MySqlCommand(
                    "SELECT id FROM app_users WHERE username=@username AND role='Student'", connection, transaction);
                student.Parameters.AddWithValue("@username", username);
                if (await student.ExecuteScalarAsync(cancellationToken) is long userId) studentIds.Add(userId);
            }

            var added = 0;
            foreach (var userId in studentIds)
            {
                if (scope is long schoolId)
                {
                    if (await SchoolClassMembership.AddByTeacherAsync(connection, transaction, userId, classId, schoolId, cancellationToken))
                        added++;
                    continue;
                }

                if (await TeacherSchool.LockRoleAsync(connection, transaction, userId, cancellationToken) != "Student") continue;
                await using var add = new MySqlCommand("""
                    INSERT IGNORE INTO class_members(class_id,user_id)
                    SELECT @class,id FROM app_users WHERE id=@user AND role='Student'
                    """, connection, transaction);
                add.Parameters.AddWithValue("@class", classId);
                add.Parameters.AddWithValue("@user", userId);
                added += await add.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
            return added;
        }
        catch { await transaction.RollbackAsync(cancellationToken); throw; }
    }

    public async Task<IReadOnlyList<GradeRecord>> GetGradesAsync(long studentId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<GradeRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT a.id,e.title,a.total_score,a.submitted_at FROM exam_attempts a JOIN exams e ON e.id=a.exam_id WHERE a.user_id=@student AND a.status='Submitted' AND e.grades_published=TRUE AND e.end_at <= UTC_TIMESTAMP() ORDER BY a.submitted_at DESC", connection);
        command.Parameters.AddWithValue("@student", studentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new GradeRecord(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetDateTime(3)));
        return result;
    }

    private static void AddQuestionParameters(MySqlCommand command, QuestionInput input)
    {
        var singleChoice = input.QuestionType == ExamQuestionTypes.SingleChoice;
        command.Parameters.AddWithValue("@stem", input.Stem.Trim());
        command.Parameters.AddWithValue("@a", singleChoice ? input.OptionA.Trim() : "");
        command.Parameters.AddWithValue("@b", singleChoice ? input.OptionB.Trim() : "");
        command.Parameters.AddWithValue("@c", singleChoice ? input.OptionC.Trim() : "");
        command.Parameters.AddWithValue("@d", singleChoice ? input.OptionD.Trim() : "");
        command.Parameters.AddWithValue("@correct", singleChoice ? input.CorrectOption : 0);
        command.Parameters.AddWithValue("@published", input.IsPublished);
        command.Parameters.AddWithValue("@visibility", input.Visibility);
        command.Parameters.AddWithValue("@type", input.QuestionType);
        command.Parameters.AddWithValue("@definition", ExamQuestionTypes.Serialize(input.Definition));
        command.Parameters.AddWithValue("@points", (object?)input.Points ?? DBNull.Value);
        command.Parameters.AddWithValue("@explanation", (object?)input.PracticeExplanation?.Trim() ?? DBNull.Value);
    }

}
