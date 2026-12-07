using System.Security.Claims;
using MySqlConnector;

internal sealed class GradeExportRegister(string connectionString, ExamDatabase database)
{
    internal sealed record ExportRequest(string[]? Recipients);
    internal sealed record ExportFile(string FileName, string Csv);
    private sealed record Notice(long Id, long ExamId, string FileName, string Action, DateTime CreatedAt, bool Read);

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/grade-export-notices", (HttpContext http, ClaimsPrincipal user, GradeExportRegister register, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return register.ListAsync(user.UserId(), ct);
        });
        api.MapPut("/grade-export-notices/{id:long}/read", (long id, ClaimsPrincipal user, GradeExportRegister register, CancellationToken ct) =>
            register.MarkReadAsync(user.UserId(), id, ct));
    }

    internal async Task<ExportFile?> CreateAsync(long teacher, long exam, string[]? recipients, CancellationToken ct)
    {
        if (recipients?.Length > 20 || recipients?.Any(name => string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120) == true)
            throw new ArgumentException("每次导出最多登记 20 个有效账号。");
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        // Coordinate with account deletion and lock the exam against a concurrent correction.
        await ClassAdministration.LockAsync(connection, tx, ct);
        using var lookup = new MySqlCommand("""
            SELECT COALESCE(school_id,0) FROM exams WHERE id=@exam AND responsible_teacher_id=@teacher FOR UPDATE
            """, connection, tx);
        lookup.Parameters.AddWithValue("@exam", exam);
        lookup.Parameters.AddWithValue("@teacher", teacher);
        var scope = await lookup.ExecuteScalarAsync(ct);
        if (scope is null) return null;
        var school = Convert.ToInt64(scope);
        var people = new HashSet<long> { teacher };
        foreach (var name in recipients ?? [])
        {
            using var recipient = new MySqlCommand("""
                SELECT u.id FROM app_users u
                JOIN teacher_school_grants g ON g.user_id=u.id AND g.school_id=@school AND g.redeemed_at IS NOT NULL
                WHERE u.username=@name AND u.disabled_at IS NULL AND u.role='Teacher'
                """, connection, tx);
            recipient.Parameters.AddWithValue("@school", school);
            recipient.Parameters.AddWithValue("@name", name.Trim());
            if (await recipient.ExecuteScalarAsync(ct) is not long id)
                throw new ArgumentException("接收方须为当前考试所属学校的有效认证教师账号。");
            people.Add(id);
        }
        var report = await TeacherGradeReportQuery.ReadAsync(connection, tx, teacher, exam, ct);
        if (report is null) return null;
        var now = DateTime.UtcNow;
        var fileName = $"exam-{exam}-grades-{now:yyyyMMdd-HHmmss-fffffff}-utc.csv";
        using var insert = new MySqlCommand("""
            INSERT INTO grade_exports(exam_id,file_name,created_at) VALUES (@exam,@file,@now)
            """, connection, tx);
        insert.Parameters.AddWithValue("@exam", exam);
        insert.Parameters.AddWithValue("@file", fileName);
        insert.Parameters.AddWithValue("@now", now);
        await insert.ExecuteNonQueryAsync(ct);
        var export = insert.LastInsertedId;
        using var register = new MySqlCommand("INSERT INTO grade_export_recipients(export_id,user_id) VALUES (@export,@user)", connection, tx);
        register.Parameters.AddWithValue("@export", export);
        var recipientId = register.Parameters.Add("@user", MySqlDbType.Int64);
        foreach (var person in people)
        {
            recipientId.Value = person;
            await register.ExecuteNonQueryAsync(ct);
        }
        using var snapshot = new MySqlCommand("""
            INSERT INTO grade_export_students(export_id,user_id)
            SELECT @export,s.user_id FROM exam_assignments s WHERE s.exam_id=@exam
            """, connection, tx);
        snapshot.Parameters.AddWithValue("@exam", exam);
        snapshot.Parameters.AddWithValue("@export", export);
        await snapshot.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return new(fileName, report.ToCsv());
    }

    internal static async Task NotifyAsync(MySqlConnection connection, MySqlTransaction tx,
        string action, long eventId, long? attempt, long? deletedUser, CancellationToken ct)
    {
        using var insert = new MySqlCommand("""
            INSERT INTO grade_export_notices(export_id,user_id,action,event_id,created_at)
            SELECT r.export_id,r.user_id,@action,@event,UTC_TIMESTAMP(6)
            FROM grade_export_students s JOIN grade_exports e ON e.id=s.export_id
            JOIN grade_export_recipients r ON r.export_id=e.id
            LEFT JOIN exam_attempts t ON t.id=@attempt
            WHERE (@attempt IS NOT NULL AND t.exam_id=e.exam_id AND t.user_id=s.user_id)
               OR (@deleted IS NOT NULL AND s.user_id=@deleted AND r.user_id<>@deleted)
            ON DUPLICATE KEY UPDATE read_at=grade_export_notices.read_at
            """, connection, tx);
        insert.Parameters.AddWithValue("@action", action);
        insert.Parameters.AddWithValue("@event", eventId);
        insert.Parameters.AddWithValue("@attempt", attempt);
        insert.Parameters.AddWithValue("@deleted", deletedUser);
        await insert.ExecuteNonQueryAsync(ct);
    }

    private async Task<IResult> ListAsync(long user, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var command = new MySqlCommand("""
            SELECT n.id,e.exam_id,e.file_name,n.action,n.created_at,n.read_at IS NOT NULL
            FROM grade_export_notices n JOIN grade_exports e ON e.id=n.export_id
            WHERE n.user_id=@user ORDER BY n.read_at IS NOT NULL,n.id DESC LIMIT 100
            """, connection);
        command.Parameters.AddWithValue("@user", user);
        var notices = new List<Notice>();
        await using var row = await command.ExecuteReaderAsync(ct);
        while (await row.ReadAsync(ct))
            notices.Add(new(row.GetInt64(0), row.GetInt64(1), row.GetString(2), row.GetString(3),
                DateTime.SpecifyKind(row.GetDateTime(4), DateTimeKind.Utc), row.GetBoolean(5)));
        return Results.Ok(notices);
    }

    private async Task<IResult> MarkReadAsync(long user, long notice, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var update = new MySqlCommand("""
            UPDATE grade_export_notices SET read_at=COALESCE(read_at,UTC_TIMESTAMP(6)) WHERE id=@notice AND user_id=@user
            """, connection);
        update.Parameters.AddWithValue("@notice", notice);
        update.Parameters.AddWithValue("@user", user);
        return await update.ExecuteNonQueryAsync(ct) == 1 ? Results.NoContent() : Results.NotFound();
    }
}
