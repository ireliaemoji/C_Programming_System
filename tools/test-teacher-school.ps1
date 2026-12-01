param(
    [Parameter(Mandatory)][string]$ApiDll,
    [string]$BaseUrl = 'http://127.0.0.1:5127'
)

$ErrorActionPreference = 'Stop'
if (-not $env:ConnectionStrings__Default) { throw 'Set ConnectionStrings__Default to the isolated API database.' }

function Call($path, $body, $token, $expected = 200) {
    $arguments = @{ Uri = "$BaseUrl$path"; SkipHttpErrorCheck = $true; TimeoutSec = 10 }
    if ($token) { $arguments.Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $body) {
        $arguments.Method = 'Post'
        $arguments.ContentType = 'application/json'
        $arguments.Body = ConvertTo-Json -Compress -InputObject $body
    }
    $response = Invoke-WebRequest @arguments
    if ($response.StatusCode -ne $expected) { throw "$path returned $($response.StatusCode), expected $expected." }
    if ($response.Content) { return ConvertFrom-Json -InputObject $response.Content -NoEnumerate }
}

function Issue($arguments) {
    $result = @(& dotnet $ApiDll @arguments)
    if ($LASTEXITCODE -ne 0 -or $result[-1] -notmatch '^[0-9A-F]{32}$') { throw 'Issuance failed.' }
    return $result[-1]
}

function Register($name) {
    $account = @{ username = $name; password = 'Synthetic-Pass!123' }
    $accountId = (Call '/api/auth/register' $account $null).id
    return @{ id = $accountId; token = (Call '/api/auth/login' $account $null).token }
}

$prefix = [guid]::NewGuid().ToString('N')
$school = "School A $prefix"
$otherSchool = "School B $prefix"
$teacherName = "teacher-$prefix"
$teacher = Register $teacherName
$studentName = "pupil-$prefix"
$student = Register $studentName
$otherName = "other-$prefix"
$other = Register $otherName
$studentCode = Issue @('issue-student-activation', $school, '00123', 'Synthetic Student', 'Class X')
$otherCode = Issue @('issue-student-activation', $otherSchool, '00123', 'Synthetic Student', 'Class X')
$null = Call '/api/student/school-identity/confirm' @{ studentNumber = '00123'; activationCode = $studentCode } $student.token
$null = Call '/api/student/school-identity/confirm' @{ studentNumber = '00123'; activationCode = $otherCode } $other.token

$path = '/api/teacher-school/redeem'
$old = Issue @('issue-teacher-invite', $school, $teacherName)
$code = Issue @('issue-teacher-invite', $school, $teacherName)
$invite = @{ inviteCode = $code }
$null = Call '/api/teacher/classes' @{ name = 'Class X' } $teacher.token 403
$null = Call $path $invite $null 401
$null = Call $path @{ inviteCode = $old } $teacher.token 400
$null = Call $path $invite $other.token 400
if ((Call $path $invite $teacher.token).school -ne $school) { throw 'Wrong school granted.' }
if ((Call $path $invite $teacher.token).school -ne $school) { throw 'Retry returned a different grant.' }
if ((Call '/api/auth/session' $null $teacher.token).role -ne 'Teacher') { throw 'Role did not change.' }

$id = (Call '/api/teacher/classes' @{ name = 'Class X' } $teacher.token).id
$classes = Call '/api/teacher/classes' $null $teacher.token
$class = $classes | Where-Object id -eq $id
if ($id -le 0 -or $class.school -ne $school -or !$class.joinCode) { throw 'School class not returned.' }
$memberPath = "/api/teacher/classes/$id/members"
if ((Call $memberPath @{ usernames = @($otherName) } $teacher.token).added -ne 0) { throw 'Cross-school add succeeded.' }
if ((Call $memberPath @{ usernames = @($studentName) } $teacher.token).added -ne 1) { throw 'Same-school add failed.' }

$question = (Call '/api/teacher/questions' $null $teacher.token | Select-Object -First 1).id
$publication = @{ title = 'Synthetic exam'; questionIds = @($question); studentIds = @($other.id) }
$null = Call '/api/teacher/exams' $publication $teacher.token 400
$publication.Remove('studentIds')
$publication.classIds = @($id)
$null = Call '/api/teacher/exams' $publication $teacher.token
'Teacher school checks passed.'

$secondId = (Call '/api/teacher/classes' @{ name = 'Class Y' } $teacher.token).id
$thirdId = (Call '/api/teacher/classes' @{ name = 'Class Z' } $teacher.token).id
$classes = Call '/api/teacher/classes' $null $teacher.token
$codes = @($classes | Where-Object { $_.id -in @($secondId, $thirdId) } | ForEach-Object joinCode)
if ($codes.Count -ne 2) { throw 'Missing class codes.' }
$membershipPath = '/api/student/class-membership'
$null = Call "$membershipPath/preview" @{ joinCode = $codes[0] } $other.token 400
$null = Call "$membershipPath/confirm" @{ joinCode = $codes[0] } $student.token 409

$newName = "join-$prefix"
$new = Register $newName
$code = Issue @('issue-student-activation', $school, '00124', 'Synthetic Pupil', 'Class X')
$null = Call "$membershipPath/preview" @{ joinCode = $codes[0] } $new.token 400
$null = Call '/api/student/school-identity/confirm' @{ studentNumber = '00124'; activationCode = $code } $new.token
$preview = (Call "$membershipPath/preview" @{ joinCode = $codes[0].ToLowerInvariant() } $new.token).membership
if ($preview.school -ne $school -or $preview.teacher -ne $teacherName) { throw 'Wrong preview.' }
if ((Call $membershipPath $null $new.token).membership) { throw 'Preview wrote a membership.' }

$client = [Net.Http.HttpClient]::new()
try {
    $requests = foreach ($joinCode in $codes) {
        $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, "$BaseUrl$membershipPath/confirm")
        $request.Headers.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $new.token)
        $request.Content = [Net.Http.StringContent]::new((ConvertTo-Json @{ joinCode = $joinCode } -Compress), [Text.Encoding]::UTF8, 'application/json')
        $client.SendAsync($request)
    }
    $statuses = @($requests | ForEach-Object { [int]$_.GetAwaiter().GetResult().StatusCode })
    if ((($statuses | Sort-Object) -join ',') -ne '200,409') { throw "Expected exactly one concurrent join. Results $statuses." }
}
finally { $client.Dispose() }

$winner = if ($statuses[0] -eq 200) { $codes[0] } else { $codes[1] }
$current = (Call $membershipPath $null $new.token).membership
if ($current.id -ne (Call "$membershipPath/confirm" @{ joinCode = $winner } $new.token).membership.id) {
    throw 'Repeat confirmation changed membership.'
}
foreach ($otherId in @($id, $secondId, $thirdId) | Where-Object { $_ -ne $current.id }) {
    if ((Call "/api/teacher/classes/$otherId/members" @{ usernames = @($newName) } $teacher.token).added -ne 0) {
        throw 'Manual add bypassed current class.'
    }
}
$null = Call '/api/teacher/exams' @{ title = 'Post-join exam'; questionIds = @($question); classIds = @($current.id) } $teacher.token
if (-not ((Call '/api/exams' $null $new.token) | Where-Object title -eq 'Post-join exam')) {
    throw 'Student cannot see exam assigned to joined class.'
}
'School class membership checks passed.'
