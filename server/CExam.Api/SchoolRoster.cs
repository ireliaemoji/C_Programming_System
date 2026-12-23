using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using MySqlConnector;

internal sealed class SchoolRoster(string connectionString, ExamDatabase database)
{
    private const int MaxRows = 500;
    private static readonly string[] Header = ["studentNumber", "studentName", "administrativeClass"];

    internal static void Map(WebApplication app)
    {
        var routes = app.MapGroup("/api/teacher/school-roster").RequireAuthorization("Teacher");
        routes.MapPost("/preview", (RosterRequest request, ClaimsPrincipal user, SchoolRoster roster, CancellationToken ct) =>
            roster.ProcessAsync(user.UserId(), request, false, ct));
        routes.MapPost("/commit", (RosterRequest request, HttpContext context, SchoolRoster roster, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return roster.ProcessAsync(context.User.UserId(), request, true, ct);
        });
    }

    private async Task<IResult> ProcessAsync(long teacherId, RosterRequest request, bool commit, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await using var grant = Command(connection, tx, """
            SELECT s.id, s.name FROM teacher_school_grants g JOIN schools s ON s.id=g.school_id
            WHERE g.user_id=@teacher AND g.redeemed_at IS NOT NULL AND g.can_manage_roster=TRUE
            """ + (commit ? " FOR UPDATE" : ""), ("@teacher", teacherId));
        long schoolId;
        string school;
        await using (var reader = await grant.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return Results.Forbid();
            schoolId = reader.GetInt64(0);
            school = reader.GetString(1);
        }

        var mode = request.Mode ?? "import";
        if (mode is not ("import" or "reissue" or "correct") ||
            request.Csv is not { Length: > 0 and <= 300_000 } csv)
            return Results.BadRequest(new { message = "请提供名单 CSV 和有效的操作类型。" });

        List<RosterRow> rows;
        try { rows = Parse(csv, mode); }
        catch (ArgumentException ex) { return Results.BadRequest(new { message = ex.Message }); }

        var numbers = rows.Where(row => row.Status == "pending").Select(row => row.StudentNumber)
            .Distinct(StringComparer.Ordinal).ToArray();
        var existing = await LoadAsync(connection, tx, schoolId, numbers, commit, ct);
        var snapshots = new List<ExistingRow?>(rows.Count);
        foreach (var row in rows)
        {
            existing.TryGetValue(row.StudentNumber, out var current);
            snapshots.Add(current);
            if (row.Status != "pending") continue;
            row.Status = Classify(row, current, mode);
        }

        var fileHash = SHA256.HashData(Encoding.UTF8.GetBytes(csv));
        var review = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { teacherId, schoolId, mode, fileHash, snapshots })));
        var changed = rows.Where(row => row.Status is "new" or "reissue" or "correct").ToArray();
        var blocked = rows.Any(row => row.Status is "invalid" or "conflict" or "missing" or "bound");
        if (!commit)
            return Results.Ok(new { school, review, canCommit = !blocked && changed.Length > 0, rows });
        if (!string.Equals(request.Review, review, StringComparison.Ordinal))
            return Results.Conflict(new { message = "名单状态已变化，请重新预览。" });
        if (blocked || changed.Length == 0)
            return Results.BadRequest(new { message = "请处理预览中的问题，或选择有待处理记录的操作。" });

        foreach (var row in changed)
        {
            var code = RandomNumberGenerator.GetBytes(16);
            var current = existing.GetValueOrDefault(row.StudentNumber);
            var sql = current is null ? """
                INSERT INTO school_students(school_id,student_number,student_name,administrative_class,activation_hash,activation_expires_at)
                VALUES (@school,@number,@name,@class,@hash,UTC_TIMESTAMP(6)+INTERVAL 7 DAY)
                """ : """
                UPDATE school_students SET student_name=@name,administrative_class=@class,
                    activation_hash=@hash,activation_expires_at=UTC_TIMESTAMP(6)+INTERVAL 7 DAY
                WHERE school_id=@school AND student_number=@number AND bound_at IS NULL
                """;
            await using var write = Command(connection, tx, sql,
                ("@school", schoolId), ("@number", row.StudentNumber), ("@name", row.StudentName),
                ("@class", row.AdministrativeClass), ("@hash", SHA256.HashData(code)));
            if (await write.ExecuteNonQueryAsync(ct) != 1)
                throw new InvalidOperationException("Roster row changed during commit.");
            row.ActivationCode = Convert.ToHexString(code);
        }

        await using var history = Command(connection, tx, """
            INSERT INTO school_roster_history(school_id,teacher_id,operation,file_hash,affected_count)
            VALUES (@school,@teacher,@mode,@hash,@count)
            """, ("@school", schoolId), ("@teacher", teacherId), ("@mode", mode),
            ("@hash", fileHash), ("@count", changed.Length));
        await history.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Ok(new { school, rows = changed });
    }

    private static async Task<Dictionary<string, ExistingRow>> LoadAsync(MySqlConnection connection, MySqlTransaction tx,
        long schoolId, string[] numbers, bool commit, CancellationToken ct)
    {
        var result = new Dictionary<string, ExistingRow>(StringComparer.Ordinal);
        if (numbers.Length == 0) return result;
        var parameters = numbers.Select((number, index) => ($"@number{index}", (object)number)).ToArray();
        await using var query = Command(connection, tx, """
            SELECT student_number,student_name,administrative_class,user_id,bound_at,activation_hash
            FROM school_students WHERE school_id=@school AND student_number IN (
            """ + string.Join(",", parameters.Select(parameter => parameter.Item1)) + ")" +
            (commit ? " ORDER BY student_number FOR UPDATE" : ""), parameters);
        query.Parameters.AddWithValue("@school", schoolId);
        await using var reader = await query.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(reader.GetString(0), new ExistingRow(reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3), !reader.IsDBNull(4), Convert.ToHexString((byte[])reader.GetValue(5))));
        return result;
    }

    private static string Classify(RosterRow row, ExistingRow? current, string mode)
    {
        if (current is null) return mode == "import" ? "new" : "missing";
        var same = current.Name == row.StudentName && current.AdministrativeClass == row.AdministrativeClass;
        return mode switch
        {
            "import" => same ? "duplicate" : "conflict",
            _ when current.Bound => "bound",
            "reissue" => same ? "reissue" : "conflict",
            _ => same ? "duplicate" : "correct"
        };
    }

    private static List<RosterRow> Parse(string csv, string mode)
    {
        using var parser = new TextFieldParser(new StringReader(csv.TrimStart('\uFEFF')));
        parser.SetDelimiters(",");
        try
        {
            if (parser.ReadFields() is not { } header || !header.SequenceEqual(Header, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("首行应为 studentNumber,studentName,administrativeClass。");
        }
        catch (MalformedLineException) { throw new ArgumentException("CSV 表头格式错误。"); }

        var rows = new List<RosterRow>();
        var firstByNumber = new Dictionary<string, RosterRow>(StringComparer.Ordinal);
        while (!parser.EndOfData)
        {
            if (rows.Count == MaxRows) throw new ArgumentException("每次最多处理 500 条名单。");
            var line = parser.LineNumber;
            string[]? fields;
            try { fields = parser.ReadFields(); }
            catch (MalformedLineException)
            {
                rows.Add(new RosterRow(line, "", "", "", "invalid"));
                continue;
            }
            if (fields is not [var number, var name, var group] ||
                number.Length is < 1 or > 64 || name.Length is < 1 or > 120 || group.Length is < 1 or > 120 ||
                fields.Any(field => field.Any(char.IsControl)))
            {
                rows.Add(new RosterRow(line, "", "", "", "invalid"));
                continue;
            }
            var row = new RosterRow(line, number, name, group, "pending");
            if (firstByNumber.TryGetValue(number, out var first))
            {
                if (first.StudentName == name && first.AdministrativeClass == group)
                    row.Status = "duplicate";
                else
                    first.Status = row.Status = "conflict";
            }
            else firstByNumber.Add(number, row);
            rows.Add(row);
        }
        if (rows.Count == 0) throw new ArgumentException("名单没有学生记录。");
        if (mode != "import" && rows.Count != 1) throw new ArgumentException("补发与纠错每次处理一条名单。");
        return rows;
    }

    internal static string[]? SelectCommand(MySqlConnectionStringBuilder db, string mode)
    {
        Console.WriteLine($"学校管理 · {mode} · {db.Server}:{db.Port}/{db.Database}");
        Console.WriteLine("1 开通学校    2 签发教师邀请码    3 授予名单权限    4 收回名单权限    0 退出");
        var option = Console.ReadLine()?.Trim();
        if (option is not ("1" or "2" or "3" or "4")) return null;
        Console.WriteLine("学校名称");
        var school = Console.ReadLine()?.Trim();
        if (school is not { Length: >= 1 and <= 120 }) return null;
        var account = "";
        if (option != "1")
        {
            Console.WriteLine("教师账号");
            account = Console.ReadLine()?.Trim();
            if (account is not { Length: >= 1 and <= 64 }) return null;
        }
        var action = option switch
        {
            "1" => "开通学校", "2" => "签发邀请码（替换未兑换的旧码，请私下交付）",
            "3" => "授予名单管理权限", _ => "收回名单管理权限（保留教师身份）"
        };
        Console.WriteLine($"{action} · {school} · {account}。输入 YES 确认，其他输入取消。");
        if (Console.ReadLine() != "YES") return null;
        return option switch
        {
            "1" => ["school-admin", "open", school],
            "2" => ["issue-teacher-invite", school, account],
            "3" => ["school-admin", "grant-roster", school, account],
            _ => ["school-admin", "revoke-roster", school, account]
        };
    }

    internal async Task<int> AdminAsync(string[] args, CancellationToken ct)
    {
        try
        {
            if (args is not [_, var name, ..] || name.Trim().Length is < 1 or > 120)
                throw new ArgumentException("school-admin open <学校> | grant-roster <学校> <账号> | revoke-roster <学校> <账号> | review <学校> <学号> <核对结果> | revoke <学校> <学号> <误绑账号> <原因> [--apply]");
            name = name.Trim();
            await database.EnsureReadyAsync(ct);
            await using var connection = new MySqlConnection(connectionString);
            await connection.OpenAsync(ct);
            if (args is ["open", _])
            {
                await using var open = Command(connection, null, """
                    INSERT INTO schools(name) VALUES (@name) ON DUPLICATE KEY UPDATE id=id
                    """, ("@name", name));
                await open.ExecuteNonQueryAsync(ct);
            }
            else if (args is ["grant-roster" or "revoke-roster", _, var username] && username.Trim().Length is >= 1 and <= 64)
            {
                await using var enable = Command(connection, null, """
                    UPDATE teacher_school_grants g JOIN schools s ON s.id=g.school_id
                    JOIN app_users u ON u.id=g.user_id
                    SET g.can_manage_roster=@enabled
                    WHERE s.name=@name AND u.username=@username AND g.redeemed_at IS NOT NULL AND u.role='Teacher'
                    """, ("@name", name), ("@username", username.Trim()), ("@enabled", args[0] == "grant-roster"));
                if (await enable.ExecuteNonQueryAsync(ct) != 1)
                    throw new ArgumentException("未找到该学校下已兑换授权的教师账号。");
            }
            else if (args is ["review", _, var number, var reason] && number.Trim().Length is >= 1 and <= 64 &&
                reason.Trim().Length is >= 1 and <= 500)
            {
                await using var review = Command(connection, null, """
                    INSERT INTO school_roster_history(school_id,operation,affected_count,roster_id,operator_name,reason)
                    SELECT r.school_id,'review',0,r.id,@operator,@reason
                    FROM school_students r JOIN schools s ON s.id=r.school_id
                    WHERE s.name=@name AND r.student_number=@number AND r.bound_at IS NOT NULL
                    """, ("@name", name), ("@number", number.Trim()), ("@operator", Environment.UserName), ("@reason", reason.Trim()));
                if (await review.ExecuteNonQueryAsync(ct) != 1)
                    throw new ArgumentException("未找到已绑定的名单记录。");
            }
            else if (args[0] == "revoke")
            {
                var apply = args.LastOrDefault() == "--apply";
                var fields = apply ? args[..^1] : args;
                if (fields is not [_, _, var studentNumber, var account, var cause] ||
                    studentNumber.Trim().Length is < 1 or > 64 || account.Trim().Length is < 1 or > 64 ||
                    cause.Trim().Length is < 1 or > 500)
                    throw new ArgumentException("school-admin revoke <学校> <学号> <误绑账号> <原因> [--apply]");
                await RevokeAsync(connection, name, studentNumber.Trim(), account.Trim(), cause.Trim(), apply, ct);
                Console.WriteLine(apply ? "APPLIED" : "PREVIEW");
                return 0;
            }
            else throw new ArgumentException("学校管理命令或参数无效。");
            Console.WriteLine("OK");
            return 0;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static async Task RevokeAsync(MySqlConnection connection, string school, string number,
        string account, string reason, bool apply, CancellationToken ct)
    {
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await ClassAdministration.LockAsync(connection, tx, ct);
        await using var accountQuery = Command(connection, tx,
            "SELECT id FROM app_users WHERE username=@account AND role='Student' FOR UPDATE", ("@account", account));
        if (await accountQuery.ExecuteScalarAsync(ct) is not long userId)
            throw new ArgumentException("未找到指定的学生账号。");

        await using var bound = Command(connection, tx, """
            SELECT r.id, r.school_id, r.bound_at
            FROM school_students r JOIN schools s ON s.id=r.school_id
            WHERE s.name=@school AND r.student_number=@number AND r.user_id=@user AND r.bound_at IS NOT NULL
            FOR UPDATE
            """, ("@school", school), ("@number", number), ("@user", userId));
        long rosterId, schoolId;
        DateTime boundAt;
        await using (var reader = await bound.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
                throw new ArgumentException("该学校和学号当前未绑定到指定账号。");
            rosterId = reader.GetInt64(0);
            schoolId = reader.GetInt64(1);
            boundAt = reader.GetDateTime(2);
        }

        const string affectedAssignments = """
            FROM exam_assignments a JOIN exams e ON e.id=a.exam_id
            WHERE e.school_id=@school AND a.user_id=@user AND a.access_revoked_at IS NULL
              AND TIMESTAMPADD(SECOND,UNIX_TIMESTAMP(e.created_at),'1970-01-01 00:00:00') + INTERVAL 1 SECOND > @bound
            """;
        await using var assignments = Command(connection, tx, "SELECT COUNT(*) " + affectedAssignments,
            ("@school", schoolId), ("@user", userId), ("@bound", boundAt));
        var affected = Convert.ToInt32(await assignments.ExecuteScalarAsync(ct));
        Console.WriteLine($"受影响的考试分配数 {affected}");
        if (!apply) return;

        var revokeHash = SHA256.HashData(RandomNumberGenerator.GetBytes(32));
        await using var revoke = Command(connection, tx, """
            UPDATE exam_assignments a JOIN exams e ON e.id=a.exam_id
            SET a.access_revoked_at=UTC_TIMESTAMP(6)
            WHERE e.school_id=@school AND a.user_id=@user AND a.access_revoked_at IS NULL
              AND TIMESTAMPADD(SECOND,UNIX_TIMESTAMP(e.created_at),'1970-01-01 00:00:00') + INTERVAL 1 SECOND > @bound;
            DELETE m FROM class_members m JOIN classes c ON c.id=m.class_id
            WHERE c.school_id=@school AND m.user_id=@user;
            UPDATE school_students
            SET user_id=NULL,bound_at=NULL,activation_hash=@hash,activation_expires_at=NULL
            WHERE id=@roster;
            INSERT INTO school_roster_history
                (school_id,operation,affected_count,roster_id,former_user_id,operator_name,reason)
            VALUES (@school,'revoke',@affected,@roster,@user,@operator,@reason);
            """, ("@school", schoolId), ("@user", userId), ("@bound", boundAt), ("@hash", revokeHash),
            ("@roster", rosterId), ("@affected", affected), ("@operator", Environment.UserName), ("@reason", reason));
        await revoke.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static MySqlCommand Command(MySqlConnection connection, MySqlTransaction? tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        var command = new MySqlCommand(sql, connection, tx);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return command;
    }

    private sealed record RosterRequest(string? Csv, string? Mode, string? Review);
    private sealed record ExistingRow(string Name, string AdministrativeClass, long? UserId, bool Bound, string Hash);
    private sealed class RosterRow(long line, string studentNumber, string studentName, string administrativeClass, string status)
    {
        public long Line { get; } = line;
        public string StudentNumber { get; } = studentNumber;
        public string StudentName { get; } = studentName;
        public string AdministrativeClass { get; } = administrativeClass;
        public string Status { get; set; } = status;
        public string? ActivationCode { get; set; }
    }
}
