param([Parameter(Mandatory)][string]$BaseUrl)
$ErrorActionPreference = 'Stop'
if (([uri]$BaseUrl).Host -ne '127.0.0.1') { throw 'Use an isolated loopback fixture API.' }

function Api($method, $path, $token=$null, $body=$null, $code=200) {
    $request = @{ Method=$method; Uri="$BaseUrl$path"; SkipHttpErrorCheck=$true; TimeoutSec=10 }
    if ($token) { $request.Headers = @{ Authorization="Bearer $token" } }
    if ($null -ne $body) { $request.ContentType='application/json'; $request.Body=ConvertTo-Json $body -Compress }
    $response = Invoke-WebRequest @request
    if ($response.StatusCode -ne $code) { throw "$method $path returned $($response.StatusCode), expected $code" }
    if ($response.Content -and $response.Headers.'Content-Type' -match 'json') {
        ConvertFrom-Json $response.Content -NoEnumerate
    }
}

$tag = [guid]::NewGuid().ToString('N').Substring(0,8)
$student = @{ username="history-$tag"; password='TestPass123' }
$other = @{ username="other-$tag"; password='TestPass123' }
$null = Api POST /api/auth/register $null $student
$null = Api POST /api/auth/register $null $other
$first = Api POST /api/auth/login $null $student
$second = Api POST /api/auth/login $null $student
$isolated = Api POST /api/auth/login $null $other
$teacher = (Api POST /api/auth/login $null @{username='teacher';password='teacher123'}).token
if ($first.userId -le 0 -or $first.userId -ne $second.userId -or $first.userId -eq $isolated.userId) {
    throw 'Account identity is missing or inconsistent.'
}
$null = Api GET /api/practice-history $null $null 401
$null = Api GET /api/practice-history $teacher $null 403
$question = @{ stem="History $tag"; optionA='a'; optionB='b'; optionC='c'; optionD='d'; correctOption=2
    isPublished=$true; visibility='PublicPractice'; questionType='SingleChoice'; practiceExplanation='Immutable receipt' }
$questionId = (Api POST /api/teacher/questions $teacher $question).id
$revision = (Api GET /api/questions $first.token).Where({ $_.id -eq $questionId })[0].revision
$path = "/api/questions/$questionId/answer"
$wrong = @{ selectedOption=1; submissionId=[guid]::NewGuid().ToString('D'); revision=$revision }

$http = [Net.Http.HttpClient]::new()
try {
    $http.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $first.token)
    $json = ConvertTo-Json $wrong -Compress
    $calls = @(1..3 | ForEach-Object {
        $http.PostAsync("$BaseUrl$path", [Net.Http.StringContent]::new($json, [Text.Encoding]::UTF8, 'application/json'))
    })
    foreach ($call in $calls) {
        $response = $call.GetAwaiter().GetResult()
        if (!$response.IsSuccessStatusCode) { throw "Concurrent submission returned $([int]$response.StatusCode)." }
        $response.Dispose()
    }
} finally { $http.Dispose() }
$page = Api GET /api/practice-history $second.token
if ($page.items.Count -ne 1 -or $page.items[0].isCorrect -or $page.items[0].questionId -ne $questionId -or
    (Api GET /api/practice-history $isolated.token).items.Count) {
    throw 'Concurrent deduplication or account isolation failed.'
}
$conflict = $wrong.Clone()
$conflict.selectedOption = 2
$null = Api POST $path $first.token $conflict 409
$correct = @{ selectedOption=2; submissionId=[guid]::NewGuid().ToString('D'); revision=$revision }
$null = Api POST $path $second.token $correct
$null = Api POST $path $first.token $wrong
if (!(Api GET /api/practice-review $first.token).Where({ $_.id -eq $questionId })[0].corrected) {
    throw 'A replay reopened the corrected mistake.'
}

$question.stem = 'Updated practice question'
$null = Api PUT "/api/teacher/questions/$questionId" $teacher $question
$stale = @{ selectedOption=2; submissionId=[guid]::NewGuid().ToString('D'); revision=$revision }
$null = Api POST $path $first.token $stale 409
$question.isPublished = $false
$null = Api PUT "/api/teacher/questions/$questionId" $teacher $question
$null = Api POST $path $first.token $stale 404
$receipt = Api POST $path $first.token $wrong
if ($receipt.isCorrect -or $receipt.explanation -ne 'Immutable receipt') { throw 'Original receipt changed.' }

1..21 | ForEach-Object { $null = Api POST /api/questions/1/answer $first.token @{ selectedOption=2 } }
$page = Api GET /api/practice-history $first.token
$older = Api GET "/api/practice-history?beforeId=$($page.nextBeforeId)" $second.token
if ($page.items.Count -ne 20 -or $older.items.Count -ne 3 -or $older.items[0].id -ge $page.items[19].id) {
    throw 'History pagination failed.'
}
'Practice history checks passed.'
