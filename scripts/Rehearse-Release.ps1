<#
.SYNOPSIS
    Rehearses a release on this machine: stands the packaged application up as an isolated staging copy, restarts it,
    and proves a restore from backup. Nothing outside its own working folder, one disposable database and the
    certificate it creates is touched.

.DESCRIPTION
    Actions (run in this order; each prints what it did and fails loudly):

      Up                Verify the package hash, unpack it, create the database with db\provision.sql, apply the grant
                        scripts and the schema script, load the catalog with the packaged tool and reconcile it, create
                        an administrator with --setup-admin, create a self-signed certificate, start the packaged
                        application under Kestrel with HTTPS in the Staging environment and wait for /health/ready.
      Restart           Stop the application and start it again with the same settings.
      RestoreRehearsal  Back up the database (full + log), restore it under another name and compare every table,
                        then rehearse a disaster: drop the database, empty the file-storage and key folders, restore all
                        three from backup, start the application and show that a sign-in cookie issued before the
                        disaster still works and the data and an uploaded image are intact.
      Down              Stop the application and remove the databases, logins, certificate and files it created.

    It follows docs\backend\DEPLOYMENT.md step by step, with two differences forced by a single developer machine:
    the schema is applied as the current Windows identity (the deployment identity cannot be impersonated) and the
    application runs as the current Windows identity (not an IIS application pool). IIS and the ASP.NET Core Module
    are not exercised.

    The working folder holds a state file with throwaway random secrets; delete it with -Action Down.

.PARAMETER Package
    The release zip. Default: the newest artifacts\release\LumaBeauty-*.zip.

.PARAMETER RaiseRateLimits
    Raise the sign-in and checkout limits so a browser test suite can run against the instance. Leave it off to
    exercise the default limits.

.EXAMPLE
    .\scripts\Rehearse-Release.ps1 -Action Up -RaiseRateLimits
    npm run test:e2e -- --attach https://localhost:7443        (with E2E_* variables from the printed summary)
    .\scripts\Rehearse-Release.ps1 -Action Restart
    .\scripts\Rehearse-Release.ps1 -Action RestoreRehearsal
    .\scripts\Rehearse-Release.ps1 -Action Down
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Up', 'Restart', 'RestoreRehearsal', 'Down')]
    [string]$Action,

    [string]$Package,
    [string]$Root,
    [string]$SqlServer = 'localhost',
    [int]$HttpsPort = 7443,
    [int]$HttpPort = 7080,
    [string]$DeployPrincipal = 'NT AUTHORITY\NETWORK SERVICE',
    [string]$AppPrincipal = 'NT AUTHORITY\LOCAL SERVICE',
    [switch]$RaiseRateLimits
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$backend = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $Root) { $Root = Join-Path $backend 'artifacts\staging' }
$stateFile = Join-Path $Root 'state.json'
$environmentName = 'Staging'

# A rehearsal certificate is self-signed on purpose. A script-block callback does not work here (the TLS handshake
# runs on a thread without a PowerShell runspace), so the policy is a small compiled class.
if (-not ('LumaRehearsalTrustPolicy' -as [type])) {
    Add-Type -TypeDefinition @'
using System.Net;
using System.Security.Cryptography.X509Certificates;
public class LumaRehearsalTrustPolicy : ICertificatePolicy
{
    public bool CheckValidationResult(ServicePoint servicePoint, X509Certificate certificate, WebRequest request, int problem) { return true; }
}
'@
}
[System.Net.ServicePointManager]::CertificatePolicy = New-Object LumaRehearsalTrustPolicy
[System.Net.ServicePointManager]::SecurityProtocol = [System.Net.SecurityProtocolType]::Tls12

function Step([string]$message) { Write-Host ''; Write-Host "==> $message" -ForegroundColor Cyan }
function Ok([string]$message) { Write-Host "  ok   $message" -ForegroundColor Green }
function Fail([string]$message) { throw $message }

