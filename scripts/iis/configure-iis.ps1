<#
.SYNOPSIS
    Applies the IIS settings of ged_banque (plan item 3.7). Idempotent: running it twice changes nothing the second time.

.DESCRIPTION
    Run once as an administrator after creating the site and its application pool, then run check-iis.ps1 to verify.
    The pool variable ASPNETCORE_ENVIRONMENT is set to Production. The SMTP password is NOT set here: put it in the pool
    environment (Email__MotDePasse) by hand, and purge C:\inetpub\history afterwards (docs/deploiement.md, section 2.1).

.EXAMPLE
    .\configure-iis.ps1 -SiteName ged_banque -AppPoolName ged_banque -TempPath D:\GedBanque\temp -ServiceAccount 'BANQUE\gged_app$'
#>
[CmdletBinding()]
param(
    [string]$SiteName = 'ged_banque',
    [string]$AppPoolName = 'ged_banque',
    [Parameter(Mandatory)][string]$TempPath,        # local folder for ASPNETCORE_TEMP (not on the system drive)
    [string]$ServiceAccount = ''                    # gMSA of the pool: gets Modify on TempPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module WebAdministration

$pool = "IIS:\AppPools\$AppPoolName"
$site = "IIS:\Sites\$SiteName"

# Pool: no managed code, 64-bit, always running, never idle, no overlapping rotation, no daytime recycling.
Set-ItemProperty $pool -Name managedRuntimeVersion -Value ''
Set-ItemProperty $pool -Name enable32BitAppOnWin64 -Value $false
Set-ItemProperty $pool -Name startMode -Value 'AlwaysRunning'
Set-ItemProperty $pool -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)
Set-ItemProperty $pool -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)
Set-ItemProperty $pool -Name recycling.disallowOverlappingRotation -Value $true

# Site: Application Initialization preloads the application at start.
Set-ItemProperty $site -Name applicationDefaults.preloadEnabled -Value $true

# W3C logs without cs-uri-query (a password link carries its token in the query string).
$fields = 'Date,Time,ClientIP,UserName,SiteName,ComputerName,ServerIP,Method,UriStem,HttpStatus,Win32Status,BytesSent,BytesRecv,TimeTaken,ServerPort,UserAgent,Referer,HttpSubStatus'
Set-ItemProperty $site -Name logFile.logFormat -Value 'W3C'
Set-ItemProperty $site -Name logFile.logExtFileFlags -Value $fields

# Local temporary folder (uploads in progress) for the pool.
New-Item -ItemType Directory -Force -Path $TempPath | Out-Null
if ($ServiceAccount) { & icacls $TempPath /grant "${ServiceAccount}:(OI)(CI)M" | Out-Null }

# Pool environment variables (replaced, never duplicated).
$appcmd = Join-Path $env:windir 'System32\inetsrv\appcmd.exe'
# TEMP and TMP point to the same local folder: it is where uploads are scanned by the real-time antivirus (it must not be excluded by its policy).
foreach ($variable in @{ ASPNETCORE_ENVIRONMENT = 'Production'; ASPNETCORE_TEMP = $TempPath; TEMP = $TempPath; TMP = $TempPath }.GetEnumerator()) {
    & $appcmd set config -section:system.applicationHost/applicationPools "/-[name='$AppPoolName'].environmentVariables.[name='$($variable.Key)']" /commit:apphost 2>$null | Out-Null
    & $appcmd set config -section:system.applicationHost/applicationPools "/+[name='$AppPoolName'].environmentVariables.[name='$($variable.Key)',value='$($variable.Value)']" /commit:apphost | Out-Null
}

# Time zone of the bank. The clock itself must be synchronised by the domain (checked by check-iis.ps1).
Set-TimeZone -Id 'W. Central Africa Standard Time'

Write-Host 'IIS configuration applied. Run check-iis.ps1 to verify it.'
