param([string]$BaseUrl = 'http://127.0.0.1:51735')
$ErrorActionPreference = 'Stop'
function Call($method, $path, $token, $body = $null, $expected = 200) {
    $request = @{ Method = $method; Uri = "$BaseUrl$path"; SkipHttpErrorCheck = $true; TimeoutSec = 10 }
    if ($token) { $request.Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $body) { $request.ContentType = 'application/json'; $request.Body = ConvertTo-Json $body -Depth 8 -Compress }
    $result = Invoke-WebRequest @request
    if ($result.StatusCode -ne $expected) { throw "$method $path returned $($result.StatusCode), expected ${expected}: $($result.Content)" }
    if ($result.Content -and $result.Headers.'Content-Type' -match 'json') {
        return ConvertFrom-Json -InputObject $result.Content -NoEnumerate
    }
    return $result.Content
}
$teacher = (Call POST /api/auth/login $null @{ username='teacher'; password='teacher123' }).token
$student = (Call POST /api/auth/login $null @{ username='student'; password='student123' }).token
$case = @{ input=''; expectedOutput="42`n" }
$question = @{ stem='Program scoring fixture'; points=10; questionType='Program'; isPublished=$true; visibility='TeacherPrivate' }
$question.definition = @{ scoringMode='Automatic'; testCases=@() }
$null = Call POST /api/teacher/questions $teacher $question 400
$question.definition = @{ scoringMode='Unknown'; testCases=@($case) }
$null = Call POST /api/teacher/questions $teacher $question 400
$question.definition = @{ scoringMode='Automatic'; testCases=@($case) }
$automatic = (Call POST /api/teacher/questions $teacher $question).id
$question.definition = @{ scoringMode='Manual'; testCases=@() }
$manual = (Call POST /api/teacher/questions $teacher $question).id
$question.definition = @{ scoringMode='Mixed'; testCases=@($case) }
$mixed = (Call POST /api/teacher/questions $teacher $question).id
$exam = (Call POST /api/teacher/exams $teacher @{ title='Three scoring modes'; questionIds=@($automatic,$manual,$mixed); studentIds=@(1); durationMinutes=0 }).id
$question.definition = @{ scoringMode='Manual'; testCases=@() }
$null = Call PUT "/api/teacher/questions/$mixed" $teacher $question
$attempt = (Call POST "/api/exams/$exam/start" $student @{}).id
$source = '#include <stdio.h>' + "`n" + 'int main(void) { puts("42"); return 0; }'
foreach ($id in $automatic,$manual,$mixed) {
    $null = Call POST "/api/exam-attempts/$attempt/answers" $student @{ questionId=$id; revision=1; answerText=$source }
}
$null = Call POST "/api/exam-attempts/$attempt/submit" $student @{}
$null = Call POST "/api/teacher/exams/$exam/close" $teacher @{}
$reviewPath = "/api/teacher/attempts/$attempt/answers"
$publishPath = "/api/teacher/exams/$exam/publish-grades"
$reportPath = "/api/teacher/exams/$exam/grade-report"
$timeout = [DateTime]::UtcNow.AddSeconds(75)
do {
    $answers = Call GET $reviewPath $teacher
    if ($answers[0].judgeStatus -ne 'Pending' -and $answers[2].judgeStatus -ne 'Pending') { break }
    Start-Sleep -Milliseconds 700
} while ([DateTime]::UtcNow -lt $timeout)
if ($answers[0].judgeStatus -ne 'Accepted' -or $answers[0].automaticPoints -ne 10 -or $answers[0].canGrade -or
    $answers[1].judgeStatus -ne 'AwaitingManual' -or $null -ne $answers[1].automaticPoints -or !$answers[1].gradingPending -or
    $answers[2].scoringMode -ne 'Mixed' -or $answers[2].automaticPoints -ne 10 -or !$answers[2].gradingPending) {
    throw 'Unexpected scoring or snapshot state.'
}
$attempts = Call GET "/api/teacher/exams/$exam/attempts" $teacher
if (!$attempts[0].gradingPending -or $attempts[0].totalScore -ne 10) { throw 'Mixed provisional score affected total.' }
$null = Call POST $publishPath $teacher @{} 409
$null = Call GET "/api/grades/$attempt/answers" $student $null 404
$null = Call POST "/api/teacher/attempts/$attempt/answers/$automatic/grade" $teacher @{ points=9 } 400
$null = Call POST "/api/teacher/attempts/$attempt/answers/$manual/grade" $teacher @{ points=0; feedback='Reviewed manually' }
$null = Call POST $publishPath $teacher @{} 409
if ((Call GET $reportPath $teacher).pendingCount -ne 1) { throw 'Report stopped showing pending grading too early.' }
$null = Call POST "/api/teacher/attempts/$attempt/answers/$mixed/grade" $teacher @{ points=7; feedback='Reviewed automatic result' }
$null = Call POST $publishPath $teacher @{}
$studentAnswers = Call GET "/api/grades/$attempt/answers" $student
$report = Call GET $reportPath $teacher
$csv = Call GET "$reportPath.csv" $teacher
if (!$studentAnswers[1].manuallyGraded -or $studentAnswers[1].points -ne 0 -or $studentAnswers[2].points -ne 7 -or
    $studentAnswers[2].automaticPoints -ne 10 -or $report.publishedCount -ne 1 -or $report.averageScore -ne 17 -or $csv -notmatch ',17,') {
    throw 'Final scores diverged across review, report and CSV.'
}
$null = Call POST "/api/teacher/attempts/$attempt/answers/$mixed/grade" $teacher @{ points=9 } 400
'Program scoring modes checks passed.'
