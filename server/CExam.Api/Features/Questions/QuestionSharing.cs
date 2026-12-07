using MySqlConnector;

internal static class QuestionSharing
{
    // Scope queries use q as the question alias. The teacher id parameter is @teacher.
    internal const string TeacherCanUse = """
        (((q.owner_id=@teacher OR q.owner_id IS NULL) AND NOT EXISTS (
            SELECT 1 FROM question_shares own_scope WHERE own_scope.question_id=q.id AND own_scope.class_id IS NOT NULL
        )) OR EXISTS (
            SELECT 1 FROM question_shares qs
            JOIN teacher_school_grants tg ON tg.school_id=qs.school_id AND tg.redeemed_at IS NOT NULL
            LEFT JOIN classes sc ON sc.id=qs.class_id
            WHERE qs.question_id=q.id AND tg.user_id=@teacher
              AND (qs.class_id IS NULL OR (sc.teacher_id=@teacher AND sc.is_open))
        ))
        """;

    internal const string StudentCanPractice = """
        q.is_published AND (q.visibility='PublicPractice' OR EXISTS (
            SELECT 1 FROM question_shares qs
            JOIN school_students ss ON ss.school_id=qs.school_id AND ss.user_id=@user
            WHERE qs.question_id=q.id AND qs.student_practice AND (
                qs.class_id IS NULL OR EXISTS (
                    SELECT 1 FROM class_members cm JOIN classes sc ON sc.id=cm.class_id
                    WHERE cm.class_id=qs.class_id AND cm.user_id=@user AND sc.is_open
                )
            )
        ))
        """;

    internal sealed record Change(string? Scope, long? ClassId, bool StudentPractice, bool OfflineDownload);

    internal static async Task<IResult> SetAsync(string connectionString, ExamDatabase database, IConfiguration configuration,
        long teacherId, long questionId, Change request, CancellationToken ct)
    {
        if (request.Scope is not ("School" or "Class" or "Remove") ||
            (request.Scope == "Class" ? request.ClassId is null or <= 0 : request.ClassId.HasValue) ||
            request.OfflineDownload && (request.Scope != "Class" || !request.StudentPractice))
            return Results.BadRequest(new { message = "请检查共享范围和下载设置。" });
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await ClassAdministration.LockAsync(connection, transaction, ct);
        using var lookup = new MySqlCommand("""
            SELECT actor.school_id, q.owner_id, q.question_type, q.is_published, q.visibility,
                   COALESCE(NULLIF(JSON_UNQUOTE(JSON_EXTRACT(q.definition,'$.scoringMode')),''),'Automatic'),
                   qs.class_id, qs.school_id, author.school_id
            FROM questions q
            JOIN teacher_school_grants actor ON actor.user_id=@teacher AND actor.redeemed_at IS NOT NULL
            JOIN app_users u ON u.id=actor.user_id AND u.disabled_at IS NULL
            LEFT JOIN teacher_school_grants author ON author.user_id=q.owner_id AND author.redeemed_at IS NOT NULL
            LEFT JOIN question_shares qs ON qs.question_id=q.id
            WHERE q.id=@question AND q.owner_id IS NOT NULL FOR UPDATE OF q
            """, connection, transaction);
        lookup.Parameters.AddWithValue("@teacher", teacherId);
        lookup.Parameters.AddWithValue("@question", questionId);
        await using var row = await lookup.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return Results.NotFound();
        var school = row.GetInt64(0);
        var owner = row.GetInt64(1);
        var type = row.GetString(2);
        var canPublish = row.GetBoolean(3) && row.GetString(4) != QuestionVisibilities.PublicPractice;
        var automatic = row.GetString(5) == ExamQuestionTypes.Automatic;
        var existingClass = row.IsDBNull(6) ? (long?)null : row.GetInt64(6);
        var existingSchool = row.IsDBNull(7) ? (long?)null : row.GetInt64(7);
        var authorSchool = row.IsDBNull(8) ? (long?)null : row.GetInt64(8);
        await row.DisposeAsync();
        var administrator = configuration.GetSection("QuestionBank:Administrators").Get<long[]>()?.Contains(teacherId) == true;
        if (existingSchool.HasValue)
        {
            var mayManage = existingSchool == school && (existingClass.HasValue
                ? await OwnsClassAsync(connection, transaction, teacherId, school, existingClass.Value, false, ct)
                : administrator);
            if (!mayManage) return Results.NotFound();
            if (request.Scope != "Remove" && request.ClassId != existingClass)
                return Results.Conflict(new { message = "请先撤回原共享，再指定新的共享范围。" });
        }
        if (request.Scope != "Remove")
        {
            if (!canPublish || request.StudentPractice && type == ExamQuestionTypes.Program && !automatic ||
                request.OfflineDownload && type != ExamQuestionTypes.SingleChoice)
                return Results.BadRequest(new { message = "仅可共享已发布的非公开题，程序练习须为自动评分，离线包仅含单选。" });
            if (request.Scope == "School" && (!administrator || authorSchool != school) ||
                request.Scope == "Class" && ((!existingSchool.HasValue && owner != teacherId) ||
                    !await OwnsClassAsync(connection, transaction, teacherId, school, request.ClassId!.Value, true, ct)))
                return Results.NotFound();
        }
        else if (!existingSchool.HasValue) return Results.NotFound();

        using var save = new MySqlCommand(request.Scope == "Remove"
            ? "DELETE FROM question_shares WHERE question_id=@question"
            : """
              INSERT INTO question_shares(question_id,school_id,class_id,student_practice,offline_download)
              VALUES (@question,@school,@class,@practice,@offline)
              ON DUPLICATE KEY UPDATE student_practice=@practice,offline_download=@offline
              """, connection, transaction);
        save.Parameters.AddWithValue("@question", questionId);
        save.Parameters.AddWithValue("@school", school);
        save.Parameters.AddWithValue("@class", request.ClassId);
        save.Parameters.AddWithValue("@practice", request.StudentPractice);
        save.Parameters.AddWithValue("@offline", request.OfflineDownload);
        await save.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<bool> OwnsClassAsync(MySqlConnection connection, MySqlTransaction transaction,
        long teacher, long school, long classId, bool requireOpen, CancellationToken ct)
    {
        using var command = new MySqlCommand("""
            SELECT id FROM classes WHERE id=@class AND teacher_id=@teacher AND school_id=@school AND (NOT @requireOpen OR is_open)
            """, connection, transaction);
        command.Parameters.AddWithValue("@class", classId);
        command.Parameters.AddWithValue("@teacher", teacher);
        command.Parameters.AddWithValue("@school", school);
        command.Parameters.AddWithValue("@requireOpen", requireOpen);
        return await command.ExecuteScalarAsync(ct) is not null;
    }
}
