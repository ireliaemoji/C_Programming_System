using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using MySqlConnector;

public sealed class SchoolIdentity(string connectionString, ExamDatabase database)
{
    private const string SummaryQuery = """
        SELECT s.name, r.student_number, r.student_name
        FROM school_students r JOIN schools s ON s.id=r.school_id WHERE
        """;
    private const string ValidCredential =
        "activation_hash=@hash AND student_number=@number AND activation_expires_at>UTC_TIMESTAMP(6) AND bound_at IS NULL";

    public static void Map(WebApplication app)
    {
        var student = app.MapGroup("/api/student/school-identity").RequireAuthorization("Student");
        student.MapGet("", async (ClaimsPrincipal user, SchoolIdentity identity, CancellationToken ct) =>
            Results.Ok(new { identity = await identity.GetAsync(user.UserId(), ct) }));

        var activation = student.MapGroup("").RequireRateLimiting("account");
        activation.MapPost("/preview", async (ActivationRequest request, ClaimsPrincipal user, SchoolIdentity identity, CancellationToken ct) =>
            ActivationResult(await identity.ActivateAsync(user.UserId(), request, false, ct)));
        activation.MapPost("/confirm", async (ActivationRequest request, ClaimsPrincipal user, SchoolIdentity identity, CancellationToken ct) =>
            ActivationResult(await identity.ActivateAsync(user.UserId(), request, true, ct)));
    }

    private static IResult ActivationResult(Summary? identity) => identity is null
        ? Results.BadRequest(new { message = "无法激活，请检查学号、激活码和当前账号，或联系学校管理员。" })
        : Results.Ok(identity);

    private async Task<Summary?> GetAsync(long userId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand(SummaryQuery + " r.user_id=@user", connection);
        command.Parameters.AddWithValue("@user", userId);
        return await ReadAsync(command, ct);
    }

    private async Task<Summary?> ActivateAsync(long userId, ActivationRequest request, bool confirm, CancellationToken ct)
    {
        var number = request.StudentNumber?.Trim();
        var code = request.ActivationCode?.Trim();
        if (number is not { Length: >= 1 and <= 64 } || code is not { Length: 32 } || !code.All(char.IsAsciiHexDigit))
            return null;

        var hash = SHA256.HashData(Convert.FromHexString(code));
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        if (!confirm)
        {
            await using var preview = new MySqlCommand(SummaryQuery + " " + ValidCredential +
                " AND NOT EXISTS (SELECT 1 FROM school_students WHERE user_id=@user)", connection);
            AddCredential(preview, userId, number, hash);
            return await ReadAsync(preview, ct);
        }

        await using var transaction = await connection.BeginTransactionAsync(ct);
        if (await TeacherSchool.LockRoleAsync(connection, transaction, userId, ct) != "Student") return null;

        // Bind and consume together while holding the account lock shared by teacher redemption.
        await using var update = new MySqlCommand(
            "UPDATE school_students SET user_id=@user, bound_at=UTC_TIMESTAMP(6), activation_expires_at=NULL WHERE " +
            ValidCredential, connection, transaction);
        AddCredential(update, userId, number, hash);
        try { await update.ExecuteNonQueryAsync(ct); }
        catch (MySqlException exception) when (exception.Number == 1062) { return null; }

        // A retry by the same account returns the result of the first successful confirmation.
        await using var bound = new MySqlCommand(SummaryQuery +
            " r.user_id=@user AND r.student_number=@number AND r.activation_hash=@hash", connection, transaction);
        AddCredential(bound, userId, number, hash);
        var result = await ReadAsync(bound, ct);
        await transaction.CommitAsync(ct);
        return result;
    }

    public async Task<string?> IssueAsync(string school, string number, string name, string administrativeClass, CancellationToken ct)
    {
        school = school.Trim();
        number = number.Trim();
        name = name.Trim();
        administrativeClass = administrativeClass.Trim();
        if (school.Length is < 1 or > 120 || number.Length is < 1 or > 64 ||
            name.Length is < 1 or > 120 || administrativeClass.Length is < 1 or > 120)
            throw new ArgumentException("请填写学校、学号、姓名和行政班级，学号最多 64 字，其余最多 120 字。");

        var code = RandomNumberGenerator.GetBytes(16);
        var hash = SHA256.HashData(code);
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        await using var schoolCommand = new MySqlCommand("""
            INSERT INTO schools(name) VALUES (@school) ON DUPLICATE KEY UPDATE id=LAST_INSERT_ID(id);
            SELECT LAST_INSERT_ID();
            """, connection, transaction);
        schoolCommand.Parameters.AddWithValue("@school", school);
        var schoolId = Convert.ToInt64(await schoolCommand.ExecuteScalarAsync(ct));

        await using var roster = new MySqlCommand("""
            INSERT INTO school_students(school_id, student_number, student_name, administrative_class,
                activation_hash, activation_expires_at)
            VALUES (@school, @number, @name, @class, @hash, UTC_TIMESTAMP(6) + INTERVAL 7 DAY)
            ON DUPLICATE KEY UPDATE id=id
            """, connection, transaction);
        roster.Parameters.AddWithValue("@school", schoolId);
        roster.Parameters.AddWithValue("@number", number);
        roster.Parameters.AddWithValue("@name", name);
        roster.Parameters.AddWithValue("@class", administrativeClass);
        roster.Parameters.AddWithValue("@hash", hash);
        await roster.ExecuteNonQueryAsync(ct);

        await using var issue = new MySqlCommand("""
            UPDATE school_students SET activation_hash=@hash, activation_expires_at=UTC_TIMESTAMP(6) + INTERVAL 7 DAY
            WHERE school_id=@school AND student_number=@number AND bound_at IS NULL
                AND CAST(student_name AS BINARY)=CAST(@name AS BINARY)
                AND CAST(administrative_class AS BINARY)=CAST(@class AS BINARY)
            """, connection, transaction);
        issue.Parameters.AddWithValue("@school", schoolId);
        issue.Parameters.AddWithValue("@number", number);
        issue.Parameters.AddWithValue("@name", name);
        issue.Parameters.AddWithValue("@class", administrativeClass);
        issue.Parameters.AddWithValue("@hash", hash);
        if (await issue.ExecuteNonQueryAsync(ct) != 1) return null;
        await transaction.CommitAsync(ct);
        return Convert.ToHexString(code);
    }

    private static void AddCredential(MySqlCommand command, long userId, string number, byte[] hash)
    {
        command.Parameters.AddWithValue("@user", userId);
        command.Parameters.AddWithValue("@number", number);
        command.Parameters.AddWithValue("@hash", hash);
    }

    private static async Task<Summary?> ReadAsync(MySqlCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var number = new StringInfo(reader.GetString(1));
        var name = new StringInfo(reader.GetString(2));
        return new Summary(reader.GetString(0),
            number.LengthInTextElements > 2 ? "••" + number.SubstringByTextElements(number.LengthInTextElements - 2) : "••",
            name.LengthInTextElements > 1 ? name.SubstringByTextElements(0, 1) + "＊" : "＊");
    }

    private sealed record Summary(string School, string StudentNumber, string StudentName);
    private sealed record ActivationRequest(string? StudentNumber, string? ActivationCode);
}
