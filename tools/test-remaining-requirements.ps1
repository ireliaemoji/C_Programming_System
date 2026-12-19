param([string]$BaseUrl = 'http://127.0.0.1:5000')

# Run on an isolated fixture database with the demo teacher and Docker judge enabled.
$ErrorActionPreference = 'Stop'
if (([uri]$BaseUrl).Host -ne '127.0.0.1') { throw 'Use an isolated loopback fixture API.' }
$suffix = [DateTime]::UtcNow.ToString('yyyyMMddHHmmssfff')

function Call($method, $path, $token, $body = $null, $expected = 200) {
    $request = @{ Method = $method; Uri = "$BaseUrl$path"; SkipHttpErrorCheck = $true; TimeoutSec = 120 }
    if ($token) { $request.Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $body) {
        $request.ContentType = 'application/json'
        $request.Body = ConvertTo-Json $body -Depth 8 -Compress
    }
    $response = Invoke-WebRequest @request
    if ($response.StatusCode -ne $expected) {
        throw "$method $path returned $($response.StatusCode), expected $expected"
    }
    if ($response.Content) { return ConvertFrom-Json -InputObject $response.Content -NoEnumerate }
}

$teacher = (Call POST /api/auth/login $null @{ username = 'teacher'; password = 'teacher123' }).token
$username = "learning_$suffix"
$credentials = @{ username = $username; password = 'Learning123!' }
$null = Call POST /api/auth/register $null $credentials
$student = (Call POST /api/auth/login $null $credentials).token
$null = Call GET /api/practice-catalog $teacher $null 403
$null = Call GET /api/teacher/grade-trend $student $null 403

$blank = (Call POST /api/teacher/questions $teacher @{
    stem = '变量的初值'; questionType = 'FillBlank'; isPublished = $true; visibility = 'TeacherPrivate'
    definition = @{ acceptedAnswers = @('42') }
}).id
$program = (Call POST /api/teacher/questions $teacher @{
    stem = '输出 42'; questionType = 'Program'; points = 10; isPublished = $true; visibility = 'PublicPractice'
    definition = @{ scoringMode = 'Automatic'; testCases = @(@{ input = ''; expectedOutput = '42' }) }
}).id
$null = Call PUT "/api/practice-catalog/$blank/favorite" $student @{ favorite = $true } 404
$null = Call POST "/api/practice-catalog/$blank/text-answer" $student @{ answer = '42' } 404
$null = Call PATCH "/api/teacher/questions/$blank/practice-metadata" $teacher @{
    topic = '变量与表达式'; difficulty = 2; visibility = 'PublicPractice'
}
1..2 | ForEach-Object { $null = Call PUT "/api/practice-catalog/$blank/favorite" $student @{ favorite = $true } }
$entry = (Call GET /api/practice-catalog $student) | Where-Object id -eq $blank
if (!$entry.favorite -or $entry.topic -ne '变量与表达式' -or $entry.difficulty -ne 2 -or
    $entry.PSObject.Properties.Name -contains 'definition') { throw 'Catalog metadata or answer visibility differs.' }
$null = Call PUT "/api/practice-catalog/$blank/favorite" $student @{ favorite = $false }
if ((Call GET /api/practice-catalog $student | Where-Object id -eq $blank).favorite) { throw 'Favorite was not removed.' }

