#requires -Version 7.0
# Only extract diagnostic functions: never execute Compose or read its environment file.
$ErrorActionPreference='Stop'
$path=Join-Path $PSScriptRoot 'compose.ps1'
$errors=$null; $tokens=$null
$ast=[System.Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Compose parser failure'}
foreach($name in @('MaskOutput','Native')) {
    $function=$ast.Find({param($n) $n -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$false)
    . ([scriptblock]::Create($function.Extent.Text))
}
$repo=Split-Path $PSScriptRoot -Parent
$settings=@{SQL_SA_PASSWORD='synthetic-sa'; SQL_RUNTIME_PASSWORD='synthetic-runtime'}
$step='Diagnostic fixture'
$originalCulture=[Threading.Thread]::CurrentThread.CurrentCulture
try {
    [Threading.Thread]::CurrentThread.CurrentCulture=[Globalization.CultureInfo]::GetCultureInfo('tr-TR')
    $safe=MaskOutput 'synthetic-sa synthetic-runtime User ID=synthetic-user;Password="quoted;value";Pwd=plain-value;Authorization: Bearer synthetic-token'
    foreach($secret in @('synthetic-sa','synthetic-runtime','synthetic-user','quoted;value','plain-value','synthetic-token')) {
        if($safe.Contains($secret)){throw 'Masking assertion failed'}
    }
    if((MaskOutput ('x'*3000)).Length -gt 1620){throw 'Output limit assertion failed'}
    $failure=$null
    try {
        $null=Native (Get-Process -Id $PID).Path @('-NoProfile','-Command','[Console]::Out.WriteLine($env:SQL_SA_PASSWORD); [Console]::Error.WriteLine("Error 207; Pwd=unknown-value;"); exit 7')
    } catch {$failure=$_.Exception.Message}
    if(-not $failure -or $failure -notmatch "Diagnostic fixture.*exit 7" -or
        $failure -notmatch 'stdout:' -or $failure -notmatch 'stderr: Error 207' -or
        $failure.Contains('synthetic-sa') -or $failure.Contains('unknown-value')) {throw 'Native failure diagnostic assertion failed'}
    Write-Host 'PASS parser, culture-invariant redaction, output bounds and native stdout/stderr/exit diagnostics'
} finally {[Threading.Thread]::CurrentThread.CurrentCulture=$originalCulture}
