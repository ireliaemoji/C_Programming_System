using System.Globalization;
using System.Text;
using MySqlConnector;

public sealed record PracticeResult(long QuestionId, bool IsCorrect, int CorrectOption, string? Explanation);
public sealed record PracticeReviewQuestion(long Id, string Stem, string OptionA, string OptionB, string OptionC, string OptionD, bool Corrected);
public sealed record TeacherGradeRow(string StudentUsername, string Status, int? Score, DateTime? SubmittedAt);
public sealed record TeacherGradeReport(int AssignedCount, int SubmittedCount, int PendingCount, int PublishedCount, decimal? AverageScore, IReadOnlyList<TeacherGradeRow> Rows)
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

public sealed partial class ExamStore
{
    public async Task<IReadOnlyList<PracticeReviewQuestion>> GetPracticeReviewAsync(long userId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        var result = new List<PracticeReviewQuestion>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT q.id, q.stem, q.option_a, q.option_b, q.option_c, q.option_d, r.corrected_at IS NOT NULL
            FROM practice_review r JOIN questions q ON q.id=r.question_id
            WHERE r.user_id=@user AND q.is_published=TRUE AND q.visibility='PublicPractice' AND q.question_type='SingleChoice'
            ORDER BY r.corrected_at IS NOT NULL, r.updated_at DESC, q.id
            """, connection);
        command.Parameters.AddWithValue("@user", userId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(new PracticeReviewQuestion(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetBoolean(6)));
        return result;
    }

    public async Task<TeacherGradeReport?> GetTeacherGradeReportAsync(long teacherId, long examId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT e.grades_published, COALESCE(e.end_at<=UTC_TIMESTAMP(),FALSE), u.username, a.status, a.total_score,
                   a.submitted_at, EXISTS (
                       SELECT 1 FROM exam_answers pa
                       LEFT JOIN exam_grade_overrides pg ON pg.attempt_id=pa.attempt_id AND pg.question_id=pa.question_id
                       WHERE pa.attempt_id=a.id AND (pa.judge_status='Pending' OR (pa.judge_status='SystemError' AND pg.attempt_id IS NULL))
                   )
            FROM exams e LEFT JOIN exam_assignments s ON s.exam_id=e.id
            LEFT JOIN app_users u ON u.id=s.user_id
            LEFT JOIN exam_attempts a ON a.exam_id=e.id AND a.user_id=s.user_id
            WHERE e.id=@exam AND e.created_by=@teacher
            ORDER BY u.username
            """, connection);
        command.Parameters.AddWithValue("@teacher", teacherId);
        command.Parameters.AddWithValue("@exam", examId);

        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var rows = new List<TeacherGradeRow>();
        var submitted = 0;
        var pending = 0;
        do
        {
            if (reader.IsDBNull(2)) continue;
            var status = reader.IsDBNull(3) ? null : reader.GetString(3);
            var isSubmitted = status == "Submitted";
            if (isSubmitted) submitted++;
            var ungraded = isSubmitted && (reader.IsDBNull(4) || reader.GetBoolean(6));
            if (ungraded) pending++;
            int? score = isSubmitted && !ungraded && reader.GetBoolean(0) ? reader.GetInt32(4) : null;
            var label = status switch
            {
                null => reader.GetBoolean(1) ? "缺考" : "未开考",
                "Submitted" when ungraded => "待评分",
                "Submitted" when score.HasValue => "已发布",
                "Submitted" => "待发布",
                "InProgress" => "未交卷",
                _ => status
            };
            rows.Add(new TeacherGradeRow(reader.GetString(2), label, score,
                reader.IsDBNull(5) ? null : reader.GetDateTime(5)));
        } while (await reader.ReadAsync(ct));

        var grades = rows.Where(row => row.Score.HasValue).Select(row => (decimal)row.Score!.Value).ToArray();
        decimal? average = grades.Length == 0 ? null : Math.Round(grades.Average(), 2, MidpointRounding.AwayFromZero);
        return new TeacherGradeReport(rows.Count, submitted, pending, grades.Length, average, rows);
    }
}
