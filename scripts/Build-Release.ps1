<#
.SYNOPSIS
    Builds the Luma Beauty release package: the React storefront, the ASP.NET Core API, the SQL scripts and a
    manifest, then verifies the package contents and zips it.

.DESCRIPTION
    Output: <OutputRoot>\<Version>\{app, db, docs, release-manifest.json} and <OutputRoot>\LumaBeauty-<Version>.zip
    (+ .sha256). Nothing is deployed; deployment is a separate, authorised action (docs\backend\DEPLOYMENT.md).

    Gates, in order (the script stops at the first failure):
      1. frontend type-check, unit tests, production build
      2. backend unit + SQL Server integration tests (skip only with -SkipTests, and say so in the checklist)
      3. publish of the API and of the cutover tool with sample data excluded (IncludeDevSeed=false) and
         Development settings excluded
      4. the idempotent schema script is regenerated and must match the committed backend\db\LumaBeauty.sql
      5. package inspection: no development settings, no sample-data resources, no secrets, no local URLs

.PARAMETER Version
    Semantic version of the release, for example 1.0.0-rc.1. Reported by /health/live.

.PARAMETER OutputRoot
    Where releases are written. Default: <backend>\artifacts\release (git-ignored).

.PARAMETER FrontendRoot
    The storefront project: package.json, dist, data\db.json and docs\backend. Default: the FrontEnd folder beside
    the backend folder.

.PARAMETER SkipNpmCi
    Reuse the existing node_modules instead of running `npm ci`.

.PARAMETER SkipTests
    Skip the backend test suites (the frontend gates always run).

.EXAMPLE
    .\scripts\Build-Release.ps1 -Version 1.0.0-rc.1
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string]$Version,

    [string]$OutputRoot,

    [string]$FrontendRoot,

    [switch]$SkipNpmCi,

    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0

$backend = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
# The storefront is a separate folder: it holds the npm project, the production build served from wwwroot, the
# cutover data and the deployment documents.
if (-not $FrontendRoot) { $FrontendRoot = Join-Path (Split-Path $backend -Parent) 'FrontEnd' }
if (-not (Test-Path (Join-Path $FrontendRoot 'package.json'))) { throw "No storefront (package.json) at '$FrontendRoot'. Pass -FrontendRoot." }
$frontend = (Resolve-Path $FrontendRoot).Path
# Every step below runs in its own working directory, so the output location must be absolute.
if (-not $OutputRoot) { $OutputRoot = Join-Path $backend 'artifacts\release' }
$OutputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)
$releaseDir = Join-Path $OutputRoot $Version
$appDir = Join-Path $releaseDir 'app'
$dbDir = Join-Path $releaseDir 'db'
$docsDir = Join-Path $releaseDir 'docs'

function Step([string]$message) { Write-Host ""; Write-Host "==> $message" -ForegroundColor Cyan }

function Invoke-Checked([string]$file, [string[]]$arguments, [string]$workingDirectory) {
    Push-Location $workingDirectory
    try {
        & $file @arguments
        if ($LASTEXITCODE -ne 0) { throw "$file $($arguments -join ' ') failed with exit code $LASTEXITCODE" }
    }
    finally { Pop-Location }
}

if (Test-Path $releaseDir) { Remove-Item $releaseDir -Recurse -Force }
New-Item -ItemType Directory -Path $appDir, $dbDir, $docsDir | Out-Null

# 1. Frontend ---------------------------------------------------------------------------------------------------
Step 'Frontend: install, type-check, test, build'
if (-not $SkipNpmCi) { Invoke-Checked 'npm.cmd' @('ci') $frontend }
Invoke-Checked 'npm.cmd' @('run', 'typecheck') $frontend
Invoke-Checked 'npm.cmd' @('test') $frontend
Invoke-Checked 'npm.cmd' @('run', 'build') $frontend

# 2. Backend tests ----------------------------------------------------------------------------------------------
if ($SkipTests) {
    Write-Warning 'Backend tests were SKIPPED (-SkipTests). Record this in docs\backend\RELEASE_CHECKLIST.md (kept in the repository, not in the package).'
}
else {
    Step 'Backend: unit and SQL Server integration tests'
    Invoke-Checked 'dotnet' @('test', 'LumaBeauty.sln', '--nologo') $backend
}

# 3. Publish ----------------------------------------------------------------------------------------------------
Step "Backend: publish $Version"
Invoke-Checked 'dotnet' @(
    'publish', 'src\LumaBeauty.Api\LumaBeauty.Api.csproj',
    '-c', 'Release', '-o', $appDir, '--nologo',
    "-p:Version=$Version", '-p:IncludeDevSeed=false', '-p:ContinuousIntegrationBuild=true') $backend

$webRoot = Join-Path $appDir 'wwwroot'
if (Test-Path $webRoot) { Remove-Item $webRoot -Recurse -Force }
Copy-Item (Join-Path $frontend 'dist') $webRoot -Recurse

# The tool that loads the prototype's catalog into a new database and proves the result (docs\backend\CUTOVER.md).
Step 'Cutover tool: publish with the prototype catalog'
$toolDir = Join-Path $releaseDir 'tools\legacy-data'
Invoke-Checked 'dotnet' @(
    'publish', 'tools\LumaBeauty.LegacyData\LumaBeauty.LegacyData.csproj',
    '-c', 'Release', '-o', $toolDir, '--nologo',
    "-p:Version=$Version", '-p:IncludeDevSeed=false', '-p:ContinuousIntegrationBuild=true') $backend
