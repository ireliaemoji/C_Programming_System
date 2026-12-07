using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;

internal sealed record ExamTemplateItem(long QuestionId, int? Points);
internal sealed record ExamTemplateInput(string? Name, string? Instructions, ExamTemplateItem[]? Items, int? Version);
internal sealed record ExamTemplate(long Id, string Name, string Instructions, ExamTemplateItem[] Items, int Version);
internal sealed record ExamTemplatePreview(ExamTemplate Template, string Preview, int TotalPoints, ExamTemplateItem[] Items);

internal sealed class ExamTemplates(string connectionString, ExamDatabase database)
{
    internal const int MaxInstructions = 2000;

    internal async Task<IReadOnlyList<ExamTemplate>> ListAsync(long teacher, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT id,name,instructions,items,version FROM exam_templates WHERE teacher_id=@teacher ORDER BY id DESC
            """, connection);
        command.Parameters.AddWithValue("@teacher", teacher);
        await using var rows = await command.ExecuteReaderAsync(ct);
        var result = new List<ExamTemplate>();
        while (await rows.ReadAsync(ct)) result.Add(Read(rows));
        return result;
    }

    internal async Task<ExamTemplate?> SaveAsync(long teacher, long? id, ExamTemplateInput input, CancellationToken ct)
    {
        var name = input.Name?.Trim();
        var instructions = input.Instructions?.Trim() ?? "";
        if (name is not { Length: > 0 and <= 200 } || instructions.Length > MaxInstructions ||
            input.Items is not { Length: > 0 and <= 200 } items ||
            items.Any(item => item is null || item.QuestionId <= 0 || item.Points is <= 0) ||
            items.Select(item => item.QuestionId).Distinct().Count() != items.Length ||
            (id.HasValue && input.Version is null or <= 0))
            throw new ArgumentException("请填写有效的模板名称、说明、题目和分值。");

        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        var current = id.HasValue ? await FindAsync(connection, tx, teacher, id.Value, true, ct) : null;
        if (id.HasValue && current is null) return null;
        if (current is not null && current.Version != input.Version)
            throw new InvalidOperationException("模板已更新，请重新加载。");

        var template = new ExamTemplate(id ?? 0, name, instructions, items, current?.Version + 1 ?? 1);
        var resolved = await ResolveAsync(connection, tx, teacher, template, ct);
        var saved = template with { Items = resolved.Items };
        await using var command = new MySqlCommand(id.HasValue ? """
            UPDATE exam_templates SET name=@name,instructions=@instructions,items=@items,version=@version
            WHERE id=@id AND teacher_id=@teacher
            """ : """
            INSERT INTO exam_templates(teacher_id,name,instructions,items,version)
            VALUES (@teacher,@name,@instructions,@items,@version)
            """, connection, tx);
        command.Parameters.AddWithValue("@teacher", teacher);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@name", name);
        command.Parameters.AddWithValue("@instructions", instructions);
        command.Parameters.AddWithValue("@items", JsonSerializer.Serialize(saved.Items));
        command.Parameters.AddWithValue("@version", saved.Version);
        await command.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return saved with { Id = id ?? command.LastInsertedId };
    }

    internal async Task<ExamTemplatePreview?> PreviewAsync(long teacher, long id, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
        var template = await LoadPreviewAsync(connection, tx, teacher, id, ct);
        await tx.CommitAsync(ct);
        return template;
    }

    internal static async Task<ExamTemplatePreview?> LoadPreviewAsync(MySqlConnection connection, MySqlTransaction tx, long teacher, long id, CancellationToken ct)
    {
        var template = await FindAsync(connection, tx, teacher, id, false, ct);
        return template is null ? null : await ResolveAsync(connection, tx, teacher, template, ct);
    }

    private static async Task<ExamTemplate?> FindAsync(MySqlConnection connection, MySqlTransaction tx, long teacher, long id, bool editing, CancellationToken ct)
    {
        await using var command = new MySqlCommand("""
            SELECT id,name,instructions,items,version FROM exam_templates WHERE id=@id AND teacher_id=@teacher
            """ + (editing ? " FOR UPDATE" : " FOR SHARE"), connection, tx);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@teacher", teacher);
        await using var rows = await command.ExecuteReaderAsync(ct);
        return await rows.ReadAsync(ct) ? Read(rows) : null;
    }

    private static ExamTemplate Read(MySqlDataReader row) => new(row.GetInt64(0), row.GetString(1), row.GetString(2),
        JsonSerializer.Deserialize<ExamTemplateItem[]>(row.GetString(3))!, row.GetInt32(4));

    private static async Task<ExamTemplatePreview> ResolveAsync(MySqlConnection connection, MySqlTransaction tx, long teacher, ExamTemplate template, CancellationToken ct)
    {
        var items = (ExamTemplateItem[])template.Items.Clone();
        var snapshots = new string[items.Length];
        foreach (var index in Enumerable.Range(0, items.Length).OrderBy(index => items[index].QuestionId))
        {
            await using var command = new MySqlCommand($"""
                SELECT points, CAST(JSON_ARRAY(stem,option_a,option_b,option_c,option_d,correct_option,
                   question_type,definition) AS CHAR)
                FROM questions q WHERE q.id=@id AND q.is_published=TRUE AND {QuestionSharing.TeacherCanUse}
                FOR SHARE OF q
                """, connection, tx);
            command.Parameters.AddWithValue("@id", items[index].QuestionId);
            command.Parameters.AddWithValue("@teacher", teacher);
            await using var rows = await command.ExecuteReaderAsync(ct);
            if (!await rows.ReadAsync(ct)) throw new ArgumentException("模板含有已不可用的题目。");
            items[index] = items[index] with { Points = items[index].Points ?? rows.GetInt32(0) };
            snapshots[index] = rows.GetString(1);
        }

        var total = items.Sum(item => (long)item.Points!.Value);
        if (total > int.MaxValue) throw new ArgumentException("整份试卷的总分过大。");
        var snapshot = JsonSerializer.Serialize(new { template.Id, template.Version, items, snapshots });
        var preview = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshot)));
        return new ExamTemplatePreview(template, preview, (int)total, items);
    }
}
