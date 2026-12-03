[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$composeFile = Join-Path $repoRoot 'deploy/local-smoke/compose.yaml'
$envFile = Join-Path $repoRoot 'deploy/local-smoke/.env'
$project = 'rasheepharma-local-smoke'

if (-not (Test-Path -LiteralPath $envFile -PathType Leaf)) { throw 'Missing deploy/local-smoke/.env; cleanup requires the project interpolation file.' }
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw 'Docker CLI is not installed or not on PATH.' }
$info = & docker info 2>&1
if ($LASTEXITCODE -ne 0) { throw 'Docker Desktop daemon is unavailable.' }
$prefix = @('compose','--project-name',$project,'--env-file',$envFile,'-f',$composeFile,'--profile','migration')
$config = & docker @($prefix + @('config','--quiet')) 2>&1
if ($LASTEXITCODE -ne 0) { throw 'Compose configuration is invalid; cleanup stopped.' }
$containers = & docker @($prefix + @('ps','-a','-q')) 2>$null
if ($LASTEXITCODE -ne 0) { throw 'Could not inspect this Compose project; cleanup stopped.' }
$network = & docker network ls --filter 'name=^rasheepharma-local-smoke-network$' --format '{{.Name}}' 2>$null
if ($LASTEXITCODE -ne 0) { throw 'Could not inspect the local smoke network; cleanup stopped.' }
if (-not (($containers -join '').Trim()) -and -not (($network -join '').Trim())) { Write-Host 'No containers or network exist for rasheepharma-local-smoke.'; exit 0 }
if (($network -join '').Trim()) {
    $owner = & docker network inspect --format '{{ index .Labels "com.docker.compose.project" }}' rasheepharma-local-smoke-network 2>$null
    if ($LASTEXITCODE -ne 0 -or (($owner -join '').Trim() -cne $project)) { throw 'The named network is not labeled as owned by this Compose project; cleanup stopped.' }
}

Write-Host 'This removes only containers and the network in Compose project rasheepharma-local-smoke.' -ForegroundColor Yellow
Write-Host 'It does not remove images, the SQL database, or the local uploads directory.'
$confirmation = Read-Host 'Type exactly: REMOVE LOCAL SMOKE CONTAINERS AND NETWORK'
if ($confirmation -cne 'REMOVE LOCAL SMOKE CONTAINERS AND NETWORK') { Write-Host 'Cancelled; nothing was removed.'; exit 0 }

# Remove service and one-off containers for this Compose project, then its network.
# Deliberately no -v, --rmi, volume deletion, database commands, or broad Docker prune.
& docker @($prefix + @('rm','--force','--stop','--all'))
if ($LASTEXITCODE -ne 0) { throw 'Compose could not remove this project containers. No broader cleanup was attempted.' }
& docker @($prefix + @('down'))
if ($LASTEXITCODE -ne 0) { throw 'Compose could not remove this project containers/network. No broader cleanup was attempted.' }
Write-Host 'Removed this project containers and network. SQL database, images, and upload files remain.' -ForegroundColor Green
