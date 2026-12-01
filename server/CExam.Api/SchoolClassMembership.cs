using System.Data;
using System.Security.Claims;
using MySqlConnector;

public sealed class SchoolClassMembership(string connectionString, ExamDatabase database)
{
    private const string ClassDetails = """
        SELECT c.id,c.name,s.name,t.username,c.is_open
        FROM classes c JOIN schools s ON s.id=c.school_id JOIN app_users t ON t.id=c.teacher_id
        """;
    private const string CurrentClass = """
        JOIN class_members m ON m.class_id=c.id
        WHERE m.user_id=@user ORDER BY c.id LIMIT 2
        """;

    public static void Map(WebApplication app)
    {
        var student = app.MapGroup("/api/student/class-membership").RequireAuthorization("Student");
        student.MapGet("", (ClaimsPrincipal user, SchoolClassMembership classes, CancellationToken ct) =>
            classes.GetAsync(user.UserId(), ct));
        var join = student.MapGroup("").RequireRateLimiting("account");
        join.MapPost("/preview", (JoinRequest request, ClaimsPrincipal user, SchoolClassMembership classes, CancellationToken ct) =>
            classes.JoinAsync(user.UserId(), request.JoinCode, false, ct));
        join.MapPost("/confirm", (JoinRequest request, ClaimsPrincipal user, SchoolClassMembership classes, CancellationToken ct) =>
            classes.JoinAsync(user.UserId(), request.JoinCode, true, ct));
    }

    private async Task<IResult> GetAsync(long userId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        var current = await ReadCurrentAsync(connection, null, userId, ct);
        return current.Count > 1 ? MultipleClasses() : Results.Ok(new { membership = current.SingleOrDefault() });
    }

    private async Task<IResult> JoinAsync(long userId, string? code, bool confirm, CancellationToken ct)
    {
        code = code?.Trim().ToUpperInvariant();
        if (code is not { Length: > 0 and <= 32 } || !code.All(char.IsAsciiLetterOrDigit))
            return InvalidClass();

        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        if (confirm && await TeacherSchool.LockRoleAsync(connection, transaction, userId, ct) != "Student")
            return Results.Forbid();

        await using var find = new MySqlCommand(ClassDetails + """
             JOIN school_students r ON r.school_id=c.school_id AND r.user_id=@user
             WHERE c.join_code=@code
            """ + (confirm ? " FOR SHARE" : ""), connection, transaction);
        find.Parameters.AddWithValue("@user", userId);
        find.Parameters.AddWithValue("@code", code);
        ClassMembership candidate;
        await using (var reader = await find.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return InvalidClass();
            candidate = ReadClass(reader);
        }

        var current = await ReadCurrentAsync(connection, transaction, userId, ct);
        if (current.Count > 1) return MultipleClasses();
        if (current.Count == 1)
            return current[0].Id == candidate.Id
                ? Results.Ok(new { membership = current[0] })
                : Results.Conflict(new { message = "你已有课程班，请联系学校办理转班。" });

        if (!candidate.IsOpen) return InvalidClass();
        if (confirm) await InsertAsync(connection, transaction, userId, candidate.Id, ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new { membership = candidate });
    }

    internal static async Task<bool> AddByTeacherAsync(MySqlConnection connection, MySqlTransaction transaction,
        long userId, long classId, long schoolId, CancellationToken ct)
    {
        // Every school membership writer locks app_users first and reads the latest committed membership.
        if (await TeacherSchool.LockRoleAsync(connection, transaction, userId, ct) != "Student") return false;
        await using var eligible = new MySqlCommand("""
            SELECT 1 FROM school_students
            WHERE user_id=@user AND school_id=@school AND NOT EXISTS (
                SELECT 1 FROM class_members m JOIN classes c ON c.id=m.class_id
                WHERE m.user_id=@user AND c.school_id IS NOT NULL
            )
            """, connection, transaction);
        eligible.Parameters.AddWithValue("@user", userId);
        eligible.Parameters.AddWithValue("@school", schoolId);
        if (await eligible.ExecuteScalarAsync(ct) is null) return false;
        await InsertAsync(connection, transaction, userId, classId, ct);
        return true;
    }

    private static async Task InsertAsync(MySqlConnection connection, MySqlTransaction transaction,
        long userId, long classId, CancellationToken ct)
    {
        await using var insert = new MySqlCommand(
            "INSERT INTO class_members(class_id,user_id) VALUES (@class,@user)", connection, transaction);
        insert.Parameters.AddWithValue("@class", classId);
        insert.Parameters.AddWithValue("@user", userId);
        await insert.ExecuteNonQueryAsync(ct);
    }

    private static async Task<List<ClassMembership>> ReadCurrentAsync(MySqlConnection connection,
        MySqlTransaction? transaction, long userId, CancellationToken ct)
    {
        await using var command = new MySqlCommand(ClassDetails + "\n" + CurrentClass, connection, transaction);
        command.Parameters.AddWithValue("@user", userId);
        var classes = new List<ClassMembership>(2);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) classes.Add(ReadClass(reader));
        return classes;
    }

    private static ClassMembership ReadClass(MySqlDataReader reader) =>
        new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4));

    private static IResult InvalidClass() =>
        Results.BadRequest(new { message = "无法加入，请核对班级码、学校身份和班级开放状态。" });

    private static IResult MultipleClasses() =>
        Results.Conflict(new { message = "已有多条课程班记录，请联系学校核对。" });

    private sealed record JoinRequest(string? JoinCode);
    private sealed record ClassMembership(long Id, string Name, string School, string Teacher, bool IsOpen);
}
