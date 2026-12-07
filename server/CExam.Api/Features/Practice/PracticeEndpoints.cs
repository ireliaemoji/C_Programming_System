using System.Security.Claims;

internal static class PracticeEndpoints
{
    private static readonly SemaphoreSlim PracticeJudge = new(1, 1);
    private sealed record FavoriteRequest(bool Favorite);
    private sealed record TextAnswerRequest(string? Answer);

    internal static void Map(RouteGroupBuilder api)
    {
        var student = api.MapGroup("/practice-catalog").RequireAuthorization("Student");
        student.MapGet("", async (HttpContext http, ClaimsPrincipal user, PracticeStore store, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await store.GetCatalogAsync(user.UserId(), ct));
        });
        student.MapPut("/{id:long}/favorite", async (long id, FavoriteRequest request, ClaimsPrincipal user, PracticeStore store, CancellationToken ct) =>
            await store.SetFavoriteAsync(user.UserId(), id, request.Favorite, ct) ? Results.Ok() : Results.NotFound());
        student.MapPost("/{id:long}/text-answer", GradeTextAsync).RequireRateLimiting("practice-text");
        api.MapGet("/practice-pack", async (int? schemaVersion, HttpContext http, PracticeStore store, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (schemaVersion is not (null or 1 or 2)) return Results.BadRequest();
            var pack = await store.GetOfflinePackAsync(ct);
            return schemaVersion == 2 ? Results.Ok(pack.ToVerifiedPack()) : Results.Ok(pack);
        }).AllowAnonymous();

        api.MapGet("/questions", async (PracticeStore store, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await store.GetQuestionsAsync(cancellationToken));
        });

        api.MapGet("/practice-review", async (ClaimsPrincipal user, PracticeStore store, CancellationToken ct) =>
        {
            return Results.Ok(await store.GetPracticeReviewAsync(user.UserId(), ct));
        }).RequireAuthorization("Student");

        api.MapGet("/practice-history", async (long? beforeId, HttpContext http, ClaimsPrincipal user, PracticeStore store, CancellationToken ct) =>
        {
            if (beforeId is <= 0) return Results.BadRequest();
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await store.GetHistoryAsync(user.UserId(), beforeId, ct));
        }).RequireAuthorization("Student");

        api.MapPost("/questions/{id:long}/answer", async (long id, PracticeAnswerRequest request, ClaimsPrincipal user, PracticeStore store, CancellationToken cancellationToken) =>
        {
            if (request.SelectedOption is < 1 or > 4) return Results.BadRequest(new { message = "选项必须是 1 到 4。" });
            if (request.SubmissionId == Guid.Empty || request.Revision is { } revision &&
                (revision.Length != 64 || !revision.All(Uri.IsHexDigit)))
                return Results.BadRequest(new { message = "作答编号或题目版本无效。" });
            var saved = await store.SaveAnswerAsync(user.UserId(), id, request, cancellationToken);
            if (saved.Conflict is { } conflict) return Results.Conflict(new { message = conflict });
            return saved.Result is null ? Results.NotFound() : Results.Ok(saved.Result);
        });
    }

    private static async Task<IResult> GradeTextAsync(long id, TextAnswerRequest request, PracticeStore store,
        DockerProgramJudge judge, IConfiguration configuration, CancellationToken ct)
    {
        var answer = request.Answer;
        if (string.IsNullOrWhiteSpace(answer) || answer.Length > ExamQuestionTypes.MaxCodeCharacters)
            return Results.BadRequest(new { message = "请填写有效答案。" });
        var question = await store.GetTextQuestionAsync(id, ct);
        if (question is null) return Results.NotFound();
        if (question.QuestionType == ExamQuestionTypes.FillBlank)
        {
            if (answer.Length > ExamQuestionTypes.MaxBlankCharacters) return Results.BadRequest(new { message = "填空答案最多 500 字。" });
            return Results.Ok(new { isCorrect = ExamQuestionTypes.MatchesBlank(question.Definition, answer),
                acceptedAnswers = question.Definition.AcceptedAnswers, question.Explanation });
        }
        if (!configuration.GetValue<bool>("Judge:Enabled") || question.Definition.TestCases is not { Count: > 0 })
            return Results.Json(new { message = "程序练习评测暂不可用。" }, statusCode: 503);
        if (!await PracticeJudge.WaitAsync(0, ct))
            return Results.Json(new { message = "程序练习评测繁忙，请稍后重试。" }, statusCode: 429);
        try
        {
            if (!await judge.CanRunAsync(ct))
                return Results.Json(new { message = "程序练习评测暂不可用。" }, statusCode: 503);
            var result = await judge.EvaluateAsync(new ProgramJudgeJob(0, id, "", answer, question.Points, question.Definition), ct);
            if (result.Status == "SystemError")
                return Results.Json(new { message = "程序练习评测暂不可用。" }, statusCode: 503);
            return Results.Ok(new { isCorrect = result.Status == "Accepted", judgeStatus = result.Status,
                testResults = result.Cases, question.Explanation });
        }
        finally { PracticeJudge.Release(); }
    }
}
