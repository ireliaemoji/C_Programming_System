param(
    [string]$BaseUrl = 'http://127.0.0.1:5000',
    [string]$Outbox = (Join-Path (Split-Path -Parent $PSScriptRoot) '.local/mail-outbox')
)

$ErrorActionPreference = 'Stop'
$suffix = [guid]::NewGuid().ToString('N')
$username = 'account_' + $suffix
$email = $username + '@example.test'
$password = 'Check-' + [guid]::NewGuid().ToString('N')
$newPassword = 'Check-' + [guid]::NewGuid().ToString('N')

function Request([string]$Method, [string]$Path, [int]$Expected, [hashtable]$Body, [string]$Token) {
    $parameters = @{
        Uri = $BaseUrl.TrimEnd('/') + $Path
        Method = $Method
        UseBasicParsing = $true
        TimeoutSec = 10
    }
    if ($null -ne $Body) {
        $parameters.ContentType = 'application/json'
        $parameters.Body = ConvertTo-Json -Compress -InputObject $Body
    }
    if ($Token) { $parameters.Headers = @{ Authorization = "Bearer $Token" } }
    try {
        $response = Invoke-WebRequest @parameters
        $status = [int]$response.StatusCode
        $payload = if ($response.Content) { ConvertFrom-Json -InputObject $response.Content } else { $null }
    } catch {
        if ($null -eq $_.Exception.Response) { throw }
        $status = [int]$_.Exception.Response.StatusCode
        $payload = $null
    }
    if ($status -ne $Expected) { throw "$Method $Path expected HTTP $Expected, got $status." }
    return $payload
}

function Read-Code([string]$Purpose) {
    foreach ($file in Get-ChildItem -LiteralPath $Outbox -Filter '*.json' | Sort-Object LastWriteTimeUtc -Descending) {
        $message = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($message.to -eq $email -and $message.purpose -eq $Purpose) {
            if ($message.code -notmatch '^[0-9]{6}$') { throw 'Invalid test code format.' }
            return $message.code
        }
    }
    throw "Missing local mail for purpose $Purpose."
}

$register = Request POST '/api/auth/register' 200 @{ username = $username; password = $password; email = $email }
if (!$register.verificationRequired) { throw 'Verified registration was expected.' }
Request POST '/api/auth/login' 409 @{ username = $username; password = $password } | Out-Null
$verify = Read-Code 'verify'
$wrong = if ($verify -eq '000001') { '000002' } else { '000001' }
Request POST '/api/auth/verify-email' 400 @{ email = $email; code = $wrong } | Out-Null
Request POST '/api/auth/verify-email' 200 @{ email = $email; code = $verify } | Out-Null
Request POST '/api/auth/verify-email' 400 @{ email = $email; code = $verify } | Out-Null
$session = Request POST '/api/auth/login' 200 @{ username = $username; password = $password }
if ($session.role -ne 'Student') { throw 'Student role was expected.' }
Request GET '/api/auth/session' 200 $null $session.token | Out-Null
Request GET '/api/teacher/classes' 403 $null $session.token | Out-Null
Request POST '/api/auth/email-code' 202 @{ email = $email; purpose = 'reset' } | Out-Null
$reset = Read-Code 'reset'
Request POST '/api/auth/reset-password' 200 @{ email = $email; code = $reset; newPassword = $newPassword } | Out-Null
Request POST '/api/auth/reset-password' 400 @{ email = $email; code = $reset; newPassword = $newPassword } | Out-Null
Request GET '/api/auth/session' 401 $null $session.token | Out-Null
Request POST '/api/auth/login' 401 @{ username = $username; password = $password } | Out-Null
$session = Request POST '/api/auth/login' 200 @{ username = $username; password = $newPassword }
Request POST '/api/auth/logout' 204 $null $session.token | Out-Null
Request GET '/api/auth/session' 401 $null $session.token | Out-Null
Write-Output 'Account checks passed: verification, password reset, student role, and session revocation.'
