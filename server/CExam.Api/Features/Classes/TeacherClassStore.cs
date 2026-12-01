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
}
