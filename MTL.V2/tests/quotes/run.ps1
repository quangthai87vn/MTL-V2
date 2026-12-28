# Run in a separate pwsh process. Uses fresh loopback-only databases and never loads a real store.
param([string]$PgBin = 'C:\Program Files\PostgreSQL\18\bin', [switch]$Browser, [switch]$Profiles, [switch]$Payments, [switch]$Adaptive, [switch]$ThreeForms, [switch]$Trash)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location (Resolve-Path "$PSScriptRoot/../..")
foreach ($port in 55832,55833,55834) {
    if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains $port) {
        throw "Test port $port is occupied"
    }
}
$dir = (New-Item -ItemType Directory -Path "artifacts/quotes-$(New-Guid)" -Force).FullName
Write-Output "Output $dir"
$env:QUOTE_TEST_OUTPUT = $dir
$env:QUOTE_PSQL = Join-Path $PgBin 'psql.exe'
$env:PGPASSWORD = (New-Guid).ToString()
$env:PGCLIENTENCODING = 'UTF8'
$env:PGPASSWORD | Set-Content "$dir/pw" -Encoding ascii
$env:DataProtection__KeysPath = "$dir/keys"
$env:Seed__CreatePreviewCashAccount = 'true'
$env:Seed__AdminEmail = 'quote@example.test'
$env:Seed__AdminPassword = 'Qa!1' + $env:PGPASSWORD
$env:Quotes__Enabled = 'true'
$env:Quotes__Conversion = 'true'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Logging__LogLevel__Default = 'Warning'
$env:PYTHONDONTWRITEBYTECODE = '1'
$api = (Resolve-Path 'src/MTL.Api').Path
$processes = @()
& "$PgBin/initdb" -U mtlqa -A scram-sha-256 -D "$dir/cluster" --pwfile="$dir/pw" -E UTF8 --locale=C
& "$PgBin/pg_ctl" -D "$dir/cluster" -o "-p 55832 -h 127.0.0.1" -l "$dir/postgres.log" start
try {
    foreach ($name in 'quotes_legacy_test','quotes_web_test') {
        & "$PgBin/createdb" -h 127.0.0.1 -p 55832 -U mtlqa $name
        $env:ConnectionStrings__Database="Host=127.0.0.1;Port=55832;Database=$name;Username=mtlqa;Password=$env:PGPASSWORD"
        if ($name -eq 'quotes_web_test') {
            $env:ASPNETCORE_URLS='http://127.0.0.1:55833'
            $env:FinancialCore__Enabled='true'
            $env:FinancialCore__WriteMode='FinancialCore'
            $env:FinancialCore__ReadMode='FinancialCoreOnly'
            $env:FinancialCore__CutoverEffectiveAtUtc='2025-01-01T00:00:00Z'
            $env:FinancialCore__ReconciliationApprovalReference='ISOLATED-QUOTE-TEST'
        } else {
            $env:ASPNETCORE_URLS='http://127.0.0.1:55834'
            $env:FinancialCore__Enabled='false'
            $env:FinancialCore__WriteMode='Legacy'
            $env:FinancialCore__ReadMode='LegacyOnly'
        }
        $p=Start-Process dotnet -WorkingDirectory $api -ArgumentList 'bin/Debug/net10.0/MTL.Api.dll' -PassThru -WindowStyle Hidden -RedirectStandardOutput "$dir/$name.log" -RedirectStandardError "$dir/$name.err"
        $processes += $p
        $ready = $false
        for ($i=0; $i -lt 60 -and !$p.HasExited; $i++) {
            try {
                $null=Invoke-RestMethod "$env:ASPNETCORE_URLS/api/auth/csrf" -NoProxy
                $ready=$true
                break
            } catch { Start-Sleep 1 }
        }
        if (!$ready -or $p.HasExited) {throw "API failed: see $dir/$name.err"}
        & $env:QUOTE_PSQL -h 127.0.0.1 -p 55832 -U mtlqa -d $name -v ON_ERROR_STOP=1 -f "$PSScriptRoot/seed.sql"
    }
    & $env:QUOTE_PSQL -h 127.0.0.1 -p 55832 -U mtlqa -d quotes_web_test -v ON_ERROR_STOP=1 -f "$PSScriptRoot/actors.sql"
    python -X utf8 "$PSScriptRoot/accept.py"
    if ($Trash) {
        node "$PSScriptRoot/browser.cjs" --trash
        node "$PSScriptRoot/../excel/quotes.cjs"
    }
    if ($Browser) { node "$PSScriptRoot/browser.cjs" }
    if ($Payments -or $Adaptive) { node "$PSScriptRoot/payments.cjs" }
    if ($Adaptive) { node "$PSScriptRoot/adaptive.cjs" }
    if ($ThreeForms) {
        node "$PSScriptRoot/three-forms.cjs"
        if ($LASTEXITCODE) { throw "Sale, repair or trade-in checks failed." }
        node "$PSScriptRoot/three-forms.cjs" --quote
        if ($LASTEXITCODE) { throw "Quote picker checks failed." }
    }
    if ($Profiles) { node "$PSScriptRoot/customer-profile.cjs" }
} finally {
    foreach ($p in $processes) { if (!$p.HasExited) {Stop-Process -InputObject $p} }
    & "$PgBin/pg_ctl" -D "$dir/cluster" stop -m fast
}
