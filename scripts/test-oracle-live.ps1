<#
.SYNOPSIS
  Ephemeral Oracle live-test harness for the Avalonia Oracle plugin (Phase 0).

.DESCRIPTION
  Starts a throwaway Oracle container (default gvenzl/oracle-free:23-slim; set
  JUSTYBASE_ORACLE_IMAGE for another image), waits until the database is open,
  provisions the JBL_LIVE test user (idempotent; PLAN_TABLE installed), then
  optionally runs the Oracle live suites with ORACLE_LIVE_TEST_REQUIRED=true
  so missing configuration fails instead of silently skipping:

    * sibling JustyBase.NetezzaSql integration tests (FullyQualifiedName~OracleLive)
    * source/JustyBase.IntegrationTests (Category=OracleLive, plugin driver smoke)

  Both CDB/PDB images (23ai Free) and non-CDB images (community 19c) are
  supported; the mode is detected from V$DATABASE.CDB and the service name is
  the discovered PDB or the configured SID respectively.

  Actions:
    Up     start/reuse the container, wait, provision, print the env block
    Test   Up + run both live suites above (default)
    Down   remove the container and all of its data
    Status print container state and TCP reachability

  The container binds 127.0.0.1 only and holds no durable data. Never point
  it at production credentials or data. The sibling harness is
  ../JustyBase.NetezzaSql/eng/Run-OracleLiveProof.ps1 (parser/linter only);
  this script is the Avalonia entry point and also runs that suite.

.PARAMETER Distro
  WSL distro hosting Docker (default: $env:JUSTYBASE_WSL_DISTRO or Ubuntu).

.PARAMETER Configuration
  dotnet configuration for the test suites (default Release).

.PARAMETER Privileged
  Also grant SELECT_CATALOG_ROLE + ALTER SYSTEM (session-monitor halves of
  EXPLAIN ANALYZE / cancel / kill verification in later phases).

.PARAMETER Teardown
  With -Action Test, remove the container after the suites finish.

.EXAMPLE
  pwsh ./scripts/test-oracle-live.ps1
  pwsh ./scripts/test-oracle-live.ps1 -Action Up -Privileged
  pwsh ./scripts/test-oracle-live.ps1 -Action Down

  # 19c non-CDB leg (community image; Oracle's official 19c registry image
  # needs an Oracle account and license acceptance):
  $env:JUSTYBASE_ORACLE_IMAGE='doctorkirk/oracle-19c:19.3'
  $env:JUSTYBASE_ORACLE_SID='JBL19'
  pwsh ./scripts/test-oracle-live.ps1 -Action Test -Privileged -ReadyTimeoutSeconds 2400

.NOTES
  Configuration via environment (all optional):
    ORACLE_LIVE_TEST_PASSWORD   throwaway password (default JbLive26Throwaway;
                                keep it simple: letters/digits/underscore)
    ORACLE_LIVE_TEST_PORT       host port (default 1521)
    ORACLE_LIVE_TEST_USER       test schema (default JBL_LIVE)
    JUSTYBASE_ORACLE_IMAGE      image (default gvenzl/oracle-free:23-slim)
    JUSTYBASE_ORACLE_SID        database SID for new containers (default FREE;
                                use JBL19 for the 19c image)
    JUSTYBASE_ORACLE_PDB        optional PDB name passed to images that create
                                a CDB (default: image default)
    JUSTYBASE_ORACLE_MEMORY     docker --memory (default 5g)
    JUSTYBASE_ORACLE_PRIVILEGED=1  same as -Privileged
