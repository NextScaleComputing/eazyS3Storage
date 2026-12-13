param(
	[string]$BaseUri = 'http://127.0.0.1:52739',
	[string]$AdminKey = $env:EAZYSTORAGE_ADMIN_KEY,
	[switch]$ConfirmIsolatedEnvironment
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (-not $ConfirmIsolatedEnvironment) { throw 'Run only against a disposable test host/database and pass -ConfirmIsolatedEnvironment.' }
if ([string]::IsNullOrWhiteSpace($AdminKey)) { throw 'Set EAZYSTORAGE_ADMIN_KEY or pass -AdminKey.' }
Add-Type -AssemblyName System.Net.Http

function Get-Token([string]$Html) {
	$match = [regex]::Match($Html, 'name="__RequestVerificationToken"[^>]*value="([^"]+)"')
	if (-not $match.Success) { throw 'Antiforgery token was not rendered.' }
	return [System.Net.WebUtility]::HtmlDecode($match.Groups[1].Value)
}

function Assert-Contains([string]$Html, [string]$Text) {
	if (-not $Html.Contains($Text)) { throw "Expected rendered content: $Text" }
}

$login = Invoke-WebRequest "$BaseUri/login" -UseBasicParsing -SessionVariable session
Invoke-WebRequest "$BaseUri/login" -UseBasicParsing -WebSession $session -Method Post -Body @{
	adminKey = $AdminKey; __RequestVerificationToken = (Get-Token $login.Content)
} | Out-Null
$headers = @{ Authorization = "Bearer $AdminKey" }
$bucket = Invoke-RestMethod "$BaseUri/api/buckets" -Method Post -Headers $headers -ContentType 'application/json' -Body (@{
	name = 'storage-smoke-' + [Guid]::NewGuid().ToString('N')
} | ConvertTo-Json)
$bucketUri = "$BaseUri/Buckets/$($bucket.id)"
$dashboard = Invoke-WebRequest "$BaseUri/Dashboard" -UseBasicParsing -WebSession $session
Assert-Contains $dashboard.Content 'Storage cleanup'
Assert-Contains $dashboard.Content 'Disk space'
$edit = Invoke-WebRequest "$bucketUri/edit" -UseBasicParsing -WebSession $session -Headers @{ Accept = 'text/html' }
Assert-Contains $edit.Content 'Save quota'
Assert-Contains $edit.Content 'Limit in GB'
Invoke-WebRequest "$bucketUri/quota" -UseBasicParsing -WebSession $session -Method Post -Body @{
	QuotaGB = '0.000000005'; __RequestVerificationToken = (Get-Token $edit.Content)
} | Out-Null
$explorer = Invoke-WebRequest "$bucketUri/Explorer" -UseBasicParsing -WebSession $session
Assert-Contains $explorer.Content '5 bytes'

$handler = [System.Net.Http.HttpClientHandler]::new()
$handler.CookieContainer = $session.Cookies
$handler.AllowAutoRedirect = $false
$client = [System.Net.Http.HttpClient]::new($handler)
try {
	for ($attempt = 1; $attempt -le 2; $attempt++) {
		$multipart = [System.Net.Http.MultipartFormDataContent]::new()
		$multipart.Add([System.Net.Http.StringContent]::new((Get-Token $explorer.Content)), '__RequestVerificationToken')
		$file = [System.Net.Http.ByteArrayContent]::new([Text.Encoding]::UTF8.GetBytes('12345'))
		$file.Headers.ContentType = [System.Net.Http.Headers.MediaTypeHeaderValue]::new('text/plain')
		$multipart.Add($file, 'files', 'smoke.txt')
		try {
			$response = $client.PostAsync("$bucketUri/Explorer/upload", $multipart).GetAwaiter().GetResult()
			try {
				$html = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
				if ([int]$response.StatusCode -in @(301, 302, 303)) {
					$redirect = [Uri]::new([Uri]$BaseUri, $response.Headers.Location)
					$html = (Invoke-WebRequest $redirect -UseBasicParsing -WebSession $session).Content
				}
				elseif (-not $response.IsSuccessStatusCode) {
					throw "HTTP $([int]$response.StatusCode) at $($response.RequestMessage.RequestUri): $html"
				}
				if ($attempt -eq 1) { Assert-Contains $html 'smoke.txt' }
				else { Assert-Contains $html 'Bucket quota exceeded' }
			}
			finally { $response.Dispose() }
		}
		finally { $multipart.Dispose() }
	}
}
finally { $client.Dispose() }

$explorer = Invoke-WebRequest "$bucketUri/Explorer" -UseBasicParsing -WebSession $session
$objectId = [regex]::Match($explorer.Content, '/objects/([a-fA-F0-9-]{36})').Groups[1].Value
if (-not $objectId) { throw 'Uploaded object link was not rendered.' }
$details = Invoke-WebRequest "$bucketUri/objects/$objectId" -UseBasicParsing -WebSession $session
Assert-Contains $details.Content 'Enable protection'
Invoke-WebRequest "$bucketUri/objects/$objectId/protection" -UseBasicParsing -WebSession $session -Method Post -Body @{
	IsProtected = 'true'; Reason = 'HTTP smoke protection'; __RequestVerificationToken = (Get-Token $details.Content)
} | Out-Null
$protectionUri = "$BaseUri/api/buckets/$($bucket.id)/objects/$objectId/protection"
$state = Invoke-RestMethod $protectionUri -Headers $headers
if (-not $state.isProtected) { throw 'Protection was not persisted.' }
$blocked = Invoke-WebRequest "$bucketUri/objects/$objectId/delete" -UseBasicParsing -WebSession $session -Method Post -Body @{
	__RequestVerificationToken = (Get-Token $details.Content)
}
Assert-Contains $blocked.Content 'This file is protected.'
Assert-Contains $blocked.Content 'Remove protection'
$blockedAudit = Invoke-WebRequest "$BaseUri/Audit?action=ObjectDeleteBlocked&bucketId=$($bucket.id)" -UseBasicParsing -WebSession $session
Assert-Contains $blockedAudit.Content 'ObjectDeleteBlocked'
Invoke-RestMethod $protectionUri -Method Put -Headers $headers -ContentType 'application/json' -Body (@{
	isProtected = $false; reason = 'HTTP smoke authorized release'
} | ConvertTo-Json) | Out-Null
$state = Invoke-RestMethod $protectionUri -Headers $headers
if ($state.isProtected) { throw 'Management API failed to remove protection.' }
$recycled = Invoke-WebRequest "$bucketUri/objects/$objectId/delete" -UseBasicParsing -WebSession $session -Method Post -Body @{
	__RequestVerificationToken = (Get-Token $explorer.Content)
}
Assert-Contains $recycled.Content 'Total retained: 5 bytes'
Assert-Contains $recycled.Content 'Restore selected'
Invoke-WebRequest "$bucketUri/Recycle/restore" -UseBasicParsing -WebSession $session -Method Post -Body @{
	objectIds = $objectId; __RequestVerificationToken = (Get-Token $recycled.Content)
} | Out-Null
$explorer = Invoke-WebRequest "$bucketUri/Explorer" -UseBasicParsing -WebSession $session
Assert-Contains $explorer.Content 'smoke.txt'
$audit = Invoke-WebRequest "$BaseUri/Audit?action=ObjectRestored&bucketId=$($bucket.id)" -UseBasicParsing -WebSession $session
Assert-Contains $audit.Content 'ObjectRestored'
Assert-Contains $audit.Content 'admin'
$buckets = Invoke-WebRequest "$BaseUri/Buckets" -UseBasicParsing -WebSession $session
Assert-Contains $buckets.Content 'Storage / quota'
Write-Output 'PASS: authenticated pages, quotas, upload, admin protection, blocked deletion/audit, management API release, recycle, restore, disk dashboard, and actor audit.'
Write-Output 'Resources were left in the isolated test database; discard the test host/database when finished.'
