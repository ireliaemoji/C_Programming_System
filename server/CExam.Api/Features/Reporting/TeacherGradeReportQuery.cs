using System.Globalization;
using System.Text;
using MySqlConnector;

public sealed record TeacherGradeRow(string StudentUsername, string Status, int? Score, DateTime? SubmittedAt);
public sealed record TeacherGradeReport(int AssignedCount, int SubmittedCount, int PendingCount, int PublishedCount,
    decimal? AverageScore, IReadOnlyList<TeacherGradeRow> Rows, int OriginalAssignedCount, int InvalidCount, int RevokedCount,
    bool IsVoided, decimal? AttendanceRate, bool AttendanceFinal, int ValidSubmittedCount)
{
    public string ToCsv()
    {
        var csv = new StringBuilder("\uFEFF学生账号,状态,最终分,交卷时间（UTC）\r\n");
        foreach (var row in Rows)
        {
            // Spreadsheet apps may interpret text with a leading operator as a formula.
            var account = row.StudentUsername;
            var trimmed = account.TrimStart();
            if (account.Length > 0 && (char.IsControl(account[0]) ||
                (trimmed.Length > 0 && "=+-@＝＋－＠".Contains(trimmed[0])))) account = "'" + account;
            csv.Append('"').Append(account.Replace("\"", "\"\"")).Append("\",")
                .Append(row.Status).Append(',')
                .Append(row.Score?.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(row.SubmittedAt?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("\r\n");
        }
        return csv.ToString();
    }
}

internal sealed class TeacherGradeReportQuery(string connectionString, ExamDatabase database)
{
    private const string PublishedAttempts = $"""
        SELECT t.id, t.exam_id, t.user_id, COALESCE(t.published_score_override, t.total_score) AS score
        FROM exam_attempts t
        JOIN exams e ON e.id=t.exam_id
        JOIN exam_assignments s ON s.exam_id=t.exam_id AND s.user_id=t.user_id
        WHERE e.responsible_teacher_id=@teacher AND e.grades_published AND e.voided_at IS NULL
          AND t.status='Submitted' AND t.invalid_reason IS NULL AND s.access_revoked_at IS NULL
          AND COALESCE(t.published_score_override, t.total_score) IS NOT NULL
          AND (t.published_score_override IS NOT NULL OR NOT EXISTS ({AttemptScore.PendingGrading}))
        """;

    internal async Task<IReadOnlyList<ExamTrendRow>> GetTrendAsync(long teacherId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var command = new MySqlCommand($"""
            WITH eligible AS ({PublishedAttempts}),
            maxima AS (SELECT exam_id, SUM(points) AS max_score FROM exam_questions GROUP BY exam_id)
            SELECT e.id, e.title, e.end_at, m.max_score, COUNT(a.id), ROUND(AVG(a.score), 2)
            FROM exams e JOIN maxima m ON m.exam_id=e.id
            LEFT JOIN eligible a ON a.exam_id=e.id
            WHERE e.responsible_teacher_id=@teacher AND e.grades_published AND e.voided_at IS NULL
            GROUP BY e.id, e.title, e.end_at, m.max_score
            ORDER BY e.end_at DESC, e.id DESC LIMIT 100
            """, connection);
        command.Parameters.AddWithValue("@teacher", teacherId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<ExamTrendRow>();
        while (await reader.ReadAsync(ct))
            rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetDateTime(2),
                reader.GetInt32(3), reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetDecimal(5)));
        return rows;
    }

    internal async Task<IReadOnlyList<ClassStatsRow>?> GetClassStatsAsync(long teacherId, long examId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var command = new MySqlCommand($"""
            WITH eligible AS ({PublishedAttempts} AND e.id=@exam)
            SELECT c.id, c.name, SUM(s.user_id IS NOT NULL), COUNT(t.id), ROUND(AVG(t.score),2)
            FROM exams e
            LEFT JOIN exam_class_assignments ca ON ca.exam_id=e.id
            LEFT JOIN classes c ON c.id=ca.class_id
            LEFT JOIN exam_assignments s ON s.exam_id=ca.exam_id AND s.user_id=ca.user_id AND s.access_revoked_at IS NULL
            LEFT JOIN eligible t ON t.exam_id=ca.exam_id AND t.user_id=ca.user_id
            WHERE e.id=@exam AND e.responsible_teacher_id=@teacher AND e.grades_published AND e.voided_at IS NULL
            GROUP BY c.id, c.name ORDER BY c.name, c.id
            """, connection);
        command.Parameters.AddWithValue("@teacher", teacherId);
        command.Parameters.AddWithValue("@exam", examId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var rows = new List<ClassStatsRow>();
        do
        {
            if (!reader.IsDBNull(0))
                rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetDecimal(4)));
        } while (await reader.ReadAsync(ct));
        return rows;
    }

    internal async Task<IReadOnlyList<QuestionStatsRow>?> GetQuestionStatsAsync(long teacherId, long examId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var command = new MySqlCommand($"""
            WITH eligible AS ({PublishedAttempts} AND e.id=@exam AND NOT EXISTS ({AttemptScore.PendingGrading}))
            SELECT q.question_id, q.stem, q.points, COUNT(t.id),
                   COALESCE(SUM(a.selected_option BETWEEN 1 AND 4 OR COALESCE(a.answer_text, '')<>''),0),
                   ROUND(AVG(CASE WHEN t.id IS NOT NULL THEN COALESCE(g.points, a.points, 0) END),2)
            FROM exams e JOIN exam_questions q ON q.exam_id=e.id
            LEFT JOIN eligible t ON t.exam_id=e.id
            LEFT JOIN exam_answers a ON a.attempt_id=t.id AND a.question_id=q.question_id
            LEFT JOIN exam_grade_overrides g ON g.attempt_id=t.id AND g.question_id=q.question_id
            WHERE e.id=@exam AND e.responsible_teacher_id=@teacher AND e.grades_published AND e.voided_at IS NULL
              AND e.answers_expired_at IS NULL
            GROUP BY q.question_id, q.stem, q.points ORDER BY q.question_id
            """, connection);
        command.Parameters.AddWithValue("@teacher", teacherId);
        command.Parameters.AddWithValue("@exam", examId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<QuestionStatsRow>();
        while (await reader.ReadAsync(ct))
            rows.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt32(3),
                reader.GetInt32(4), reader.IsDBNull(5) ? null : reader.GetDecimal(5)));
        return rows.Count == 0 ? null : rows;
    }

    internal async Task<TeacherGradeReport?> GetAsync(long teacherId, long examId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        return await ReadAsync(connection, null, teacherId, examId, ct);
    }

    internal static async Task<TeacherGradeReport?> ReadAsync(MySqlConnection connection, MySqlTransaction? transaction,
        long teacherId, long examId, CancellationToken ct)
    {
        await using var command = new MySqlCommand($"""
            SELECT e.grades_published, COALESCE(e.end_at<=UTC_TIMESTAMP(),FALSE), u.username, t.status, COALESCE(t.published_score_override,t.total_score),
                   t.submitted_at, EXISTS ({AttemptScore.PendingGrading}), s.access_revoked_at IS NOT NULL,
                   t.invalid_reason IS NOT NULL, e.voided_at IS NOT NULL,e.attendance_assigned,e.attendance_submitted,
                   t.published_score_override IS NOT NULL
            FROM exams e LEFT JOIN exam_assignments s ON s.exam_id=e.id
            LEFT JOIN app_users u ON u.id=s.user_id
            LEFT JOIN exam_attempts t ON t.exam_id=e.id AND t.user_id=s.user_id
            WHERE e.id=@exam AND e.responsible_teacher_id=@teacher
            ORDER BY u.username
            """, connection, transaction);
        command.Parameters.AddWithValue("@teacher", teacherId);
        command.Parameters.AddWithValue("@exam", examId);

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var voided = reader.GetBoolean(9);
        int? finalAssigned = reader.IsDBNull(10) ? null : reader.GetInt32(10);
        int? finalSubmitted = reader.IsDBNull(11) ? null : reader.GetInt32(11);
        var rows = new List<TeacherGradeRow>();
        var submitted = 0;
        var pending = 0;
        var revoked = 0;
        var invalid = 0;
        do
        {
            if (reader.IsDBNull(2)) continue;
            var status = reader.IsDBNull(3) ? null : reader.GetString(3);
            var accessRevoked = reader.GetBoolean(7);
            var isInvalid = !accessRevoked && reader.GetBoolean(8);
            var isSubmitted = !accessRevoked && status == "Submitted";
            if (accessRevoked) revoked++;
            if (isInvalid) invalid++;
            if (isSubmitted) submitted++;
            var ungraded = isSubmitted && !isInvalid && (reader.IsDBNull(4) || (reader.GetBoolean(6) && !reader.GetBoolean(12)));
            if (ungraded) pending++;
            int? score = !voided && isSubmitted && !isInvalid && !ungraded && reader.GetBoolean(0) ? reader.GetInt32(4) : null;
            var label = voided ? "考试已作废" : (accessRevoked, isInvalid, status) switch
            {
                (true, _, _) => "访问已撤销",
                (_, true, _) => "答卷无效",
                (_, _, null) => reader.GetBoolean(1) ? "缺考" : "未开考",
                (_, _, "Submitted") when ungraded => "待评分",
                (_, _, "Submitted") when score.HasValue => "已发布",
                (_, _, "Submitted") => "待发布",
                (_, _, "InProgress") => "未交卷",
                _ => status
            };
            rows.Add(new TeacherGradeRow(reader.GetString(2), label, score,
                reader.IsDBNull(5) ? null : reader.GetDateTime(5)));
        } while (await reader.ReadAsync(ct));

        var grades = rows.Where(row => row.Score.HasValue).Select(row => (decimal)row.Score!.Value).ToArray();
        decimal? average = grades.Length == 0 ? null : Math.Round(grades.Average(), 2, MidpointRounding.AwayFromZero);
        var assigned = finalAssigned ?? rows.Count - revoked;
        var counted = finalSubmitted ?? submitted;
        decimal? rate = voided || assigned == 0 ? null : Math.Round(counted * 100m / assigned, 2);
        return new TeacherGradeReport(assigned, counted, voided ? 0 : pending, grades.Length, average, rows, rows.Count, invalid, revoked,
            voided, rate, finalAssigned.HasValue, voided ? 0 : submitted - invalid);
    }
}

internal sealed record ExamTrendRow(long ExamId, string Title, DateTime? EndAt, int MaxScore, int Count, decimal? Average);
internal sealed record QuestionStatsRow(long QuestionId, string Stem, int MaxScore, int Count, int Answered, decimal? Average);
internal sealed record ClassStatsRow(long ClassId, string Name, int Assigned, int Count, decimal? Average);
