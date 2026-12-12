param([ValidateSet("distributed-cache","negative-cache","stampede")][string]$Mode="distributed-cache")
# Owns a disposable Redis only. SQL fixture is the runner's unique LocalDB, never app/lab.
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
$name='university-redis57-test-'+[Guid]::NewGuid().ToString('N')
$owned=$false;$exitCode=0;$previous=$env:CatalogRedisTestConnection
function Docker([string[]]$Arguments) {
    $info=[Diagnostics.ProcessStartInfo]::new('docker')
    $info.UseShellExecute=$false;$info.CreateNoWindow=$true;$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
    foreach($argument in $Arguments){$info.ArgumentList.Add($argument)}
    $process=[Diagnostics.Process]::Start($info)
    try {
        $output=$process.StandardOutput.ReadToEndAsync();$errorOutput=$process.StandardError.ReadToEndAsync()
        if(-not $process.WaitForExit(60000)){$process.Kill($true);$process.WaitForExit();throw 'Docker command timed out; check Linux daemon/image availability.'}
        $text=$output.GetAwaiter().GetResult();$null=$errorOutput.GetAwaiter().GetResult()
        if($process.ExitCode -ne 0){throw 'Docker command failed; check Linux daemon/image availability (no credentials printed).'}
        return $text
    } finally {$process.Dispose()}
}
try {
    if((Docker -Arguments @('version','--format','{{.Server.Os}}')).Trim() -ne 'linux'){throw 'Linux Docker engine required.'}
    $null=Docker -Arguments @('run','-d','--name',$name,'--label',"university.redis57.owner=$name",'-p','127.0.0.1::6379','--memory','128m','--cpus','0.5','redis:7.4-alpine','redis-server','--maxmemory','64mb','--maxmemory-policy','volatile-lru','--save','','--appendonly','no');$owned=$true
    $binding=(Docker -Arguments @('port',$name,'6379/tcp')).Trim()
    if($binding -notmatch '^127\.0\.0\.1:(\d+)$'){throw 'Expected isolated loopback mapping.'}
    $env:CatalogRedisTestConnection="127.0.0.1:$($Matches[1]),connectTimeout=3000,asyncTimeout=3000,connectRetry=0"
    $deadline=[DateTime]::UtcNow.AddSeconds(30)
    do {
        $ready=(Docker -Arguments @('exec',$name,'redis-cli','PING')).Trim() -eq 'PONG'
        if(-not $ready){if([DateTime]::UtcNow -ge $deadline){throw 'Redis readiness timeout.'};Start-Sleep -Milliseconds 100}
    } while(-not $ready)
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'verify-course-writes.ps1') -Mode $Mode
    $exitCode=$LASTEXITCODE
} catch { [Console]::Error.WriteLine('FAIL distributed-cache: '+$_.Exception.Message);$exitCode=2 }
finally {
    $env:CatalogRedisTestConnection=$previous
    if($owned){try{if((Docker -Arguments @('inspect','--format','{{index .Config.Labels "university.redis57.owner"}}',$name)).Trim() -ne $name){throw 'Ownership mismatch.'};$null=Docker -Arguments @('rm','-f',$name)}catch{[Console]::Error.WriteLine('Owned Redis cleanup failed.');if($exitCode -eq 0){$exitCode=3}}}
}
exit $exitCode
