using System.Security.Claims;

internal static class QuestionsEndpoints
{
    private sealed record PracticeExplanationRequest(string? PracticeExplanation);
    private sealed record PracticeMetadataRequest(string? Topic, int Difficulty, string? Visibility, string? Source, string? Template);

    internal static void Map(RouteGroupBuilder teacher)
    {
        teacher.MapPut("/questions/{id:long}/sharing", (long id, QuestionSharing.Change request, ClaimsPrincipal user,
            ExamDatabase database, IConfiguration configuration, CancellationToken ct) =>
            QuestionSharing.SetAsync(configuration.GetConnectionString("Default")!, database, configuration, user.UserId(), id, request, ct));
        teacher.MapGet("/questions", async (ClaimsPrincipal user, QuestionStore store, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await store.GetTeacherQuestionsAsync(user.UserId(), cancellationToken));
        });
        teacher.MapPatch("/questions/{id:long}/practice-metadata",
            async (long id, PracticeMetadataRequest request, ClaimsPrincipal user, QuestionStore store, CancellationToken ct) =>
            {
                var topic = request.Topic?.Trim();
                if (topic is { Length: > 64 } || topic?.Any(char.IsControl) == true || request.Difficulty is < 0 or > 3 ||
                    request.Visibility is not (null or "" or "PublicPractice" or "TeacherPrivate") ||
                    request.Source?.Trim().Length > 200 || request.Template?.Trim().Length > 4000)
                    return Results.BadRequest(new { message = "请检查知识点、难度、可见性、来源及模板的范围。" });
                return await store.UpdatePracticeMetadataAsync(user.UserId(), id, topic, request.Difficulty,
                    string.IsNullOrEmpty(request.Visibility) ? null : request.Visibility, request.Source?.Trim(), request.Template?.Trim(), ct)
                    ? Results.Ok() : Results.NotFound(new { message = "题目不可编辑或程序题未使用自动评分。" });
            });

        teacher.MapPost("/questions", async (QuestionInput request, ClaimsPrincipal user, QuestionStore store, CancellationToken cancellationToken) =>
        {
            if (ExamQuestionTypes.Validate(request) is { } message) return Results.BadRequest(new { message });
            return Results.Ok(new { id = await store.CreateQuestionAsync(user.UserId(), request, cancellationToken) });
        });

        teacher.MapPut("/questions/{id:long}", async (long id, QuestionInput request, ClaimsPrincipal user, QuestionStore store, CancellationToken cancellationToken) =>
        {
            if (ExamQuestionTypes.Validate(request) is { } message) return Results.BadRequest(new { message });
            return await store.UpdateQuestionAsync(user.UserId(), id, request, cancellationToken) ? Results.Ok() : Results.NotFound();
        });

        teacher.MapPatch("/questions/{id:long}/practice-explanation", async (long id, PracticeExplanationRequest request, ClaimsPrincipal user, QuestionStore store, CancellationToken ct) =>
        {
            var explanation = request.PracticeExplanation?.Trim();
            if (explanation is null || explanation.Length > 500)
                return Results.BadRequest(new { message = "请提供解析，最多 500 字，可留空清除。" });
            return await store.UpdatePracticeExplanationAsync(user.UserId(), id, explanation, ct)
                ? Results.Ok() : Results.NotFound();
        });

        teacher.MapPost("/questions/import", async (HttpRequest http, ClaimsPrincipal user, QuestionStore store, QuestionImportService importer, CancellationToken cancellationToken) =>
        {
            if (!http.HasFormContentType) return Results.BadRequest(new { message = "请使用 multipart/form-data 上传 CSV 或 XLSX 题库文件。" });
            var form = await http.ReadFormAsync(cancellationToken);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0 || file.Length > 5 * 1024 * 1024) return Results.BadRequest(new { message = "文件不能为空且不能超过5MB。" });
            await using var stream = file.OpenReadStream();
            var parsed = await importer.ParseAsync(stream, file.FileName, cancellationToken);
            if (parsed.Errors.Count > 0) return Results.BadRequest(new { errors = parsed.Errors });
            var count = await store.CreateQuestionsAsync(user.UserId(), parsed.Rows, cancellationToken);
            return Results.Ok(new { imported = count, visibility = "TeacherPrivate" });
        });
    }
}