Copy-Item (Join-Path $frontend 'data\db.json') (Join-Path $toolDir 'db.json')

# 4. SQL scripts ------------------------------------------------------------------------------------------------
Step 'Database: the committed schema script must match what the migrations generate'
& (Join-Path $PSScriptRoot 'Update-SchemaScript.ps1') -Check
Copy-Item (Join-Path $backend 'db\LumaBeauty.sql') $dbDir

foreach ($script in 'provision.sql', 'grant-runtime-access.sql', 'grant-deploy-access.sql', 'verify-runtime-permissions.sql') {
    Copy-Item (Join-Path $backend "db\$script") $dbDir
}
foreach ($doc in 'DEPLOYMENT.md', 'CUTOVER.md', 'DECISIONS.md', 'API_CONTRACTS.md') {
    $source = Join-Path $frontend "docs\backend\$doc"
    if (Test-Path $source) { Copy-Item $source $docsDir }
}
$exampleSettings = Join-Path $frontend 'docs\backend\deploy\appsettings.Production.example.json'
if (Test-Path $exampleSettings) { Copy-Item $exampleSettings $docsDir }

# 5. Inspect the package ----------------------------------------------------------------------------------------
Step 'Inspect the package: no development content, no secrets, no local addresses'
$problems = New-Object System.Collections.Generic.List[string]

if (Test-Path (Join-Path $appDir 'appsettings.Development.json')) { $problems.Add('appsettings.Development.json is in the package.') }
if (-not (Test-Path (Join-Path $webRoot 'index.html'))) { $problems.Add('The storefront build (wwwroot\index.html) is missing.') }
if (-not (Test-Path (Join-Path $appDir 'web.config'))) { $problems.Add('web.config is missing.') }
$packagedSettings = Get-Content (Join-Path $appDir 'appsettings.json') -Raw | ConvertFrom-Json
if ($packagedSettings.ConnectionStrings.Default) { $problems.Add('appsettings.json carries a connection string; it must be supplied by the deployment.') }
if ($packagedSettings.AllowedHosts -ne '*') { Write-Host 'note: packaged AllowedHosts is not the default' }

foreach ($folder in $appDir, $toolDir) {
    $infrastructure = [System.IO.File]::ReadAllBytes((Join-Path $folder 'LumaBeauty.Infrastructure.dll'))
    $infrastructureText = [System.Text.Encoding]::UTF8.GetString($infrastructure)
    if ($infrastructureText.Contains('dev-catalog.json') -or $infrastructureText.Contains('dev-orders.json')) {
        $problems.Add("Sample-data resources are embedded in $folder\LumaBeauty.Infrastructure.dll (IncludeDevSeed was not false).")
    }
}
if (-not (Test-Path (Join-Path $toolDir 'db.json'))) { $problems.Add('tools\legacy-data\db.json is missing.') }

$secretPatterns = @(
    'LumaAdmin!', 'LumaDemo!', 'GEMINI_API_KEY',
    '-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----',
    '(?i)\b(password|pwd)\s*=\s*[^;"\s<]{3,}'
)
$localPatterns = @('localhost:5080', 'localhost:5173', '127.0.0.1:5080', 'localhost:7108', '127.0.0.1:7108')

$textFiles = Get-ChildItem $appDir, (Join-Path $releaseDir 'tools') -Recurse -File |
    Where-Object { $_.Extension -in '.json', '.config', '.js', '.css', '.html', '.txt', '.xml' }
foreach ($file in $textFiles) {
    $content = Get-Content $file.FullName -Raw -ErrorAction SilentlyContinue
    if (-not $content) { continue }
    $relative = $file.FullName.Substring($releaseDir.Length + 1)
    foreach ($pattern in $secretPatterns) {
        if ($content -match $pattern) { $problems.Add("Possible secret in $relative (pattern: $pattern)") }
    }
    foreach ($pattern in $localPatterns) {
        if ($content.Contains($pattern)) { $problems.Add("Local development address '$pattern' in $relative") }
    }
}

if ($problems.Count -gt 0) {
    $problems | ForEach-Object { Write-Host "  - $_" -ForegroundColor Red }
    throw "Package inspection failed with $($problems.Count) problem(s)."
}
Write-Host 'Package inspection passed.' -ForegroundColor Green

# 6. Manifest and zip -------------------------------------------------------------------------------------------
Step 'Manifest and archive'
$files = Get-ChildItem $releaseDir -Recurse -File | Sort-Object FullName
$entries = foreach ($file in $files) {
    [ordered]@{
        path   = $file.FullName.Substring($releaseDir.Length + 1).Replace('\', '/')
        bytes  = $file.Length
        sha256 = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}
$manifest = [ordered]@{
    product    = 'LumaBeauty'
    version    = $Version
    builtAtUtc = (Get-Date).ToUniversalTime().ToString('o')
    dotnetSdk  = (& dotnet --version)
    node       = (& node --version)
    testsRun   = (-not $SkipTests)
    fileCount  = @($entries).Count
    files      = @($entries)
}
$manifest | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $releaseDir 'release-manifest.json') -Encoding UTF8

$zip = Join-Path $OutputRoot "LumaBeauty-$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $releaseDir '*') -DestinationPath $zip
$zipHash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
"$zipHash  LumaBeauty-$Version.zip" | Set-Content "$zip.sha256" -Encoding ASCII

Write-Host ""
Write-Host "Release $Version built." -ForegroundColor Green
Write-Host "  package : $zip"
Write-Host "  sha256  : $zipHash"
Write-Host "  files   : $(@($entries).Count)"
