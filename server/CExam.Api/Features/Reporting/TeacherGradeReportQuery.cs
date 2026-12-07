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
    internal async Task<TeacherGradeReport?> GetAsync(long teacherId, long examId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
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
            """, connection);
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
