# =====================================================================
#  schedule_task.ps1  -  AssetHub automatic scan (Task Scheduler)
#
#  Install :  schedule_task.ps1 -ExePath "C:\Program Files\AssetHub\AssetHub.exe"
#  Remove  :  schedule_task.ps1 -Remove
#
#  Task runs "AssetHub.exe /auto" for the logged-in user:
#    - 5 minutes after the laptop connects to a network (Wi-Fi / LAN / VPN)
#    - 5 minutes after user logs in (backup)
#  AssetHub itself decides if a scan is due (ApiConfig.AutoScanEveryDays),
#  so connecting many times a day does NOT scan many times.
# =====================================================================
param(
    [string]$ExePath = "",
    [switch]$Remove
)

$ErrorActionPreference = "Stop"
$TaskName = "AssetHub\AutoScan"

# Old task names from earlier versions - removed so only one task remains
$OldTasks = @("AssetHub Auto Scan", "AssetHub\Auto Scan", "JTAssetInventory Auto Scan", "JTKMS Asset Inventory")

function Remove-Task([string]$name) {
    schtasks /Query /TN "$name" > $null 2>&1
    if ($LASTEXITCODE -eq 0) {
        schtasks /Delete /TN "$name" /F > $null 2>&1
        Write-Host "Removed task: $name"
    }
}

# ---------------- REMOVE ----------------
if ($Remove) {
    Remove-Task $TaskName
    foreach ($t in $OldTasks) { Remove-Task $t }
    exit 0
}

# ---------------- INSTALL ----------------
if ([string]::IsNullOrWhiteSpace($ExePath) -or -not (Test-Path $ExePath)) {
    Write-Host "[ERROR] AssetHub.exe not found: $ExePath"
    exit 1
}

foreach ($t in $OldTasks) { Remove-Task $t }

# Network connected = event 10000 in Microsoft-Windows-NetworkProfile/Operational
$subscription = '<QueryList><Query Id="0" Path="Microsoft-Windows-NetworkProfile/Operational"><Select Path="Microsoft-Windows-NetworkProfile/Operational">*[System[(EventID=10000)]]</Select></Query></QueryList>'
$subscriptionXml = [System.Security.SecurityElement]::Escape($subscription)
$exeXml = [System.Security.SecurityElement]::Escape($ExePath)

$xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Author>Jati Tinggi ICT</Author>
    <Description>AssetHub automatic laptop scan. Starts 5 minutes after network connects or user logs in. AssetHub only scans when a scan is due.</Description>
  </RegistrationInfo>
  <Triggers>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Delay>PT5M</Delay>
      <Subscription>$subscriptionXml</Subscription>
    </EventTrigger>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <Delay>PT5M</Delay>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <GroupId>S-1-5-32-545</GroupId>
      <RunLevel>LeastPrivilege</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>
    <ExecutionTimeLimit>PT30M</ExecutionTimeLimit>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>"$exeXml"</Command>
      <Arguments>/auto</Arguments>
    </Exec>
  </Actions>
</Task>
"@

$tmp = Join-Path $env:TEMP "AssetHub_AutoScan.xml"
$xml | Out-File -FilePath $tmp -Encoding Unicode -Force

schtasks /Create /TN "$TaskName" /XML "$tmp" /F
$code = $LASTEXITCODE
Remove-Item $tmp -Force -ErrorAction SilentlyContinue

if ($code -ne 0) {
    Write-Host "[ERROR] Could not create scheduled task (code $code)"
    exit $code
}
Write-Host "Scheduled task created: $TaskName"
exit 0
