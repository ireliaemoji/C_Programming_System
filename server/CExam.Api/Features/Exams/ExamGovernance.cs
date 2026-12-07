using System.Security.Claims;
using MySqlConnector;

internal sealed class ExamGovernance(string connectionString, ExamDatabase database)
{
    internal static void Map(RouteGroupBuilder teacher, RouteGroupBuilder api)
    {
        teacher.MapPost("/exams/{id:long}/void", (long id, ChangeInput input, ClaimsPrincipal user, ExamGovernance store, CancellationToken ct) =>
            store.RequestAsync(user.UserId(), id, null, input, ct));
        teacher.MapPost("/exams/{id:long}/attempts/{attemptId:long}/correction",
            (long id, long attemptId, ChangeInput input, ClaimsPrincipal user, ExamGovernance store, CancellationToken ct) =>
                store.RequestAsync(user.UserId(), id, attemptId, input, ct));
        teacher.MapPut("/exams/{id:long}/event-retention-hold", async (long id, HoldInput input, ClaimsPrincipal user, ExamGovernance store, CancellationToken ct) =>
        {
            if (input.Hold is not bool hold) return Results.BadRequest(new { message = "请选择暂停或恢复清理。" });
            await using var connection = await store.OpenAsync(ct);
            using var command = new MySqlCommand("UPDATE exams SET event_retention_hold=@hold WHERE id=@exam AND responsible_teacher_id=@user", connection);
            command.Parameters.AddWithValue("@hold", hold);
            command.Parameters.AddWithValue("@exam", id);
            command.Parameters.AddWithValue("@user", user.UserId());
            return await command.ExecuteNonQueryAsync(ct) == 1 ? Results.Ok() : Results.NotFound();
        });
        api.MapGet("/exam-result-reviews", async (ClaimsPrincipal user, ExamGovernance store, CancellationToken ct) =>
            Results.Ok(await store.ListAsync(user.UserId(), ct)));
        api.MapGet("/exam-result-reviews/{id:long}/evidence", async (long id, HttpContext http, ClaimsPrincipal user, ExamGovernance store, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return await store.ReadEvidenceAsync(user.UserId(), id, ct);
        }).RequireAuthorization("Teacher");
        api.MapPost("/exam-result-reviews/{id:long}", (long id, ReviewInput input, ClaimsPrincipal user, ExamGovernance store, CancellationToken ct) =>
            input.Approve is bool approve ? store.ReviewAsync(user.UserId(), id, approve, ct)
                : Task.FromResult(Results.BadRequest(new { message = "请选择批准或驳回。" })));
    }