$pack = Call GET '/api/practice-pack?schemaVersion=2' $null
$legacy = Call GET '/api/practice-pack' $null
$bytes = [Convert]::FromBase64String($pack.payload)
$items = ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString($bytes))
if ($pack.packId -ne 'public-single-choice' -or $pack.schemaVersion -ne 2 -or $pack.sizeBytes -ne $bytes.Length -or
    $pack.contentHash -ne [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -or
    $pack.version -ne $legacy.version -or $items.Count -ne $legacy.items.Count -or
    ($items | Where-Object { $_.id -in @($blank, $program) })) { throw 'Pack contract differs.' }
# Replay the persisted submission after a lost response and a fresh login.
$blankPath = "/api/practice-catalog/$blank/text-answer"
$pending = @{ answer = ' 42 '; submissionId = [guid]::NewGuid().ToString('D') }
$null = Call POST $blankPath $student $pending
$student = (Call POST /api/auth/login $null $credentials).token
1..2 | ForEach-Object {
    if (!(Call POST $blankPath $student $pending).isCorrect) { throw 'Blank retry lost its receipt.' }
}
$null = Call POST $blankPath $student @{ answer = '41'; submissionId = $pending.submissionId } 409
$history = Call GET /api/practice-history $student
if ($history.items.Count -ne 1 -or $history.items[0].questionId -ne $blank) {
    throw 'Blank retry must leave exactly one history entry.'
}
if ((Call POST $blankPath $student @{ answer = '41' }).isCorrect) { throw 'Blank scoring differs.' }
$code = "#include <stdio.h>`nint main(void) { puts(`"42`"); return 0; }"
$practiceResult = Call POST "/api/practice-catalog/$program/text-answer" $student @{ answer = $code }
if (!$practiceResult.isCorrect -or $practiceResult.testResults.Count -ne 1) { throw 'Program practice failed.' }

$class = (Call POST /api/teacher/classes $teacher @{ name = "Learning class $suffix" }).id
$null = Call POST "/api/teacher/classes/$class/members" $teacher @{ usernames = @($username) }
$exam = (Call POST /api/teacher/exams $teacher @{
    title = "Learning exam $suffix"; questionIds = @($program); classIds = @($class); durationMinutes = 0
}).id
$attempt = (Call POST "/api/exams/$exam/start" $student @{}).id
$null = Call POST "/api/exam-attempts/$attempt/answers" $student @{ questionId = $program; answerText = $code; revision = 1 }
$null = Call POST "/api/exam-attempts/$attempt/submit" $student @{}
$null = Call POST "/api/teacher/exams/$exam/close" $teacher @{}
$statsPath = "/api/teacher/exams/$exam/class-stats"
$null = Call GET $statsPath $teacher $null 404
$rejudges = "/api/teacher/attempts/$attempt/answers/$program/rejudges"
$answers = "/api/teacher/attempts/$attempt/answers"

function Wait-ForResult([scriptblock]$Read, [scriptblock]$Complete) {
    $deadline = [DateTime]::UtcNow.AddSeconds(60)
    do {
        $result = & $Read
        if (& $Complete $result) { return ,$result }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Timed out waiting for assessment.'
}
$null = Wait-ForResult { Call GET $answers $teacher } { param($rows) $rows[0].judgeStatus -eq 'Accepted' }
$null = Call POST $rejudges $teacher @{ reason = '复核环境' } 202
$audit = Wait-ForResult { Call GET $rejudges $teacher } { param($rows) $rows.Count -eq 1 -and $rows[0].nextStatus }
if ($audit[0].previousPoints -ne 10 -or $audit[0].nextPoints -ne 10 -or $audit[0].nextStatus -ne 'Accepted' -or
    $audit[0].reason -ne '复核环境') { throw 'Rejudge audit differs.' }
$null = Call POST "/api/teacher/exams/$exam/publish-grades" $teacher @{}
$null = Call POST $rejudges $teacher @{ reason = '已发布的答卷' } 409
$trendRows = Call GET /api/teacher/grade-trend $teacher
$trend = $trendRows | Where-Object examId -eq $exam
$classStats = Call GET $statsPath $teacher
$questionStats = Call GET "/api/teacher/exams/$exam/question-stats" $teacher
if ($trend.average -ne 10 -or $trend.maxScore -ne 10 -or $classStats[0].assigned -ne 1 -or
    $classStats[0].count -ne 1 -or $classStats[0].average -ne 10 -or $questionStats[0].answered -ne 1 -or
    $questionStats[0].average -ne 10) { throw 'Report statistics differ.' }
'Remaining requirements HTTP checks passed.'
