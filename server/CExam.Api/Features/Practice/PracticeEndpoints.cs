using System.Security.Claims;

internal static class PracticeEndpoints
{
    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/questions", async (PracticeStore store, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await store.GetQuestionsAsync(cancellationToken));
        });

        api.MapGet("/practice-review", async (ClaimsPrincipal user, PracticeStore store, CancellationToken ct) =>
        {
            return Results.Ok(await store.GetPracticeReviewAsync(user.UserId(), ct));
        }).RequireAuthorization("Student");

        api.MapPost("/questions/{id:long}/answer", async (long id, AnswerRequest request, ClaimsPrincipal user, PracticeStore store, CancellationToken cancellationToken) =>
        {
            if (request.SelectedOption is < 1 or > 4) return Results.BadRequest(new { message = "选项必须是 1 到 4。" });
            var result = await store.SaveAnswerAsync(user.UserId(), id, request.SelectedOption, cancellationToken);
            return result is null ? Results.NotFound() : Results.Ok(result);
        });
    }
}
