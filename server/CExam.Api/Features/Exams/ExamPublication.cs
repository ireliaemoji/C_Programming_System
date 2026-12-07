using MySqlConnector;

internal sealed class ExamPreviewChangedException : Exception;
internal sealed record ExamInstructions(string Title, string Instructions, int QuestionCount, int TotalPoints,
    DateTime? StartAt, DateTime? EndAt, DateTime ServerNow, bool CanStart);

internal sealed class ExamPublication(string connectionString, ExamDatabase database)
{
    public async Task<long> CreateExamAsync(long teacherId, ExamCreateRequest request, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        if (request.TemplateId is null or <= 0)
        {
            if (request.QuestionIds is not { Count: > 0 } ids) throw new ArgumentException("考试至少需要一道题目。");
            if (ids.Distinct().Count() != ids.Count) throw new ArgumentException("考试题目不能重复。");
        }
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
            using var teacher = new MySqlCommand("SELECT id FROM app_users WHERE id=@teacher AND disabled_at IS NULL FOR UPDATE", connection, transaction);
            teacher.Parameters.AddWithValue("@teacher", teacherId);
            if (await teacher.ExecuteScalarAsync(cancellationToken) is null)
                throw new ArgumentException("教师账号已停用。");
            ExamTemplatePreview? template = null;
            if (request.TemplateId is long templateId && templateId > 0)
            {
                try { template = await ExamTemplates.LoadPreviewAsync(connection, transaction, teacherId, templateId, cancellationToken); }
                catch (ArgumentException) { throw new ExamPreviewChangedException(); }
                if (template is null || !string.Equals(template.Preview, request.TemplatePreview, StringComparison.Ordinal))
                    throw new ExamPreviewChangedException();
            }
            var items = template?.Items ?? request.QuestionIds!.Select(id => new ExamTemplateItem(id, null)).ToArray();
            await using var create = new MySqlCommand("""
                INSERT INTO exams(title, created_by, responsible_teacher_id, is_published, start_at, end_at, instructions, has_direct_assignments, school_id)
                VALUES (@title, @teacher, @teacher, TRUE, @start, @end, @instructions, @direct,
                    (SELECT school_id FROM teacher_school_grants WHERE user_id=@teacher AND redeemed_at IS NOT NULL));
                SELECT LAST_INSERT_ID();
                """, connection, transaction);
            create.Parameters.AddWithValue("@title", request.Title.Trim());
            create.Parameters.AddWithValue("@teacher", teacherId);
            create.Parameters.AddWithValue("@start", (object?)startAt ?? DBNull.Value);
            create.Parameters.AddWithValue("@end", (object?)endAt ?? DBNull.Value);
            create.Parameters.AddWithValue("@instructions", template?.Template.Instructions);
            create.Parameters.AddWithValue("@direct", request.StudentIds is { Count: > 0 });
            var examId = Convert.ToInt64(await create.ExecuteScalarAsync(cancellationToken));
            for (var index = 0; index < items.Length; index++)
            {
                await using var add = new MySqlCommand($"""
                    INSERT INTO exam_questions(exam_id, question_id, sort_order, points, stem, option_a, option_b, option_c, option_d, correct_option, question_type, definition)
                    SELECT @exam, id, @order, COALESCE(@points,points), stem, option_a, option_b, option_c, option_d, correct_option, question_type, definition
                    FROM questions q WHERE q.id=@question AND q.is_published=TRUE AND {QuestionSharing.TeacherCanUse}
                    """, connection, transaction);
                add.Parameters.AddWithValue("@exam", examId);
                add.Parameters.AddWithValue("@teacher", teacherId);
                add.Parameters.AddWithValue("@question", items[index].QuestionId);
                add.Parameters.AddWithValue("@points", items[index].Points);
                add.Parameters.AddWithValue("@order", index + 1);
                if (await add.ExecuteNonQueryAsync(cancellationToken) != 1) throw new ArgumentException("考试包含不存在或未发布的题目。");
            }
            await using var maxScore = new MySqlCommand("SELECT SUM(points) FROM exam_questions WHERE exam_id=@exam", connection, transaction);
            maxScore.Parameters.AddWithValue("@exam", examId);
            if (Convert.ToInt64(await maxScore.ExecuteScalarAsync(cancellationToken)) > int.MaxValue)
                throw new ArgumentException("整份试卷的总分过大。");
            var studentIds = new HashSet<long>(request.StudentIds ?? []);
            var classAssignments = new List<(long ClassId, long UserId)>();
            if (request.ClassIds is not null)
            {
                foreach (var classId in request.ClassIds.Distinct().Order())
                {
                    await using var open = new MySqlCommand(
                        "SELECT 1 FROM classes WHERE id=@class AND teacher_id=@teacher AND is_open=TRUE FOR UPDATE", connection, transaction);
                    open.Parameters.AddWithValue("@class", classId);
                    open.Parameters.AddWithValue("@teacher", teacherId);
                    if (await open.ExecuteScalarAsync(cancellationToken) is null)
                        throw new ArgumentException("考试包含不存在、已关闭或不属于当前教师的班级。");

                    await using var members = new MySqlCommand("SELECT cm.user_id FROM class_members cm JOIN classes c ON c.id=cm.class_id LEFT JOIN school_students r ON r.user_id=cm.user_id AND r.school_id=c.school_id WHERE c.id=@class AND c.teacher_id=@teacher AND c.is_open=TRUE AND (c.school_id IS NULL OR r.user_id IS NOT NULL)", connection, transaction);
                    members.Parameters.AddWithValue("@class", classId); members.Parameters.AddWithValue("@teacher", teacherId);
                    await using var target = new MySqlCommand("INSERT INTO exam_class_targets(exam_id,class_id) VALUES (@exam,@class)", connection, transaction);
                    target.Parameters.AddWithValue("@exam", examId);
                    target.Parameters.AddWithValue("@class", classId);
                    await target.ExecuteNonQueryAsync(cancellationToken);
                    await using var memberReader = await members.ExecuteReaderAsync(cancellationToken);
                    while (await memberReader.ReadAsync(cancellationToken))
                    {
                        var userId = memberReader.GetInt64(0);
                        studentIds.Add(userId);
                        classAssignments.Add((classId, userId));
                    }
                    await memberReader.DisposeAsync();
                }
            }
            if (studentIds.Count == 0) throw new ArgumentException("考试必须指定至少一个学生或班级，避免题目意外公开。");
            foreach (var studentId in studentIds)
            {
                await using var assign = new MySqlCommand("""
                    INSERT INTO exam_assignments(exam_id,user_id)
                    SELECT e.id,u.id FROM exams e JOIN app_users u ON u.id=@student AND u.role='Student' AND u.disabled_at IS NULL
                    WHERE e.id=@exam AND (e.school_id IS NULL OR EXISTS (
                        SELECT 1 FROM class_members cm
                        JOIN classes c ON c.id=cm.class_id
                        JOIN school_students r ON r.user_id=cm.user_id AND r.school_id=c.school_id
                        WHERE cm.user_id=u.id AND c.teacher_id=e.created_by AND c.school_id=e.school_id AND c.is_open=TRUE
                    ))
                    """, connection, transaction);
                assign.Parameters.AddWithValue("@exam", examId); assign.Parameters.AddWithValue("@student", studentId);
                if (await assign.ExecuteNonQueryAsync(cancellationToken) != 1) throw new ArgumentException("考试包含不存在或不在当前教师授权范围内的学生。");
            }
            using var classAssign = new MySqlCommand("""
                INSERT INTO exam_class_assignments(exam_id,class_id,user_id) VALUES (@exam,@class,@student)
                """, connection, transaction);
            classAssign.Parameters.AddWithValue("@exam", examId);
            var classParameter = classAssign.Parameters.Add("@class", MySqlDbType.Int64);
            var studentParameter = classAssign.Parameters.Add("@student", MySqlDbType.Int64);
            foreach (var assignment in classAssignments)
            {
                classParameter.Value = assignment.ClassId;
                studentParameter.Value = assignment.UserId;
                await classAssign.ExecuteNonQueryAsync(cancellationToken);
            }
            await using var scoped = new MySqlCommand("""
                SELECT 1 FROM exam_questions eq
                JOIN question_shares qs ON qs.question_id=eq.question_id AND qs.class_id IS NOT NULL
                JOIN exam_assignments ea ON ea.exam_id=eq.exam_id
                WHERE eq.exam_id=@exam AND NOT EXISTS (
                    SELECT 1 FROM class_members cm WHERE cm.class_id=qs.class_id AND cm.user_id=ea.user_id
                ) LIMIT 1
                """, connection, transaction);
            scoped.Parameters.AddWithValue("@exam", examId);
            if (await scoped.ExecuteScalarAsync(cancellationToken) is not null)
                throw new ArgumentException("试卷中的班级共享题只可分配给该班成员。");
            await transaction.CommitAsync(cancellationToken);
            return examId;
        }
        catch { await transaction.RollbackAsync(cancellationToken); throw; }
    }

    internal async Task<ExamInstructions?> GetInstructionsAsync(long user, long exam, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT e.title,COALESCE(e.instructions,''),COUNT(eq.question_id),COALESCE(SUM(eq.points),0),
                   e.start_at,e.end_at,UTC_TIMESTAMP(6),
                   (e.start_at IS NULL OR e.start_at<=UTC_TIMESTAMP(6)) AND
                   (e.end_at IS NULL OR e.end_at>UTC_TIMESTAMP(6))
            FROM exams e JOIN exam_assignments ea ON ea.exam_id=e.id
            LEFT JOIN exam_questions eq ON eq.exam_id=e.id
            WHERE e.id=@exam AND ea.user_id=@user AND e.is_published=TRUE AND e.voided_at IS NULL AND ea.access_revoked_at IS NULL
            GROUP BY e.id,e.title,e.instructions,e.start_at,e.end_at
            """, connection);
        command.Parameters.AddWithValue("@exam", exam);
        command.Parameters.AddWithValue("@user", user);
        await using var row = await command.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct) ? new ExamInstructions(row.GetString(0), row.GetString(1), row.GetInt32(2), row.GetInt32(3),
            row.IsDBNull(4) ? null : AsUtc(row.GetDateTime(4)), row.IsDBNull(5) ? null : AsUtc(row.GetDateTime(5)),
            AsUtc(row.GetDateTime(6)), row.GetBoolean(7)) : null;
    }

    public async Task<IReadOnlyList<ExamSummary>> GetExamsAsync(long studentId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<ExamSummary>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT e.id, e.title, COUNT(eq.question_id), e.start_at, e.end_at, IF(e.voided_at IS NOT NULL,'Voided',MAX(a.status)), UTC_TIMESTAMP(6), MAX(a.id), e.void_public_note FROM exams e JOIN exam_assignments ea ON ea.exam_id=e.id LEFT JOIN exam_questions eq ON eq.exam_id=e.id LEFT JOIN exam_attempts a ON a.exam_id=e.id AND a.user_id=ea.user_id WHERE e.is_published=TRUE AND ea.user_id=@student AND ea.access_revoked_at IS NULL GROUP BY e.id, e.title, e.start_at, e.end_at, e.voided_at, e.void_public_note ORDER BY e.id DESC", connection);
        command.Parameters.AddWithValue("@student", studentId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new ExamSummary(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.IsDBNull(3) ? null : reader.GetDateTime(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4), reader.IsDBNull(5) ? null : reader.GetString(5), AsUtc(reader.GetDateTime(6)), reader.IsDBNull(7) ? null : reader.GetInt64(7), ExamDbValues.NullableText(reader, 8)));
        return result;
    }

    public async Task<IReadOnlyList<TeacherExamRecord>> GetTeacherExamsAsync(long teacherId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<TeacherExamRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT e.id, e.title, COUNT(DISTINCT eq.question_id), COUNT(DISTINCT ea.user_id), e.start_at, e.end_at, e.grades_published, COALESCE(e.end_at <= UTC_TIMESTAMP(), FALSE), e.voided_at IS NOT NULL FROM exams e LEFT JOIN exam_questions eq ON eq.exam_id=e.id LEFT JOIN exam_assignments ea ON ea.exam_id=e.id WHERE e.responsible_teacher_id=@teacher GROUP BY e.id, e.title, e.start_at, e.end_at, e.grades_published, e.voided_at ORDER BY e.id DESC", connection);
        command.Parameters.AddWithValue("@teacher", teacherId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) result.Add(new TeacherExamRecord(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4), reader.IsDBNull(5) ? null : reader.GetDateTime(5), reader.GetBoolean(6), reader.GetBoolean(7), reader.GetBoolean(8)));
        return result;
    }

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
