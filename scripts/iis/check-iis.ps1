<#
.SYNOPSIS
    Control script of the IIS configuration of ged_banque (plan item 3.7). Read-only: it changes nothing.

.DESCRIPTION
    Verifies the application pool, the site, the pool environment variables, web.config, the W3C log fields, the time zone
    and the clock synchronisation, then asks the application for its health. Exit code 0 = every check passed, 1 = at least one failed.
    Run it on the server after every installation or change of configuration (see docs/deploiement.md), as an administrator.
    With -RestartTest it also recycles the pool and requires the application to come back healthy by itself.

.EXAMPLE
    .\check-iis.ps1 -SiteName ged_banque -BaseUrl https://ged.staging.banque.local -RestartTest
#>
[CmdletBinding()]
param(
    [string]$SiteName = 'ged_banque',
    [string]$AppPoolName = '',
    [string]$BaseUrl = 'https://localhost',
    [switch]$RestartTest,
    [switch]$InsecureTls,   # staging only: internal certificate not trusted on this machine
    [switch]$SkipIis,       # run only the checks that do not need IIS (clock, time zone, and web.config when -WebConfigPath is given)
    [string]$WebConfigPath = ''
)

Set-StrictMode -Version Latest
$script:Findings = New-Object System.Collections.Generic.List[object]

function Add-Finding {
    param([string]$Name, $Expected, $Actual, [bool]$Pass)
    $script:Findings.Add([pscustomobject]@{ Check = $Name; Expected = "$Expected"; Actual = "$Actual"; Pass = $Pass })
}

function Test-Equal {
    param([string]$Name, $Expected, $Actual)
    Add-Finding $Name $Expected $Actual ("$Expected" -eq "$Actual")
}

# ---- Pure functions (no IIS needed: they are unit-tested) -------------------------------------------------------------

function Test-LogFlags {
    # The W3C log must not record the query string: reset links carry their token there.
    param([string]$LogExtFileFlags)
    -not ($LogExtFileFlags -split '[,\s]+' | Where-Object { $_ -eq 'UriQuery' })
}

function Test-RecycleSchedule {
    # Periodic recycling is disabled (time 0, no schedule) or happens only at night (22:00-05:00).
    param([TimeSpan]$PeriodicTime, [TimeSpan[]]$ScheduledTimes = @())
    if ($PeriodicTime -ne [TimeSpan]::Zero) { return $false }
    foreach ($t in $ScheduledTimes) {
        if (-not ($t -ge [TimeSpan]::FromHours(22) -or $t -lt [TimeSpan]::FromHours(5))) { return $false }
    }
    return $true
}

function Test-NtpSource {
    # A machine that trusts its own clock is not synchronised.
    param([string]$Source)
    -not ($Source -match 'CMOS|Free-running|fonctionnement libre')
}

function Get-OffsetSeconds {
    # Parses a line of "w32tm /stripchart /dataonly", e.g. "09:12:01, +00.0012345s".
    param([string]$Line)
    if ($Line -match '([+-]\d+(?:[.,]\d+)?)s') { return [math]::Abs([double](($Matches[1]) -replace ',', '.')) }
    return $null
}

function Get-WebConfigFindings {
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { Add-Finding 'web.config present' 'present' 'missing' $false; return }

    [xml]$xml = Get-Content -Raw -LiteralPath $Path
    $asp = $xml.SelectSingleNode('//aspNetCore')
    if ($null -eq $asp) { Add-Finding 'web.config aspNetCore element' 'present' 'missing' $false; return }

    Test-Equal 'web.config hostingModel' 'inprocess' $asp.GetAttribute('hostingModel')
    Test-Equal 'web.config stdoutLogEnabled' 'false' $asp.GetAttribute('stdoutLogEnabled')
    Test-Equal 'web.config shutdownTimeLimit' '30' $asp.GetAttribute('shutdownTimeLimit')

    $limits = $xml.SelectSingleNode('//requestFiltering/requestLimits')
    Test-Equal 'web.config maxAllowedContentLength' '110000000' $(if ($limits) { $limits.GetAttribute('maxAllowedContentLength') } else { '' })

    $error413 = $xml.SelectSingleNode("//httpErrors/error[@statusCode='404' and @subStatusCode='13']")
    Add-Finding 'web.config page for 404.13' 'defined' $(if ($error413) { 'defined' } else { 'missing' }) ($null -ne $error413)
}

# ---- Checks that need the machine ---------------------------------------------------------------------------------------

