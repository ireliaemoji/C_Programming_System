using System.Data;
using System.Text.Json;
using MySqlConnector;

internal static class ClassAdministration
{
    internal static async Task<int> RunAsync(string connectionString, ExamDatabase database, string[] args)
    {
        var apply = args.LastOrDefault() == "--apply";
        if (apply) args = args[..^1];
        try
        {
            if (args.Length == 0) throw new ArgumentException(Usage);
            await using var connection = new MySqlConnection(connectionString);
            if (args is ["inspect"] && !apply)
            {
                await connection.OpenAsync();
                await InspectAsync(connection);
                return 0;
            }

            if (apply) await database.EnsureReadyAsync(CancellationToken.None);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await LockAsync(connection, transaction, CancellationToken.None);
            if (args is ["adopt", var legacyClass, var school])
                await AdoptAsync(connection, transaction, Id(legacyClass), Id(school), apply);
            else if (args is ["transfer", var transferSchool, var number, var from, var to, var reason])
                await TransferAsync(connection, transaction, Id(transferSchool), number.Trim(), Id(from), Id(to), reason.Trim(), apply);
            else if (args is ["archive", var archiveSchool, var archiveClass])
                await ArchiveAsync(connection, transaction, Id(archiveSchool), Id(archiveClass), apply);
            else throw new ArgumentException(Usage);

            await transaction.CommitAsync();
            Console.WriteLine(apply ? "APPLIED" : "PREVIEW");
            return 0;
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    // Publication and administrative changes share this lock. Published assignments are historical snapshots.
    internal static async Task LockAsync(MySqlConnection connection, MySqlTransaction transaction, CancellationToken ct)
    {
        await using var command = Command(connection, transaction,
            "SELECT id FROM class_administration_lock WHERE id=1 FOR UPDATE");
        if (await command.ExecuteScalarAsync(ct) is null)
            throw new InvalidOperationException("Class administration lock row is missing.");
    }

    private static async Task InspectAsync(MySqlConnection connection)
    {
        await using var command = new MySqlCommand("""
            SELECT c.id,c.name,c.is_open,c.teacher_id,g.school_id,m.user_id,r.school_id,
                (SELECT COUNT(*) FROM class_members x WHERE x.user_id=m.user_id)
            FROM classes c
            LEFT JOIN teacher_school_grants g ON g.user_id=c.teacher_id AND g.redeemed_at IS NOT NULL
            LEFT JOIN class_members m ON m.class_id=c.id
            LEFT JOIN school_students r ON r.user_id=m.user_id
            WHERE c.school_id IS NULL
            ORDER BY c.id,m.user_id
            """, connection);
        await using var rows = await command.ExecuteReaderAsync();
        while (await rows.ReadAsync())
        {
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                classId = rows.GetInt64(0),
                className = rows.GetString(1),
                isOpen = rows.GetBoolean(2),
                teacherId = rows.GetInt64(3),
                teacherSchoolId = rows.IsDBNull(4) ? (long?)null : rows.GetInt64(4),
                memberId = rows.IsDBNull(5) ? (long?)null : rows.GetInt64(5),
                memberSchoolId = rows.IsDBNull(6) ? (long?)null : rows.GetInt64(6),
                memberClassCount = rows.GetInt64(7)
            }));
        }
    }

    private static async Task AdoptAsync(MySqlConnection connection, MySqlTransaction transaction,
        long classId, long schoolId, bool apply)
    {
        await using var eligible = Command(connection, transaction, """
            SELECT c.school_id
            FROM classes c JOIN teacher_school_grants g ON g.user_id=c.teacher_id
            WHERE c.id=@class AND g.school_id=@school AND g.redeemed_at IS NOT NULL
            FOR UPDATE OF c
            """, ("@class", classId), ("@school", schoolId));
        var scope = await eligible.ExecuteScalarAsync();
        if (scope is null || scope is long existing && existing != schoolId)
            throw new ArgumentException("班级不存在，或负责教师与目标学校授权不匹配。");
        Console.WriteLine(JsonSerializer.Serialize(new { classId, schoolId, alreadyAdopted = scope is long }));
        if (scope is long) return;

        await using var members = Command(connection, transaction,
            "SELECT user_id FROM class_members WHERE class_id=@class ORDER BY user_id", ("@class", classId));
        var ids = new List<long>();
        await using (var reader = await members.ExecuteReaderAsync())
            while (await reader.ReadAsync()) ids.Add(reader.GetInt64(0));

        foreach (var id in ids)
        {
            if (await TeacherSchool.LockRoleAsync(connection, transaction, id, CancellationToken.None) != "Student")
                throw new ArgumentException($"成员 {id} 缺少有效学生账号。");
        }

        await using var conflicts = Command(connection, transaction, """
            SELECT COUNT(*) FROM class_members m
            LEFT JOIN school_students r ON r.user_id=m.user_id AND r.school_id=@school
            WHERE m.class_id=@class AND (r.user_id IS NULL OR EXISTS (
                SELECT 1 FROM class_members other WHERE other.user_id=m.user_id AND other.class_id<>@class
            ))
            """, ("@class", classId), ("@school", schoolId));
        if ((long)(await conflicts.ExecuteScalarAsync())! > 0)
            throw new ArgumentException("存在未绑定、跨校或已有其他班级的成员，请先核对旧班预检。");
        if (!apply) return;

        await using var adopt = Command(connection, transaction,
            "UPDATE classes SET school_id=@school WHERE id=@class",
            ("@school", schoolId), ("@class", classId));
        await adopt.ExecuteNonQueryAsync();
        await AuditAsync(connection, transaction, "adopt", schoolId, classId);
    }

    private static async Task TransferAsync(MySqlConnection connection, MySqlTransaction transaction,
        long schoolId, string number, long source, long destination, string reason, bool apply)
    {
        if (source == destination || number.Length is < 1 or > 64 || reason.Length is < 1 or > 500)
            throw new ArgumentException("请填写不同的原班和目标班、有效学号及转班原因。");

        await using var student = Command(connection, transaction,
            "SELECT user_id FROM school_students WHERE school_id=@school AND student_number=@number",
            ("@school", schoolId), ("@number", number));
        if (await student.ExecuteScalarAsync() is not long userId ||
            await TeacherSchool.LockRoleAsync(connection, transaction, userId, CancellationToken.None) != "Student")
            throw new ArgumentException("找不到该学校已绑定的学生。");

        await using var current = Command(connection, transaction, """
            SELECT c.id FROM class_members m JOIN classes c ON c.id=m.class_id
            WHERE m.user_id=@student AND c.school_id IS NOT NULL
            """, ("@student", userId));
        var currentIds = new List<long>();
        await using (var rows = await current.ExecuteReaderAsync())
            while (await rows.ReadAsync()) currentIds.Add(rows.GetInt64(0));

        if (currentIds.Count == 1 && currentIds[0] == destination)
        {
            await using var previous = Command(connection, transaction, """
                SELECT source_class_id,destination_class_id FROM class_administration_history
                WHERE student_id=@student AND operation='transfer' AND school_id=@school
                ORDER BY id DESC LIMIT 1
                """, ("@student", userId), ("@school", schoolId));
            await using var recorded = await previous.ExecuteReaderAsync();
            if (await recorded.ReadAsync() && recorded.GetInt64(0) == source && recorded.GetInt64(1) == destination)
                return;
        }
        if (currentIds.Count != 1 || currentIds[0] != source)
            throw new ArgumentException("原班与学生当前的唯一课程班不一致。");

        await using var classes = Command(connection, transaction, """
            SELECT COUNT(*) FROM classes WHERE school_id=@school AND (id=@source OR (id=@target AND is_open=TRUE))
            """, ("@school", schoolId), ("@source", source), ("@target", destination));
        if ((long)(await classes.ExecuteScalarAsync())! != 2)
            throw new ArgumentException("原班和目标班必须同校，目标班须开放。");

        await using var active = Command(connection, transaction, """
            SELECT e.id FROM exam_assignments ea JOIN exams e ON e.id=ea.exam_id
            LEFT JOIN exam_attempts a ON a.exam_id=e.id AND a.user_id=ea.user_id
            WHERE ea.user_id=@student AND e.is_published=TRUE AND ea.access_revoked_at IS NULL
              AND (e.start_at IS NULL OR e.start_at<=UTC_TIMESTAMP(6))
              AND (e.end_at IS NULL OR e.end_at>UTC_TIMESTAMP(6))
              AND (a.id IS NULL OR a.status<>'Submitted')
            LIMIT 1
            """, ("@student", userId));
        if (await active.ExecuteScalarAsync() is not null)
            throw new ArgumentException("学生仍有开放且尚未交卷的考试。");
        Console.WriteLine(JsonSerializer.Serialize(new { schoolId, studentId = userId, source, destination, reason }));
        if (!apply) return;

        await using var transfer = Command(connection, transaction, """
            UPDATE class_members SET class_id=@target, created_at=UTC_TIMESTAMP()
            WHERE user_id=@student AND class_id=@source
            """, ("@target", destination), ("@student", userId), ("@source", source));
        if (await transfer.ExecuteNonQueryAsync() != 1)
            throw new InvalidOperationException("Current membership changed during transfer.");
        await AuditAsync(connection, transaction, "transfer", schoolId, source, userId, destination, reason);
    }

    private static async Task ArchiveAsync(MySqlConnection connection, MySqlTransaction transaction,
        long schoolId, long classId, bool apply)
    {
        await using var lookup = Command(connection, transaction,
            "SELECT is_open FROM classes WHERE id=@class AND school_id=@school FOR UPDATE",
            ("@class", classId), ("@school", schoolId));
        var state = await lookup.ExecuteScalarAsync();
        if (state is null) throw new ArgumentException("该学校没有此课程班。");
        Console.WriteLine(JsonSerializer.Serialize(new { schoolId, classId, alreadyArchived = !Convert.ToBoolean(state) }));
        if (!apply || !Convert.ToBoolean(state)) return;

        await using var archive = Command(connection, transaction,
            "UPDATE classes SET is_open=FALSE WHERE id=@class", ("@class", classId));
        await archive.ExecuteNonQueryAsync();
        await AuditAsync(connection, transaction, "archive", schoolId, classId);
    }

    private static async Task AuditAsync(MySqlConnection connection, MySqlTransaction transaction,
        string operation, long schoolId, long source, long? student = null, long? target = null, string? reason = null)
    {
        await using var insert = Command(connection, transaction, """
            INSERT INTO class_administration_history
                (operation,school_id,student_id,source_class_id,destination_class_id,operator_name,reason)
            VALUES (@operation,@school,@student,@source,@target,@operator,@reason)
            """, ("@operation", operation), ("@school", schoolId), ("@student", student),
            ("@source", source), ("@target", target), ("@operator", $"{Environment.UserDomainName}\\{Environment.UserName}"), ("@reason", reason));
        await insert.ExecuteNonQueryAsync();
    }

    private static MySqlCommand Command(MySqlConnection connection, MySqlTransaction transaction,
        string sql, params (string Name, object? Value)[] parameters)
    {
        var command = new MySqlCommand(sql, connection, transaction);
        foreach (var parameter in parameters) command.Parameters.AddWithValue(parameter.Name, parameter.Value ?? DBNull.Value);
        return command;
    }

    private static long Id(string value) =>
        long.TryParse(value, out var id) && id > 0 ? id : throw new ArgumentException("请输入有效的学校或班级 ID。");

    private const string Usage = """
        class-admin inspect
        class-admin adopt <class-id> <school-id> [--apply]
        class-admin transfer <school-id> <student-number> <source-class-id> <target-class-id> <reason> [--apply]
        class-admin archive <school-id> <class-id> [--apply]
        """;
}
