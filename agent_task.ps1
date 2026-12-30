# =====================================================================
#  agent_task.ps1  -  AssetHub agent check-in (Task Scheduler)
#
#  Install :  agent_task.ps1 -ExePath "C:\Program Files\AssetHub\AssetHubAgent.exe"
#  Remove  :  agent_task.ps1 -Remove
#
#  THIS is what triggers "Anything for me?":
#    - every hour, day and night
#    - 1 minute after Windows starts
#  Runs as SYSTEM: works before anyone logs in, and shows no window.
# =====================================================================
param(
    [string]$ExePath = "",
    [switch]$Remove
)

$TaskName = "AssetHub\Agent"

if ($Remove) {
    schtasks /Delete /TN "$TaskName" /F
    exit 0
}

if ([string]::IsNullOrWhiteSpace($ExePath) -or -not (Test-Path $ExePath)) {
    Write-Host "[ERROR] AssetHubAgent.exe not found: $ExePath"
    exit 1
}

# Folder for the laptop key and log: only SYSTEM and Administrators can open it
$data = Join-Path (Split-Path $ExePath) "AgentData"
New-Item -ItemType Directory -Path $data -Force | Out-Null
icacls "$data" /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" | Out-Null
if ($LASTEXITCODE -ne 0) {
    Write-Host "[ERROR] Could not protect $data"
    exit 1
}

$exeXml = [System.Security.SecurityElement]::Escape($ExePath)

$xml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Author>Jati Tinggi ICT</Author>
    <Description>AssetHub agent. Asks JTKMS every hour if ICT has a request for this laptop.</Description>
  </RegistrationInfo>
  <Triggers>
    <TimeTrigger>
      <Repetition>
        <Interval>PT1H</Interval>
        <StopAtDurationEnd>false</StopAtDurationEnd>
      </Repetition>
      <StartBoundary>2026-01-01T00:00:00</StartBoundary>
      <Enabled>true</Enabled>
    </TimeTrigger>
    <BootTrigger>
      <Enabled>true</Enabled>
      <Delay>PT1M</Delay>
    </BootTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>true</RunOnlyIfNetworkAvailable>
    <ExecutionTimeLimit>PT10M</ExecutionTimeLimit>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>"$exeXml"</Command>
    </Exec>
  </Actions>
</Task>
"@

# Written inside the protected folder, so nobody can swap it before it is used
$tmp = Join-Path $data "agent_task.xml"
$xml | Out-File -FilePath $tmp -Encoding Unicode -Force
schtasks /Create /TN "$TaskName" /XML "$tmp" /F
$code = $LASTEXITCODE
Remove-Item $tmp -Force -ErrorAction SilentlyContinue

if ($code -ne 0) {
    Write-Host "[ERROR] Could not create scheduled task (code $code)"
    exit $code
}
Write-Host "Scheduled task created: $TaskName (every hour)"
exit 0