function Get-PoolFindings {
    param([string]$Site, [string]$Pool)

    Import-Module WebAdministration -ErrorAction Stop
    if (-not $Pool) { $Pool = (Get-ItemProperty "IIS:\Sites\$Site" -Name applicationPool) }
    $pool = "IIS:\AppPools\$Pool"

    Test-Equal 'pool: managed runtime (No Managed Code)' '' (Get-ItemProperty $pool -Name managedRuntimeVersion)
    Test-Equal 'pool: enable32BitAppOnWin64' 'False' (Get-ItemProperty $pool -Name enable32BitAppOnWin64)
    Test-Equal 'pool: startMode' 'AlwaysRunning' (Get-ItemProperty $pool -Name startMode)
    Test-Equal 'pool: idleTimeout' '00:00:00' (Get-ItemProperty $pool -Name processModel.idleTimeout)
    Test-Equal 'pool: disallowOverlappingRotation' 'True' (Get-ItemProperty $pool -Name recycling.disallowOverlappingRotation)

    $periodic = [TimeSpan](Get-ItemProperty $pool -Name recycling.periodicRestart.time)
    $scheduled = @(Get-ItemProperty $pool -Name recycling.periodicRestart.schedule.Collection -ErrorAction SilentlyContinue | ForEach-Object { [TimeSpan]$_.value })
    Add-Finding 'pool: periodic recycling disabled or at night' 'off or 22:00-05:00' "time=$periodic schedule=$($scheduled -join ',')" (Test-RecycleSchedule $periodic $scheduled)

    Test-Equal 'site: preloadEnabled (Application Initialization)' 'True' (Get-ItemProperty "IIS:\Sites\$Site" -Name applicationDefaults.preloadEnabled)

    $variables = @{}
    Get-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter "system.applicationHost/applicationPools/add[@name='$Pool']/environmentVariables" -Name Collection |
        ForEach-Object { $variables[$_.name] = $_.value }
    Test-Equal 'pool variable ASPNETCORE_ENVIRONMENT' 'Production' $variables['ASPNETCORE_ENVIRONMENT']

    $temp = $variables['ASPNETCORE_TEMP']
    $onSystemDrive = $temp -and ([IO.Path]::GetPathRoot($temp) -eq [IO.Path]::GetPathRoot($env:SystemRoot))
    Add-Finding 'pool variable ASPNETCORE_TEMP (existing local folder, not on the system drive)' 'D:\... exists' "$temp" ([bool]$temp -and (Test-Path $temp) -and -not $onSystemDrive)

    Test-Equal 'pool variables TEMP and TMP (antivirus scanning folder) equal ASPNETCORE_TEMP' "$temp|$temp" "$($variables['TEMP'])|$($variables['TMP'])"

    $log = Get-ItemProperty "IIS:\Sites\$Site" -Name logFile
    Test-Equal 'site log format' 'W3C' $log.logFormat
    Add-Finding 'site log fields exclude cs-uri-query' 'no UriQuery' "$($log.logExtFileFlags)" (Test-LogFlags "$($log.logExtFileFlags)")

    $physical = (Get-ItemProperty "IIS:\Sites\$Site").physicalPath
    Get-WebConfigFindings -Path (Join-Path ([Environment]::ExpandEnvironmentVariables($physical)) 'web.config')

    $appInit = if (Get-Command Get-WindowsFeature -ErrorAction SilentlyContinue) { (Get-WindowsFeature Web-AppInit).Installed } else { $true }
    Test-Equal 'Application Initialization module installed' 'True' $appInit
}

function Get-ClockFindings {
    Test-Equal 'time zone' 'W. Central Africa Standard Time' (Get-TimeZone).Id

    $source = (& w32tm /query /source 2>&1 | Out-String).Trim()
    Add-Finding 'clock source is a time server' 'NTP / domain controller' $source (Test-NtpSource $source)
    if (Test-NtpSource $source) {
        $server = ($source -split ',')[0].Trim()
        $line = (& w32tm /stripchart /computer:$server /samples:1 /dataonly 2>&1 | Select-Object -Last 1)
        $offset = Get-OffsetSeconds "$line"
        # More than 5 minutes of drift breaks Kerberos towards SQL Server and SMB.
        Add-Finding 'clock offset below 5 minutes' '< 300 s' $(if ($null -eq $offset) { 'unreadable' } else { "$offset s" }) ($null -ne $offset -and $offset -lt 300)
    }
}

function Get-HealthFindings {
    param([string]$Url, [bool]$Restart, [string]$Pool, [string]$Site)

    if ($InsecureTls) { [Net.ServicePointManager]::ServerCertificateValidationCallback = { $true } }
    $probe = {
        param($path)
        try { (Invoke-WebRequest -Uri "$Url$path" -UseBasicParsing -TimeoutSec 15).StatusCode } catch { 0 }
    }
    Test-Equal '/sante/vivant answers 200' 200 (& $probe '/sante/vivant')
    Test-Equal '/sante/pret answers 200' 200 (& $probe '/sante/pret')

    if ($Restart) {
        if (-not $Pool) { $Pool = (Get-ItemProperty "IIS:\Sites\$Site" -Name applicationPool) }
        Restart-WebAppPool -Name $Pool
        $deadline = (Get-Date).AddSeconds(120)
        $status = 0
        while ((Get-Date) -lt $deadline -and $status -ne 200) { Start-Sleep -Seconds 3; $status = & $probe '/sante/pret' }
        Add-Finding 'after a pool recycle the application is ready again within 120 s, unaided' 200 $status ($status -eq 200)
    }
}

function Invoke-Main {
    if (-not $SkipIis) { Get-PoolFindings -Site $SiteName -Pool $AppPoolName }
    elseif ($WebConfigPath) { Get-WebConfigFindings -Path $WebConfigPath }
    Get-ClockFindings
    if (-not $SkipIis) { Get-HealthFindings -Url $BaseUrl -Restart $RestartTest.IsPresent -Pool $AppPoolName -Site $SiteName }

    $script:Findings | Format-Table -AutoSize Check, Expected, Actual, @{ Name = 'Result'; Expression = { if ($_.Pass) { 'PASS' } else { 'FAIL' } } } | Out-String -Width 220 | Write-Host
    $failed = @($script:Findings | Where-Object { -not $_.Pass }).Count
    Write-Host "$($script:Findings.Count - $failed) passed, $failed failed."
    exit $(if ($failed -eq 0) { 0 } else { 1 })
}

# Dot-sourcing the file (tests) only defines the functions.
if ($MyInvocation.InvocationName -ne '.') { Invoke-Main }
