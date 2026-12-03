[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$envPath = Join-Path $repoRoot 'deploy/local-smoke/.env'
$expectedDatabase = 'RasheePharmaDb_LocalSmokeTests'
$expectedLogin = 'rasheepharma_smoke'

function New-LocalRandomSecret([int]$ByteCount) {
    $bytes = [byte[]]::new($ByteCount)
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    return [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+','-').Replace('/','_')
}

function Get-LocalSha256([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Bytes)).Replace('-','') } finally { $sha.Dispose() }
}

if (-not (Test-Path -LiteralPath $envPath -PathType Leaf)) { throw 'The local .env file is missing. Copy .env.example first.' }
$ignoreResult = & git -C $repoRoot check-ignore -q -- deploy/local-smoke/.env
if ($LASTEXITCODE -ne 0) { throw 'Git does not ignore deploy/local-smoke/.env; refusing to write secrets.' }

$originalBytes = [IO.File]::ReadAllBytes($envPath)
$originalHash = Get-LocalSha256 $originalBytes
$text = [IO.File]::ReadAllText($envPath)
$lines = [Collections.Generic.List[string]]::new()
foreach ($line in ($text -split "`r?`n")) { $lines.Add($line) }

$values = @{}
foreach ($line in $lines) {
    $trimmed = $line.Trim()
    if (-not $trimmed -or $trimmed.StartsWith('#')) { continue }
    if ($trimmed -match '^([^=]+)=(.*)$') { $value = $Matches[2]; if ($value.StartsWith("'") -and $value.EndsWith("'")) { $value = $value.Substring(1,$value.Length-2).Replace("\'", "'") }; $values[$Matches[1]] = $value }
}

if (-not $values.ContainsKey('ConnectionStrings__DefaultConnection')) { throw 'The SQL connection setting is missing from the local .env.' }
$connection = $values['ConnectionStrings__DefaultConnection']
if ($connection -notmatch '(?i)(?:Server|Data Source)=host\.docker\.internal,1433(?:;|$)' -or $connection -notmatch '(?i)(?:Database|Initial Catalog)=RasheePharmaDb_LocalSmokeTests(?:;|$)') { throw 'The existing .env does not target the exact local smoke SQL host and database; it was left unchanged.' }
if ($connection -notmatch '(?i)(?:User Id|UID)=(?:CHANGE_ME_LOCAL_SQL_USER|rasheepharma_smoke)(?:;|$)') { throw 'The existing SQL login is customized; the .env was left unchanged.' }

$needsSqlPassword = $connection -match '(?i)(?:Password|Pwd)=CHANGE_ME_LOCAL_SQL_PASSWORD(?:;|$)'
$needsJwt = $values['JWT__KEY'] -match 'CHANGE_ME|placeholder'
$needsRabbitPassword = $values['RabbitMQ__Password'] -match 'CHANGE_ME|placeholder'
if (-not $values['RabbitMQ__Username'].StartsWith('local-smoke',[StringComparison]::OrdinalIgnoreCase) -or $values['RabbitMQ__VirtualHost'] -cne '/local-smoke') { throw 'The existing RabbitMQ settings are not scoped to the local smoke environment; they were left unchanged.' }

$sqlPassword = $null
if ($needsSqlPassword) {
    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing
    $form = New-Object Windows.Forms.Form
    $form.Text = 'Local smoke test SQL password'
    $form.StartPosition = 'CenterScreen'
    $form.FormBorderStyle = 'FixedDialog'
    $form.MinimizeBox = $false
    $form.MaximizeBox = $false
    $form.TopMost = $true
    $form.ClientSize = New-Object Drawing.Size(500,150)
    $label = New-Object Windows.Forms.Label
    $label.Text = 'Enter the password for local SQL login rasheepharma_smoke. It will be stored only in the ignored local .env file; it will not be displayed or logged.'
    $label.AutoSize = $false
    $label.Location = New-Object Drawing.Point(16,14)
    $label.Size = New-Object Drawing.Size(465,48)
    $box = New-Object Windows.Forms.TextBox
    $box.Location = New-Object Drawing.Point(16,70)
    $box.Size = New-Object Drawing.Size(465,24)
    $box.UseSystemPasswordChar = $true
    $ok = New-Object Windows.Forms.Button
    $ok.Text = 'Continue'
    $ok.DialogResult = [Windows.Forms.DialogResult]::OK
    $ok.Location = New-Object Drawing.Point(300,108)
    $cancel = New-Object Windows.Forms.Button
    $cancel.Text = 'Cancel'
    $cancel.DialogResult = [Windows.Forms.DialogResult]::Cancel
    $cancel.Location = New-Object Drawing.Point(390,108)
    $form.Controls.AddRange(@($label,$box,$ok,$cancel))
    $form.AcceptButton = $ok
    $form.CancelButton = $cancel
    $result = $form.ShowDialog()
    if ($result -ne [Windows.Forms.DialogResult]::OK) { $form.Dispose(); throw 'Password entry cancelled; .env was not changed.' }
    $sqlPassword = $box.Text
    $box.Clear()
    $form.Dispose()
    if ([string]::IsNullOrEmpty($sqlPassword) -or $sqlPassword.Contains("`r") -or $sqlPassword.Contains("`n")) { throw 'Password was empty or contained a line break; .env was not changed.' }
}

