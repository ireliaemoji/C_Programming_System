using System.Globalization;
using System.Security.Claims;
using MySqlConnector;

internal sealed class ExamEvents(string connectionString, ExamDatabase database)
{
    private const int BatchSize = 50;
    private const int PageSize = 50;
    private const int UploadGraceHours = 24;

    internal static void Map(RouteGroupBuilder teacher, RouteGroupBuilder api)
    {
        api.MapPost("/exam-attempts/{id:long}/events", async (long id, EventBatch batch, ClaimsPrincipal user, ExamEvents store, CancellationToken ct) =>
            await store.AcceptAsync(id, user.UserId(), user.FindFirstValue(AccountAuthentication.SessionClaim), batch, ct))
            .RequireAuthorization("Student")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(32 * 1024));

        teacher.MapGet("/attempts/{id:long}/events", (long id, long? after, ClaimsPrincipal user, ExamEvents store, CancellationToken ct) =>
            store.ReadAsync(id, user.UserId(), after ?? 0, ct));
    }

    private async Task<IResult> AcceptAsync(long attempt, long student, string? session, EventBatch batch, CancellationToken ct)
    {
        if (session is null) return Results.Unauthorized();
        if (batch.Events is not { Length: <= BatchSize } events)
            return Results.BadRequest(new { message = "每批最多 50 条考试事件。" });

        var parsed = new List<ParsedEvent>(events.Length);
        foreach (var item in events)
        {
            if (item is null ||
                !Guid.TryParseExact(item.EventId, "N", out var eventId) ||
                !Guid.TryParseExact(item.ClientSession, "N", out var clientSession) ||
                item.Sequence <= 0 ||
                item.Kind is not ("focus_lost" or "focus_restored" or "background" or "foreground" or "network_lost" or "network_restored") ||
                !DateTimeOffset.TryParseExact(item.OccurredAt, "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var occurred) ||
                occurred.UtcDateTime.Year < 1000)
                return Results.BadRequest(new { message = "考试事件格式无效。" });
            parsed.Add(new(eventId.ToString("N"), clientSession.ToString("N"), item.Sequence, item.Kind, occurred.UtcDateTime));
        }

        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        await using var check = new MySqlCommand("""
            SELECT a.write_session_hash,
                   a.status='Submitted' OR COALESCE(e.end_at<=UTC_TIMESTAMP(6),FALSE),
                   CASE WHEN a.submitted_at IS NOT NULL AND e.end_at IS NOT NULL THEN LEAST(a.submitted_at,e.end_at)
                        ELSE COALESCE(a.submitted_at,e.end_at) END
            FROM exam_attempts a
            JOIN exams e ON e.id=a.exam_id AND e.is_published=TRUE AND e.voided_at IS NULL
            JOIN exam_assignments ea ON ea.exam_id=e.id AND ea.user_id=a.user_id AND ea.access_revoked_at IS NULL
            WHERE a.id=@attempt AND a.user_id=@student FOR UPDATE
            """, connection, tx);
        check.Parameters.AddWithValue("@attempt", attempt);
        check.Parameters.AddWithValue("@student", student);
        DateTime? closedAt;
        bool ended;
        await using (var row = await check.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return Results.NotFound();
            ended = row.GetBoolean(1);
            if (!ended && !string.Equals(ExamDbValues.NullableText(row, 0), session, StringComparison.Ordinal))
                return Results.Conflict(new { code = "attempt_session_changed" });
            closedAt = row.IsDBNull(2) ? null : row.GetDateTime(2);
        }

        if (ended && closedAt.HasValue)
        {
            await using var clock = new MySqlCommand("SELECT UTC_TIMESTAMP(6) > DATE_ADD(@closed, INTERVAL @hours HOUR)", connection, tx);
            clock.Parameters.AddWithValue("@closed", closedAt.Value);
            clock.Parameters.AddWithValue("@hours", UploadGraceHours);
            if (Convert.ToBoolean(await clock.ExecuteScalarAsync(ct)))
                return Results.Problem(statusCode: 410, title: "考试事件补传期限已结束。");
        }

        if (parsed.Count != 0)
        {
            await using var insert = new MySqlCommand("""
                INSERT INTO exam_attempt_events(attempt_id,event_id,client_session,sequence_number,kind,occurred_at,received_at,received_after_close)
                VALUES
                """ + string.Join(",", parsed.Select((_, i) => $"(@attempt,@id{i},@session{i},@seq{i},@kind{i},@time{i},UTC_TIMESTAMP(6),@late)")) +
                " ON DUPLICATE KEY UPDATE id=id", connection, tx);
            insert.Parameters.AddWithValue("@attempt", attempt);
            insert.Parameters.AddWithValue("@late", ended);
            for (var i = 0; i < parsed.Count; i++)
            {
                var item = parsed[i];
                insert.Parameters.AddWithValue($"@id{i}", item.EventId);
                insert.Parameters.AddWithValue($"@session{i}", item.ClientSession);
                insert.Parameters.AddWithValue($"@seq{i}", item.Sequence);
                insert.Parameters.AddWithValue($"@kind{i}", item.Kind);
                insert.Parameters.AddWithValue($"@time{i}", item.OccurredAt);
            }
            await insert.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new { ended });
    }

    private async Task<IResult> ReadAsync(long attempt, long teacher, long after, CancellationToken ct)
    {
        if (after < 0) return Results.BadRequest();
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT a.id FROM exam_attempts a JOIN exams e ON e.id=a.exam_id WHERE a.id=@attempt AND e.responsible_teacher_id=@teacher;
            SELECT ev.id,ev.client_session,ev.sequence_number,ev.kind,ev.occurred_at,ev.received_at,ev.received_after_close
            FROM exam_attempt_events ev
            JOIN exam_attempts a ON a.id=ev.attempt_id
            JOIN exams e ON e.id=a.exam_id
            WHERE ev.attempt_id=@attempt AND e.responsible_teacher_id=@teacher AND ev.id>@after
            ORDER BY ev.id LIMIT @limit;
            """, connection);
        command.Parameters.AddWithValue("@attempt", attempt);
        command.Parameters.AddWithValue("@teacher", teacher);
        command.Parameters.AddWithValue("@after", after);
        command.Parameters.AddWithValue("@limit", PageSize + 1);
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return Results.NotFound();
        await row.NextResultAsync(ct);
        var items = new List<TimelineEvent>();
        while (await row.ReadAsync(ct))
            items.Add(new(row.GetInt64(0), row.GetString(1), row.GetInt64(2), row.GetString(3),
                DateTime.SpecifyKind(row.GetDateTime(4), DateTimeKind.Utc), DateTime.SpecifyKind(row.GetDateTime(5), DateTimeKind.Utc), row.GetBoolean(6)));
        var next = items.Count > PageSize ? items[PageSize - 1].Id : 0;
        if (next != 0) items.RemoveAt(PageSize);
        return Results.Ok(new { items, next });
    }

    private sealed record EventBatch(EventInput[]? Events);
    private sealed record EventInput(string? EventId, string? ClientSession, long Sequence, string? Kind, string? OccurredAt);
    private sealed record ParsedEvent(string EventId, string ClientSession, long Sequence, string Kind, DateTime OccurredAt);
    private sealed record TimelineEvent(long Id, string ClientSession, long Sequence, string Kind, DateTime OccurredAt,
        DateTime ReceivedAt, bool ReceivedAfterClose);
}
