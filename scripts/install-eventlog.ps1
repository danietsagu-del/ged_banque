# Plan 3.4: creates the Windows Event Log source used by the site and by the emergency command (run once, as administrator).
# The program never creates it itself (it runs without that right).
if (-not [System.Diagnostics.EventLog]::SourceExists('ged_banque')) {
    New-EventLog -LogName Application -Source 'ged_banque'
    Write-Host "Source 'ged_banque' created."
} else {
    Write-Host "Source 'ged_banque' already exists."
}
