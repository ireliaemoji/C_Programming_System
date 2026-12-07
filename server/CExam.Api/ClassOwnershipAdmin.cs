using MySqlConnector;

internal static class ClassOwnershipAdmin
{
    internal static async Task<int> RunAsync(ExamGovernance store, string[] args)
    {
        var apply = args is [_, _, _, _, "--apply"];
        if ((!apply && args.Length != 4) || !long.TryParse(args[0], out var schoolId) ||
            !long.TryParse(args[1], out var classId) || args[3].Trim().Length is < 1 or > 1000)
        {
            Console.Error.WriteLine("operations-admin transfer-class <school-id> <class-id> <successor-username> <reason> [--apply]");
            return 1;
        }

        await using var connection = await store.OpenAsync(CancellationToken.None);
        await using var transaction = await connection.BeginTransactionAsync();
        await ClassAdministration.LockAsync(connection, transaction, CancellationToken.None);
        using var lookup = new MySqlCommand("""
            SELECT c.teacher_id,u.id FROM classes c
            JOIN teacher_school_grants g ON g.school_id=c.school_id AND g.redeemed_at IS NOT NULL
            JOIN app_users u ON u.id=g.user_id AND u.role='Teacher' AND u.disabled_at IS NULL
            WHERE c.id=@class AND c.school_id=@school AND u.username=@teacher AND u.id<>c.teacher_id
            FOR UPDATE
            """, connection, transaction);
        lookup.Parameters.AddWithValue("@class", classId);
        lookup.Parameters.AddWithValue("@school", schoolId);
        lookup.Parameters.AddWithValue("@teacher", args[2]);
        long previous, next;
        await using (var row = await lookup.ExecuteReaderAsync())
        {
            if (!await row.ReadAsync())
            {
                Console.Error.WriteLine("Class or eligible successor does not match the specified school.");
                return 1;
            }
            previous = row.GetInt64(0);
            next = row.GetInt64(1);
        }

        using var exams = new MySqlCommand("""
            SELECT e.id, e.responsible_teacher_id=@previous AND NOT e.has_direct_assignments AND NOT EXISTS
                (SELECT 1 FROM exam_class_targets t WHERE t.exam_id=e.id AND t.class_id<>@class),
                e.start_at IS NULL OR e.start_at<=UTC_TIMESTAMP(6),
                e.voided_at IS NULL AND (e.end_at IS NULL OR e.end_at>UTC_TIMESTAMP(6))
            FROM exam_class_targets t JOIN exams e ON e.id=t.exam_id
            WHERE t.class_id=@class AND e.school_id=@school ORDER BY e.id FOR UPDATE
            """, connection, transaction);
        exams.Parameters.AddWithValue("@class", classId);
        exams.Parameters.AddWithValue("@school", schoolId);
        exams.Parameters.AddWithValue("@previous", previous);
        var transferable = new List<long>();
        var blocked = false;
        Console.WriteLine($"Class {classId}: teacher {previous} -> {next}");
        await using (var rows = await exams.ExecuteReaderAsync())
        {
            while (await rows.ReadAsync())
            {
                var exam = rows.GetInt64(0);
                var eligible = rows.GetBoolean(1);
                var running = rows.GetBoolean(2) && rows.GetBoolean(3);
                Console.WriteLine($"Exam {exam}: {(running ? "in progress" : eligible ? "transfer" : "review separately")}");
                blocked |= running;
                if (eligible) transferable.Add(exam);
            }
        }

        if (blocked)
        {
            Console.Error.WriteLine("Wait for linked exams in progress to end before transferring the class.");
            return 1;
        }
        if (!apply) return 0;

        using var change = new MySqlCommand("""
            UPDATE classes SET teacher_id=@next WHERE id=@class;
            INSERT INTO class_ownership_history(class_id,previous_owner,next_owner,operator_name,reason,changed_at)
            VALUES(@class,@previous,@next,@operator,@reason,UTC_TIMESTAMP(6));
            """, connection, transaction);
        change.Parameters.AddWithValue("@class", classId);
        change.Parameters.AddWithValue("@previous", previous);
        change.Parameters.AddWithValue("@next", next);
        change.Parameters.AddWithValue("@operator", Environment.UserName);
        change.Parameters.AddWithValue("@reason", args[3].Trim());
        await change.ExecuteNonQueryAsync();

        change.CommandText = """
            UPDATE exams SET responsible_teacher_id=@next WHERE id=@exam;
            INSERT INTO exam_ownership_history(exam_id,previous_owner,next_owner,operator_name,reason,changed_at)
            VALUES(@exam,@previous,@next,@operator,@reason,UTC_TIMESTAMP(6));
            """;
        var examParameter = change.Parameters.Add("@exam", MySqlDbType.Int64);
        foreach (var exam in transferable)
        {
            examParameter.Value = exam;
            await change.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
        return 0;
    }
}
