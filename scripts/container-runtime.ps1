# Dot-sourced only by compose.ps1 -Action ContainerRuntime; uses its owned resources and masked Native.
function RuntimeHealth([string]$kind,[int]$status) {
    $r=Invoke-WebRequest "http://127.0.0.1:$($settings.API_PORT)/health/$kind" -SkipHttpErrorCheck -TimeoutSec 8
    $body=if($status -eq 200){'Healthy'}else{'Unhealthy'}
    if($r.StatusCode -ne $status -or $r.Content -ne $body -or $r.Headers['Cache-Control'] -notmatch 'no-store'){
        throw "Unexpected $kind health contract."
    }
}
function WaitDockerHealth([string]$expected) {
    $id=(Compose @('ps','-q','api')).Trim()
    $deadline=[DateTime]::UtcNow.AddSeconds(100)
    do {
        $state=(Native docker @('inspect','--format','{{.State.Health.Status}}',$id)).Trim()
        if($state -eq $expected){return}
        if([DateTime]::UtcNow -ge $deadline){throw "Docker health did not reach $expected."}
        Start-Sleep -Milliseconds 500
    } while($true)
}
function RuntimeHealthy {
    Step 'Runtime identity/files/resources/health'
    $id=(Compose @('ps','-q','api')).Trim()
    $uid=(Compose @('exec','-T','api','id','-u')).Trim()
    if($uid -ne '1654'){throw 'Unexpected non-root runtime UID.'}
    $null=Compose @('exec','-T','api','sh','-ec',
        'test -r /app/UniversityRegistration.dll; test -r /app/wwwroot/index.html; if (echo forbidden > /app/forbidden-write) 2>/dev/null; then exit 1; fi; if (echo forbidden >> /app/wwwroot/index.html) 2>/dev/null; then exit 1; fi; test "$(stat -c %a /app/.local/accounts/keys)" = 700; echo test > /app/.local/accounts/keys/permission-test; rm /app/.local/accounts/keys/permission-test; echo test > /tmp/permission-test; rm /tmp/permission-test')
    $hostConfig=Native docker @('inspect','--format','{{json .HostConfig}}',$id) | ConvertFrom-Json
    if($hostConfig.Memory -ne 536870912 -or $hostConfig.NanoCpus -ne 1000000000 -or
       -not $hostConfig.ReadonlyRootfs -or $hostConfig.Privileged -or
       $hostConfig.LogConfig.Type -ne 'json-file' -or $hostConfig.LogConfig.Config.'max-size' -ne '10m' -or
       $hostConfig.LogConfig.Config.'max-file' -ne '3'){throw 'Runtime limits/logging mismatch.'}
    RuntimeHealth live 200
    RuntimeHealth ready 200
    WaitDockerHealth healthy
    $times=@()
    $null=ReadCourses
    for($i=0;$i -lt 20;$i++){
        $clock=[Diagnostics.Stopwatch]::StartNew(); $rows=@(ReadCourses); $clock.Stop()
        if($rows.Count -ne 1 -or $rows[0].code -ne 'COMPOSE52'){throw 'Load response mismatch.'}
        $times+=$clock.Elapsed.TotalMilliseconds
    }
    $stats=Native docker @('stats','--no-stream','--format','{{.CPUPerc}} {{.MemUsage}}',$id)
    Write-Host ("PASS non-root UID1654/read-only code/700 key volume/tmp; health+no-store; CPU1/memory512MiB/log10m*3; 20 GET errors0 mean {0:N1}ms max {1:N1}ms; sampled {2}" -f ($times|Measure-Object -Average).Average,($times|Measure-Object -Maximum).Maximum,$stats.Trim())
}
function RuntimeOutage {
    RuntimeHealth live 200
    RuntimeHealth ready 503
    WaitDockerHealth unhealthy
    $id=(Compose @('ps','-q','api')).Trim()
    if((Native docker @('inspect','--format','{{.RestartCount}}',$id)).Trim() -ne '0'){throw 'Unexpected restart.'}
    Write-Host 'PASS DB outage: live200/ready503/Docker unhealthy/no restart'
}
function RuntimeShutdown {
    Step 'API SIGTERM'
    $id=(Compose @('ps','-q','api')).Trim()
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $null=Compose @('stop','api')
    $clock.Stop()
    $state=Native docker @('inspect','--format','{{json .State}}',$id) | ConvertFrom-Json
    $logs=Native docker @('logs',$id)
    if($state.Running -or $state.ExitCode -ne 0 -or $state.OOMKilled -or $clock.Elapsed.TotalSeconds -ge 30 -or
        $logs -notmatch 'Application stopping' -or $logs -notmatch 'Application stopped'){throw 'API graceful shutdown evidence missing.'}
    $null=Compose @('start','api'); WaitApi; WaitDockerHealth healthy
    if(@(ReadCourses)[0].code -ne 'COMPOSE52'){throw 'Restart persistence mismatch.'}
    Write-Host ("PASS real API SIGTERM stopping/stopped/exit0 in {0:N1}s; restart persisted fixture; no OOM experiment" -f $clock.Elapsed.TotalSeconds)
    InvokeShutdownFixture
}
function InvokeShutdownFixture {
    Step 'Isolated sample host drain/forced-stop'
    $publish=Join-Path $testDirectory 'shutdown-publish'
    $null=Native dotnet @('publish','scripts/container-runtime/ShutdownFixture.csproj','-c','Release','-o',$publish,'/p:UseAppHost=false')
    foreach($mode in @('drain','hang')){
        $name="$($settings.COMPOSE_PROJECT_NAME)-shutdown-$mode"
        $client=$null; $request=$null; $created=$false; $failure=$null
        try {
            $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
            try{$listener.Start();$port=$listener.LocalEndpoint.Port}finally{$listener.Stop()}
            $null=Native docker @('run','-d','--name',$name,'--label',"university.runtime-test=$($settings.COMPOSE_PROJECT_NAME)",
                '--publish',"127.0.0.1:$($port):8080",'--mount',"type=bind,source=$publish,target=/fixture,readonly",
                '--env',"FIXTURE_MODE=$mode",'--no-healthcheck','--entrypoint','dotnet',$settings.API_IMAGE,'/fixture/ShutdownFixture.dll')
            $created=$true
            $deadline=[DateTime]::UtcNow.AddSeconds(30)
            do {
                try {$r=Invoke-RestMethod "http://127.0.0.1:$port/entered" -TimeoutSec 2; break}
                catch {if([DateTime]::UtcNow -ge $deadline){throw 'Fixture start deadline.'}; Start-Sleep -Milliseconds 100}
            }while($true)
            $client=[Net.Http.HttpClient]::new(); $client.Timeout=[TimeSpan]::FromSeconds(30)
            $request=$client.GetAsync("http://127.0.0.1:$port/work")
            do {
                $entered=Invoke-RestMethod "http://127.0.0.1:$port/entered" -TimeoutSec 2
                if($entered -eq 1){break}
                if([DateTime]::UtcNow -ge $deadline){throw 'Fixture request never entered.'}
                Start-Sleep -Milliseconds 100
            }while($true)
            $grace=if($mode -eq 'drain'){'10'}else{'2'}
            $null=Native docker @('stop','--time',$grace,$name)
            $state=Native docker @('inspect','--format','{{json .State}}',$name) | ConvertFrom-Json
            $logs=Native docker @('logs',$name)
            if($logs -notmatch 'FIXTURE entered' -or $logs -notmatch 'FIXTURE stopping' -or $state.OOMKilled){throw 'Missing fixture signal evidence.'}
            if($mode -eq 'drain'){
                $response=$request.GetAwaiter().GetResult()
                try {$body=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
                    if(-not $response.IsSuccessStatusCode -or $body -ne 'completed' -or $state.ExitCode -ne 0 -or
                       $logs -notmatch 'FIXTURE stopped' -or $logs -notmatch 'FIXTURE request finally'){throw 'Drain failed.'}
                }finally{$response.Dispose()}
                Write-Host 'PASS sample host: entered request completed on SIGTERM, finally/stopped/exit0'
            }else{
                $received=$false
                try {$response=$request.GetAwaiter().GetResult(); $received=$response.IsSuccessStatusCode; $response.Dispose()}catch{}
                if($received -or $state.ExitCode -ne 137 -or $logs -match 'FIXTURE stopped|FIXTURE request finally|FIXTURE completed'){throw 'Forced-stop evidence mismatch.'}
                Write-Host 'PASS sample host: entered work exceeds external2s grace; stopping then SIGKILL/137, no completion/finally/stopped (not an API transaction test)'
            }
        }catch{$failure=$_}finally{
            if($client){$client.CancelPendingRequests(); $client.Dispose()}
            if($request){try{$null=$request.GetAwaiter().GetResult()}catch{}}
            if($created){
                try {$null=Native docker @('rm','--force',$name)}
                catch {if(-not $failure){$failure=$_}else{[Console]::Error.WriteLine('Fixture cleanup failed; original error preserved.')}}
            }
        }
        if($failure){throw $failure}
    }
}