#>
[CmdletBinding()]
param(
    [ValidateSet('Up', 'Down', 'Status', 'Test')]
    [string] $Action = 'Test',

    [string] $Distro = 'Ubuntu',

    [string] $Configuration = 'Release',

    [switch] $Privileged,

    [switch] $Teardown,

    [int] $ReadyTimeoutSeconds = 900
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false

$repositoryRoot = Split-Path -Parent $PSScriptRoot
$containerName = 'justybase-oracle-live'
$image = if ([string]::IsNullOrWhiteSpace($env:JUSTYBASE_ORACLE_IMAGE)) { 'gvenzl/oracle-free:23-slim' } else { $env:JUSTYBASE_ORACLE_IMAGE }
$memory = if ([string]::IsNullOrWhiteSpace($env:JUSTYBASE_ORACLE_MEMORY)) { '5g' } else { $env:JUSTYBASE_ORACLE_MEMORY }
$port = if ($env:ORACLE_LIVE_TEST_PORT -match '^\d+$') { [int]$env:ORACLE_LIVE_TEST_PORT } else { 1521 }
$user = if ([string]::IsNullOrWhiteSpace($env:ORACLE_LIVE_TEST_USER)) { 'JBL_LIVE' } else { $env:ORACLE_LIVE_TEST_USER.ToUpperInvariant() }
$sid = if ([string]::IsNullOrWhiteSpace($env:JUSTYBASE_ORACLE_SID)) { 'FREE' } else { $env:JUSTYBASE_ORACLE_SID.ToUpperInvariant() }
$pdb = $env:JUSTYBASE_ORACLE_PDB
$script:Service = 'FREEPDB1'
$script:PdbDiscovered = $false
$script:IsCdb = $null
$script:OracleSid = $sid
$isPrivileged = $Privileged.IsPresent -or $env:JUSTYBASE_ORACLE_PRIVILEGED -eq '1'

if ([string]::IsNullOrWhiteSpace($env:JUSTYBASE_WSL_DISTRO) -eq $false -and $Distro -eq 'Ubuntu') {
    $Distro = $env:JUSTYBASE_WSL_DISTRO
}

$password = $env:ORACLE_LIVE_TEST_PASSWORD
if ([string]::IsNullOrWhiteSpace($password)) {
    $password = 'JbLive26Throwaway'
    Write-Host '[oracle-live] ORACLE_LIVE_TEST_PASSWORD not set; using the documented throwaway default (loopback container only).' -ForegroundColor Yellow
}

$script:RemoteScriptCounter = 0

function Invoke-Docker {
    param(
        [Parameter(Mandatory)][string[]] $DockerArgs,
        [switch] $Quiet
    )

    $output = & wsl -d $Distro -- docker @DockerArgs 2>&1
    $exitCode = $LASTEXITCODE
    $text = ($output | Out-String)
    if (-not $Quiet -and $text) {
        Write-Host $text.TrimEnd()
    }

    return [pscustomobject]@{ ExitCode = $exitCode; Output = $text }
}

function ConvertTo-WslPath {
    param([Parameter(Mandatory)][string] $WindowsPath)

    $normalized = $WindowsPath -replace '\\', '/'
    if ($normalized -match '^([a-zA-Z]):/(.*)$') {
        return "/mnt/$($Matches[1].ToLowerInvariant())/$($Matches[2])"
    }

    return $normalized
}

function Invoke-SqlInContainer {
    param(
        [Parameter(Mandatory)][string] $Sql,
        [switch] $Quiet
    )

    $script:RemoteScriptCounter++
    $remoteFile = "/tmp/justybase-oracle-$PID-$($script:RemoteScriptCounter).sql"
    $tempDir = Join-Path ([IO.Path]::GetTempPath()) "justybase-oracle-$PID-$($script:RemoteScriptCounter)"
    New-Item -ItemType Directory -Path $tempDir -Force | Out-Null
    try {
        $localFile = Join-Path $tempDir 'script.sql'
        [IO.File]::WriteAllText($localFile, $Sql)

        $copied = Invoke-Docker -Quiet @('cp', (ConvertTo-WslPath $localFile), "${containerName}:$remoteFile")
        if ($copied.ExitCode -ne 0) {
            return [pscustomobject]@{ ExitCode = $copied.ExitCode; Output = $copied.Output }
        }

        if ($Quiet) {
            return Invoke-Docker -Quiet @('exec', $containerName, 'timeout', '60s', 'sqlplus', '-s', '/', 'as', 'sysdba', "@$remoteFile")
        }

        return Invoke-Docker @('exec', $containerName, 'timeout', '60s', 'sqlplus', '-s', '/', 'as', 'sysdba', "@$remoteFile")
    }
    finally {
        # Best effort: files copied as root may not be removable by the exec user.
        Invoke-Docker -Quiet @('exec', '-u', 'oracle', $containerName, 'rm', '-f', $remoteFile) | Out-Null
        Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Get-ContainerState {
    $result = Invoke-Docker -Quiet @('inspect', '--format', '{{.State.Status}} {{.State.Running}}', $containerName)
    if ($result.ExitCode -ne 0) {
        return 'absent'
    }

    if ($result.Output.Trim().StartsWith('running true')) {
        return 'running'
    }

    return 'stopped'
}

function Test-TcpReachable {
    $client = [System.Net.Sockets.TcpClient]::new()
    try {
        $task = $client.ConnectAsync('127.0.0.1', $port)
        return $task.Wait(3000) -and $client.Connected
    }
    catch {
        return $false
    }
    finally {
        $client.Dispose()
    }
}

function Discover-PdbName {
    $probe = Invoke-SqlInContainer -Quiet @"
SET PAGESIZE 0 FEEDBACK OFF HEADING OFF TRIMSPOOL ON
SELECT NAME FROM V`$PDBS WHERE NAME <> 'PDB`$SEED' ORDER BY CON_ID;
EXIT;
"@
    if ($probe.ExitCode -ne 0) {
        return $null
    }

    foreach ($line in ($probe.Output -split "`r?`n")) {
        $trimmed = $line.Trim()
        if ($trimmed -match '^[A-Z][A-Z0-9_#$]*$' -and $trimmed -ne 'PDB$SEED') {
            return $trimmed
        }
    }

    return $null
}

function Get-CdbMode {
    # Community 19c images (for example doctorkirk/oracle-19c) are non-CDB
    # single-instance databases: there is no PDB to discover and no
    # ALTER SESSION SET CONTAINER. V$DATABASE.CDB exists on 12c+ and tells us
    # which provisioning path to use before the PDB probe runs.
    $probe = Invoke-SqlInContainer -Quiet @"
SET PAGESIZE 0 FEEDBACK OFF HEADING OFF TRIMSPOOL ON
SELECT CDB FROM V`$DATABASE;
EXIT;
"@
    if ($probe.ExitCode -ne 0) {
        return $null
    }

    foreach ($line in ($probe.Output -split "`r?`n")) {
        $trimmed = $line.Trim().ToUpperInvariant()
        if ($trimmed -eq 'YES') {
            return 'CDB'
        }

        if ($trimmed -eq 'NO') {
            return 'NONCDB'
        }
    }

    return $null
}

function Test-ContainerReady {
    if ($script:IsCdb -eq 'NONCDB') {
        $probe = Invoke-SqlInContainer -Quiet @"
SET PAGESIZE 0 FEEDBACK OFF HEADING OFF TRIMSPOOL ON
SELECT OPEN_MODE FROM V`$DATABASE;
EXIT;
"@
        return $probe.ExitCode -eq 0 -and $probe.Output -match 'READ WRITE'
    }

    $probe = Invoke-SqlInContainer -Quiet @"
ALTER SESSION SET CONTAINER = $($script:Service);
SELECT OPEN_MODE FROM V`$PDBS WHERE NAME = '$($script:Service.ToUpperInvariant())';
EXIT;
"@
    return $probe.ExitCode -eq 0 -and $probe.Output -match 'READ WRITE'
}

function Wait-OracleReady {
    $deadline = [DateTime]::UtcNow.AddSeconds($ReadyTimeoutSeconds)
    $lastState = ''
    while ([DateTime]::UtcNow -lt $deadline) {
        $state = Get-ContainerState
        if ($state -ne $lastState) {
            Write-Host "[oracle-live] state: $state"
            $lastState = $state
        }

        if ($state -eq 'absent') {
            Invoke-Docker @('logs', '--tail', '80', $containerName) | Out-Null
            throw 'Oracle container disappeared during startup; see logs above.'
        }

        if ($state -eq 'running') {
            if ($null -eq $script:IsCdb) {
                $mode = Get-CdbMode
                if ($mode -eq 'NONCDB') {
                    $script:IsCdb = 'NONCDB'
                    $script:Service = $script:OracleSid
                    $script:PdbDiscovered = $true
                    Write-Host "[oracle-live] non-CDB instance detected; using service $($script:Service)"
                }
                elseif ($mode -eq 'CDB') {
                    $script:IsCdb = 'CDB'
                }
            }

            if ($script:IsCdb -eq 'CDB' -and -not $script:PdbDiscovered) {
                $discovered = Discover-PdbName
                if ($discovered) {
                    if ($discovered -ne $script:Service) {
                        Write-Host "[oracle-live] PDB discovered in container: $discovered (configured service is not this container; using the container PDB)"
                    }
                    $script:Service = $discovered
                    $script:PdbDiscovered = $true
                }
            }

            if ($script:PdbDiscovered -and (Test-ContainerReady)) {
                return
            }
        }

        Start-Sleep -Seconds 10
    }

    Invoke-Docker @('logs', '--tail', '80', $containerName) | Out-Null
    throw "Oracle container did not become ready within ${ReadyTimeoutSeconds}s; see logs above."
}

function Ensure-Container {
    $state = Get-ContainerState
    if ($state -eq 'running') {
        Write-Host "[oracle-live] reusing running container `"$containerName`""
        return
    }

    if ($state -eq 'stopped') {
        Write-Host "[oracle-live] starting existing container `"$containerName`""
        $started = Invoke-Docker @('start', $containerName)
        if ($started.ExitCode -ne 0) {
            throw 'Failed to start the existing Oracle container.'
        }
        return
    }

    Write-Host "[oracle-live] creating `"$containerName`" from $image"
    $dockerArgs = @(
        'run', '-d', '--name', $containerName,
        '--memory', $memory,
        '--shm-size=1g',
        '-p', "127.0.0.1:${port}:1521",
        '-e', "ORACLE_PASSWORD=$password",
        # Official/community 19c images read ORACLE_PWD; gvenzl images read ORACLE_PASSWORD.
        '-e', "ORACLE_PWD=$password",
        '-e', "ORACLE_SID=$sid",
        '-e', 'ORACLE_CHARACTERSET=AL32UTF8'
    )
    if (-not [string]::IsNullOrWhiteSpace($pdb)) {
        $dockerArgs += @('-e', "ORACLE_PDB=$pdb")
    }
    $dockerArgs += $image
    $created = Invoke-Docker $dockerArgs
    if ($created.ExitCode -ne 0) {
        throw 'Failed to create the Oracle container (is the host port free and the image available?).'
    }
}

function Build-ProvisionSql {
    # Oracle 23ai rejects single-quoted password literals (ORA-00988); passwords
    # are delimited identifiers and need double quotes.
    $passwordLiteral = '"' + ($password -replace '"', '""') + '"'
    $lines = @(
        'WHENEVER SQLERROR CONTINUE;'
    )
    if ($script:IsCdb -ne 'NONCDB') {
        $lines += "ALTER SESSION SET CONTAINER = $($script:Service);"
    }
    $lines += @(
        "CREATE USER $user IDENTIFIED BY $passwordLiteral DEFAULT TABLESPACE USERS QUOTA UNLIMITED ON USERS;",
        "ALTER USER $user IDENTIFIED BY $passwordLiteral;",
        "GRANT CREATE SESSION, CREATE TABLE, CREATE VIEW, CREATE PROCEDURE, CREATE SEQUENCE, CREATE SYNONYM, CREATE TRIGGER, CREATE TYPE, CREATE MATERIALIZED VIEW, QUERY REWRITE TO $user;"
    )
    if ($isPrivileged) {
        $lines += "GRANT SELECT_CATALOG_ROLE TO $user;"
        $lines += "GRANT ALTER SYSTEM TO $user;"
    }
    $lines += 'EXIT;'
    return ($lines -join "`n") + "`n"
}

function Ensure-PlanTable {
    $homeResult = Invoke-Docker -Quiet @('exec', $containerName, 'printenv', 'ORACLE_HOME')
    $oracleHome = $homeResult.Output.Trim()
    if ($homeResult.ExitCode -ne 0 -or [string]::IsNullOrWhiteSpace($oracleHome)) {
        throw 'Could not read ORACLE_HOME inside the container to install PLAN_TABLE.'
    }

    $installSql = @"
CONNECT ${user}/${password}@//localhost:1521/$($script:Service)
@${oracleHome}/rdbms/admin/utlxplan.sql
EXIT;
"@
    Invoke-SqlInContainer -Quiet $installSql | Out-Null

    $verifySql = @"
CONNECT ${user}/${password}@//localhost:1521/$($script:Service)
SELECT COUNT(*) AS CNT FROM PLAN_TABLE;
EXIT;
"@
    $verify = Invoke-SqlInContainer -Quiet $verifySql
    if ($verify.ExitCode -ne 0 -or $verify.Output -notmatch '(?m)^\s*\d+\s*$') {
        throw 'PLAN_TABLE is not available in the test schema after running utlxplan.sql.'
    }

    Write-Host '[oracle-live] PLAN_TABLE installed in test schema.'
}

function Provision-TestUser {
    Write-Host '[oracle-live] provisioning test user...'
    $result = Invoke-SqlInContainer (Build-ProvisionSql)
    if ($result.ExitCode -ne 0) {
        throw 'Provisioning SQL failed (see sqlplus output above).'
    }

    # sqlplus exits 0 despite SQL errors under WHENEVER SQLERROR CONTINUE, so
    # verify instead of trusting the exit code.
    $verify = Invoke-SqlInContainer -Quiet @"
ALTER SESSION SET CONTAINER = $($script:Service);
SELECT USERNAME FROM DBA_USERS WHERE USERNAME = '$user';
EXIT;
"@
    if ($verify.ExitCode -ne 0 -or -not $verify.Output.Contains($user)) {
        throw "Provisioning did not create user $user in PDB $($script:Service)."
    }

    Ensure-PlanTable
}

function Set-LiveEnvironment {
    $env:ORACLE_LIVE_TEST_HOST = '127.0.0.1'
    $env:ORACLE_LIVE_TEST_PORT = "$port"
    $env:ORACLE_LIVE_TEST_DATABASE = $script:Service
    $env:ORACLE_LIVE_TEST_USER = $user
    $env:ORACLE_LIVE_TEST_PASSWORD = $password
    $env:ORACLE_LIVE_TEST_REQUIRED = 'true'
    if ($isPrivileged) {
        $env:JUSTYBASE_ORACLE_PRIVILEGED = '1'
    }
}

function Show-EnvironmentBlock {
    Write-Host ''
    Write-Host '[oracle-live] live-suite environment is set for this session (ORACLE_LIVE_TEST_REQUIRED=true).'
    Write-Host "  HOST=127.0.0.1 PORT=$port DATABASE=$($script:Service) USER=$user"
    Write-Host '  (password matches the provisioned throwaway test user; not printed)'
}

function Invoke-Up {
    Ensure-Container
    Wait-OracleReady
    Provision-TestUser

    if (-not (Test-TcpReachable)) {
        throw "Oracle is ready inside the container but not reachable at 127.0.0.1:${port} from Windows (check WSL localhost forwarding / port mapping)."
    }

    Write-Host "[oracle-live] TCP 127.0.0.1:${port} reachable from Windows."
    Set-LiveEnvironment
    Show-EnvironmentBlock
}

function Invoke-Tests {
    Set-LiveEnvironment

    $siblingProject = Join-Path (Split-Path -Parent $repositoryRoot) 'JustyBase.NetezzaSql\tests\JustyBase.NetezzaSql.IntegrationTests\JustyBase.NetezzaSql.IntegrationTests.csproj'
    if (-not (Test-Path -LiteralPath $siblingProject)) {
        throw "Sibling JustyBase.NetezzaSql integration project not found at $siblingProject (required checkout next to this repo)."
    }

    Write-Host '==> Oracle live parser/linter suite (JustyBase.NetezzaSql)' -ForegroundColor Cyan
    dotnet test $siblingProject -c $Configuration --filter 'FullyQualifiedName~OracleLive'
    if ($LASTEXITCODE -ne 0) {
        throw "JustyBase.NetezzaSql Oracle live suite failed with exit code $LASTEXITCODE."
    }

    Write-Host '==> Oracle live driver suite (JustyBase.IntegrationTests, Category=OracleLive)' -ForegroundColor Cyan
    $integrationProject = Join-Path $repositoryRoot 'source\JustyBase.IntegrationTests\JustyBase.IntegrationTests.csproj'
    dotnet test $integrationProject -c $Configuration --filter 'Category=OracleLive'
    if ($LASTEXITCODE -ne 0) {
        throw "JustyBase Oracle live driver suite failed with exit code $LASTEXITCODE."
    }

    Write-Host 'test-oracle-live: all Oracle live suites passed.' -ForegroundColor Green
}

switch ($Action) {
    'Up' {
        Invoke-Up
    }
    'Down' {
        if ((Get-ContainerState) -eq 'absent') {
            Write-Host "[oracle-live] `"$containerName`" does not exist; nothing to remove."
        }
        else {
            $removed = Invoke-Docker @('rm', '-f', $containerName)
            if ($removed.ExitCode -ne 0) {
                throw 'Failed to remove the Oracle container.'
            }
            Write-Host "[oracle-live] removed `"$containerName`" (all data discarded)."
        }
    }
    'Status' {
        $state = Get-ContainerState
        Write-Host "[oracle-live] `"$containerName`" ($image): $state"
        if ($state -eq 'running') {
            $reachable = Test-TcpReachable
            Write-Host "[oracle-live] TCP 127.0.0.1:${port}: $(if ($reachable) { 'reachable' } else { 'not reachable' })"
        }
    }
    'Test' {
        try {
            Invoke-Up
            Invoke-Tests
        }
        finally {
            if ($Teardown) {
                Invoke-Docker -Quiet @('rm', '-f', $containerName) | Out-Null
                Write-Host "[oracle-live] removed `"$containerName`" (-Teardown)."
            }
        }
    }
}
