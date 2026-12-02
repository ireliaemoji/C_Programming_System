param([string]$BaseUrl = 'http://127.0.0.1:51732')
$ErrorActionPreference = 'Stop'
function Call($method, $path, $token, $body = $null, $expected = 200) {
    $request = @{ Method = $method; Uri = "$BaseUrl$path"; SkipHttpErrorCheck = $true; TimeoutSec = 10 }
    if ($token) { $request.Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $body) { $request.ContentType = 'application/json'; $request.Body = ConvertTo-Json $body -Depth 8 -Compress }
    $result = Invoke-WebRequest @request
    if ($result.StatusCode -ne $expected) { throw "$method $path returned $($result.StatusCode), expected ${expected}: $($result.Content)" }
    if ($result.Content) { return ConvertFrom-Json -InputObject $result.Content -NoEnumerate }
}
$teacher = (Call POST /api/auth/login $null @{ username='teacher'; password='teacher123' }).token
$credential = @{ username='student'; password='student123' }
$student = (Call POST /api/auth/login $null $credential).token
$otherName = 'events-'+[guid]::NewGuid().ToString('N').Substring(0,12)
$otherCredentials = @{ username=$otherName; password='Synthetic-test!123' }
$null = Call POST /api/auth/register $null $otherCredentials
$other = (Call POST /api/auth/login $null $otherCredentials).token
$question = (Call POST /api/teacher/questions $teacher @{ stem='Event fixture'; optionA='A'; optionB='B'; optionC='C'; optionD='D'; correctOption=1; isPublished=$true; visibility='TeacherPrivate' }).id
$exam = (Call POST /api/teacher/exams $teacher @{ title=$otherName; questionIds=@($question); studentIds=@(1); durationMinutes=0 }).id
$attempt = (Call POST "/api/exams/$exam/start" $student @{}).id
$path = "/api/exam-attempts/$attempt/events"
$timeline = "/api/teacher/attempts/$attempt/events"
$session = [guid]::NewGuid().ToString('N')
function Event($kind, $sequence) {
    @{ eventId=[guid]::NewGuid().ToString('N'); clientSession=$session; kind=$kind; sequence=$sequence; occurredAt=[DateTimeOffset]::UtcNow.ToString('O') }
}
$first = @{ events=@((Event 'focus_lost' 1), (Event 'network_lost' 2)) }
$null = Call POST $path $other $first 404
$null = Call GET $timeline $student $null 403
$null = Call POST $path $student @{ events=@((Event 'unexpected' 3)) } 400
$null = Call POST $path $student @{ events=@(1..51 | ForEach-Object { Event 'focus_lost' $_ }) } 400
$null = Call POST $path $student $first
$null = Call POST $path $student $first
$events = Call GET $timeline $teacher
if ($events.items.Count -ne 2 -or $events.items[0].kind -ne 'focus_lost') { throw 'Replay was duplicated or records are unordered.' }
$replacement = (Call POST /api/auth/login $null $credential).token
$null = Call POST "/api/exams/$exam/start" $replacement @{}
$null = Call POST $path $student @{ events=@((Event 'network_restored' 3)) } 409
$null = Call POST $path $replacement @{ events=@(3..52 | ForEach-Object { Event 'focus_restored' $_ }) }
$page = Call GET $timeline $teacher
$next = Call GET "${timeline}?after=$($page.next)" $teacher
if ($page.items.Count -ne 50 -or $next.items.Count -ne 2) { throw 'Timeline pagination failed.' }
$null = Call POST "/api/teacher/exams/$exam/close" $teacher @{}
$null = Call POST "/api/exam-attempts/$attempt/answers" $replacement @{ questionId=$question; selectedOption=1; revision=1 } 404
if (!(Call POST $path $replacement @{ events=@((Event 'network_restored' 53)) }).ended) { throw 'Closing exam did not mark a late batch.' }
$late = Call GET "${timeline}?after=$($page.next)" $teacher
if ($late.items.Count -ne 3 -or !$late.items[-1].receivedAfterClose) { throw 'Late receipt missing from timeline.' }
'Exam event checks passed.'
