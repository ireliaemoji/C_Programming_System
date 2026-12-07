using MySqlConnector;

internal sealed class TeacherClassStore(string connectionString, ExamDatabase database, bool allowDemoClasses)
{
    public async Task<long?> CreateClassAsync(long teacherId, string name, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("""
            INSERT INTO classes(name, join_code, teacher_id, school_id)
            SELECT @name, UPPER(SUBSTRING(REPLACE(UUID(),'-',''),1,8)), u.id, g.school_id
            FROM app_users u LEFT JOIN teacher_school_grants g ON g.user_id=u.id AND g.redeemed_at IS NOT NULL
            WHERE u.id=@teacher AND u.role='Teacher' AND u.disabled_at IS NULL AND (g.school_id IS NOT NULL OR (@allowDemo AND u.username='teacher'))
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

    public async Task<MemberPage?> GetMembersAsync(long teacherId, long classId, int page, string query, long? examId, string? status, CancellationToken ct)
    {
        const int pageSize = 20;
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT id FROM classes WHERE id=@class AND teacher_id=@teacher AND (@exam IS NULL OR EXISTS (
                SELECT 1 FROM exam_class_targets x JOIN exams e ON e.id=x.exam_id
                WHERE x.class_id=@class AND e.id=@exam AND e.responsible_teacher_id=@teacher AND e.voided_at IS NULL
            ));
            SELECT e.id,e.title FROM exam_class_targets x JOIN exams e ON e.id=x.exam_id
            JOIN classes c ON c.id=x.class_id AND c.teacher_id=@teacher
            WHERE x.class_id=@class AND e.responsible_teacher_id=@teacher AND e.voided_at IS NULL ORDER BY e.id DESC;
            SELECT username,student_number,student_name,administrative_class,exam_status FROM (
            SELECT u.id,u.username, r.student_number, r.student_name, r.administrative_class,
                CASE WHEN e.id IS NULL THEN NULL
                     WHEN ea.user_id IS NULL OR ea.access_revoked_at IS NOT NULL THEN 'NotAssigned'
                     WHEN t.status='Submitted' THEN 'Submitted'
                     WHEN t.status='InProgress' THEN 'InProgress'
                     WHEN e.end_at<=UTC_TIMESTAMP() THEN 'Absent' ELSE 'NotStarted' END AS exam_status
            FROM classes c
            JOIN class_members m ON m.class_id=c.id
            JOIN app_users u ON u.id=m.user_id
            LEFT JOIN school_students r ON r.school_id=c.school_id AND r.user_id=u.id
            LEFT JOIN exams e ON e.id=@exam AND e.responsible_teacher_id=@teacher AND e.voided_at IS NULL
            LEFT JOIN exam_assignments ea ON ea.exam_id=e.id AND ea.user_id=u.id
            LEFT JOIN exam_attempts t ON t.exam_id=ea.exam_id AND t.user_id=ea.user_id
            WHERE c.id=@class AND c.teacher_id=@teacher
              AND (@query='' OR LOCATE(@query,r.student_number)>0
                OR LOCATE(@query,r.student_name)>0 OR LOCATE(@query,r.administrative_class)>0
                OR (c.school_id IS NULL AND LOCATE(@query,u.username)>0))
            ) members WHERE @status IS NULL OR exam_status=@status
            ORDER BY student_number,id LIMIT @limit OFFSET @offset;
            """, connection);
        command.Parameters.AddWithValue("@class", classId);
        command.Parameters.AddWithValue("@teacher", teacherId);
        command.Parameters.AddWithValue("@query", query);
        command.Parameters.AddWithValue("@exam", examId);
        command.Parameters.AddWithValue("@status", status);
        command.Parameters.AddWithValue("@limit", pageSize + 1);
        command.Parameters.AddWithValue("@offset", (page - 1L) * pageSize);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        await reader.NextResultAsync(ct);
        var exams = new List<MemberExam>();
        while (await reader.ReadAsync(ct)) exams.Add(new(reader.GetInt64(0), reader.GetString(1)));
        await reader.NextResultAsync(ct);
        var items = new List<MemberRow>();
        while (await reader.ReadAsync(ct))
            items.Add(new MemberRow(reader.GetString(0), ExamDbValues.NullableText(reader, 1),
                ExamDbValues.NullableText(reader, 2), ExamDbValues.NullableText(reader, 3), ExamDbValues.NullableText(reader, 4)));
        var hasNext = items.Count > pageSize;
        if (hasNext) items.RemoveAt(pageSize);
        return new MemberPage(page, hasNext, items, exams);
    }

    internal sealed record MemberRow(string Username, string? StudentNumber, string? StudentName, string? AdministrativeClass, string? ExamStatus);
    internal sealed record MemberExam(long Id, string Title);
    internal sealed record MemberPage(int Page, bool HasNext, IReadOnlyList<MemberRow> Items, IReadOnlyList<MemberExam> Exams);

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
}
