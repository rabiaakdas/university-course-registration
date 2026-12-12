param([ValidateSet('full','unit','core','preview','factories','specifications','eligibility','state','decorator','adapter','summary','builder','observer','repository','cqrs','identity-model','accounts','cookie','jwt','refresh','refresh-family','password-reset','roles','resource-access','auth-abuse','web-client','cors-lab','oidc','concurrency-lab','isolation-lab','locking-lab','seat-capacity','course-version','idempotency','waitlist','drop-placement','concurrency-invariants','reports','window-functions','index-performance','pagination','database-operations','memory-cache','cache-policy','cache-invalidation','distributed-cache','negative-cache','negative-cache-memory','stampede','stampede-memory')][string]$Mode = 'full', [switch]$Reverse, [switch]$ProbeFailure)
# Real LocalDB + HTTP checks, no test framework or permanent test project.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$work = Join-Path $root 'obj/day5-checks'
New-Item -ItemType Directory -Path $work -Force | Out-Null
$project = [System.Security.SecurityElement]::Escape((Join-Path $root 'UniversityRegistration.csproj'))
$related = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'RelatedWriteChecks.cs'))
$stampede = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'StampedeChecks.cs'))
$negativeCache = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'NegativeCacheChecks.cs'))
$distributedCache = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'DistributedCacheChecks.cs'))
$cacheInvalidation = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CacheInvalidationChecks.cs'))
$cachePolicy = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CachePolicyChecks.cs'))
$memoryCache = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'MemoryCacheChecks.cs'))
$catalog = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CatalogChecks.cs'))
$enrollment = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'EnrollmentChecks.cs'))
$batch = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'BatchEnrollmentChecks.cs'))
$core = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CoreBehaviorChecks.cs'))
$priority = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'PriorityChecks.cs'))
$factories = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'FactoryExperiments.cs'))
$specifications = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'SpecificationChecks.cs'))
$eligibility = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'EligibilityChecks.cs'))
$state = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'StateChecks.cs'))
$stateExperiment = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'EnrollmentStateExperiment.cs'))
$decorator = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'DecoratorChecks.cs'))
$observer = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'EvaluationLogObserver.cs'))
$adapter = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'AdapterChecks.cs'))
$notificationDemo = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'NotificationAdapterDemo.cs'))
$databaseOperations = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'DatabaseOperationsChecks.cs'))
$pagination = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'PaginationChecks.cs'))
$indexes = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'IndexPerformanceChecks.cs'))
$windows = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'WindowFunctionChecks.cs'))
$reports = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'ReportsChecks.cs'))
$summary = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'SummaryChecks.cs'))
$builder = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'EligibilityScenarioBuilder.cs'))
$builderChecks = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'BuilderChecks.cs'))
$approvalObserver = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'ObserverChecks.cs'))
$repository = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'EnrollmentRepositoryExperiment.cs'))
$repositoryChecks = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'RepositoryChecks.cs'))
$mediator = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'MediatorExperiment.cs'))
$cqrs = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CqrsChecks.cs'))
$identityModel = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'IdentityModelChecks.cs'))
$accounts = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'AccountsChecks.cs'))
$cookie = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CookieSessionChecks.cs'))
$jwt = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'JwtChecks.cs'))
$refresh = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'RefreshChecks.cs'))
$passwordReset = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'PasswordResetChecks.cs'))
$catalogIdentity = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CatalogTestIdentity.cs'))
$invariants = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'ConcurrencyInvariantChecks.cs'))
$dropPlacement = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'DropPlacementChecks.cs'))
$waitlist = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'WaitlistChecks.cs'))
$idempotency = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'IdempotencyChecks.cs'))
$courseVersion = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CourseVersionChecks.cs'))
$seatCapacity = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'SeatCapacityChecks.cs'))
$lockingLab = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'LockingLabChecks.cs'))
$isolationLab = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'IsolationLabChecks.cs'))
$concurrencyLab = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'ConcurrencyLabChecks.cs'))
$oidcChecks = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'OidcChecks.cs'))
$webChecks = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'WebClientChecks.cs'))
$abuseChecks = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'AuthAbuseChecks.cs'))
$abuseSettings = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'AuthAbuseTestSettings.cs'))
$resourceAccess = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'ResourceAccessChecks.cs'))
$roles = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'RolesChecks.cs'))
$source = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CourseWriteChecks.cs'))
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup>
  <ItemGroup><Compile Include="$negativeCache" />
    <Compile Include="$stampede" /><Compile Include="$distributedCache" /><Compile Include="$cacheInvalidation" /><Compile Include="$cachePolicy" /><Compile Include="$memoryCache" /><Compile Include="$catalogIdentity" /><Compile Include="$roles" /><Compile Include="$resourceAccess" /><Compile Include="$abuseSettings" /><Compile Include="$abuseChecks" /><Compile Include="$webChecks" /><Compile Include="$oidcChecks" /><Compile Include="$concurrencyLab" /><Compile Include="$isolationLab" /><Compile Include="$lockingLab" /><Compile Include="$seatCapacity" /><Compile Include="$courseVersion" /><Compile Include="$idempotency" /><Compile Include="$waitlist" /><Compile Include="$dropPlacement" /><Compile Include="$invariants" /><Compile Include="$accounts" /><Compile Include="$cookie" /><Compile Include="$jwt" /><Compile Include="$refresh" /><Compile Include="$passwordReset" /></ItemGroup>
  <ItemGroup><PackageReference Include="Dapper" Version="2.1.66" /></ItemGroup>
  <ItemGroup><ProjectReference Include="$project" /><Compile Include="$source" /><Compile Include="$identityModel" /><Compile Include="$mediator" /><Compile Include="$cqrs" /><Compile Include="$repository" /><Compile Include="$repositoryChecks" /><Compile Include="$approvalObserver" /><Compile Include="$builder" /><Compile Include="$builderChecks" /><Compile Include="$summary" /><Compile Include="$reports" /><Compile Include="$windows" /><Compile Include="$indexes" /><Compile Include="$pagination" /><Compile Include="$databaseOperations" /><Compile Include="$adapter" /><Compile Include="$notificationDemo" /><Compile Include="$decorator" /><Compile Include="$observer" /><Compile Include="$core" /><Compile Include="$priority" /><Compile Include="$factories" /><Compile Include="$specifications" /><Compile Include="$eligibility" /><Compile Include="$state" /><Compile Include="$stateExperiment" /><Compile Include="$related" /><Compile Include="$catalog" /><Compile Include="$enrollment" /><Compile Include="$batch" /><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup>
</Project>
"@ | Set-Content (Join-Path $work 'Checks.csproj') -Encoding utf8
dotnet run --project (Join-Path $work 'Checks.csproj') -- $root $Mode $Reverse.IsPresent $ProbeFailure.IsPresent
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
