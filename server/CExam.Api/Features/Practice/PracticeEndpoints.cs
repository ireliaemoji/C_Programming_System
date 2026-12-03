using System.Security.Claims;

internal static class PracticeEndpoints
{
    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/practice-pack", async (HttpContext http, PracticeStore store, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await store.GetOfflinePackAsync(ct));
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
}
