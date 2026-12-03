[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$composeFile = Join-Path $repoRoot 'deploy/local-smoke/compose.yaml'
$envFile = Join-Path $repoRoot 'deploy/local-smoke/.env'
$project = 'rasheepharma-local-smoke'

function Stop-Smoke([string]$Message) {
    Write-Host "FAIL: $Message" -ForegroundColor Red
    exit 1
}

function Invoke-DockerSafe([string[]]$Arguments, [string]$FailureMessage) {
    # Windows PowerShell can promote native stderr (including normal Docker
    # progress) into an error record. Capture it with a non-terminating policy
    # and make the process exit code the sole success check.
    $priorErrorActionPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'SilentlyContinue'
        $output = & docker @Arguments 2>&1
        $dockerExitCode = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $priorErrorActionPreference
    }
    if ($dockerExitCode -ne 0) { Stop-Smoke $FailureMessage }
    return ,$output
}

function ConvertFrom-LocalSqlConnectionString([string]$Value) {
    $items = @{}
    $parts = [Collections.Generic.List[string]]::new()
    $partBuilder = [Text.StringBuilder]::new()
    $inBraces = $false
    for ($i=0; $i -lt $Value.Length; $i++) {
        $character = $Value[$i]
        if ($character -eq '{' -and -not $inBraces) { $inBraces=$true; [void]$partBuilder.Append($character); continue }
        if ($character -eq '}' -and $inBraces -and $i+1 -lt $Value.Length -and $Value[$i+1] -eq '}') { [void]$partBuilder.Append('}}'); $i++; continue }
        if ($character -eq '}') { $inBraces=$false; [void]$partBuilder.Append($character); continue }
        if ($character -eq ';' -and -not $inBraces) { $parts.Add($partBuilder.ToString()); [void]$partBuilder.Clear(); continue }
        [void]$partBuilder.Append($character)
    }
    if ($partBuilder.Length -gt 0) { $parts.Add($partBuilder.ToString()) }
    if ($inBraces) { Stop-Smoke 'SQL connection string has an unclosed braced value.' }
    foreach ($part in $parts) {
        if ([string]::IsNullOrWhiteSpace($part)) { continue }
        $separator = $part.IndexOf('=')
        if ($separator -lt 1) { Stop-Smoke 'SQL connection string has an invalid setting.' }
        $key = $part.Substring(0,$separator).Trim().ToLowerInvariant()
        $itemValue = $part.Substring($separator+1).Trim()
        if ($itemValue.StartsWith('{') -and $itemValue.EndsWith('}')) { $itemValue = $itemValue.Substring(1,$itemValue.Length-2).Replace('}}','}') }
        if ($items.ContainsKey($key)) { Stop-Smoke 'SQL connection string has a duplicate setting.' }
        $items[$key] = $itemValue
    }
    $database = if ($items.ContainsKey('database')) { $items['database'] } elseif ($items.ContainsKey('initial catalog')) { $items['initial catalog'] } else { '' }
    $serverValue = if ($items.ContainsKey('server')) { $items['server'] } elseif ($items.ContainsKey('data source')) { $items['data source'] } else { '' }
    $userValue = if ($items.ContainsKey('user id')) { $items['user id'] } elseif ($items.ContainsKey('uid')) { $items['uid'] } else { '' }
    $passwordValue = if ($items.ContainsKey('password')) { $items['password'] } elseif ($items.ContainsKey('pwd')) { $items['pwd'] } else { '' }
    return @{ Database=$database; Server=$serverValue; User=$userValue; Password=$passwordValue; Integrated=($items['integrated security'] -match '^(?i:true|sspi)$' -or $items['trusted_connection'] -match '^(?i:true|yes)$') }
}

if (-not (Test-Path -LiteralPath $envFile -PathType Leaf)) {
    Stop-Smoke 'Missing deploy/local-smoke/.env. Copy .env.example, configure local-only values, and retry.'
}
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { Stop-Smoke 'Docker CLI is not installed or not on PATH.' }
if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) { Stop-Smoke 'sqlcmd is required for a read-only preflight of the pre-created local SQL database.' }
if (-not (Test-Path -LiteralPath $composeFile -PathType Leaf)) { Stop-Smoke 'Compose file is missing.' }

