using System.Security.Claims;
using System.Text;

internal static class TeacherGradeReportEndpoints
{
    internal static void MapTeacherGradeReports(this RouteGroupBuilder teacher)
    {
        teacher.MapGet("/exams/{id:long}/grade-report", GetReportAsync);
        teacher.MapGet("/exams/{id:long}/grade-report.csv", ExportReportAsync);
    }

    private static async Task<IResult> GetReportAsync(
        long id, ClaimsPrincipal user, TeacherGradeReportQuery query, CancellationToken cancellationToken)
    {
        var report = await query.GetAsync(user.UserId(), id, cancellationToken);
        return report is null ? Results.NotFound() : Results.Ok(report);
    }

    private static async Task<IResult> ExportReportAsync(
        long id, ClaimsPrincipal user, TeacherGradeReportQuery query, CancellationToken cancellationToken)
    {
        var report = await query.GetAsync(user.UserId(), id, cancellationToken);
        return report is null
            ? Results.NotFound()
            : Results.File(Encoding.UTF8.GetBytes(report.ToCsv()), "text/csv; charset=utf-8", $"exam-{id}-grades.csv");
    }
}
