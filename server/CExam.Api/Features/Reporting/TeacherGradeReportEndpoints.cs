using System.Security.Claims;
using System.Text;

internal static class TeacherGradeReportEndpoints
{
    internal static void MapTeacherGradeReports(this RouteGroupBuilder teacher)
    {
        teacher.MapGet("/exams/{id:long}/grade-report", GetReportAsync);
        teacher.MapGet("/exams/{id:long}/grade-report.csv", (long id, HttpContext http, ClaimsPrincipal user,
            GradeExportRegister register, CancellationToken ct) => ExportReportAsync(id, http, user, register, null, ct));
        teacher.MapPost("/exams/{id:long}/grade-report.csv", (long id, GradeExportRegister.ExportRequest request,
            HttpContext http, ClaimsPrincipal user, GradeExportRegister register, CancellationToken ct) =>
                ExportReportAsync(id, http, user, register, request.Recipients, ct));
        teacher.MapGet("/grade-trend", async (ClaimsPrincipal user, TeacherGradeReportQuery query, CancellationToken ct) =>
            Results.Ok(await query.GetTrendAsync(user.UserId(), ct)));
        teacher.MapGet("/exams/{id:long}/question-stats", async (long id, ClaimsPrincipal user, TeacherGradeReportQuery query, CancellationToken ct) =>
        {
            var rows = await query.GetQuestionStatsAsync(user.UserId(), id, ct);
            return rows is null ? Results.NotFound() : Results.Ok(rows);
        });
        teacher.MapGet("/exams/{id:long}/class-stats", async (long id, ClaimsPrincipal user, TeacherGradeReportQuery query, CancellationToken ct) =>
        {
            var rows = await query.GetClassStatsAsync(user.UserId(), id, ct);
            return rows is null ? Results.NotFound() : Results.Ok(rows);
        });
    }

    private static async Task<IResult> GetReportAsync(
        long id, ClaimsPrincipal user, TeacherGradeReportQuery query, CancellationToken cancellationToken)
    {
        var report = await query.GetAsync(user.UserId(), id, cancellationToken);
        return report is null ? Results.NotFound() : Results.Ok(report);
    }

    private static async Task<IResult> ExportReportAsync(
        long id, HttpContext http, ClaimsPrincipal user, GradeExportRegister register, string[]? recipients, CancellationToken cancellationToken)
    {
        http.Response.Headers.CacheControl = "no-store";
        try
        {
            var file = await register.CreateAsync(user.UserId(), id, recipients, cancellationToken);
            if (file is null) return Results.NotFound();
            http.Response.Headers["X-Grade-Export-File"] = file.FileName;
            return Results.File(Encoding.UTF8.GetBytes(file.Csv), "text/csv; charset=utf-8", file.FileName);
        }
        catch (ArgumentException error) { return Results.BadRequest(new { message = error.Message }); }
    }
}