function New-Secret([int]$bytes) {
    $buffer = New-Object byte[] $bytes
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($buffer)
    ($buffer | ForEach-Object { $_.ToString('x2') }) -join ''
}

function Read-State { if (-not (Test-Path $stateFile)) { Fail "No rehearsal is up (no $stateFile). Run -Action Up first." }; Get-Content $stateFile -Raw | ConvertFrom-Json }
function Write-State($state) { $state | ConvertTo-Json -Depth 6 | Set-Content $stateFile -Encoding UTF8 }

# sqlcmd with the same trust setting the scripts document for a local server.
function Invoke-Sqlcmd([string[]]$arguments) {
    $output = & sqlcmd -S $SqlServer -E -C -b @arguments 2>&1
    if ($LASTEXITCODE -ne 0) { Fail "sqlcmd $($arguments -join ' ') failed:`n$($output -join "`n")" }
    $output
}

function Invoke-Query([string]$database, [string]$query) {
    $rows = Invoke-Sqlcmd @('-d', $database, '-h', '-1', '-W', '-Q', "SET NOCOUNT ON; $query")
    # The comma keeps a single row an array, so callers can always index it.
    return , @($rows | Where-Object { $_ -and "$_".Trim() })
}

function Set-ScriptingVariables($state) {
    $env:DatabaseName = $state.database
    $env:RecoveryModel = 'FULL'
    $env:DeployPrincipal = $DeployPrincipal
    $env:AppPrincipal = $AppPrincipal
}

function Clear-ScriptingVariables {
    Remove-Item Env:DatabaseName, Env:RecoveryModel, Env:DeployPrincipal, Env:AppPrincipal -ErrorAction SilentlyContinue
}

function Test-LoginExists([string]$name) {
    $rows = Invoke-Query 'master' "SELECT CASE WHEN SUSER_ID(N'$name') IS NULL THEN 0 ELSE 1 END"
    [int]$rows[0] -eq 1
}

function Get-ApplicationEnvironment($state) {
    @{
        ASPNETCORE_ENVIRONMENT                         = $environmentName
        Quotes__SigningKey                             = $state.signingKey
        Kestrel__Endpoints__Https__Url                 = "https://localhost:$($state.httpsPort)"
        Kestrel__Endpoints__Https__Certificate__Path   = $state.pfxPath
        Kestrel__Endpoints__Https__Certificate__Password = $state.pfxPassword
        Kestrel__Endpoints__Http__Url                  = "http://localhost:$($state.httpPort)"
    }
}

function Start-Application($state, [int]$httpsPort, [int]$httpPort, [string]$logSuffix = '', [hashtable]$extraEnvironment = @{}) {
    $environment = Get-ApplicationEnvironment $state
    $environment['Kestrel__Endpoints__Https__Url'] = "https://localhost:$httpsPort"
    $environment['Kestrel__Endpoints__Http__Url'] = "http://localhost:$httpPort"
    foreach ($key in $extraEnvironment.Keys) { $environment[$key] = $extraEnvironment[$key] }
    foreach ($key in $environment.Keys) { Set-Item -Path "Env:$key" -Value $environment[$key] }

    $logs = Join-Path $Root 'logs'
    New-Item -ItemType Directory -Force $logs | Out-Null
    $process = Start-Process dotnet -ArgumentList 'LumaBeauty.Api.dll' -WorkingDirectory $state.appPath -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput (Join-Path $logs "api$logSuffix.out.log") -RedirectStandardError (Join-Path $logs "api$logSuffix.err.log")

    foreach ($key in $environment.Keys) { Remove-Item "Env:$key" -ErrorAction SilentlyContinue }

    $deadline = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $deadline) {
        if ($process.HasExited) { Fail "The application exited (code $($process.ExitCode)). See $logs\api$logSuffix.out.log and .err.log" }
        try {
            $ready = Invoke-WebRequest "https://localhost:$httpsPort/health/ready" -UseBasicParsing -TimeoutSec 5
            if ($ready.StatusCode -eq 200) { return $process }
        }
        catch { Start-Sleep -Milliseconds 500 }
    }
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    Fail "The application did not become ready on https://localhost:$httpsPort within 90 seconds."
}

function Stop-Application([int]$processId) {
    if ($processId -le 0) { return }
    $process = Get-Process -Id $processId -ErrorAction SilentlyContinue
    if ($process) {
        Stop-Process -Id $processId -Force
        $process.WaitForExit(15000) | Out-Null
    }
}

function Confirm-ApplicationRunning($state) {
    try {
        if ((Invoke-WebRequest "https://localhost:$($state.httpsPort)/health/ready" -UseBasicParsing -TimeoutSec 5).StatusCode -eq 200) { return }
    }
    catch { }
    Stop-Application $state.processId
    $process = Start-Application $state $state.httpsPort $state.httpPort '.ensure'
    $state.processId = $process.Id
    Write-State $state
    Ok 'the application was not running; started it'
}

function Get-TableFingerprints([string]$database) {
    # Row count and an order-independent checksum of every row, for every table, as one comparable list.
    $tables = Invoke-Query $database "SELECT QUOTENAME(SCHEMA_NAME(schema_id)) + '.' + QUOTENAME(name) FROM sys.tables ORDER BY 1"
    $lines = foreach ($table in $tables) {
        $row = Invoke-Query $database "SELECT COUNT_BIG(*), COALESCE(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM $table"
        "$table | $($row[0] -replace '\s+', ' ')"
    }
    @($lines)
}

function New-WebSession { New-Object Microsoft.PowerShell.Commands.WebRequestSession }

function Invoke-Api([string]$method, [string]$url, $session, $body = $null) {
    $headers = @{}
    if ($method -ne 'GET') {
        $csrf = Invoke-RestMethod "$($url -replace '/api/v1/.*$', '')/api/v1/auth/csrf" -WebSession $session -UseBasicParsing
        $headers[$csrf.headerName] = $csrf.token
    }
    $arguments = @{ Method = $method; Uri = $url; WebSession = $session; Headers = $headers; UseBasicParsing = $true }
    if ($null -ne $body) { $arguments.Body = ($body | ConvertTo-Json -Depth 6); $arguments.ContentType = 'application/json' }
    Invoke-RestMethod @arguments
}

# ---------------------------------------------------------------------------------------------------------------
function Invoke-Up {
    if (Test-Path $stateFile) { Fail "A rehearsal already exists under $Root. Run -Action Down first." }

    if (-not $Package) {
        $Package = (Get-ChildItem (Join-Path $backend 'artifacts\release') -Filter 'LumaBeauty-*.zip' | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
    }
    if (-not $Package -or -not (Test-Path $Package)) { Fail 'No release package found. Build one with scripts\Build-Release.ps1.' }

    Step "Package $(Split-Path $Package -Leaf)"
    $expected = ((Get-Content "$Package.sha256" -Raw).Trim() -split '\s+')[0]
    $actual = (Get-FileHash $Package -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($expected -ne $actual) { Fail "The package hash $actual does not match $expected." }
    Ok "sha256 $actual"

    New-Item -ItemType Directory -Force $Root | Out-Null
    $release = Join-Path $Root 'release'
    Expand-Archive $Package $release
    $manifest = (Get-Content (Join-Path $release 'release-manifest.json') -Raw).TrimStart([char]0xFEFF) | ConvertFrom-Json
    Ok "unpacked version $($manifest.version) ($($manifest.fileCount) files)"

    $suffix = (New-Secret 4)
    $state = [ordered]@{
        version = $manifest.version; root = $Root; appPath = (Join-Path $release 'app'); dbPath = (Join-Path $release 'db')
        toolPath = (Join-Path $release 'tools\legacy-data'); database = "LumaBeauty_Staging_$suffix"; restoredDatabase = ''
        sqlServer = $SqlServer; httpsPort = $HttpsPort; httpPort = $HttpPort; processId = 0
        signingKey = (New-Secret 32); adminEmail = 'owner@staging.example.com'; adminPassword = "Aa1!$(New-Secret 12)"
        pfxPath = (Join-Path $Root 'staging.pfx'); pfxPassword = (New-Secret 12); thumbprint = ''
        createdLogins = @(); keysPath = (Join-Path $Root 'data\keys'); storagePath = (Join-Path $Root 'data\storage')
    }
    Write-State $state

    Step "Database $($state.database): provision, grants, schema"
    Set-ScriptingVariables $state
    try {
        foreach ($principal in $DeployPrincipal, $AppPrincipal) {
            if (-not (Test-LoginExists $principal)) { $state.createdLogins += $principal }
        }
        Write-State $state

        Invoke-Sqlcmd @('-i', (Join-Path $state.dbPath 'provision.sql')) | Out-Null
        Ok 'provision.sql (collation Arabic_100_CI_AI, recovery FULL)'
        Invoke-Sqlcmd @('-i', (Join-Path $state.dbPath 'grant-deploy-access.sql')) | Out-Null
        Ok "grant-deploy-access.sql for $DeployPrincipal"
        Invoke-Sqlcmd @('-d', $state.database, '-i', (Join-Path $state.dbPath 'LumaBeauty.sql')) | Out-Null
        Ok 'LumaBeauty.sql applied'
        Invoke-Sqlcmd @('-d', $state.database, '-i', (Join-Path $state.dbPath 'LumaBeauty.sql')) | Out-Null
        Ok 'LumaBeauty.sql applied a second time (nothing pending, no error)'
        Invoke-Sqlcmd @('-i', (Join-Path $state.dbPath 'grant-runtime-access.sql')) | Out-Null
        Ok "grant-runtime-access.sql for $AppPrincipal"
        $verify = Invoke-Sqlcmd @('-i', (Join-Path $state.dbPath 'verify-runtime-permissions.sql'))
        if (-not ($verify -match 'All permission probes behaved as expected')) { Fail "verify-runtime-permissions.sql:`n$($verify -join "`n")" }
        Ok 'verify-runtime-permissions.sql: every probe behaved as expected'
    }
    finally { Clear-ScriptingVariables }

    $connection = "Server=$SqlServer;Database=$($state.database);Trusted_Connection=True;TrustServerCertificate=True"

    Step 'Catalog: import and reconcile with the packaged tool'
    $tool = Join-Path $state.toolPath 'LumaBeauty.LegacyData.dll'
    $source = Join-Path $state.toolPath 'db.json'
    & dotnet $tool import --source $source --connection $connection --scope catalog | Out-Null
    if ($LASTEXITCODE -ne 0) { Fail 'The catalog import failed.' }
    $reconcile = & dotnet $tool reconcile --source $source --connection $connection --scope catalog --ignore-stock
    if ($LASTEXITCODE -ne 0) { Fail "The reconciliation failed:`n$($reconcile -join "`n")" }
    Ok ($reconcile | Select-String 'RESULT').Line.Trim()

    Step 'Certificate, settings, administrator'
    $certificate = New-SelfSignedCertificate -DnsName 'localhost' -CertStoreLocation 'Cert:\CurrentUser\My' -NotAfter (Get-Date).AddDays(14) -FriendlyName 'LumaBeauty staging rehearsal'
    $state.thumbprint = $certificate.Thumbprint
    Export-PfxCertificate -Cert $certificate -FilePath $state.pfxPath -Password (ConvertTo-SecureString $state.pfxPassword -AsPlainText -Force) | Out-Null
    Write-State $state
    Ok "self-signed certificate $($state.thumbprint) for localhost"

    New-Item -ItemType Directory -Force $state.keysPath, $state.storagePath | Out-Null
    $settings = (Get-Content (Join-Path $release 'docs\appsettings.Production.example.json') -Raw) | ConvertFrom-Json
    $settings.ConnectionStrings.Default = $connection
    $settings.AllowedHosts = 'localhost'
    $settings.DataProtection.KeysPath = $state.keysPath
    $settings.DataProtection.CertificateThumbprint = $state.thumbprint
    $settings.FileStorage.RootPath = $state.storagePath
    $settings.Hosting | Add-Member -NotePropertyName HttpsPort -NotePropertyValue $state.httpsPort
    if ($RaiseRateLimits) { $settings.RateLimits.AuthPermitLimit = 100000; $settings.RateLimits.CheckoutPermitLimit = 100000 }
    $settings | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $state.appPath "appsettings.$environmentName.json") -Encoding UTF8
    Ok "appsettings.$environmentName.json written (no secret in it); key ring protected by the certificate"

    foreach ($pair in (Get-ApplicationEnvironment $state).GetEnumerator()) { Set-Item -Path "Env:$($pair.Key)" -Value $pair.Value }
    $env:AdminSetup__Email = $state.adminEmail
    $env:AdminSetup__Password = $state.adminPassword
    Push-Location $state.appPath
    try {
        $setup = & dotnet LumaBeauty.Api.dll --setup-admin 2>&1
        if ($LASTEXITCODE -ne 0) { Fail "--setup-admin failed:`n$($setup -join "`n")" }
        if (($setup -join "`n") -match [regex]::Escape($state.adminPassword)) { Fail '--setup-admin printed the password.' }
        Ok ($setup | Select-String 'created').Line.Trim()
    }
    finally {
        Pop-Location
        Remove-Item Env:AdminSetup__Email, Env:AdminSetup__Password -ErrorAction SilentlyContinue
        foreach ($key in (Get-ApplicationEnvironment $state).Keys) { Remove-Item "Env:$key" -ErrorAction SilentlyContinue }
    }

    Step "Start the application: Staging, HTTPS $($state.httpsPort), HTTP $($state.httpPort)"
    $process = Start-Application $state $state.httpsPort $state.httpPort
    $state.processId = $process.Id
    Write-State $state
    $ready = Invoke-RestMethod "https://localhost:$($state.httpsPort)/health/ready" -UseBasicParsing
    Ok "/health/ready $($ready.status), version $($ready.version): $((($ready.checks | ForEach-Object { "$($_.name)=$($_.status)" }) -join ', '))"

    Write-Host ''
    Write-Host 'The staging copy is up.' -ForegroundColor Green
    Write-Host "  URL       https://localhost:$($state.httpsPort)   (self-signed certificate)"
    Write-Host "  database  $($state.database)"
    Write-Host "  admin     $($state.adminEmail)"
    Write-Host '  browser suite against it:'
    Write-Host "    `$env:NODE_TLS_REJECT_UNAUTHORIZED='0'; `$env:E2E_ACCEPT_INSECURE_CERTS='1'"
    Write-Host "    `$env:E2E_ADMIN_EMAIL='$($state.adminEmail)'; `$env:E2E_ADMIN_PASSWORD=(Get-Content $stateFile | ConvertFrom-Json).adminPassword"
    Write-Host "    npm run test:e2e -- --attach https://localhost:$($state.httpsPort)"
}

