using System.Security.Claims;

internal static class ClassesEndpoints
{
    internal static void Map(RouteGroupBuilder teacher)
    {
        teacher.MapPost("/classes", async (ClassCreateRequest request, ClaimsPrincipal user, TeacherClassStore store, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 120) return Results.BadRequest(new { message = "班级名称不能为空且不能超过120个字符。" });
            var id = await store.CreateClassAsync(user.UserId(), request.Name, cancellationToken);
            return id is null ? Results.Conflict(new { message = "请先完成教师学校授权。" }) : Results.Ok(new { id });
        });

        teacher.MapGet("/classes", async (ClaimsPrincipal user, TeacherClassStore store, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await store.GetTeacherClassesAsync(user.UserId(), cancellationToken));
        });

        teacher.MapGet("/classes/{id:long}/members", async (long id, int? page, string? query, ClaimsPrincipal user, TeacherClassStore store, CancellationToken cancellationToken) =>
        {
            query = query?.Trim() ?? "";
            if (page is < 1 || query.Length > 120)
                return Results.BadRequest(new { message = "页码必须为正数，搜索条件最多 120 字。" });
            var members = await store.GetMembersAsync(user.UserId(), id, page ?? 1, query, cancellationToken);
            return members is null ? Results.NotFound() : Results.Ok(members);
        });

        teacher.MapPost("/classes/{id:long}/members", async (long id, ClassMemberRequest request, ClaimsPrincipal user, TeacherClassStore store, CancellationToken cancellationToken) =>
        {
            if (request.Usernames is null || request.Usernames.Count == 0) return Results.BadRequest(new { message = "至少需要一个学生账号。" });
            try { return Results.Ok(new { added = await store.AddClassMembersAsync(user.UserId(), id, request.Usernames, cancellationToken) }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
        });
    }
}