# Parse only simple KEY=value .env lines; values remain in memory and are never echoed.
$envValues = @{}
foreach ($line in Get-Content -LiteralPath $envFile) {
    $trimmed = $line.Trim()
    if (-not $trimmed -or $trimmed.StartsWith('#')) { continue }
    if ($trimmed -notmatch '^([A-Za-z_][A-Za-z0-9_]*)=(.*)$') { Stop-Smoke 'The local .env contains a malformed line.' }
    $key = $Matches[1]
    $value = $Matches[2]
    if ($value.StartsWith("'") -and $value.EndsWith("'")) { $value = $value.Substring(1,$value.Length-2).Replace("\'", "'") }
    if ($envValues.ContainsKey($key)) { Stop-Smoke 'The local .env contains a duplicate variable.' }
    if ($value -match 'CHANGE_ME|<|>') { Stop-Smoke 'Replace all CHANGE_ME/example placeholders in deploy/local-smoke/.env.' }
    $envValues[$key] = $value
}

$required = @('ConnectionStrings__DefaultConnection','JWT__KEY','Stripe__SecretKey','RabbitMQ__VirtualHost','RabbitMQ__Username','RabbitMQ__Password','RabbitMQ__BulkUploadQueueName','RabbitMQ__DeadLetterExchangeName','RabbitMQ__DeadLetterQueueName','Frontend__BaseUrl','Cors__AllowedOrigins__0','NEXT_PUBLIC_API_BASE_URL','LOCAL_SMOKE_UPLOADS_PATH')
foreach ($key in $required) { if (-not $envValues.ContainsKey($key) -or [string]::IsNullOrWhiteSpace($envValues[$key])) { Stop-Smoke "Required .env setting is missing: $key" } }
if ($envValues['JWT__KEY'].Length -lt 32) { Stop-Smoke 'JWT__KEY must be at least 32 characters.' }
if ($envValues['RabbitMQ__VirtualHost'] -cne '/local-smoke') { Stop-Smoke 'RabbitMQ__VirtualHost must be exactly /local-smoke.' }
if ($envValues['RabbitMQ__Username'] -notmatch '^local-smoke') { Stop-Smoke 'Use a dedicated RabbitMQ username beginning with local-smoke.' }
foreach ($key in @('RabbitMQ__BulkUploadQueueName','RabbitMQ__DeadLetterExchangeName','RabbitMQ__DeadLetterQueueName')) { if ($envValues[$key] -notmatch '^rasheepharma-local-smoke') { Stop-Smoke "$key must use the rasheepharma-local-smoke prefix." } }
if ($envValues['Frontend__BaseUrl'] -cne 'http://localhost:13000' -or $envValues['Cors__AllowedOrigins__0'] -cne 'http://localhost:13000') { Stop-Smoke 'Frontend and CORS URLs must be http://localhost:13000.' }
if ($envValues['NEXT_PUBLIC_API_BASE_URL'] -cne 'http://localhost:15104/api') { Stop-Smoke 'NEXT_PUBLIC_API_BASE_URL must be http://localhost:15104/api.' }
if ($envValues['LOCAL_SMOKE_UPLOADS_PATH'] -notmatch '^[A-Za-z]:[\\/]' -or $envValues['LOCAL_SMOKE_UPLOADS_PATH'] -match '^(?i)(\\\\|/opt/|/var/|/home/)') { Stop-Smoke 'LOCAL_SMOKE_UPLOADS_PATH must be a dedicated absolute Windows path.' }
$uploadPath = [IO.Path]::GetFullPath($envValues['LOCAL_SMOKE_UPLOADS_PATH'])
$repoPrefix = $repoRoot.TrimEnd([IO.Path]::DirectorySeparatorChar,[IO.Path]::AltDirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if ($uploadPath.Equals($repoRoot,[StringComparison]::OrdinalIgnoreCase) -or $uploadPath.StartsWith($repoPrefix,[StringComparison]::OrdinalIgnoreCase)) { Stop-Smoke 'LOCAL_SMOKE_UPLOADS_PATH must be outside the repository.' }

$sqlConfig = ConvertFrom-LocalSqlConnectionString $envValues['ConnectionStrings__DefaultConnection']
$dbName = $sqlConfig.Database
$server = $sqlConfig.Server
$sqlUser = $sqlConfig.User
$sqlPassword = $sqlConfig.Password
if ($dbName -cne 'RasheePharmaDb_LocalSmokeTests') { Stop-Smoke 'SQL connection string must target exactly RasheePharmaDb_LocalSmokeTests.' }
if ($server -notmatch '^host\.docker\.internal,(\d+)$') { Stop-Smoke 'SQL Server must be host.docker.internal on an explicit TCP port.' }
if ($sqlUser -cne 'rasheepharma_smoke' -or [string]::IsNullOrWhiteSpace($sqlPassword) -or $sqlConfig.Integrated) { Stop-Smoke 'Configure the dedicated rasheepharma_smoke SQL authentication.' }
$sqlPort = [int]$Matches[1]
if (-not $envValues.ContainsKey('RabbitMQ__Password') -or $envValues['RabbitMQ__Password'].Length -lt 16) { Stop-Smoke 'RabbitMQ__Password should be at least 16 characters.' }

# Process-scoped unique image names avoid overwriting staging or existing generic tags.
$env:LOCAL_SMOKE_IMAGE_TAG = 'run-' + [Guid]::NewGuid().ToString('N')
$composePrefix = @('compose','--project-name',$project,'--env-file',$envFile,'-f',$composeFile,'--profile','migration')
Invoke-DockerSafe @('info') 'Docker Desktop daemon is unavailable.' | Out-Null

# Validate resolved Compose in memory because process environment variables override .env.
$resolvedText = Invoke-DockerSafe ($composePrefix + @('config','--format','json')) 'Compose configuration is invalid; inspect local .env values and Compose syntax.'
try { $resolved = ($resolvedText -join "`n") | ConvertFrom-Json } catch { Stop-Smoke 'Resolved Compose configuration could not be parsed.' }
foreach ($serviceName in @('api','bulk-upload-worker','db-migrator')) {
    $service = $resolved.services.$serviceName
    $connection = $service.environment.ConnectionStrings__DefaultConnection
    $check = ConvertFrom-LocalSqlConnectionString ([string]$connection)
    if ($check.Database -cne 'RasheePharmaDb_LocalSmokeTests' -or $check.Server -cnotmatch '^host\.docker\.internal,\d+$') { Stop-Smoke "Resolved $serviceName configuration is not isolated to the local smoke database." }
}
if ($resolved.services.api.environment.RabbitMQ__Host -cne 'rabbitmq' -or $resolved.services.'bulk-upload-worker'.environment.RabbitMQ__Host -cne 'rabbitmq' -or $resolved.services.frontend.environment.API_INTERNAL_BASE_URL -cne 'http://api:8080/api') { Stop-Smoke 'Resolved application service URLs do not point to the private local Compose services.' }
$apiPort = $resolved.services.api.ports | Select-Object -First 1
$frontendPort = $resolved.services.frontend.ports | Select-Object -First 1
if ($apiPort.host_ip -cne '127.0.0.1' -or $apiPort.published -cne '15104' -or $apiPort.target -ne 8080 -or $frontendPort.host_ip -cne '127.0.0.1' -or $frontendPort.published -cne '13000' -or $frontendPort.target -ne 3000) { Stop-Smoke 'Resolved host port bindings differ from the loopback-only smoke-test ports.' }

# Refuse to take over an existing project deployment or occupied localhost ports.
$existing = Invoke-DockerSafe ($composePrefix + @('ps','-a','-q')) 'Could not inspect the local smoke Compose project.'
if (($existing -join '').Trim()) { Stop-Smoke 'Containers for this local smoke project already exist. Inspect them or run the separately confirmed cleanup script first.' }
$network = & docker network ls --filter "name=^rasheepharma-local-smoke-network$" --format '{{.Name}}' 2>$null
if ($LASTEXITCODE -ne 0) { Stop-Smoke 'Could not check for an existing local smoke network.' }
if (($network -join '').Trim()) { Stop-Smoke 'A network named rasheepharma-local-smoke-network already exists. Inspect it and use confirmed project cleanup before retrying.' }
foreach ($port in @(13000,15104)) {
    $listener = Get-NetTCPConnection -State Listen -LocalPort $port -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($listener) { Stop-Smoke "Required localhost port $port is already in use." }
}

# Report and re-check the exact local SQL target before any permitted database creation.
Write-Host "SQL target: $dbName via 127.0.0.1,$sqlPort"
if ($dbName -cne 'RasheePharmaDb_LocalSmokeTests' -or $server -cne 'host.docker.internal,1433') { Stop-Smoke 'Local SQL safety guard failed; no SQL command was run.' }

# Read-only SQL preflight first checks existence and CREATE DATABASE permission.
$env:SQLCMDPASSWORD = $sqlPassword
try {
    $stateResult = & sqlcmd -S "127.0.0.1,$sqlPort" -d master -U $sqlUser -C -b -h -1 -W -Q "SET NOCOUNT ON; SELECT CONCAT(CASE WHEN DB_ID(N'RasheePharmaDb_LocalSmokeTests') IS NULL THEN '0' ELSE '1' END,'|',CASE WHEN IS_SRVROLEMEMBER(N'dbcreator')=1 OR HAS_PERMS_BY_NAME(NULL,NULL,N'CREATE ANY DATABASE')=1 THEN '1' ELSE '0' END);" 2>$null
    $state = (($stateResult -join '').Trim() -split '\|')
    if ($LASTEXITCODE -ne 0 -or $state.Count -ne 2 -or $state[0] -notin @('0','1') -or $state[1] -notin @('0','1')) { Stop-Smoke 'Local SQL read-only preflight failed; no database changes were made.' }
    if ($state[0] -eq '0') {
        if ($state[1] -eq '1') {
            Write-Host 'Dedicated local smoke database is absent; login has CREATE DATABASE permission. Creating only RasheePharmaDb_LocalSmokeTests.'
            & sqlcmd -S "127.0.0.1,$sqlPort" -d master -U $sqlUser -C -b -Q "IF DB_ID(N'RasheePharmaDb_LocalSmokeTests') IS NULL CREATE DATABASE [RasheePharmaDb_LocalSmokeTests];" 2>$null | Out-Null
            if ($LASTEXITCODE -ne 0) { Stop-Smoke 'Could not create the exact dedicated local smoke database.' }
        } else {
            $adminSqlPath = Join-Path $repoRoot 'deploy/local-smoke/create-local-smoke-db.sql'
            if (Test-Path -LiteralPath $adminSqlPath) { Stop-Smoke 'Local login cannot create the DB and the SSMS helper already exists; inspect that file before proceeding.' }
            $adminSql = @"
IF DB_ID(N'RasheePharmaDb_LocalSmokeTests') IS NULL
BEGIN
    CREATE DATABASE [RasheePharmaDb_LocalSmokeTests];
END
GO
IF SUSER_ID(N'rasheepharma_smoke') IS NULL
    THROW 51000, 'Expected local SQL login rasheepharma_smoke was not found.', 1;
GO
USE [RasheePharmaDb_LocalSmokeTests];
GO
IF DATABASE_PRINCIPAL_ID(N'rasheepharma_smoke') IS NULL
    CREATE USER [rasheepharma_smoke] FOR LOGIN [rasheepharma_smoke];
GO
IF IS_ROLEMEMBER(N'db_owner', N'rasheepharma_smoke') <> 1
    ALTER ROLE [db_owner] ADD MEMBER [rasheepharma_smoke];
GO
"@
            [IO.File]::WriteAllText($adminSqlPath,$adminSql,[Text.UTF8Encoding]::new($false))
            Stop-Smoke 'Local SQL login cannot create databases. Run deploy/local-smoke/create-local-smoke-db.sql in SSMS using an administrator login, then rerun this smoke test.'
        }
    }
    $existsResult = & sqlcmd -S "127.0.0.1,$sqlPort" -d master -U $sqlUser -C -b -h -1 -W -Q "SET NOCOUNT ON; SELECT CASE WHEN DB_ID(N'RasheePharmaDb_LocalSmokeTests') IS NULL THEN 0 ELSE 1 END;" 2>$null
    if ($LASTEXITCODE -ne 0 -or (($existsResult -join '').Trim() -ne '1')) { Stop-Smoke 'The exact dedicated local smoke database is not accessible after preflight.' }
} finally { Remove-Item Env:SQLCMDPASSWORD -ErrorAction SilentlyContinue }

New-Item -ItemType Directory -Path $uploadPath -Force | Out-Null
Write-Host 'Building isolated local-smoke images...'
Invoke-DockerSafe ($composePrefix + @('build','api','frontend','bulk-upload-worker','db-migrator')) 'Local image build failed. No services were started.' | Out-Null

Write-Host 'Starting only the local RabbitMQ service...'
Invoke-DockerSafe ($composePrefix + @('up','-d','--no-build','rabbitmq')) 'RabbitMQ failed to start. No automatic cleanup was run.' | Out-Null
$rabbitReady = $false
for ($i=0; $i -lt 60; $i++) {
    $state = & docker inspect --format '{{.State.Health.Status}}' "$project-rabbitmq-1" 2>$null
    if ($LASTEXITCODE -eq 0 -and (($state -join '').Trim() -eq 'healthy')) { $rabbitReady = $true; break }
    Start-Sleep -Seconds 2
}
if (-not $rabbitReady) { Stop-Smoke 'Local RabbitMQ did not become healthy. Containers were left in place for diagnosis.' }

Write-Host 'Running the one-shot database migrator without seeders...'
Invoke-DockerSafe ($composePrefix + @('run','--no-deps','db-migrator')) 'Database migration failed. No automatic cleanup was run; inspect local migrator output with the documented command.' | Out-Null

# Verify the latest repository migration and tables needed by the bulk-upload path.
$env:SQLCMDPASSWORD = $sqlPassword
try {
    $schemaQuery = "SET NOCOUNT ON; SELECT CASE WHEN OBJECT_ID(N'dbo.__EFMigrationsHistory',N'U') IS NOT NULL AND EXISTS(SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId=N'20261125100000_AddUniqueRoleName') AND OBJECT_ID(N'dbo.Products',N'U') IS NOT NULL AND OBJECT_ID(N'dbo.ProductImages',N'U') IS NOT NULL AND OBJECT_ID(N'dbo.BulkUploadJobs',N'U') IS NOT NULL AND OBJECT_ID(N'dbo.BulkUploadFiles',N'U') IS NOT NULL AND OBJECT_ID(N'dbo.BulkUploadDispatchOutbox',N'U') IS NOT NULL THEN 1 ELSE 0 END;"
    $schemaResult = & sqlcmd -S "127.0.0.1,$sqlPort" -d RasheePharmaDb_LocalSmokeTests -U $sqlUser -C -b -h -1 -W -Q $schemaQuery 2>$null
    if ($LASTEXITCODE -ne 0 -or (($schemaResult -join '').Trim() -ne '1')) { Stop-Smoke 'Migration history or required local bulk-upload schema verification failed.' }
} finally { Remove-Item Env:SQLCMDPASSWORD -ErrorAction SilentlyContinue }

Write-Host 'Starting local API, frontend, and bulk-upload worker...'
Invoke-DockerSafe ($composePrefix + @('up','-d','--no-build','--no-recreate','api','frontend','bulk-upload-worker')) 'Application services failed to start. Containers were left in place for diagnosis.' | Out-Null

$timeout = 180
if ($envValues.ContainsKey('LOCAL_SMOKE_TIMEOUT_SECONDS')) { $parsed=0; if ([int]::TryParse($envValues['LOCAL_SMOKE_TIMEOUT_SECONDS'],[ref]$parsed) -and $parsed -ge 30 -and $parsed -le 900) { $timeout=$parsed } }
$apiHealthy = $false; $frontHealthy = $false
for ($i=0; $i -lt $timeout; $i+=3) {
    try { $apiResponse=Invoke-WebRequest -Uri 'http://127.0.0.1:15104/health' -TimeoutSec 3; if ($apiResponse.StatusCode -eq 200) {$apiHealthy=$true} } catch {}
    try { $frontResponse=Invoke-WebRequest -Uri 'http://127.0.0.1:13000/' -TimeoutSec 3; if ($frontResponse.StatusCode -eq 200) {$frontHealthy=$true} } catch {}
    if ($apiHealthy -and $frontHealthy) {break}
    Start-Sleep -Seconds 3
}
if (-not $apiHealthy) { Stop-Smoke 'API /health did not return HTTP 200. Services remain available for diagnosis.' }
try {
    $dbProbe=Invoke-WebRequest -Uri 'http://127.0.0.1:15104/api/ProductImages/product/0' -TimeoutSec 15
    if ($dbProbe.StatusCode -ne 200) { Stop-Smoke 'API read-only product-image DB connectivity probe did not return HTTP 200.' }
} catch { Stop-Smoke 'API read-only product-image DB connectivity probe failed. Check API logs and local SQL configuration.' }
if (-not $frontHealthy) { Stop-Smoke 'Frontend did not return HTTP 200. Services remain available for diagnosis.' }

# Verify frontend container DNS/routing to API without logging response content.
$internalProbe = Invoke-DockerSafe ($composePrefix + @('exec','-T','frontend','node','-e',"const u=process.env.API_INTERNAL_BASE_URL; fetch(u.slice(0,u.lastIndexOf('/api'))+'/health').then(r=>process.exit(r.ok?0:1)).catch(()=>process.exit(1))")) 'Frontend container cannot reach the API over its configured private Compose URL.'
$workerReady = $false
for ($i=0; $i -lt [Math]::Min($timeout,180); $i+=3) {
    $workerLog = & docker logs "$project-bulk-upload-worker-1" 2>$null
    if (($workerLog -join "`n") -match 'Bulk upload RabbitMQ consumer registered') { $workerReady=$true; break }
    Start-Sleep -Seconds 3
}
if (-not $workerReady) { Stop-Smoke 'Worker consumer registration was not observed. Check worker and RabbitMQ logs; services remain running.' }

$vhostResult = Invoke-DockerSafe ($composePrefix + @('exec','-T','rabbitmq','rabbitmqctl','list_vhosts','name')) 'Could not query the isolated RabbitMQ vhost list.'
if (($vhostResult -join "`n") -notmatch '(?m)^/local-smoke\s*$') { Stop-Smoke 'Dedicated /local-smoke RabbitMQ vhost was not found.' }
$queueResult = Invoke-DockerSafe ($composePrefix + @('exec','-T','rabbitmq','rabbitmqctl','-p','/local-smoke','list_queues','name','consumers','messages_ready')) 'Could not inspect queues in the isolated RabbitMQ vhost.'
$expectedQueue = [regex]::Escape($envValues['RabbitMQ__BulkUploadQueueName'])
if (($queueResult -join "`n") -notmatch "(?m)^$expectedQueue\s+1\s+0\s*$") { Stop-Smoke 'Expected bulk-upload queue is absent, has no consumer, or has queued work.' }
$expectedDlq = [regex]::Escape($envValues['RabbitMQ__DeadLetterQueueName'])
if (($queueResult -join "`n") -notmatch "(?m)^$expectedDlq\s+\d+\s+0\s*$") { Stop-Smoke 'Expected local dead-letter queue was not declared.' }
$exchangeResult = Invoke-DockerSafe ($composePrefix + @('exec','-T','rabbitmq','rabbitmqctl','-p','/local-smoke','list_exchanges','name','type')) 'Could not inspect exchanges in the isolated RabbitMQ vhost.'
$expectedExchange = [regex]::Escape($envValues['RabbitMQ__DeadLetterExchangeName'])
if (($exchangeResult -join "`n") -notmatch "(?m)^$expectedExchange\s+direct\s*$") { Stop-Smoke 'Expected local dead-letter exchange was not declared as direct.' }

Write-Host 'PASS: local DB creation/access, migrations and schema, RabbitMQ vhost/topology, API health/DB read, frontend HTTP/routing, and worker consumer checks succeeded.' -ForegroundColor Green
Write-Host "Project: $project | API: http://localhost:15104 | Frontend: http://localhost:13000"
Write-Host 'No bulk-upload job was submitted. No cleanup or database deletion was performed.'