$newConnectionParts = [Collections.Generic.List[string]]::new()
$segments = [Collections.Generic.List[string]]::new()
$builder = [Text.StringBuilder]::new()
$braced = $false
for ($i=0; $i -lt $connection.Length; $i++) {
    $ch = $connection[$i]
    if ($ch -eq '{' -and -not $braced) { $braced = $true; [void]$builder.Append($ch); continue }
    if ($ch -eq '}' -and $braced -and $i+1 -lt $connection.Length -and $connection[$i+1] -eq '}') { [void]$builder.Append('}}'); $i++; continue }
    if ($ch -eq '}') { $braced = $false; [void]$builder.Append($ch); continue }
    if ($ch -eq ';' -and -not $braced) { $segments.Add($builder.ToString()); [void]$builder.Clear(); continue }
    [void]$builder.Append($ch)
}
if ($builder.Length -gt 0) { $segments.Add($builder.ToString()) }
foreach ($segment in $segments) {
    $equal = $segment.IndexOf('=')
    if ($equal -lt 1) { throw 'The existing SQL connection string is malformed; .env was left unchanged.' }
    $key = $segment.Substring(0,$equal).Trim()
    $raw = $segment.Substring($equal+1).Trim()
    if ($key -match '^(?i:User Id|UID)$') { $raw = $expectedLogin }
    if ($key -match '^(?i:Password|Pwd)$' -and $needsSqlPassword) {
        $raw = if ($sqlPassword.Contains(';') -or $sqlPassword.Contains('}') -or $sqlPassword.StartsWith('{') -or $sqlPassword.EndsWith(' ')) { '{' + $sqlPassword.Replace('}','}}') + '}' } else { $sqlPassword }
    }
    $newConnectionParts.Add("$key=$raw")
}
$updatedConnection = $newConnectionParts -join ';'

$updates = @{}
if ($needsSqlPassword) { $updates['ConnectionStrings__DefaultConnection'] = "'$($updatedConnection.Replace("'","\'"))'" }
if ($needsJwt) { $updates['JWT__KEY'] = New-LocalRandomSecret 48 }
if ($needsRabbitPassword) { $updates['RabbitMQ__Password'] = New-LocalRandomSecret 32 }

foreach ($key in $updates.Keys) {
    $lineIndexes = @()
    for ($i=0; $i -lt $lines.Count; $i++) { if ($lines[$i] -match "^\s*$([regex]::Escape($key))=(.*)$") { $lineIndexes += $i } }
    if ($lineIndexes.Count -ne 1) { throw "Expected exactly one $key setting in .env; no changes were written." }
    $lineIndex = $lineIndexes[0]
    $prefix = $lines[$lineIndex].Substring(0,$lines[$lineIndex].IndexOf('=')+1)
    $lines[$lineIndex] = $prefix + $updates[$key]
}

$newText = ($lines -join [Environment]::NewLine)
$currentHash = Get-LocalSha256 ([IO.File]::ReadAllBytes($envPath))
if ($currentHash -cne $originalHash) { throw 'The local .env changed during setup; refusing to overwrite the newer file.' }
$tempPath = Join-Path ([IO.Path]::GetTempPath()) ('.rasheepharma-local-smoke-' + [Guid]::NewGuid().ToString('N') + '.tmp')
$backupPath = $envPath + '.backup-' + [Guid]::NewGuid().ToString('N')
try {
    [IO.File]::WriteAllText($tempPath,$newText,[Text.UTF8Encoding]::new($false))
    [IO.File]::Replace($tempPath,$envPath,$backupPath)
} finally {
    if (Test-Path -LiteralPath $tempPath) { Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue }
    if (Test-Path -LiteralPath $backupPath) { Remove-Item -LiteralPath $backupPath -Force -ErrorAction SilentlyContinue }
    if ($null -ne $sqlPassword) { $sqlPassword = $null }
}
Write-Host 'Local smoke .env configured. Existing non-placeholder settings were preserved; secret values were not displayed.' -ForegroundColor Green
