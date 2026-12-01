param(
    [Parameter(Mandatory)][string]$ApiDll,
    [string]$BaseUrl = 'http://127.0.0.1:5039'
)

$ErrorActionPreference = 'Stop'
if (-not $env:ConnectionStrings__Default) { throw 'Set ConnectionStrings__Default to the same isolated database used by the API.' }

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
    if ($response.Content) { return ConvertFrom-Json -InputObject $response.Content }
}

function Issue($school, $number) {
    $result = @(& dotnet $ApiDll issue-student-activation $school $number 'Synthetic Student' 'Class X')
    if ($LASTEXITCODE -ne 0 -or $result[-1] -notmatch '^[0-9A-F]{32}$') { throw 'Issuance failed.' }
    return $result[-1]
}

function Register($name) {
    $account = @{ username = $name; password = 'Synthetic-Pass!123' }
    $null = Call '/api/auth/register' $account $null
    return (Call '/api/auth/login' $account $null).token
}

$prefix = [guid]::NewGuid().ToString('N')
$schoolA = "School A $prefix"
$schoolB = "School B $prefix"
$studentA = Register "school-a-$prefix"
$studentB = Register "school-b-$prefix"
$path = '/api/student/school-identity'
$oldCode = Issue $schoolA '00123'
$codeA = Issue $schoolA '00123'
$codeB = Issue $schoolB '00123'
$a = @{ studentNumber = '00123'; activationCode = $codeA }
$b = @{ studentNumber = '00123'; activationCode = $codeB }
$wrong = @{ studentNumber = '123'; activationCode = $codeA }
$old = @{ studentNumber = '00123'; activationCode = $oldCode }

$null = Call "$path/preview" $a $null 401
$null = Call "$path/preview" $old $studentA 400
$wrongPreview = Call "$path/preview" $wrong $studentA 400
$wrongConfirm = Call "$path/confirm" $wrong $studentA 400
if ((@($wrongPreview.PSObject.Properties.Name) -join ',') -ne 'message' -or $wrongPreview.message -ne $wrongConfirm.message) {
    throw 'Invalid activation disclosed additional information.'
}
$preview = Call "$path/preview" $a $studentA
if ($preview.school -ne $schoolA -or $preview.studentNumber -eq '00123' -or $preview.studentName -eq 'Synthetic Student') {
    throw 'Preview did not resolve the correct school or mask personal details.'
}
if ((Call $path $null $studentA).identity) { throw 'Preview committed a binding.' }
if ((Call "$path/preview" $b $studentB).school -ne $schoolB) { throw 'Same number across schools did not resolve correctly.' }

$client = [Net.Http.HttpClient]::new()
try {
    $requests = foreach ($token in @($studentA, $studentB)) {
        $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, "$BaseUrl$path/confirm")
        $request.Headers.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $token)
        $request.Content = [Net.Http.StringContent]::new((ConvertTo-Json $a -Compress), [Text.Encoding]::UTF8, 'application/json')
        $client.SendAsync($request)
    }
    $codes = @($requests | ForEach-Object { [int]$_.GetAwaiter().GetResult().StatusCode })
    if ((($codes | Sort-Object) -join ',') -ne '200,400') { throw 'One code must have exactly one claimant.' }
} finally { $client.Dispose() }

$winner = if ($codes[0] -eq 200) { $studentA } else { $studentB }
$other = if ($codes[0] -eq 200) { $studentB } else { $studentA }
$null = Call "$path/confirm" $a $winner
$null = Call "$path/confirm" $b $winner 400
$null = Call "$path/confirm" $b $other
if ((Call $path $null $winner).identity.school -ne $schoolA -or (Call $path $null $other).identity.school -ne $schoolB) {
    throw 'Stored identity is incorrect.'
}
'School identity checks passed.'