function Invoke-Restart {
    $state = Read-State
    Step 'Restart the application'
    Stop-Application $state.processId
    Ok "stopped process $($state.processId)"
    $process = Start-Application $state $state.httpsPort $state.httpPort '.restart'
    $state.processId = $process.Id
    Write-State $state
    $ready = Invoke-RestMethod "https://localhost:$($state.httpsPort)/health/ready" -UseBasicParsing
    Ok "ready again: $($ready.status), version $($ready.version)"
}

function Invoke-RestoreRehearsal {
    $state = Read-State
    $base = "https://localhost:$($state.httpsPort)"
    $db = $state.database
    $backupDirectory = (Invoke-Query 'master' "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))")[0].Trim()
    $dataDirectory = (Invoke-Query 'master' "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(400))")[0].Trim()
    $logDirectory = (Invoke-Query 'master' "SELECT CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(400))")[0].Trim()
    $fullBackup = Join-Path $backupDirectory "$db.full.bak"
    $logBackup = Join-Path $backupDirectory "$db.log.trn"

    Step 'Before: a signed-in session, an image, and the state of every table'
    Confirm-ApplicationRunning $state
    $session = New-WebSession
    Invoke-Api 'POST' "$base/api/v1/auth/login" $session @{ email = $state.adminEmail; password = $state.adminPassword } | Out-Null
    $me = Invoke-Api 'GET' "$base/api/v1/auth/me" $session
    if ($me.user.email -ne $state.adminEmail) { Fail 'The administrator is not signed in before the drill.' }
    $metricsBefore = (Invoke-Api 'GET' "$base/api/v1/admin/metrics" $session).metrics
    Ok "signed in as $($me.user.email); $($metricsBefore.totalOrders) orders, $($metricsBefore.totalProducts) products"

    # FileStorage:RootPath holds an images and a documents folder; only images are public (/media/<name>).
    $imagesPath = Join-Path $state.storagePath 'images'
    $uploads = @(Get-ChildItem $imagesPath -File -ErrorAction SilentlyContinue)
    if ($uploads.Count -eq 0) {
        $bytes = [byte[]](0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A) + (New-Object byte[] 64)
        New-Item -ItemType Directory -Force $imagesPath | Out-Null
        [System.IO.File]::WriteAllBytes((Join-Path $imagesPath "$(New-Secret 16).png"), $bytes)
        $uploads = @(Get-ChildItem $imagesPath -File)
        Ok 'no image existed: wrote a stand-in image so the drill has one'
    }
    $sample = $uploads[0]
    $sampleHash = (Get-FileHash $sample.FullName -Algorithm SHA256).Hash
    $served = Invoke-WebRequest "$base/media/$($sample.Name)" -UseBasicParsing
    if ($served.StatusCode -ne 200) { Fail "The sample image is not served before the drill ($($served.StatusCode))." }
    Ok "$($uploads.Count) image(s); /media/$($sample.Name) served"

    # Nothing may change between the fingerprint and the backup (background purges, in-flight requests).
    Stop-Application $state.processId
    $before = Get-TableFingerprints $db
    Ok "application stopped; $($before.Count) tables fingerprinted"

    Step 'Backup: database (full + log), file storage (images and documents), key ring'
    $backupFolder = Join-Path $Root 'backup'
    if (Test-Path $backupFolder) { Remove-Item $backupFolder -Recurse -Force }
    New-Item -ItemType Directory -Force "$backupFolder\storage", "$backupFolder\keys" | Out-Null
    Invoke-Sqlcmd @('-Q', "BACKUP DATABASE [$db] TO DISK = N'$fullBackup' WITH COMPRESSION, CHECKSUM, INIT, FORMAT;") | Out-Null
    Invoke-Sqlcmd @('-Q', "RESTORE VERIFYONLY FROM DISK = N'$fullBackup' WITH CHECKSUM;") | Out-Null
    Ok "full backup written and verified ($backupDirectory)"
    Invoke-Sqlcmd @('-Q', "BACKUP LOG [$db] TO DISK = N'$logBackup' WITH COMPRESSION, CHECKSUM, INIT, FORMAT;") | Out-Null
    Ok 'log backup written (the recovery model is FULL)'
    & robocopy $state.storagePath "$backupFolder\storage" /MIR /R:2 /W:2 /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -ge 8) { Fail 'robocopy of the file storage failed.' }
    & robocopy $state.keysPath "$backupFolder\keys" /MIR /R:2 /W:2 /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -ge 8) { Fail 'robocopy of the key ring failed.' }
    Ok 'file storage and key ring copied'

    Step 'Restore rehearsal 1: the backup restored under another name must equal the source'
    $restored = "${db}_restored"
    $state.restoredDatabase = $restored
    Write-State $state
    $files = Invoke-Query 'master' "SELECT CAST(name AS nvarchar(128)) COLLATE DATABASE_DEFAULT + N'|' + CAST(type_desc AS nvarchar(60)) COLLATE DATABASE_DEFAULT FROM sys.master_files WHERE database_id = DB_ID(N'$db') ORDER BY file_id"
    $moves = foreach ($file in $files) {
        $name, $type = $file.Trim() -split '\|'
        $target = if ($type -eq 'LOG') { Join-Path $logDirectory "${restored}_$name.ldf" } else { Join-Path $dataDirectory "${restored}_$name.mdf" }
        "MOVE N'$name' TO N'$target'"
    }
    $moveClause = $moves -join ', '
    Invoke-Sqlcmd @('-Q', "RESTORE DATABASE [$restored] FROM DISK = N'$fullBackup' WITH $moveClause, NORECOVERY, REPLACE;") | Out-Null
    Invoke-Sqlcmd @('-Q', "RESTORE LOG [$restored] FROM DISK = N'$logBackup' WITH RECOVERY;") | Out-Null
    $after = Get-TableFingerprints $restored
    $differences = Compare-Object $before $after
    if ($differences) { Fail "The restored copy differs from the source:`n$($differences | Out-String)" }
    Ok "$($after.Count) tables: row counts and row checksums identical"
    Invoke-Sqlcmd @('-Q', "ALTER DATABASE [$restored] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$restored];") | Out-Null
    $state.restoredDatabase = ''
    Write-State $state
    Ok 'scratch copy dropped'

    Step 'Restore rehearsal 2: disaster. The database, the file storage and the key ring are destroyed, then restored'
    Invoke-Sqlcmd @('-Q', "ALTER DATABASE [$db] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$db];") | Out-Null
    Get-ChildItem $state.storagePath -Force | Remove-Item -Recurse -Force
    Get-ChildItem $state.keysPath -Force | Remove-Item -Recurse -Force
    Ok 'database dropped; file storage and key ring emptied'

    $originalMoves = foreach ($file in $files) {
        $name, $type = $file.Trim() -split '\|'
        $target = if ($type -eq 'LOG') { Join-Path $logDirectory "$db.$name.ldf" } else { Join-Path $dataDirectory "$db.$name.mdf" }
        "MOVE N'$name' TO N'$target'"
    }
    Invoke-Sqlcmd @('-Q', "RESTORE DATABASE [$db] FROM DISK = N'$fullBackup' WITH $($originalMoves -join ', '), NORECOVERY, REPLACE;") | Out-Null
    Invoke-Sqlcmd @('-Q', "RESTORE LOG [$db] FROM DISK = N'$logBackup' WITH RECOVERY;") | Out-Null
    Ok 'database restored from the full and log backups'
    & robocopy "$backupFolder\storage" $state.storagePath /MIR /R:2 /W:2 /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -ge 8) { Fail 'restoring the file storage failed.' }
    & robocopy "$backupFolder\keys" $state.keysPath /MIR /R:2 /W:2 /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -ge 8) { Fail 'restoring the key ring failed.' }
    Ok 'file storage and key ring restored'

    Set-ScriptingVariables $state
    try {
        Invoke-Sqlcmd @('-i', (Join-Path $state.dbPath 'grant-runtime-access.sql')) | Out-Null
        $verify = Invoke-Sqlcmd @('-i', (Join-Path $state.dbPath 'verify-runtime-permissions.sql'))
        if (-not ($verify -match 'All permission probes behaved as expected')) { Fail "verify-runtime-permissions.sql after the restore:`n$($verify -join "`n")" }
        Ok 'grants re-applied and verified'
    }
    finally { Clear-ScriptingVariables }

    $process = Start-Application $state $state.httpsPort $state.httpPort '.restored'
    $state.processId = $process.Id
    Write-State $state
    Ok 'application started on the restored data'

    Step 'After: the session cookie issued before the disaster, the data and an image'
    $meAfter = Invoke-Api 'GET' "$base/api/v1/auth/me" $session
    if ($meAfter.user.email -ne $state.adminEmail) { Fail 'The sign-in cookie from before the disaster no longer works.' }
    Ok 'the old sign-in cookie still authenticates (key ring and accounts restored consistently)'
    $metricsAfter = (Invoke-Api 'GET' "$base/api/v1/admin/metrics" $session).metrics
    if ($metricsAfter.totalOrders -ne $metricsBefore.totalOrders -or $metricsAfter.totalProducts -ne $metricsBefore.totalProducts) { Fail 'Order or product totals changed across the restore.' }
    Ok "$($metricsAfter.totalOrders) orders and $($metricsAfter.totalProducts) products, as before"
    $tablesAfter = Get-TableFingerprints $db
    $drift = Compare-Object $before $tablesAfter
    if ($drift) { Fail "A table differs after the disaster restore:`n$($drift | Out-String)" }
    Ok 'every table identical to the fingerprint taken before the disaster'
    $servedAgain = Invoke-WebRequest "$base/media/$($sample.Name)" -UseBasicParsing
    $tempFile = Join-Path $Root 'served.bin'
    [System.IO.File]::WriteAllBytes($tempFile, $servedAgain.Content)
    if ((Get-FileHash $tempFile -Algorithm SHA256).Hash -ne $sampleHash) { Fail 'The restored image is not byte-identical.' }
    Remove-Item $tempFile
    Ok "/media/$($sample.Name) served byte for byte"
    Write-Host ''
    Write-Host 'Restore rehearsal passed.' -ForegroundColor Green
}

function Invoke-Down {
    if (-not (Test-Path $stateFile)) { Write-Host "Nothing to remove: no state file under $Root."; return }
    $state = Read-State
    Step 'Tear down'
    Stop-Application $state.processId
    foreach ($name in $state.restoredDatabase, $state.database) {
        if ($name -and $name -match '^LumaBeauty_Staging_[0-9a-f]{8}(_restored)?$') {
            Invoke-Sqlcmd @('-Q', "IF DB_ID(N'$name') IS NOT NULL BEGIN ALTER DATABASE [$name] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$name]; END") | Out-Null
            Ok "dropped $name"
        }
    }
    foreach ($principal in $state.createdLogins) {
        Invoke-Sqlcmd @('-Q', "IF SUSER_ID(N'$principal') IS NOT NULL DROP LOGIN [$principal];") | Out-Null
        Ok "dropped login $principal"
    }
    if ($state.thumbprint) {
        Remove-Item "Cert:\CurrentUser\My\$($state.thumbprint)" -ErrorAction SilentlyContinue
        Ok 'removed the certificate'
    }

    $evidence = Join-Path $backend ('artifacts\staging-logs-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    if (Test-Path (Join-Path $Root 'logs')) { Copy-Item (Join-Path $Root 'logs') $evidence -Recurse }

    foreach ($file in (Get-ChildItem (Invoke-Query 'master' "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))")[0].Trim() -Filter "$($state.database)*" -ErrorAction SilentlyContinue)) {
        Remove-Item $file.FullName -Force
    }
    Remove-Item $Root -Recurse -Force
    Ok "removed $Root (application logs kept in $evidence)"
}

switch ($Action) {
    'Up' { Invoke-Up }
    'Restart' { Invoke-Restart }
    'RestoreRehearsal' { Invoke-RestoreRehearsal }
    'Down' { Invoke-Down }
}