    private async Task<IResult> RequestAsync(long actor, long exam, long? attempt, ChangeInput input, CancellationToken ct)
    {
        var reason = input.Reason?.Trim();
        var category = input.PublicCategory?.Trim();
        var note = input.PublicNote?.Trim();
        if (reason is not { Length: > 0 and <= 1000 } || category?.Length > 40 || note?.Length > 500 ||
            (attempt.HasValue && input.Score is null && input.IsInvalid is null))
            return Results.BadRequest(new { message = "请填写有效的变更内容和原因。" });

        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var state = await LockExamAsync(connection, transaction, exam, ct);
        if (state is null || state.Owner != actor) return Results.NotFound();
        if (state.Voided || (attempt.HasValue && !state.Published)) return Results.Conflict();
        if (state.Published && state.School is null)
            return Results.Conflict(new { message = "已开放成绩的考试需要所属学校授权复核。" });
        using var pending = new MySqlCommand("""
            SELECT 1 FROM exam_result_changes WHERE exam_id=@exam AND attempt_id <=> @attempt AND status='Pending' LIMIT 1
            """, connection, transaction);
        pending.Parameters.AddWithValue("@exam", exam);
        pending.Parameters.AddWithValue("@attempt", attempt);
        if (await pending.ExecuteScalarAsync(ct) is not null)
            return Results.Conflict(new { message = "已有待复核申请。" });

        int? oldScore = null;
        bool? oldInvalid = null;
        if (attempt.HasValue)
        {
            using var lookup = new MySqlCommand($"""
                SELECT COALESCE(t.published_score_override,t.total_score), t.invalid_reason IS NOT NULL,
                    (SELECT COALESCE(SUM(points),0) FROM exam_questions WHERE exam_id=@exam),
                    EXISTS (SELECT 1 FROM exam_answers a WHERE a.attempt_id=t.id AND a.judge_status='Pending'),
                    EXISTS ({AttemptScore.PendingGrading}), t.published_score_override IS NOT NULL
                FROM exam_attempts t JOIN exam_assignments a ON a.exam_id=t.exam_id AND a.user_id=t.user_id
                WHERE t.id=@attempt AND t.exam_id=@exam AND t.status='Submitted' AND a.access_revoked_at IS NULL FOR UPDATE
                """, connection, transaction);
            lookup.Parameters.AddWithValue("@exam", exam);
            lookup.Parameters.AddWithValue("@attempt", attempt);
            await using var reader = await lookup.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return Results.NotFound();
            oldScore = reader.IsDBNull(0) ? null : reader.GetInt32(0);
            oldInvalid = reader.GetBoolean(1);
            if (input.Score is int score && (score < 0 || score > reader.GetInt64(2))) return Results.BadRequest();
            if (input.IsInvalid == false && ((input.Score ?? oldScore) is null || reader.GetBoolean(3) ||
                (input.Score is null && reader.GetBoolean(4) && !reader.GetBoolean(5))))
                return Results.Conflict(new { message = "恢复有效时须有可用成绩，且评测已结束。" });
        }

        using var insert = new MySqlCommand("""
            INSERT INTO exam_result_changes(exam_id,attempt_id,requested_by,action,reason,public_note,public_category,
                old_score,new_score,old_invalid,new_invalid,status,requested_at,reviewed_at,reviewed_by)
            VALUES(@exam,@attempt,@actor,@action,@reason,@note,@category,@oldScore,@newScore,@oldInvalid,@newInvalid,
                @status,UTC_TIMESTAMP(6),IF(@status='Approved',UTC_TIMESTAMP(6),NULL),IF(@status='Approved',@actor,NULL));
            SELECT LAST_INSERT_ID();
            """, connection, transaction);
        insert.Parameters.AddWithValue("@exam", exam);
        insert.Parameters.AddWithValue("@attempt", attempt);
        insert.Parameters.AddWithValue("@actor", actor);
        insert.Parameters.AddWithValue("@action", attempt.HasValue ? "Correction" : "Void");
        insert.Parameters.AddWithValue("@reason", reason);
        insert.Parameters.AddWithValue("@note", note);
        insert.Parameters.AddWithValue("@category", category);
        insert.Parameters.AddWithValue("@oldScore", oldScore);
        insert.Parameters.AddWithValue("@newScore", input.Score);
        insert.Parameters.AddWithValue("@oldInvalid", oldInvalid);
        insert.Parameters.AddWithValue("@newInvalid", input.IsInvalid);
        insert.Parameters.AddWithValue("@status", state.Published ? "Pending" : "Approved");
        var id = Convert.ToInt64(await insert.ExecuteScalarAsync(ct));
        if (!state.Published) await ApplyVoidAsync(connection, transaction, exam, note, ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(new { id, pending = state.Published });
    }

    private async Task<IResult> ReviewAsync(long actor, long request, bool approve, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        using var examLookup = new MySqlCommand("""
            SELECT r.exam_id FROM exam_result_changes r JOIN exams e ON e.id=r.exam_id
            JOIN school_reviewers g ON g.school_id=e.school_id AND g.user_id=@actor
            WHERE r.id=@id AND r.requested_by<>@actor
            """, connection, transaction);
        examLookup.Parameters.AddWithValue("@actor", actor);
        examLookup.Parameters.AddWithValue("@id", request);
        if (await examLookup.ExecuteScalarAsync(ct) is not long exam) return Results.NotFound();
        var state = await LockExamAsync(connection, transaction, exam, ct);
        if (state is null) return Results.NotFound();
        using var lookup = new MySqlCommand("""
            SELECT r.attempt_id,r.reason,r.public_note,r.public_category,r.old_score,r.new_score,r.old_invalid,r.new_invalid
            FROM exam_result_changes r JOIN exams e ON e.id=r.exam_id
            JOIN school_reviewers g ON g.school_id=e.school_id AND g.user_id=@actor
            WHERE r.id=@id AND r.status='Pending' AND r.requested_by<>@actor FOR UPDATE
            """, connection, transaction);
        lookup.Parameters.AddWithValue("@id", request);
        lookup.Parameters.AddWithValue("@actor", actor);
        await using var reader = await lookup.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return Results.Conflict();
        var attempt = reader.IsDBNull(0) ? (long?)null : reader.GetInt64(0);
        var reason = reader.GetString(1);
        var note = ExamDbValues.NullableText(reader, 2);
        var category = ExamDbValues.NullableText(reader, 3);
        var oldScore = reader.IsDBNull(4) ? (int?)null : reader.GetInt32(4);
        var score = reader.IsDBNull(5) ? (int?)null : reader.GetInt32(5);
        var oldInvalid = !reader.IsDBNull(6) && reader.GetBoolean(6);
        var invalid = reader.IsDBNull(7) ? (bool?)null : reader.GetBoolean(7);
        await reader.DisposeAsync();
        if (approve)
        {
            if (state.Voided || !state.Published) return Results.Conflict();
            if (attempt.HasValue)
            {
                using var correction = new MySqlCommand("""
                    UPDATE exam_attempts t JOIN exam_assignments a ON a.exam_id=t.exam_id AND a.user_id=t.user_id
                    SET t.published_score_override=COALESCE(@score,t.published_score_override),
                        t.invalid_reason=CASE WHEN @invalid IS NULL THEN t.invalid_reason WHEN @invalid THEN @reason ELSE NULL END,
                        t.invalid_category=CASE WHEN @invalid IS NULL THEN t.invalid_category WHEN @invalid THEN @category ELSE NULL END,
                        t.invalid_public_note=CASE WHEN @invalid IS NULL THEN t.invalid_public_note WHEN @invalid THEN @note ELSE NULL END,
                        t.corrected_at=UTC_TIMESTAMP(6)
                    WHERE t.id=@attempt AND t.exam_id=@exam AND t.status='Submitted' AND a.access_revoked_at IS NULL
                        AND (COALESCE(t.published_score_override,t.total_score) <=> @oldScore)
                        AND (t.invalid_reason IS NOT NULL)=@oldInvalid
                        AND (@invalid IS NULL OR @invalid OR NOT EXISTS
                            (SELECT 1 FROM exam_answers a2 WHERE a2.attempt_id=t.id AND a2.judge_status='Pending'))
                    """, connection, transaction);
                correction.Parameters.AddWithValue("@exam", exam);
                correction.Parameters.AddWithValue("@attempt", attempt);
                correction.Parameters.AddWithValue("@score", score);
                correction.Parameters.AddWithValue("@oldScore", oldScore);
                correction.Parameters.AddWithValue("@oldInvalid", oldInvalid);
                correction.Parameters.AddWithValue("@invalid", invalid);
                correction.Parameters.AddWithValue("@reason", reason);
                correction.Parameters.AddWithValue("@category", string.IsNullOrWhiteSpace(category) ? "答卷复核" : category);
                correction.Parameters.AddWithValue("@note", string.IsNullOrWhiteSpace(note) ? "如需复核，请联系课程教师。" : note);
                if (await correction.ExecuteNonQueryAsync(ct) != 1)
                    return Results.Conflict(new { message = "答卷已变更，请重新核对后提交。" });
                await GradeExportRegister.NotifyAsync(connection, transaction, "Replace", request, attempt, null, ct);
            }
            else await ApplyVoidAsync(connection, transaction, exam, note, ct);
        }
        using var decision = new MySqlCommand("""
            UPDATE exam_result_changes SET status=@status,reviewed_by=@actor,reviewed_at=UTC_TIMESTAMP(6) WHERE id=@id
            """, connection, transaction);
        decision.Parameters.AddWithValue("@id", request);
        decision.Parameters.AddWithValue("@actor", actor);
        decision.Parameters.AddWithValue("@status", approve ? "Approved" : "Rejected");
        await decision.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok();
    }

    private async Task<IResult> ReadEvidenceAsync(long actor, long review, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        using var command = new MySqlCommand("""
            SELECT t.id,COALESCE(t.published_score_override,t.total_score),q.sort_order,a.answer_text
            FROM exam_result_changes r
            JOIN exams e ON e.id=r.exam_id
            JOIN school_reviewers g ON g.school_id=e.school_id AND g.user_id=@actor
            JOIN exam_attempts t ON t.id=r.attempt_id AND t.exam_id=e.id
            LEFT JOIN exam_questions q ON q.exam_id=e.id AND q.question_type='Program' AND e.answers_expired_at IS NULL
            LEFT JOIN exam_answers a ON a.attempt_id=t.id AND a.question_id=q.question_id
            WHERE r.id=@review AND r.status='Pending' AND r.requested_by<>@actor
            ORDER BY q.sort_order
            """, connection);
        command.Parameters.AddWithValue("@actor", actor);
        command.Parameters.AddWithValue("@review", review);
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return Results.NotFound();
        var score = row.IsDBNull(1) ? (int?)null : row.GetInt32(1);
        var programs = new List<ReviewProgram>();
        do
        {
            if (!row.IsDBNull(3)) programs.Add(new(row.GetInt32(2), row.GetString(3)));
        } while (await row.ReadAsync(ct));
        return Results.Ok(new { score, programs });
    }

    private sealed record ReviewProgram(int QuestionNumber, string Source);

    private async Task<List<ReviewRow>> ListAsync(long actor, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        using var command = new MySqlCommand("""
            SELECT r.id,r.exam_id,e.title,r.attempt_id,r.action,r.reason,r.public_note,r.public_category,r.old_score,r.new_score,
                r.old_invalid,r.new_invalid,r.status,
                g.user_id IS NOT NULL AND r.requested_by<>@actor AND r.status='Pending',
                r.old_score IS NOT NULL, r.new_score IS NOT NULL,
                CASE WHEN r.new_invalid IS NULL THEN '' WHEN r.new_invalid THEN '判为无效' ELSE '恢复有效' END,
                student.username
            FROM exam_result_changes r JOIN exams e ON e.id=r.exam_id
            LEFT JOIN school_reviewers g ON g.school_id=e.school_id AND g.user_id=@actor
            LEFT JOIN exam_attempts t ON t.id=r.attempt_id AND t.exam_id=r.exam_id
            LEFT JOIN app_users student ON student.id=t.user_id
            WHERE r.requested_by=@actor OR (g.user_id IS NOT NULL AND r.status='Pending')
            ORDER BY (r.status='Pending') DESC,r.id DESC LIMIT 100
            """, connection);
        command.Parameters.AddWithValue("@actor", actor);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<ReviewRow>();
        while (await reader.ReadAsync(ct))
            rows.Add(new(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetInt64(3),
                reader.GetString(4), reader.GetString(5), ExamDbValues.NullableText(reader, 6), ExamDbValues.NullableText(reader, 7),
                reader.IsDBNull(8) ? null : reader.GetInt32(8), reader.IsDBNull(9) ? null : reader.GetInt32(9),
                reader.IsDBNull(10) ? null : reader.GetBoolean(10), reader.IsDBNull(11) ? null : reader.GetBoolean(11), reader.GetString(12),
                reader.GetBoolean(13), reader.GetBoolean(14), reader.GetBoolean(15), reader.GetString(16),
                ExamDbValues.NullableText(reader, 17)));
        return rows;
    }

    private static async Task ApplyVoidAsync(MySqlConnection connection, MySqlTransaction transaction, long exam, string? note, CancellationToken ct)
    {
        using var command = new MySqlCommand("""
            UPDATE exams SET voided_at=UTC_TIMESTAMP(6),void_public_note=@note,
                end_at=LEAST(COALESCE(end_at,UTC_TIMESTAMP(6)),UTC_TIMESTAMP(6)) WHERE id=@exam;
            UPDATE exam_result_changes SET status='Cancelled',reviewed_at=UTC_TIMESTAMP(6)
                WHERE exam_id=@exam AND action='Correction' AND status='Pending';
            """, connection, transaction);
        command.Parameters.AddWithValue("@exam", exam);
        command.Parameters.AddWithValue("@note", string.IsNullOrWhiteSpace(note) ? "补考安排请联系课程教师。" : note);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task<ExamState?> LockExamAsync(MySqlConnection connection, MySqlTransaction transaction, long exam, CancellationToken ct)
    {
        using var command = new MySqlCommand("SELECT responsible_teacher_id,school_id,grades_published,voided_at IS NOT NULL FROM exams WHERE id=@exam FOR UPDATE", connection, transaction);
        command.Parameters.AddWithValue("@exam", exam);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new(reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetInt64(1),
            reader.GetBoolean(2), reader.GetBoolean(3)) : null;
    }

    internal async Task<MySqlConnection> OpenAsync(CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        var connection = new MySqlConnection(connectionString);
        try { await connection.OpenAsync(ct); return connection; }
        catch { await connection.DisposeAsync(); throw; }
    }

    private sealed record ExamState(long Owner, long? School, bool Published, bool Voided);
    private sealed record ChangeInput(string? Reason, string? PublicCategory, string? PublicNote, int? Score, bool? IsInvalid);
    private sealed record ReviewInput(bool? Approve);
    private sealed record HoldInput(bool? Hold);
    private sealed record ReviewRow(long Id, long ExamId, string Title, long? AttemptId, string Action, string Reason, string? PublicNote,
        string? PublicCategory, int? OldScore, int? NewScore, bool? OldInvalid, bool? NewInvalid, string Status, bool CanReview,
        bool HasOldScore, bool HasNewScore, string Validity, string? StudentUsername);
}
