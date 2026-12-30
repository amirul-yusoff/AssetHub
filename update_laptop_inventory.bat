<# : batch portion - do not edit this block
@echo off
setlocal
rem ==================================================================
rem  REMINDER: EVERY TIME YOU CHANGE THIS FILE, ADD +1 TO THE VERSION
rem    1. Change JT_VER below      (8.4 to 8.5, 8.5 to 8.6 ...)
rem    2. Add one line in the version history below  (# v8.5 : + ...)
rem    3. Change Version in AssetHub.csproj, then run build.bat
rem ==================================================================
set "JT_VER=8.4"
title ICT Asset Inventory + Laptop Health Check v%JT_VER% - Jati Tinggi ICT
color 07
set "JT_SELF=%~f0"
set "JT_DIR=%~dp0"
set "JT_ARGS=%*"
echo.
echo  ICT Asset Inventory + Laptop Health Check  (version %JT_VER%)
echo  Please SAVE your work first. The test takes about 1 minute.
echo  Do not use the laptop while the test is running.
echo.
powershell -NoProfile -ExecutionPolicy Bypass -Command "Invoke-Expression ([IO.File]::ReadAllText($env:JT_SELF))"
if /i "%~1"=="/auto" exit /b
echo.
echo  ------------------------------------------------------------
echo   Finished. Press any key to close this window.
echo  ------------------------------------------------------------
pause >nul
exit /b
#>

# =====================================================================
#  ICT ASSET INVENTORY + LAPTOP HEALTH CHECK   (version number = JT_VER at the top)  -  Jati Tinggi ICT
#  v6 : + AnyDesk ID / alias / version / status  (JTKMS hardware_inventory.anydesk_*)
#  v7 : no "Send to JTKMS? (Y/N)" question - always sends (started by JTInventory.exe)
#  v8 : + /collect mode for AssetHub.exe - collects + scores only, writes the JSON
#         to %JT_JSON_OUT% and does NOT send (the exe shows the result and sends it)
#  v8.1 : + sends AssetHub version, run source (AssetHub / Script) and run mode (Auto / Manual)
#         inside health_detail. AssetHub.exe passes them in JT_APP_VERSION and JT_RUN_MODE
#  v8.2 : + version number is now set in ONE place only (JT_VER at the top) + update reminder
#  v8.3 : + laptop location: latitude / longitude / accuracy from Windows Location service.
#         OFF by default - see $SendLocation in CONFIG. Shown in the report when it is on.
#  v8.4 : + $LocationTestUsers - test the location on ICT's own laptops while it is still off for staff
#  Usage : double-click            -> shows report and sends to JTKMS (no question)
#          update_laptop_inventory.bat /auto -> no questions, sends automatically (for GPO / scheduled task)
#          update_laptop_inventory.bat /auto /collect -> used by AssetHub.exe (no send, no popup)
#  Checks spec, runs performance tests, rates the laptop out of 100,
#  suggests improvements and safe workload limits.
#  No admin rights needed. Nothing is changed on the laptop.
# =====================================================================

# ------------------------- CONFIG ------------------------------------
$CompanyName = 'Jati Tinggi ICT'
# Optional: shared CSV so ICT can compare all laptops. Leave '' to disable.
# Example: '\\JTHQFS01\ICT\LaptopHealth\LaptopHealth.csv'
$CentralCsv  = ''
$TestFileMB  = 256
# Laptop location (lat/long). A laptop's location is also the staff member's location (home too),
# so turn this on only after management/HR approval and after staff have been told.
$SendLocation = $false     # $true = read and send location,  $false = do not read location (except test users below)
# These Windows users always send location, for testing. Example: @('amirul.yusoff', 'another.user')
$LocationTestUsers = @('amirul.yusoff')
if ($LocationTestUsers -contains $env:USERNAME) { $SendLocation = $true }
$ShowPopup   = $true      # show a popup window with the score at the end

# ---- JTKMS asset API
$ScriptVersion = [string]$env:JT_VER   # do not change here - change JT_VER at the top of this file
$ApiPingHost   = 'jtkms.ds.jatitinggi.com'
$ApiInternal   = 'http://jtkms.ds.jatitinggi.com/api/asset-from-script/store'
$ApiExternal   = 'http://jtkms-app.ddns.net:10089/api/asset-from-script/store'
$AskBeforeSend = $false   # v7: always send, no Y/N question  ($true = ask again)
$AutoMode      = ([string]$env:JT_ARGS -match '/auto')
if ($AutoMode) { $ShowPopup = $false; $AskBeforeSend = $false }
$CollectOnly   = ([string]$env:JT_ARGS -match '/collect')   # v8: started by AssetHub.exe
if ($CollectOnly) { $ShowPopup = $false; $AskBeforeSend = $false }

# ---- v8.1: who started this scan?
$RunSource  = if ($CollectOnly) { 'AssetHub' } else { 'Script' }
$RunMode    = if ([string]$env:JT_RUN_MODE -match '^(auto|manual)$') { (Get-Culture).TextInfo.ToTitleCase($env:JT_RUN_MODE.ToLower()) } elseif ($CollectOnly) { $null } elseif ($AutoMode) { 'Auto' } else { 'Manual' }
# Version given by AssetHub.exe. If empty (script started by hand), use the installed AssetHub, if any.
$AssetHubVersion = (([string]$env:JT_APP_VERSION) -split '\+')[0].Trim()
if (-not $AssetHubVersion) {
    $ahExe = Join-Path ([string]$env:ProgramFiles) 'AssetHub\AssetHub.exe'
    if (Test-Path $ahExe) { $AssetHubVersion = (([string](Get-Item $ahExe).VersionInfo.ProductVersion) -split '\+')[0].Trim() }
}
if (-not $AssetHubVersion) { $AssetHubVersion = $null }
$RunText = $RunSource + $(if ($RunMode) { " ($RunMode)" } else { '' })

# Benchmark reference values: [0] = gets 0 points, [1] = gets full points.
# Tune these after running on a known-good laptop if you want stricter/looser scoring.
$Ref = @{
    CpuSingle = @(100, 700)     # million ops/sec (1 core)
    CpuMulti  = @(400, 6000)    # million ops/sec (all cores)
    RamGBs    = @(2, 16)        # GB/s memory copy speed
    SeqRead   = @(60, 2500)     # MB/s
    SeqWrite  = @(40, 1500)     # MB/s
    Rand4K    = @(100, 15000)   # IOPS (4K random read)
}
# Average RAM per item (MB) used for the "capacity / limit" estimate
$Cost = [ordered]@{
    'Browser tabs (Chrome/Edge)' = 200
    'Excel workbooks'            = 250
    'Word documents'             = 120
    'PDF files (Acrobat)'        = 150
    'PowerPoint files'           = 250
}
# ---------------------------------------------------------------------

$ErrorActionPreference = 'SilentlyContinue'
$ProgressPreference    = 'SilentlyContinue'
try {
    $raw = $Host.UI.RawUI
    $bs = $raw.BufferSize; if ($bs.Width -lt 110) { $bs.Width = 110; if ($bs.Height -lt 3000) { $bs.Height = 3000 }; $raw.BufferSize = $bs }
    $ws = $raw.WindowSize; if ($ws.Width -lt 110) { $ws.Width = [Math]::Min(110, $raw.MaxPhysicalWindowSize.Width); $raw.WindowSize = $ws }
} catch {}

$Report = New-Object System.Collections.Generic.List[string]
$Scores = New-Object System.Collections.Generic.List[object]
$Tips   = New-Object System.Collections.Generic.List[object]

function Say([string]$t = '', [string]$c = 'Gray') { Write-Host $t -ForegroundColor $c; [void]$Report.Add($t) }
function Head([string]$t) { Say ''; Say ('=' * 100) 'DarkCyan'; Say ('  ' + $t) 'Cyan'; Say ('=' * 100) 'DarkCyan' }
function KV([string]$k, $v, [string]$c = 'White') {
    Write-Host ('  {0,-30}: ' -f $k) -NoNewline -ForegroundColor Gray
    Write-Host ([string]$v) -ForegroundColor $c
    [void]$Report.Add(('  {0,-30}: {1}' -f $k, $v))
}
function Step([string]$t) { Write-Host ('  > ' + $t) -ForegroundColor DarkGray }
function Bar([double]$got, [double]$max, [int]$w = 25) {
    $f = 0; if ($max -gt 0) { $f = [int][Math]::Round(($got / $max) * $w) }
    if ($f -lt 0) { $f = 0 }; if ($f -gt $w) { $f = $w }
    '[' + ('#' * $f) + ('-' * ($w - $f)) + ']'
}
function ColorFor([double]$pct) { if ($pct -ge 85) { 'Green' } elseif ($pct -ge 70) { 'Cyan' } elseif ($pct -ge 55) { 'Yellow' } elseif ($pct -ge 40) { 'DarkYellow' } else { 'Red' } }
function GradeFor([double]$pct) { if ($pct -ge 85) { 'EXCELLENT' } elseif ($pct -ge 70) { 'GOOD' } elseif ($pct -ge 55) { 'FAIR' } elseif ($pct -ge 40) { 'POOR' } else { 'CRITICAL' } }
function LogScore([double]$v, [double]$lo, [double]$hi, [double]$max) {
    if ($v -le 0) { return 0 }
    $s = ([Math]::Log($v) - [Math]::Log($lo)) / ([Math]::Log($hi) - [Math]::Log($lo))
    if ($s -lt 0) { $s = 0 }; if ($s -gt 1) { $s = 1 }
    [Math]::Round($s * $max, 1)
}
function AddScore([string]$sec, [string]$item, [double]$got, [double]$max, [string]$detail) {
    $Scores.Add([pscustomobject]@{ Section = $sec; Item = $item; Got = [Math]::Round($got, 1); Max = $max; Detail = $detail })
}
function Tip([int]$prio, [string]$text) { $Tips.Add([pscustomobject]@{ P = $prio; T = $text }) }   # 1 High, 2 Medium, 3 Low
function GB([double]$bytes) { [Math]::Round($bytes / 1GB, 1) }

$BigFont = @{
    '0' = @('#####', '#   #', '#   #', '#   #', '#####'); '1' = @('  #  ', ' ##  ', '  #  ', '  #  ', ' ### ')
    '2' = @('#####', '    #', '#####', '#    ', '#####'); '3' = @('#####', '    #', ' ####', '    #', '#####')
    '4' = @('#   #', '#   #', '#####', '    #', '    #'); '5' = @('#####', '#    ', '#####', '    #', '#####')
    '6' = @('#####', '#    ', '#####', '#   #', '#####'); '7' = @('#####', '    #', '   # ', '  #  ', '  #  ')
    '8' = @('#####', '#   #', '#####', '#   #', '#####'); '9' = @('#####', '#   #', '#####', '    #', '#####')
    '/' = @('    #', '   # ', '  #  ', ' #   ', '#    ')
}
function BigText([string]$text, [string]$color) {
    for ($r = 0; $r -lt 5; $r++) {
        $line = '      '
        foreach ($ch in $text.ToCharArray()) { $g = $BigFont[[string]$ch]; if ($g) { $line += ($g[$r] -replace '#', '##' -replace ' ', '  ') + '  ' } }
        Say $line $color
    }
}
function ScoreBox([int]$score, [string]$grade, [string]$color) {
    $stars = [Math]::Max(1, [Math]::Ceiling($score / 20))
    $starTxt = ('*' * $stars) + ('-' * (5 - $stars))
    $inner = 96
    $l1 = ('YOUR LAPTOP SCORE :  {0} / 100' -f $score)
    $l2 = ('RATING : {0}   [{1}]' -f $grade, $starTxt)
    $l3 = Bar $score 100 60
    Say ('  +' + ('-' * $inner) + '+') $color
    Say ('  |' + (' ' * $inner) + '|') $color
    foreach ($t in $l1, $l2, $l3) {
        $padL = [int][Math]::Floor(($inner - $t.Length) / 2); $padR = $inner - $t.Length - $padL
        Say ('  |' + (' ' * $padL) + $t + (' ' * $padR) + '|') $color
    }
    Say ('  |' + (' ' * $inner) + '|') $color
    Say ('  +' + ('-' * $inner) + '+') $color
}

# =====================================================================
#  1. COLLECT SYSTEM INFORMATION
# =====================================================================
Clear-Host
Say ('=' * 100) 'DarkCyan'
Say ('  ICT ASSET INVENTORY + LAPTOP HEALTH CHECK  v' + $ScriptVersion + '  -  ' + $CompanyName) 'Cyan'
Say ('  Date: ' + (Get-Date -Format 'dd-MMM-yyyy HH:mm') + '     User: ' + $env:USERDOMAIN + '\' + $env:USERNAME) 'Gray'
Say ('=' * 100) 'DarkCyan'
Say ''
Step 'Reading hardware information...'

$cs   = Get-CimInstance Win32_ComputerSystem
$csp  = Get-CimInstance Win32_ComputerSystemProduct
$bios = Get-CimInstance Win32_BIOS
$os   = Get-CimInstance Win32_OperatingSystem
$cpu  = @(Get-CimInstance Win32_Processor)[0]
$mods = @(Get-CimInstance Win32_PhysicalMemory)
$arr  = @(Get-CimInstance Win32_PhysicalMemoryArray)
$gpus = @(Get-CimInstance Win32_VideoController)
$enc  = Get-CimInstance Win32_SystemEnclosure
$batt = @(Get-CimInstance Win32_Battery)[0]

$brand = ([string]$cs.Manufacturer).Trim()
$model = ([string]$cs.Model).Trim()
if ($brand -match 'LENOVO' -and $csp.Version) { $model = ([string]$csp.Version).Trim() + ' (' + $model + ')' }
$serial = ([string]$bios.SerialNumber).Trim()

# --- OS
$osName  = [string]$os.Caption
$osBuild = [string]$os.BuildNumber
$isWin10 = $osName -match 'Windows 10'
$dispVer = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').DisplayVersion
$uptime  = (Get-Date) - $os.LastBootUpTime
$upDays  = [Math]::Round($uptime.TotalDays, 1)
$fastStartup = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Power').HiberbootEnabled -eq 1

# --- CPU
$cpuName    = ([string]$cpu.Name).Trim() -replace '\s+', ' '
$cpuCores   = [int]$cpu.NumberOfCores
$cpuThreads = [int]$cpu.NumberOfLogicalProcessors
$cpuMHz     = [int]$cpu.MaxClockSpeed

# --- RAM
$ramInstalledGB = [Math]::Round((($mods | Measure-Object Capacity -Sum).Sum) / 1GB, 0)
if (-not $ramInstalledGB) { $ramInstalledGB = [Math]::Round($cs.TotalPhysicalMemory / 1GB, 0) }
$ramUsableGB = GB $cs.TotalPhysicalMemory
$ramSpeed = ($mods | ForEach-Object { if ($_.ConfiguredClockSpeed -gt 0) { $_.ConfiguredClockSpeed } else { $_.Speed } } | Measure-Object -Maximum).Maximum
$ramSlots = ($arr | Measure-Object MemoryDevices -Sum).Sum
$ramMods  = $mods.Count
$memTypeMap = @{ 20 = 'DDR'; 21 = 'DDR2'; 24 = 'DDR3'; 26 = 'DDR4'; 29 = 'LPDDR3'; 30 = 'LPDDR4'; 34 = 'DDR5'; 35 = 'LPDDR5' }
$ramType = $memTypeMap[[int]($mods | Select-Object -First 1).SMBIOSMemoryType]; if (-not $ramType) { $ramType = 'DDR' }
$isLPDDR = $ramType -like 'LPDDR*'
$modText = ($mods | ForEach-Object { '{0}GB@{1}' -f [Math]::Round($_.Capacity / 1GB), $(if ($_.ConfiguredClockSpeed -gt 0) { $_.ConfiguredClockSpeed } else { $_.Speed }) }) -join ' + '

# --- Disk (system drive)
$sysLetter = $env:SystemDrive.TrimEnd(':')
$diskModel = ''; $diskType = 'Unknown'; $diskHealth = 'Unknown'; $diskSizeGB = 0
try {
    $dnum = (Get-Partition -DriveLetter $sysLetter -ErrorAction Stop).DiskNumber
    $pd = Get-PhysicalDisk -ErrorAction Stop | Where-Object { [string]$_.DeviceId -eq [string]$dnum } | Select-Object -First 1
    if ($pd) {
        $diskModel = ([string]$pd.FriendlyName).Trim(); $diskHealth = [string]$pd.HealthStatus; $diskSizeGB = [Math]::Round($pd.Size / 1GB)
        if ([string]$pd.BusType -eq 'NVMe') { $diskType = 'NVMe SSD' }
        elseif ([string]$pd.MediaType -eq 'SSD') { $diskType = 'SATA SSD' }
        elseif ([string]$pd.MediaType -eq 'HDD') { $diskType = 'HDD' }
    }
} catch {}
if (-not $diskModel) {
    $dd = Get-CimInstance Win32_DiskDrive | Where-Object { $_.MediaType -match 'Fixed' } | Select-Object -First 1
    $diskModel = ([string]$dd.Model).Trim(); $diskSizeGB = [Math]::Round($dd.Size / 1GB)
}
if ($diskType -eq 'Unknown') {
    if ($diskModel -match 'NVMe|PM9|SN7|SN5|PC SN|KXG|BG4|BG5') { $diskType = 'NVMe SSD' }
    elseif ($diskModel -match 'SSD|Solid') { $diskType = 'SATA SSD' }
}
$vol = Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='$($env:SystemDrive)'"
$volSizeGB = GB $vol.Size; $volFreeGB = GB $vol.FreeSpace
$volFreePct = if ($vol.Size) { [Math]::Round($vol.FreeSpace / $vol.Size * 100) } else { 0 }

# --- GPU
$gpuText = ($gpus | Where-Object { $_.Name -notmatch 'IDD|Virtual|Remote|Mirage|Basic Render|Basic Display|DisplayLink|Parsec' } | ForEach-Object { $_.Name }) -join ' | '

# --- BIOS
$biosVer  = ([string]$bios.SMBIOSBIOSVersion).Trim()
$biosDate = $bios.ReleaseDate
$biosAgeY = if ($biosDate) { [Math]::Round(((Get-Date) - $biosDate).TotalDays / 365, 1) } else { $null }

# --- Battery
$battHealth = $null; $battCharge = $null; $onBattery = $false
if ($batt) {
    $battCharge = $batt.EstimatedChargeRemaining
    $onBattery  = ($batt.BatteryStatus -eq 1)
    try {
        $design = (Get-CimInstance -Namespace root\wmi -ClassName BatteryStaticData -ErrorAction Stop | Select-Object -First 1).DesignedCapacity
        $full   = (Get-CimInstance -Namespace root\wmi -ClassName BatteryFullChargedCapacity -ErrorAction Stop | Select-Object -First 1).FullChargedCapacity
        if ($design -gt 0 -and $full -gt 0) { $battHealth = [Math]::Round($full / $design * 100) }
    } catch {}
    if (-not $battHealth) {
        try {
            $bx = Join-Path $env:TEMP 'jt_battery.xml'
            powercfg /batteryreport /xml /output "$bx" | Out-Null
            [xml]$bxml = Get-Content $bx -Raw
            $b1 = @($bxml.BatteryReport.Batteries.Battery)[0]
            if ([double]$b1.DesignCapacity -gt 0) { $battHealth = [Math]::Round([double]$b1.FullChargeCapacity / [double]$b1.DesignCapacity * 100) }
            Remove-Item $bx -Force
        } catch {}
    }
    if ($battHealth -gt 100) { $battHealth = 100 }
}

# --- Power plan
$planName = 'Unknown'
$pc = (powercfg /getactivescheme 2>$null) -join ' '
if ($pc -match '\((.+)\)') { $planName = $Matches[1] }
$overlay = ''
try {
    $pkey = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes'
    $og = if ($onBattery) { $pkey.ActiveOverlayDcPowerScheme } else { $pkey.ActiveOverlayAcPowerScheme }
    switch -Regex ([string]$og) {
        '^961cc777' { $overlay = 'Best power efficiency' }
        '^ded574b5' { $overlay = 'Best performance' }
        '^00000000' { $overlay = 'Balanced' }
    }
} catch {}
$powerText = $planName; if ($overlay) { $powerText += ' / Power mode: ' + $overlay }
$lowPower = ($planName -match 'saver|economy') -or ($overlay -eq 'Best power efficiency')

# --- Windows update / Antivirus
$lastUpd = $null
try { $lastUpd = (Get-HotFix | Where-Object { $_.InstalledOn } | Sort-Object InstalledOn -Descending | Select-Object -First 1).InstalledOn } catch {}
$updDays = if ($lastUpd) { [int]((Get-Date) - $lastUpd).TotalDays } else { $null }
$av = @(Get-CimInstance -Namespace root/SecurityCenter2 -ClassName AntiVirusProduct)
$avOn = @($av | Where-Object { (([int]$_.productState -shr 12) -band 0xF) -eq 1 })
$avText = if ($avOn.Count) { ($avOn | ForEach-Object { $_.displayName }) -join ', ' } else { 'None detected as active' }

# --- AnyDesk ID (for ICT remote support). Read-only: config file first, then 'AnyDesk.exe --get-id'
Step 'Reading AnyDesk ID...'
$adId = $null; $adAlias = $null; $adVer = $null; $adExe = $null
$adProc = @(Get-Process -Name 'AnyDesk*' -ErrorAction SilentlyContinue)
$adSvc  = @(Get-Service -Name 'AnyDesk*' -ErrorAction SilentlyContinue)
$adRunning = ($adProc.Count -gt 0) -or (@($adSvc | Where-Object { $_.Status -eq 'Running' }).Count -gt 0)
foreach ($ap in $adProc) { if (-not $adExe -and $ap.Path) { $adExe = $ap.Path } }
foreach ($rk in 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*') {
    $ae = Get-ItemProperty $rk -ErrorAction SilentlyContinue | Where-Object { [string]$_.DisplayName -match 'AnyDesk' } | Select-Object -First 1
    if (-not $ae) { continue }
    if (-not $adVer) { $adVer = (([string]$ae.DisplayVersion) -replace '^\s*ad\s*', '').Trim() }
    if (-not $adExe) {
        $ac = (([string]$ae.DisplayIcon) -replace '"', '' -replace ',\s*-?\d+$', '').Trim()
        if ($ac -and (Test-Path $ac)) { $adExe = $ac }
        elseif ($ae.InstallLocation) { $ac = Get-ChildItem ([string]$ae.InstallLocation) -Filter 'AnyDesk*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1; if ($ac) { $adExe = $ac.FullName } }
    }
}
if (-not $adExe) {
    foreach ($ad in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
        if (-not $ad) { continue }
        $ac = Get-ChildItem $ad -Directory -Filter 'AnyDesk*' -ErrorAction SilentlyContinue | ForEach-Object { Get-ChildItem $_.FullName -Filter 'AnyDesk*.exe' -ErrorAction SilentlyContinue } | Select-Object -First 1
        if ($ac) { $adExe = $ac.FullName; break }
    }
}
# 1) config file (installed = ProgramData, portable = AppData). Custom clients use a sub-folder.
$adConfs = @()
foreach ($ad in @((Join-Path $env:ProgramData 'AnyDesk'), (Join-Path $env:APPDATA 'AnyDesk'))) {
    foreach ($an in 'system.conf', 'service.conf') {
        $adConfs += @(Get-ChildItem $ad -Recurse -Filter $an -ErrorAction SilentlyContinue)
    }
}
foreach ($af in ($adConfs | Sort-Object LastWriteTime -Descending)) {
    $at = Get-Content $af.FullName -Raw -ErrorAction SilentlyContinue
    if (-not $adId    -and $at -match '(?m)^ad\.anynet\.id=(\d{6,12})') { $adId = $Matches[1] }
    if (-not $adAlias -and $at -match '(?m)^ad\.anynet\.alias=(\S+)') { $adAlias = $Matches[1] }
}
# 2) ask AnyDesk itself (max 8 seconds)
if (-not $adId -and $adExe) {
    try {
        $ao = Join-Path $env:TEMP 'jt_anydesk_id.txt'
        Remove-Item $ao -Force -ErrorAction SilentlyContinue
        $apx = Start-Process -FilePath $adExe -ArgumentList '--get-id' -RedirectStandardOutput $ao -NoNewWindow -PassThru -ErrorAction Stop
        if (-not $apx.WaitForExit(8000)) { try { $apx.Kill() } catch {} }
        if (Test-Path $ao) {
            $ar = Get-Content $ao -Raw -ErrorAction SilentlyContinue
            if ($ar -match '(\d{6,12})') { $adId = $Matches[1] }
        }
        Remove-Item $ao -Force -ErrorAction SilentlyContinue
    } catch {}
}
$adInstalled = [bool]($adId -or $adExe -or $adVer)
$adIdText = if ($adId) { ($adId -replace '(\d)(?=(\d{3})+$)', '$1 ') } else { $null }   # 123456789 -> 123 456 789
$adStatus = if (-not $adInstalled) { 'Not installed' } elseif ($adRunning) { 'Installed, running' } else { 'Installed, not running' }
$adText = if ($adId) { "$adIdText" + $(if ($adAlias) { "  ($adAlias)" } else { '' }) + "   [$adStatus" + $(if ($adVer) { ", v$adVer" } else { '' }) + ']' } elseif ($adInstalled) { "ID not readable   [$adStatus]" } else { 'Not installed' }

# --- Location (Windows Location service, usually from Wi-Fi). Respects the Windows privacy setting.
$locLat = $null; $locLong = $null; $locAcc = $null; $locStatus = 'Not collected'
if ($SendLocation) {
    Step 'Reading laptop location (shared with ICT)...'
    $locStatus = 'Not available'
    $locW = $null
    try {
        Add-Type -AssemblyName System.Device -ErrorAction Stop
        $locW = New-Object System.Device.Location.GeoCoordinateWatcher -ErrorAction Stop
        $locW.Start()
        for ($i = 0; $i -lt 30; $i++) {      # max 15 seconds
            if (-not $locW.Position.Location.IsUnknown) { break }
            if ([string]$locW.Permission -eq 'Denied' -or [string]$locW.Status -eq 'Disabled') { break }
            Start-Sleep -Milliseconds 500
        }
        $locP = $locW.Position.Location
        if (-not $locP.IsUnknown) {
            $locLat = [Math]::Round([double]$locP.Latitude, 6); $locLong = [Math]::Round([double]$locP.Longitude, 6)
            if ($locP.HorizontalAccuracy -gt 0) { $locAcc = [int][Math]::Round($locP.HorizontalAccuracy) }
            $locStatus = 'OK'
        } elseif ([string]$locW.Permission -eq 'Denied' -or [string]$locW.Status -eq 'Disabled') { $locStatus = 'Turned off in Windows' }
    } catch {}
    if ($locW) { try { $locW.Stop(); $locW.Dispose() } catch {} }
}
$locText = if ($null -ne $locLat) { "$locLat, $locLong" + $(if ($locAcc) { "  (within about $locAcc m)" } else { '' }) + '   [shared with ICT]' } else { $locStatus }

# =====================================================================
#  2. CURRENT USAGE
# =====================================================================
Step 'Checking current usage (CPU / RAM / apps)...'
$loads = @()
for ($i = 0; $i -lt 4; $i++) {
    $l = (Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average
    if ($null -ne $l) { $loads += $l }
    Start-Sleep -Milliseconds 700
}
$cpuIdle = if ($loads.Count) { [Math]::Round(($loads | Measure-Object -Average).Average) } else { 0 }

$os2 = Get-CimInstance Win32_OperatingSystem
$ramTotalKB = [double]$os2.TotalVisibleMemorySize
$ramFreeKB  = [double]$os2.FreePhysicalMemory
$ramUsedPct = [Math]::Round((1 - $ramFreeKB / $ramTotalKB) * 100)
$ramUsedGB  = [Math]::Round(($ramTotalKB - $ramFreeKB) / 1MB, 1)
$ramFreeGB  = [Math]::Round($ramFreeKB / 1MB, 1)

$procs = Get-Process
$topProcs = $procs | Group-Object ProcessName | ForEach-Object {
    [pscustomobject]@{ Name = $_.Name; Count = $_.Count; MB = [Math]::Round((($_.Group | Measure-Object WorkingSet64 -Sum).Sum) / 1MB) }
} | Sort-Object MB -Descending | Select-Object -First 10

function AppMem([string[]]$names) {
    $p = @($procs | Where-Object { $names -contains $_.ProcessName })
    [pscustomobject]@{ Count = $p.Count; MB = [Math]::Round((($p | Measure-Object WorkingSet64 -Sum).Sum) / 1MB) }
}
$browser = AppMem @('chrome', 'msedge', 'firefox', 'brave', 'opera')
$apps = [ordered]@{
    'Browsers (Chrome/Edge/Firefox)' = $browser
    'Excel'                          = AppMem @('EXCEL')
    'Word'                           = AppMem @('WINWORD')
    'PowerPoint'                     = AppMem @('POWERPNT')
    'Outlook'                        = AppMem @('OUTLOOK', 'olk')
    'Teams'                          = AppMem @('ms-teams', 'Teams', 'msteams')
    'PDF (Acrobat/Foxit)'            = AppMem @('Acrobat', 'AcroRd32', 'FoxitPDFReader', 'FoxitPDFEditor', 'FoxitPhantomPDF')
    'AutoCAD'                        = AppMem @('acad')
}

# --- Startup apps (exclude those disabled in Task Manager)
$disabled = @{}
$saBase = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved'
foreach ($hive in 'HKCU:', 'HKLM:') {
    foreach ($sub in 'Run', 'Run32', 'StartupFolder') {
        try {
            $p = Get-ItemProperty -Path "$hive\$saBase\$sub" -ErrorAction Stop
            foreach ($prop in $p.PSObject.Properties) {
                if (@('PSPath', 'PSParentPath', 'PSChildName', 'PSDrive', 'PSProvider') -contains $prop.Name) { continue }
                $v = $prop.Value
                if ($v -is [byte[]] -and $v.Length -gt 0 -and ($v[0] -band 1)) { $disabled[$prop.Name.ToLower()] = $true }
            }
        } catch {}
    }
}
$startup = @(Get-CimInstance Win32_StartupCommand | Where-Object {
        $n = ([string]$_.Name).ToLower()
        ([string]$_.User -notmatch 'DEFAULT') -and -not ($disabled.ContainsKey($n) -or $disabled.ContainsKey($n + '.lnk'))
    } | Sort-Object Name -Unique)

# --- Temp folder
$tempMB = [Math]::Round(((Get-ChildItem $env:TEMP -Recurse -Force -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum) / 1MB)

# --- Network
Step 'Checking network (Wi-Fi / gateway / internet)...'
function PingTest([string]$target, [int]$count = 8) {
    $p = New-Object System.Net.NetworkInformation.Ping; $ok = 0; $tot = 0
    for ($i = 0; $i -lt $count; $i++) {
        try { $r = $p.Send($target, 1000); if ($r.Status -eq 'Success') { $ok++; $tot += $r.RoundtripTime } } catch {}
        Start-Sleep -Milliseconds 100
    }
    $avg = $null; if ($ok) { $avg = [Math]::Round($tot / $ok) }
    [pscustomobject]@{ Loss = [Math]::Round((1 - $ok / $count) * 100); Avg = $avg }
}
$gwIp = $null
$nic = Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=TRUE' | Where-Object { $_.DefaultIPGateway } | Select-Object -First 1
if ($nic) { $gwIp = @($nic.DefaultIPGateway | Where-Object { $_ -match '^\d+\.\d+\.\d+\.\d+$' })[0] }
$gwPing  = if ($gwIp) { PingTest $gwIp } else { $null }
$netPing = PingTest '8.8.8.8'
$wifiSignal = $null; $wifiSsid = $null
$wl = netsh wlan show interfaces 2>$null
foreach ($line in $wl) {
    if ($line -match '^\s*Signal\s*:\s*(\d+)%') { $wifiSignal = [int]$Matches[1] }
    if ($line -match '^\s*SSID\s*:\s*(.+)$') { $wifiSsid = $Matches[1].Trim() }
}

# --- What is each top process (helps user/ICT understand)
$ProcInfo = [ordered]@{
    '^Br-uxendm$|^BrService$|^BrConsole|^Br-'   = 'HP Sure Click / Wolf Security'
    '^avp$|^avpui$|^klnagent$'                   = 'Kaspersky antivirus'
    '^rsEngineSvc$|^rsAppUI$|^rsWSC$|^rsClientSvc$|^rsSyncSvc$' = 'RAV Endpoint (ReasonLabs) - NOT company AV'
    '^MsMpEng$|^MpDefenderCoreService$|^NisSrv$' = 'Windows Defender'
    '^MsSense$'                                  = 'Defender for Endpoint'
    '^CSFalcon'                                  = 'CrowdStrike'
    '^PSANHost$|^PSUAService$'                   = 'Panda antivirus'
    '^msedgewebview2$'                           = 'Web view (Teams/Outlook/Widgets)'
    '^Memory Compression$'                       = 'Windows - RAM is under pressure'
    '^svchost$'                                  = 'Windows services'
    '^SearchIndexer$|^SearchHost$'               = 'Windows Search'
    '^OneDrive$'                                 = 'OneDrive sync'
    '^ms-teams$|^Teams$|^msteams$'               = 'Microsoft Teams'
    '^chrome$'                                   = 'Google Chrome'
    '^msedge$'                                   = 'Microsoft Edge'
    '^OUTLOOK$|^olk$'                            = 'Outlook'
    '^EXCEL$'                                    = 'Excel'
    '^WINWORD$'                                  = 'Word'
    '^explorer$'                                 = 'Windows Explorer'
    '^dwm$'                                      = 'Windows display'
    '^RuntimeBroker$'                            = 'Windows app permissions'
    '^acad$'                                     = 'AutoCAD'
    '^Zoom$'                                     = 'Zoom'
    '^AnyDesk$|^TeamViewer'                      = 'Remote access tool'
}
function ProcDesc([string]$name) { foreach ($k in $ProcInfo.Keys) { if ($name -match $k) { return $ProcInfo[$k] } }; '' }
foreach ($t in $topProcs) { $t | Add-Member -NotePropertyName Desc -NotePropertyValue (ProcDesc $t.Name) -Force }

# --- Antivirus engines running (Security Center does not show all of them)
$AvEngines = [ordered]@{ 'Kaspersky' = 'avp'; 'RAV Endpoint (ReasonLabs)' = 'rsEngineSvc'; 'Panda' = 'PSANHost'; 'McAfee' = 'mcshield|mfemms'; 'ESET' = 'ekrn'
    'Norton' = 'NortonSecurity|nsWscSvc'; 'Avast' = 'AvastSvc'; 'AVG' = 'AVGSvc'; 'Bitdefender' = 'bdservicehost|vsserv'; 'Trend Micro' = 'PccNTMon|TmListen'; 'Sophos' = 'SophosHealth|SAVService' }
$avRunning = @(foreach ($k in $AvEngines.Keys) { if (@($procs | Where-Object { $_.ProcessName -match ('^(' + $AvEngines[$k] + ')$') }).Count) { $k } })
$hpSureClickMB = (@($procs | Where-Object { $_.ProcessName -match '^Br-|^BrService$' }) | Measure-Object WorkingSet64 -Sum).Sum / 1MB

# --- RAM free now -> how many MORE items can be opened
$roomMB = [Math]::Max(0, ($ramFreeGB - 1) * 1024)

# --- Biggest folders (only when disk is getting full)
$bigFolders = @()
if ($volFreePct -lt 20) {
    Step 'Disk is getting full - measuring biggest folders...'
    function FolderMB([string]$path) {
        if (-not $path -or -not (Test-Path $path)) { return 0 }
        # skip OneDrive "online-only" files (they do not use disk space)
        $sum = (Get-ChildItem $path -Recurse -Force -File -ErrorAction SilentlyContinue | Where-Object { -not ([int]$_.Attributes -band 0x400000) -and -not ([int]$_.Attributes -band 0x1000) } | Measure-Object Length -Sum).Sum
        [Math]::Round($sum / 1MB)
    }
    $up = $env:USERPROFILE
    $cand = [ordered]@{
        'Downloads' = (Join-Path $up 'Downloads'); 'Desktop' = [Environment]::GetFolderPath('Desktop'); 'Documents' = [Environment]::GetFolderPath('MyDocuments')
        'Pictures' = [Environment]::GetFolderPath('MyPictures'); 'Videos' = [Environment]::GetFolderPath('MyVideos'); 'Temp files' = $env:TEMP
        'Outlook data (.ost/.pst)' = (Join-Path $up 'AppData\Local\Microsoft\Outlook'); 'Teams cache' = (Join-Path $up 'AppData\Local\Packages\MSTeams_8wekyb3d8bbwe\LocalCache')
        'Chrome cache/profile' = (Join-Path $up 'AppData\Local\Google\Chrome\User Data'); 'Edge cache/profile' = (Join-Path $up 'AppData\Local\Microsoft\Edge\User Data')
    }
    foreach ($k in $cand.Keys) { $mb = FolderMB $cand[$k]; if ($mb -ge 200) { $bigFolders += [pscustomobject]@{ Name = $k; MB = $mb; Path = $cand[$k] } } }
    try {
        $rb = (New-Object -ComObject Shell.Application).NameSpace(10)
        $rbMB = [Math]::Round((($rb.Items() | ForEach-Object { $_.Size } | Measure-Object -Sum).Sum) / 1MB)
        if ($rbMB -ge 200) { $bigFolders += [pscustomobject]@{ Name = 'Recycle Bin'; MB = $rbMB; Path = '' } }
    } catch {}
    $bigFolders = @($bigFolders | Sort-Object MB -Descending)
}

# =====================================================================
#  3. PERFORMANCE TESTS
# =====================================================================
Step 'Preparing performance tests...'
$benchOK = $false
$csCode = @'
using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

public static class JTBench {
    static ulong Work(long iters, ulong seed) {
        ulong x = seed | 1UL, s = 0;
        for (long i = 0; i < iters; i++) {
            x ^= x << 13; x ^= x >> 7; x ^= x << 17;
            s += x * 0x9E3779B97F4A7C15UL;
        }
        return s;
    }
    public static double CpuSingle(int ms) {
        Work(500000, 7);
        Stopwatch sw = Stopwatch.StartNew(); long total = 0; ulong sink = 0; const long chunk = 2000000;
        while (sw.ElapsedMilliseconds < ms) { sink += Work(chunk, (ulong)total + 11UL); total += chunk; }
        GC.KeepAlive(sink);
        return total / sw.Elapsed.TotalSeconds / 1e6;
    }
    public static double CpuMulti(int ms) {
        int n = Environment.ProcessorCount;
        long[] counts = new long[n]; ulong[] sinks = new ulong[n];
        Thread[] ts = new Thread[n];
        Stopwatch sw = Stopwatch.StartNew();
        for (int t = 0; t < n; t++) {
            int id = t;
            ts[t] = new Thread(delegate() {
                long c = 0; ulong s = 0; const long chunk = 2000000;
                while (sw.ElapsedMilliseconds < ms) { s += Work(chunk, (ulong)(id + 1) * 2654435761UL + (ulong)c); c += chunk; }
                counts[id] = c; sinks[id] = s;
            });
            ts[t].IsBackground = true; ts[t].Start();
        }
        foreach (Thread th in ts) th.Join();
        double sec = sw.Elapsed.TotalSeconds; long tot = 0;
        foreach (long c in counts) tot += c;
        return tot / sec / 1e6;
    }
    public static double RamCopy(int mb, int ms) {
        int size = mb * 1024 * 1024;
        byte[] a = new byte[size]; byte[] b = new byte[size];
        for (int i = 0; i < size; i += 4096) { a[i] = 1; b[i] = 2; }
        Buffer.BlockCopy(a, 0, b, 0, size);
        Stopwatch sw = Stopwatch.StartNew(); long bytes = 0;
        while (sw.ElapsedMilliseconds < ms) { Buffer.BlockCopy(a, 0, b, 0, size); bytes += size; }
        return bytes / sw.Elapsed.TotalSeconds / 1e9;
    }
    public static double SeqWrite(string path, int mb) {
        byte[] buf = new byte[1024 * 1024]; new Random(1).NextBytes(buf);
        Stopwatch sw = Stopwatch.StartNew();
        using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.WriteThrough)) {
            for (int i = 0; i < mb; i++) fs.Write(buf, 0, buf.Length);
            fs.Flush(true);
        }
        return mb / sw.Elapsed.TotalSeconds;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(SafeFileHandle h, IntPtr buf, uint toRead, out uint read, IntPtr ovl);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFilePointerEx(SafeFileHandle h, long dist, IntPtr newPos, uint method);

    static SafeFileHandle OpenNoCache(string path, uint extra) {
        SafeFileHandle h = CreateFile(path, 0x80000000, 1, IntPtr.Zero, 3, 0x20000000 | extra, IntPtr.Zero);
        if (h.IsInvalid) throw new IOException("Cannot open test file");
        return h;
    }
    public static double SeqRead(string path) {
        int bs = 1024 * 1024; IntPtr raw = Marshal.AllocHGlobal(bs + 4096);
        IntPtr buf = new IntPtr((raw.ToInt64() + 4095) & ~4095L);
        long total = 0; uint got;
        Stopwatch sw = Stopwatch.StartNew();
        using (SafeFileHandle h = OpenNoCache(path, 0x08000000)) {
            while (ReadFile(h, buf, (uint)bs, out got, IntPtr.Zero) && got > 0) total += got;
        }
        double sec = sw.Elapsed.TotalSeconds; Marshal.FreeHGlobal(raw);
        return total / 1048576.0 / sec;
    }
    public static double Rand4K(string path, int ms) {
        IntPtr raw = Marshal.AllocHGlobal(8192);
        IntPtr buf = new IntPtr((raw.ToInt64() + 4095) & ~4095L);
        long blocks = new FileInfo(path).Length / 4096; Random r = new Random(5); long ops = 0; uint got;
        Stopwatch sw;
        using (SafeFileHandle h = OpenNoCache(path, 0x10000000)) {
            sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) {
                long off = (long)(r.NextDouble() * blocks) * 4096;
                SetFilePointerEx(h, off, IntPtr.Zero, 0);
                if (!ReadFile(h, buf, 4096, out got, IntPtr.Zero)) break;
                ops++;
            }
        }
        double sec = sw.Elapsed.TotalSeconds; Marshal.FreeHGlobal(raw);
        return ops / sec;
    }
}
'@
$bench = [ordered]@{ CpuSingle = $null; CpuMulti = $null; RamGBs = $null; SeqWrite = $null; SeqRead = $null; Rand4K = $null }
try {
    if (-not ('JTBench' -as [type])) { Add-Type -TypeDefinition $csCode -Language CSharp -ErrorAction Stop }
    $benchOK = $true
} catch { $benchOK = $false }

if ($benchOK) {
    Step 'Test 1/6 : CPU single-core speed...';  $bench.CpuSingle = [Math]::Round([JTBench]::CpuSingle(3000))
    Step 'Test 2/6 : CPU all-cores speed...';    $bench.CpuMulti  = [Math]::Round([JTBench]::CpuMulti(3000))
    $memMB = if ($ramFreeGB -gt 2) { 256 } else { 64 }
    Step 'Test 3/6 : RAM speed...';              try { $bench.RamGBs = [Math]::Round([JTBench]::RamCopy($memMB, 2000), 1) } catch {}
    [GC]::Collect()
    $testFile = Join-Path $env:TEMP ('jt_disktest_' + [guid]::NewGuid().ToString('N') + '.tmp')
    $fileMB = if ($volFreeGB -gt 5) { $TestFileMB } else { 64 }
    if ($volFreeGB -gt 1) {
        Step 'Test 4/6 : Disk write speed...';   try { $bench.SeqWrite = [Math]::Round([JTBench]::SeqWrite($testFile, $fileMB)) } catch {}
        Step 'Test 5/6 : Disk read speed...';    try { $bench.SeqRead  = [Math]::Round([JTBench]::SeqRead($testFile)) } catch {}
        Step 'Test 6/6 : Disk random access...'; try { $bench.Rand4K   = [Math]::Round([JTBench]::Rand4K($testFile, 3000)) } catch {}
        Remove-Item $testFile -Force
    }
}

# =====================================================================
#  4. SCORING
# =====================================================================
# ---- A. HARDWARE (30) - same for every laptop of the same model/spec
$s = if ($ramInstalledGB -ge 32) { 12 } elseif ($ramInstalledGB -ge 16) { 10 } elseif ($ramInstalledGB -ge 12) { 8 } elseif ($ramInstalledGB -ge 8) { 6 } elseif ($ramInstalledGB -ge 6) { 4 } elseif ($ramInstalledGB -ge 4) { 2 } else { 0 }
AddScore 'HARDWARE' 'RAM size' $s 12 ("$ramInstalledGB GB")
$s = if ($cpuThreads -ge 16) { 8 } elseif ($cpuThreads -ge 12) { 7 } elseif ($cpuThreads -ge 8) { 5 } elseif ($cpuThreads -ge 4) { 3 } else { 1 }
AddScore 'HARDWARE' 'CPU cores/threads' $s 8 ("$cpuCores cores / $cpuThreads threads")
$s = switch ($diskType) { 'NVMe SSD' { 6 } 'SATA SSD' { 5 } 'HDD' { 0 } default { 3 } }
AddScore 'HARDWARE' 'Disk type' $s 6 $diskType
$dual = ($ramMods -ge 2) -or $isLPDDR
$s = if ($dual) { 2 } else { 0 }
AddScore 'HARDWARE' 'RAM dual-channel' $s 2 $(if ($dual) { 'Yes' } else { 'No (1 stick only)' })
$s = if ($ramSpeed -ge 3200) { 2 } elseif ($ramSpeed -ge 2666) { 1 } else { 0 }
AddScore 'HARDWARE' 'RAM speed' $s 2 ("$ramSpeed MHz $ramType")

# ---- B. PERFORMANCE TEST (40)
if ($benchOK) {
    AddScore 'PERFORMANCE' 'CPU single-core'   (LogScore $bench.CpuSingle $Ref.CpuSingle[0] $Ref.CpuSingle[1] 10) 10 ("{0} Mops/s" -f $bench.CpuSingle)
    AddScore 'PERFORMANCE' 'CPU all-cores'     (LogScore $bench.CpuMulti  $Ref.CpuMulti[0]  $Ref.CpuMulti[1]  10) 10 ("{0} Mops/s" -f $bench.CpuMulti)
    AddScore 'PERFORMANCE' 'RAM speed'         (LogScore $bench.RamGBs    $Ref.RamGBs[0]    $Ref.RamGBs[1]    8)  8  ("{0} GB/s" -f $bench.RamGBs)
    AddScore 'PERFORMANCE' 'Disk read'         (LogScore $bench.SeqRead   $Ref.SeqRead[0]   $Ref.SeqRead[1]   4)  4  ("{0} MB/s" -f $bench.SeqRead)
    AddScore 'PERFORMANCE' 'Disk write'        (LogScore $bench.SeqWrite  $Ref.SeqWrite[0]  $Ref.SeqWrite[1]  3)  3  ("{0} MB/s" -f $bench.SeqWrite)
    AddScore 'PERFORMANCE' 'Disk random (4K)'  (LogScore $bench.Rand4K    $Ref.Rand4K[0]    $Ref.Rand4K[1]    5)  5  ("{0} IOPS" -f $bench.Rand4K)
}

# ---- C. HEALTH / CONDITION (30) - depends on how the laptop is used
$s = if ($ramUsedPct -lt 60) { 8 } elseif ($ramUsedPct -lt 75) { 6 } elseif ($ramUsedPct -lt 85) { 3 } else { 0 }
AddScore 'HEALTH' 'RAM usage now' $s 8 ("$ramUsedPct% used ($ramUsedGB of $ramUsableGB GB)")
$s = if ($volFreePct -ge 25) { 5 } elseif ($volFreePct -ge 15) { 3 } elseif ($volFreePct -ge 10) { 1 } else { 0 }
AddScore 'HEALTH' 'Disk free space' $s 5 ("$volFreePct% free ($volFreeGB GB)")
$s = if ($upDays -lt 3) { 4 } elseif ($upDays -lt 7) { 2 } else { 0 }
AddScore 'HEALTH' 'Last restart' $s 4 ("$upDays days ago")
$s = if ($startup.Count -le 8) { 4 } elseif ($startup.Count -le 15) { 2 } else { 0 }
AddScore 'HEALTH' 'Startup apps' $s 4 ("$($startup.Count) apps")
if ($batt -and $battHealth) { $s = if ($battHealth -ge 80) { 4 } elseif ($battHealth -ge 60) { 2 } else { 0 }; $d = "$battHealth% of original capacity" }
else { $s = 4; $d = $(if ($batt) { 'Not readable' } else { 'No battery' }) }
AddScore 'HEALTH' 'Battery health' $s 4 $d
$s = if ($cpuIdle -lt 20) { 3 } elseif ($cpuIdle -lt 40) { 2 } elseif ($cpuIdle -lt 70) { 1 } else { 0 }
AddScore 'HEALTH' 'CPU busy (idle)' $s 3 ("$cpuIdle% before test")
$s = if ($lowPower) { 0 } else { 2 }
AddScore 'HEALTH' 'Power setting' $s 2 $powerText

function SecSum([string]$sec) { $r = @($Scores | Where-Object { $_.Section -eq $sec }); [pscustomobject]@{ Got = [Math]::Round((($r | Measure-Object Got -Sum).Sum), 1); Max = (($r | Measure-Object Max -Sum).Sum) } }
$hw = SecSum 'HARDWARE'; $pf = SecSum 'PERFORMANCE'; $he = SecSum 'HEALTH'
$totalGot = $hw.Got + $pf.Got + $he.Got; $totalMax = $hw.Max + $pf.Max + $he.Max
$overall = [int][Math]::Round($totalGot / $totalMax * 100)
$grade = GradeFor $overall; $gColor = ColorFor $overall
$hwPct = $hw.Got / $hw.Max * 100
$pfPct = if ($pf.Max) { $pf.Got / $pf.Max * 100 } else { $null }

# =====================================================================
#  5. CAPACITY / LIMITS
# =====================================================================
$osReserveGB = if ($isWin10) { 2.5 } else { 3.0 }
$bgReserveGB = 2.0       # Outlook + Teams + antivirus + agents
$budgetMB = (($ramUsableGB - $osReserveGB - $bgReserveGB) * 1024)
if ($budgetMB -lt 512) { $budgetMB = 512 }
$factor = if ($cpuThreads -le 2) { 0.6 } elseif ($cpuThreads -le 4) { 0.8 } elseif ($cpuThreads -le 8) { 1.0 } else { 1.1 }
if ($diskType -eq 'HDD') { $factor *= 0.8 }
$budgetMB = $budgetMB * $factor
$share = @{ 'Browser tabs (Chrome/Edge)' = 0.45; 'Excel workbooks' = 0.25; 'Word documents' = 0.10; 'PDF files (Acrobat)' = 0.12; 'PowerPoint files' = 0.08 }
$capRows = foreach ($k in $Cost.Keys) {
    $alone = [Math]::Floor($budgetMB / $Cost[$k]); if ($alone -gt 30) { $alone = '30+' }
    $mix = [Math]::Max(1, [Math]::Floor($budgetMB * $share[$k] / $Cost[$k]))
    [pscustomobject]@{ Item = $k; Mixed = $mix; Alone = $alone; More = [Math]::Floor($roomMB / $Cost[$k]) }
}

# =====================================================================
#  6. RECOMMENDATIONS
# =====================================================================
$freeSlots = if ($ramSlots -gt $ramMods) { $ramSlots - $ramMods } else { 0 }
if ($ramInstalledGB -lt 8) { Tip 1 "RAM is only $ramInstalledGB GB - too small for Windows + Teams + Browser + Excel. Upgrade to 16 GB." }
elseif ($ramInstalledGB -lt 16) { Tip 2 ("RAM is $ramInstalledGB GB (minimum level). Upgrade to 16 GB for smoother multitasking." + $(if ($freeSlots) { " ($freeSlots empty RAM slot available)" } elseif ($isLPDDR) { ' (RAM is soldered - cannot upgrade, reduce workload instead)' } else { '' })) }
if (-not $dual) { Tip 2 'Only 1 RAM stick installed (single-channel). Add a matching 2nd stick for dual-channel = about 10-25% faster.' }
if ($diskType -eq 'HDD') { Tip 1 'System disk is a hard disk (HDD). Replace with SSD - this is the BIGGEST speed improvement possible.' }
if ($diskHealth -and $diskHealth -notmatch 'Healthy|Unknown') { Tip 1 "Disk health status is '$diskHealth'. Backup data now and contact ICT for disk replacement." }
if ($ramUsedPct -ge 85) { Tip 1 ("RAM is $ramUsedPct% full right now. Close unused apps/tabs. Biggest users: " + (($topProcs | Select-Object -First 3 | ForEach-Object { "$($_.Name) ($($_.MB) MB)" }) -join ', ')) }
elseif ($ramUsedPct -ge 70) { Tip 2 "RAM is $ramUsedPct% used. Close apps/tabs you are not using." }
if ($browser.MB -ge 2500) { Tip 2 ("Browser is using {0} GB RAM ({1} processes). Close unused tabs; turn on Sleeping Tabs (Edge) or Memory Saver (Chrome)." -f [Math]::Round($browser.MB / 1024, 1), $browser.Count) }
if ($volFreePct -lt 10) { Tip 1 "Drive $($env:SystemDrive) almost full ($volFreePct% free). Empty Recycle Bin, clean Downloads, move files to OneDrive/Server, run Disk Cleanup." }
elseif ($volFreePct -lt 20) { Tip 2 "Drive $($env:SystemDrive) has only $volFreePct% free. Clean up Downloads/Desktop and run Storage Sense." }
if ($tempMB -ge 1024) { Tip $(if ($tempMB -ge 5120 -or $volFreePct -lt 15) { 2 } else { 3 }) ("Temp files are {0} GB (quick win). Press Win+R, type %temp%, select all, delete (skip files in use)." -f [Math]::Round($tempMB / 1024, 1)) }
if ($bigFolders.Count) { Tip $(if ($volFreePct -lt 10) { 1 } else { 2 }) ("Biggest space users: " + (($bigFolders | Select-Object -First 4 | ForEach-Object { '{0} {1} GB' -f $_.Name, [Math]::Round($_.MB / 1024, 1) }) -join ', ') + ". Clean or move these first.") }
if ($avRunning -contains 'RAV Endpoint (ReasonLabs)') { Tip 1 'RAV Endpoint Protection (ReasonLabs) is installed - this is NOT the company antivirus (usually comes bundled with free software). Uninstall it via Settings > Apps.' }
if ($hpSureClickMB -ge 1500) { Tip 2 ("HP Sure Click / Wolf Security is using {0} GB RAM. If not required by ICT policy, it can be disabled or removed to free memory." -f [Math]::Round($hpSureClickMB / 1024, 1)) }
$memComp = @($topProcs | Where-Object { $_.Name -eq 'Memory Compression' })[0]
if ($memComp -and $memComp.MB -ge 1000) { Tip 2 ("Windows is compressing {0} GB of RAM - a sign RAM is often full. Close unused apps or upgrade RAM." -f [Math]::Round($memComp.MB / 1024, 1)) }
if ($upDays -ge 7) { Tip 2 ("Laptop not restarted for $upDays days. RESTART at least once a week." + $(if ($fastStartup) { ' (Use Restart - Shut Down does not fully reset Windows because Fast Startup is on.)' } else { '' })) }
if ($startup.Count -gt 15) { Tip 2 ("$($startup.Count) apps start with Windows. Disable unneeded ones in Task Manager > Startup apps. e.g. " + (($startup | Select-Object -First 5 | ForEach-Object { $_.Name }) -join ', ')) }
elseif ($startup.Count -gt 8) { Tip 3 "$($startup.Count) apps start with Windows. Disable unneeded ones in Task Manager > Startup apps." }
if ($batt -and $battHealth -and $battHealth -lt 60) { Tip 2 "Battery health is only $battHealth%. Replace battery - weak battery can slow the CPU when unplugged." }
if ($onBattery) { Tip 3 'Laptop is running on battery. Plug in the charger for heavy work (Excel/AutoCAD/Teams calls).' }
if ($lowPower) { Tip 2 "Power setting is '$powerText'. Change to Balanced / Best performance (Settings > System > Power)." }
if ($cpuIdle -ge 40) { Tip 1 ("CPU was $cpuIdle% busy while idle. Something is running in background - check Task Manager. Top: " + (($topProcs | Select-Object -First 3 | ForEach-Object { $_.Name }) -join ', ')) }
if ($biosAgeY -and $biosAgeY -gt 3) { Tip 3 ("BIOS is from {0} ({1} years old). Update via vendor tool (Dell Command Update / Lenovo Vantage / HP Support Assistant)." -f $biosDate.ToString('yyyy'), $biosAgeY) }
if ($null -ne $updDays -and $updDays -gt 45) { Tip 2 "Windows updates last installed $updDays days ago. Run Windows Update and restart." }
if ($avRunning.Count -gt 1) { Tip 1 ("More than one antivirus engine running: " + ($avRunning -join ', ') + ". Keep only the company antivirus.") }
elseif ($avOn.Count -gt 1) { Tip 1 "More than one antivirus is active ($avText). Two antivirus together slow the laptop - keep only the company one." }
if ($avOn.Count -eq 0) { Tip 1 'No active antivirus detected. Contact ICT immediately.' }
if ($isWin10) { Tip 2 'Windows 10 support has ended (Oct 2025). Plan upgrade to Windows 11.' }
if ($benchOK -and $pfPct -lt 50 -and $hwPct -ge 60) { Tip 1 'Performance test is lower than expected for this hardware. Possible overheating (dust/fan), power mode, background scan, or old drivers/BIOS.' }
if ($benchOK -and $diskType -match 'SSD' -and $bench.Rand4K -and $bench.Rand4K -lt 2000) { Tip 2 "SSD random speed is low ($($bench.Rand4K) IOPS). Check disk health, free space and SSD firmware." }
if ($wifiSignal -and $wifiSignal -lt 50) { Tip 2 "Wi-Fi signal is weak ($wifiSignal%). Move closer to access point or use LAN cable. Slow internet often feels like a slow laptop." }
if ($gwPing -and ($gwPing.Loss -gt 0 -or ($gwPing.Avg -and $gwPing.Avg -gt 20))) { Tip 2 "Local network is unstable (gateway loss $($gwPing.Loss)%, avg $($gwPing.Avg) ms). Check Wi-Fi/LAN." }
if ($Tips.Count -eq 0) { Tip 3 'No major issue found. Keep it healthy: restart weekly, close unused tabs, keep 20% disk free.' }

# =====================================================================
#  7. DISPLAY REPORT
# =====================================================================
Clear-Host
Head ('LAPTOP HEALTH REPORT  -  ' + $env:COMPUTERNAME + '   (' + (Get-Date -Format 'dd-MMM-yyyy HH:mm') + ')')
Say ''
ScoreBox $overall $grade $gColor
Say '  (Full details below. Scroll down to see recommendations.)' 'DarkGray'

Head '1. LAPTOP INFORMATION'
KV 'PC Name'        $env:COMPUTERNAME
KV 'User'           ($env:USERDOMAIN + '\' + $env:USERNAME)
KV 'Brand / Model'  ("$brand  $model")
KV 'Serial Number'  $serial
KV 'Windows'        ("$osName $dispVer (Build $osBuild)")
KV 'CPU'            ("$cpuName  ($cpuCores cores / $cpuThreads threads, $cpuMHz MHz)")
KV 'RAM'            ("$ramInstalledGB GB $ramType  [$modText]  Slots used: $ramMods of $(if ($ramSlots) { $ramSlots } else { '?' })")
KV 'Disk'           ("$diskModel  -  $diskType, $diskSizeGB GB, Health: $diskHealth")
KV "Drive $($env:SystemDrive)" ("$volFreeGB GB free of $volSizeGB GB ($volFreePct% free)") $(if ($volFreePct -lt 15) { 'Yellow' } else { 'White' })
KV 'Graphics'       $gpuText
KV 'BIOS'           ("$biosVer  (" + $(if ($biosDate) { $biosDate.ToString('dd-MMM-yyyy') } else { '?' }) + ")")
if ($batt) { KV 'Battery' ("Health: " + $(if ($battHealth) { "$battHealth%" } else { 'n/a' }) + "   Charge: $battCharge%   " + $(if ($onBattery) { '(on battery)' } else { '(plugged in)' })) $(if ($battHealth -and $battHealth -lt 60) { 'Yellow' } else { 'White' }) }
KV 'Power setting'  $powerText
KV 'Antivirus'      $avText
KV 'AnyDesk ID'     $adText $(if ($adId) { 'Green' } else { 'Yellow' })
KV 'AssetHub version' $(if ($AssetHubVersion) { $AssetHubVersion } else { 'Not installed' })
KV 'Scan started by' $RunText
KV 'Location'       $locText
KV 'Last Windows update' $(if ($lastUpd) { "$($lastUpd.ToString('dd-MMM-yyyy')) ($updDays days ago)" } else { 'Unknown' })
KV 'Last restart'   ("$($os.LastBootUpTime.ToString('dd-MMM-yyyy HH:mm')) ($upDays days ago)") $(if ($upDays -ge 7) { 'Yellow' } else { 'White' })
$netLine = ''
if ($wifiSsid) { $netLine += "Wi-Fi '$wifiSsid' signal $wifiSignal%   " } else { $netLine += 'LAN / no Wi-Fi   ' }
if ($gwPing) { $netLine += "Gateway: $($gwPing.Avg) ms, loss $($gwPing.Loss)%   " }
$netLine += "Internet: " + $(if ($netPing.Avg) { "$($netPing.Avg) ms, loss $($netPing.Loss)%" } else { 'no ping reply' })
KV 'Network' $netLine

Head '2. CURRENT USAGE (at time of test)'
KV 'RAM used'     ("$ramUsedPct%  ($ramUsedGB GB of $ramUsableGB GB)  " + (Bar $ramUsedPct 100 20)) (ColorFor (100 - $ramUsedPct + 20))
KV 'CPU busy (idle)' ("$cpuIdle%  " + (Bar $cpuIdle 100 20)) $(if ($cpuIdle -ge 40) { 'Red' } elseif ($cpuIdle -ge 20) { 'Yellow' } else { 'Green' })
KV 'Startup apps' $startup.Count
KV 'Temp files'   ("{0} MB" -f $tempMB)
Say ''
Say '  Apps open now                     Processes     RAM used' 'Cyan'
foreach ($k in $apps.Keys) { if ($apps[$k].Count -gt 0) { Say ('  {0,-34}{1,9}     {2,6} MB' -f $k, $apps[$k].Count, $apps[$k].MB) } }
Say ''
Say '  Top 10 programs by RAM            Processes     RAM used    What is it' 'Cyan'
foreach ($t in $topProcs) { Say ('  {0,-34}{1,9}     {2,6} MB   {3}' -f $t.Name, $t.Count, $t.MB, $t.Desc) $(if ($t.Desc -match 'NOT company') { 'Red' } else { 'Gray' }) }
if ($bigFolders.Count) {
    Say ''
    Say '  Biggest space users on disk                     Size' 'Cyan'
    foreach ($f in $bigFolders) { Say ('  {0,-40}{1,10} GB' -f $f.Name, [Math]::Round($f.MB / 1024, 1)) $(if ($f.MB -ge 5120) { 'Yellow' } else { 'Gray' }) }
}

Head '3. SCORE DETAILS'
foreach ($sec in 'HARDWARE', 'PERFORMANCE', 'HEALTH') {
    $sum = SecSum $sec
    $label = switch ($sec) { 'HARDWARE' { 'A. HARDWARE / SPEC   (same for same model)' } 'PERFORMANCE' { 'B. PERFORMANCE TEST  (actual speed measured now)' } 'HEALTH' { 'C. HEALTH / USAGE    (depends on how laptop is used)' } }
    Say ''
    if ($sec -eq 'PERFORMANCE' -and -not $benchOK) { Say ('  ' + $label + '  :  SKIPPED (test blocked by policy) - score based on A + C only') 'Yellow'; continue }
    $pct = $sum.Got / $sum.Max * 100
    if ($sec -eq 'PERFORMANCE' -and $onBattery) { $label = 'B. PERFORMANCE TEST  (on battery - may be lower)' }
    Say ('  {0,-52} {1,5} / {2,-3} {3}' -f $label, $sum.Got, $sum.Max, (Bar $sum.Got $sum.Max 20)) (ColorFor $pct)
    foreach ($r in ($Scores | Where-Object { $_.Section -eq $sec })) {
        $c = ColorFor ($r.Got / $r.Max * 100)
        Write-Host ('     {0,-22}{1,5} / {2,-3}' -f $r.Item, $r.Got, $r.Max) -NoNewline -ForegroundColor $c
        Write-Host ('  ' + $r.Detail) -ForegroundColor Gray
        [void]$Report.Add(('     {0,-22}{1,5} / {2,-3}  {3}' -f $r.Item, $r.Got, $r.Max, $r.Detail))
    }
}

Head '4. LAPTOP CAPACITY - recommended limits (with Outlook + Teams already open)'
Say ('  Based on {0} GB RAM, {1} CPU threads, {2}.' -f $ramUsableGB, $cpuThreads, $diskType)
Say ''
Say '  Item                              Mixed use     Only this type    Can still open NOW' 'Cyan'
Say '                                    (together)    open              (RAM free now)' 'DarkCyan'
foreach ($c in $capRows) { Say ('  {0,-34}{1,-14}{2,-18}{3}' -f $c.Item, ('up to ' + $c.Mixed), ('up to ' + $c.Alone), ('about ' + $c.More + ' more')) 'White' }
Say ''
Say ('  RAM free right now: {0} GB.  "Can still open NOW" = extra items before laptop starts to slow down.' -f $ramFreeGB) $(if ($roomMB -lt 1024) { 'Yellow' } else { 'Gray' })
Say ''
Say '  * "Mixed use" = all items in the column open at the SAME time. Heavy files (big Excel with many' 'DarkGray'
Say '    formulas, scanned PDFs, YouTube/Teams video) count as 2-3 items each.' 'DarkGray'

Head '5. RECOMMENDATIONS (most important first)'
$n = 0
foreach ($t in ($Tips | Sort-Object P)) {
    $n++
    $tag = switch ($t.P) { 1 { '[HIGH]  ' } 2 { '[MEDIUM]' } default { '[LOW]   ' } }
    $col = switch ($t.P) { 1 { 'Red' } 2 { 'Yellow' } default { 'Gray' } }
    Say ('  {0,2}. {1} {2}' -f $n, $tag, $t.T) $col
}

Head '6. OVERALL RESULT'
Say ''
BigText ('{0}/100' -f $overall) $gColor
Say ''
ScoreBox $overall $grade $gColor
Say ''
Say ('        Hardware {0}/{1}   +   Performance {2}   +   Health {3}/{4}' -f $hw.Got, $hw.Max, $(if ($benchOK) { "$($pf.Got)/$($pf.Max)" } else { 'skipped' }), $he.Got, $he.Max) 'Gray'
Say ''
Say '  HOW TO READ THIS:' 'Cyan'
Say '   85-100 EXCELLENT | 70-84 GOOD | 55-69 FAIR | 40-54 POOR | below 40 CRITICAL'
Say '   - HARDWARE is the same for every laptop of this model.'
Say '   - If your score is lower than a colleague with the SAME model, the difference comes from'
Say '     HEALTH (RAM usage, startup apps, restart, disk space) and PERFORMANCE (heat, background apps).'
Say '   - Follow the [HIGH] recommendations first, restart, then run this test again.'

# =====================================================================
#  8. SAVE REPORT
# =====================================================================
$stamp = Get-Date -Format 'yyyyMMdd_HHmm'
$desk = [Environment]::GetFolderPath('Desktop'); if (-not $desk -or -not (Test-Path $desk)) { $desk = $env:USERPROFILE }
$outFile = Join-Path $desk ("LaptopHealth_{0}_Score{1}_{2}.txt" -f $env:COMPUTERNAME, $overall, $stamp)
try { $Host.UI.RawUI.WindowTitle = ('Laptop Health Check - ' + $env:COMPUTERNAME + ' - SCORE ' + $overall + '/100 (' + $grade + ')') } catch {}
try { $Report | Set-Content -Path $outFile -Encoding UTF8; Say ''; Say ("  Report saved to: " + $outFile) 'Green' } catch { Say '  Could not save report file.' 'Yellow' }

if ($CentralCsv) {
    try {
        [pscustomobject]@{
            Date = (Get-Date -Format 'yyyy-MM-dd HH:mm'); PCName = $env:COMPUTERNAME; User = $env:USERNAME; Brand = $brand; Model = $model; Serial = $serial
            CPU = $cpuName; Threads = $cpuThreads; RAM_GB = $ramInstalledGB; RAM_Sticks = $ramMods; DiskType = $diskType; Disk_FreePct = $volFreePct
            Hardware = $hw.Got; Performance = $(if ($benchOK) { $pf.Got } else { '' }); Health = $he.Got; Overall = $overall; Grade = $grade
            RAM_UsedPct = $ramUsedPct; CPU_IdlePct = $cpuIdle; Uptime_Days = $upDays; Startup_Apps = $startup.Count; Battery_Health = $battHealth
            CPU_Single = $bench.CpuSingle; CPU_Multi = $bench.CpuMulti; RAM_GBs = $bench.RamGBs; Disk_Read = $bench.SeqRead; Disk_Write = $bench.SeqWrite; Disk_4K_IOPS = $bench.Rand4K
            Browser_MB = $browser.MB
        } | Export-Csv -Path $CentralCsv -Append -NoTypeInformation -Encoding UTF8
        Say ("  Result also sent to ICT: " + $CentralCsv) 'Green'
    } catch { Say '  (Could not write to ICT shared CSV - check path/permission)' 'DarkGray' }
}
Say ''

# =====================================================================
#  9. ICT ASSET INVENTORY  ->  SEND TO JTKMS
# =====================================================================
$chassisLaptop = @(8, 9, 10, 11, 12, 14, 18, 21, 30, 31, 32)
$hardwareType = if ($batt -or (@($enc.ChassisTypes | Where-Object { $chassisLaptop -contains [int]$_ }).Count -gt 0)) { 'Laptop' } else { 'Desktop' }

$ipNic = $nic
if (-not $ipNic) { $ipNic = Get-CimInstance Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=TRUE' | Where-Object { $_.IPAddress } | Select-Object -First 1 }
$ipAddr  = @($ipNic.IPAddress | Where-Object { $_ -match '^\d+\.\d+\.\d+\.\d+$' -and $_ -notlike '169.254.*' })[0]
$macAddr = [string]$ipNic.MACAddress
if (-not $ipAddr)  { $ipAddr  = 'UNKNOWN' }
if (-not $macAddr) { $macAddr = 'UNKNOWN' }

# Device comment = score + recommendations (shown in JTKMS)
$commentParts = foreach ($t in ($Tips | Sort-Object P)) {
    $tag = switch ($t.P) { 1 { 'HIGH' } 2 { 'MEDIUM' } default { 'LOW' } }
    "[$tag] $($t.T)"
}
$deviceComment = ('Score {0}/100 ({1}). ' -f $overall, $grade) + ($commentParts -join ' | ')
if ($deviceComment.Length -gt 4000) { $deviceComment = $deviceComment.Substring(0, 3997) + '...' }

$healthDetail = [ordered]@{
    user               = ($env:USERDOMAIN + '\' + $env:USERNAME)
    os_version         = ("$dispVer build $osBuild")
    bios_version       = $biosVer
    bios_date          = $(if ($biosDate) { $biosDate.ToString('yyyy-MM-dd') } else { $null })
    cpu_cores          = $cpuCores
    cpu_threads        = $cpuThreads
    ram_type           = $ramType
    ram_modules        = $modText
    ram_slots_used     = $ramMods
    ram_slots_total    = $ramSlots
    ram_speed_mhz      = $ramSpeed
    disk_type          = $diskType
    disk_health        = $diskHealth
    disk_free_gb       = $volFreeGB
    disk_free_pct      = $volFreePct
    gpu                = $gpuText
    battery_health_pct = $battHealth
    on_battery         = $onBattery
    power_setting      = $powerText
    uptime_days        = $upDays
    startup_apps       = $startup.Count
    ram_used_pct       = $ramUsedPct
    cpu_idle_pct       = $cpuIdle
    temp_mb            = $tempMB
    browser_mb         = $browser.MB
    antivirus          = $avText
    av_running         = ($avRunning -join ', ')
    anydesk_id         = $adId
    anydesk_alias      = $adAlias
    anydesk_version    = $adVer
    anydesk_status     = $adStatus
    assethub_version   = $AssetHubVersion
    run_source         = $RunSource
    run_mode           = $RunMode
    last_update        = $(if ($lastUpd) { $lastUpd.ToString('yyyy-MM-dd') } else { $null })
    wifi_signal_pct    = $wifiSignal
    gateway_ms         = $gwPing.Avg
    internet_ms        = $netPing.Avg
    bench_cpu_single   = $bench.CpuSingle
    bench_cpu_multi    = $bench.CpuMulti
    bench_ram_gbs      = $bench.RamGBs
    bench_disk_read    = $bench.SeqRead
    bench_disk_write   = $bench.SeqWrite
    bench_disk_4k_iops = $bench.Rand4K
    top_processes      = (($topProcs | Select-Object -First 5 | ForEach-Object { '{0} {1}MB' -f $_.Name, $_.MB }) -join ', ')
}

$payload = [ordered]@{
    bios_number       = $serial
    hardware_type     = $hardwareType
    device_name       = $env:COMPUTERNAME
    operating_system  = $osName
    device_system     = ($brand + ' ' + ([string]$cs.Model).Trim())
    ip_address        = $ipAddr
    domain            = [string]$cs.Domain
    cpu               = $cpuName
    memory            = ("$ramInstalledGB GB")
    disk_one          = ("$diskModel ($diskType, $diskSizeGB GB)")
    mac_address       = $macAddr
    script_version    = $ScriptVersion
    device_score      = $overall
    device_grade      = $grade
    device_comment    = $deviceComment
    score_hardware    = $hw.Got
    score_performance = $(if ($benchOK) { $pf.Got } else { $null })
    score_health      = $he.Got
    health_checked_at = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')
    latitude          = $locLat
    longitude         = $locLong
    location_accuracy = $locAcc
    health_detail     = $healthDetail
}
$json = $payload | ConvertTo-Json -Depth 5 -Compress

Head '7. ICT ASSET INVENTORY  (data to send to JTKMS)'
foreach ($k in 'device_name', 'bios_number', 'hardware_type', 'device_system', 'operating_system', 'cpu', 'memory', 'disk_one', 'ip_address', 'mac_address', 'domain', 'script_version', 'device_score', 'device_grade', 'score_hardware', 'score_performance', 'score_health') {
    KV $k $payload[$k] $(if ($k -eq 'device_score') { $gColor } else { 'White' })
}
$cShort = $deviceComment; if ($cShort.Length -gt 150) { $cShort = $cShort.Substring(0, 147) + '...' }
KV 'device_comment' $cShort
KV 'assethub_version' $(if ($AssetHubVersion) { $AssetHubVersion } else { 'Not installed' })
KV 'run_source' $RunText
KV 'location' $locText
KV 'anydesk_id' $(if ($adId) { $adIdText } else { $adStatus })

$jsonFile = Join-Path $env:TEMP ('asset_upload_' + $env:COMPUTERNAME + '.json')
try { [IO.File]::WriteAllText($jsonFile, $json, (New-Object System.Text.UTF8Encoding($false))) } catch {}
# v8: give the JSON to AssetHub.exe
if ($env:JT_JSON_OUT) { try { [IO.File]::WriteAllText([string]$env:JT_JSON_OUT, $json, (New-Object System.Text.UTF8Encoding($false))) } catch {} }

$badSerial = (-not $serial) -or ($serial -match 'O\.E\.M|Default string|System Serial|^0+$|^None$')
$sent = $false; $sendMsg = 'Not sent'
if ($CollectOnly) {
    $sendMsg = 'Handed to AssetHub.exe'
    Say ''; Say '  [COLLECT] Data handed to AssetHub.exe - the app will send it to JTKMS.' 'Green'
} elseif ($badSerial) {
    Say ''; Say "  [ERROR] BIOS serial number not valid ('$serial'). Data NOT sent - please inform ICT." 'Red'
} else {
    $doSend = $true
    if ($AskBeforeSend) {
        Write-Host ''
        $ans = Read-Host '  Send to JTKMS server? (Y/N)'
        $doSend = ($ans -match '^\s*[Yy]')
    }
    if (-not $doSend) {
        Say '  Cancelled. No data sent.' 'Yellow'; $sendMsg = 'Cancelled by user'
    } else {
        function Send-Json([string]$url, [string]$body) {
            $bytes = [Text.Encoding]::UTF8.GetBytes($body)
            try {
                $r = Invoke-WebRequest -Uri $url -Method Post -Body $bytes -ContentType 'application/json; charset=utf-8' -Headers @{ Accept = 'application/json' } -UseBasicParsing -TimeoutSec 30 -ErrorAction Stop
                return [pscustomobject]@{ Reached = $true; Code = [int]$r.StatusCode; Body = [string]$r.Content }
            } catch {
                $er = $_.Exception.Response
                if ($er) {
                    $txt = ''
                    try { $sr = New-Object IO.StreamReader($er.GetResponseStream()); $txt = $sr.ReadToEnd(); $sr.Close() } catch {}
                    return [pscustomobject]@{ Reached = $true; Code = [int]$er.StatusCode; Body = $txt }
                }
                return [pscustomobject]@{ Reached = $false; Code = 0; Body = $_.Exception.Message }
            }
        }
        # Office network first if reachable, otherwise external. If the first fails to connect, try the other.
        $urls = @($ApiExternal)
        try { if ((New-Object System.Net.NetworkInformation.Ping).Send($ApiPingHost, 1500).Status -eq 'Success') { $urls = @($ApiInternal, $ApiExternal) } } catch {}
        if ($urls.Count -eq 1) { $urls += $ApiInternal }

        $res = $null; $usedUrl = ''
        foreach ($u in $urls) {
            Step ("Sending to " + $u + ' ...')
            $res = Send-Json $u $json; $usedUrl = $u
            if ($res.Reached) { break }
        }
        Say ''
        $obj = $null; try { $obj = $res.Body | ConvertFrom-Json } catch {}
        if ($res.Code -eq 200 -or $res.Code -eq 201) {
            $sent = $true
            $sendMsg = if ($obj -and $obj.message) { [string]$obj.message } else { 'Sent' }
            Say ('  [OK] ' + $sendMsg + '  (HTTP ' + $res.Code + ', ' + $(if ($obj.action) { $obj.action } else { '-' }) + ')') 'Green'
            Say ('       ' + $usedUrl) 'DarkGray'
            if ($obj -and $obj.data -and $obj.data.anydesk_id) { Say ('       AnyDesk ID saved in JTKMS: ' + $obj.data.anydesk_id) 'DarkGray' }
        } else {
            $sendMsg = 'FAILED (HTTP ' + $res.Code + ')'
            Say ('  [FAILED] Could not send to JTKMS. HTTP ' + $res.Code) 'Red'
            $errTxt = [string]$res.Body; if ($errTxt.Length -gt 600) { $errTxt = $errTxt.Substring(0, 600) + '...' }
            Say ('  ' + $errTxt) 'DarkYellow'
            # failed log next to the script (or TEMP if no permission)
            $logDir = [string]$env:JT_DIR
            if (-not $logDir -or -not (Test-Path $logDir)) { $logDir = $env:TEMP }
            $logFile = Join-Path $logDir 'failed_log.txt'
            $log = @('', ('=' * 60), 'FAILED ASSET UPLOAD (v' + $ScriptVersion + ')', ('=' * 60),
                ('DATE        : ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')), ('DEVICE_NAME : ' + $env:COMPUTERNAME), ('BIOS_NUMBER : ' + $serial),
                ('USER        : ' + $env:USERNAME), ('ANYDESK ID  : ' + $adId), ('IP_ADDRESS  : ' + $ipAddr), ('URL         : ' + $usedUrl), ('HTTP CODE   : ' + $res.Code),
                ('-' * 60), 'JSON DATA:', $json, ('-' * 60), 'RESPONSE / ERROR:', [string]$res.Body, ('=' * 60))
            try { Add-Content -Path $logFile -Value $log -Encoding UTF8 -ErrorAction Stop } catch { $logFile = Join-Path $env:TEMP 'failed_log.txt'; Add-Content -Path $logFile -Value $log -Encoding UTF8 }
            Say ('  Log saved: ' + $logFile) 'Gray'
        }
    }
}
try { Add-Content -Path $outFile -Value @('', 'JTKMS upload: ' + $sendMsg) -Encoding UTF8 } catch {}

if ($ShowPopup) {
    try {
        Add-Type -AssemblyName System.Windows.Forms
        $top3 = ($Tips | Sort-Object P | Select-Object -First 3 | ForEach-Object { '- ' + $_.T }) -join "`r`n`r`n"
        $msg = "YOUR LAPTOP SCORE:  $overall / 100   ($grade)`r`n`r`n" +
               "Hardware: $($hw.Got)/$($hw.Max)     Performance: $(if ($benchOK) { "$($pf.Got)/$($pf.Max)" } else { 'skipped' })     Health: $($he.Got)/$($he.Max)`r`n`r`n" +
               "TOP THINGS TO FIX:`r`n`r`n$top3`r`n`r`nAnyDesk ID: $(if ($adId) { $adIdText } else { $adStatus })`r`n" +
               "Full report saved on your Desktop.`r`nJTKMS upload: $sendMsg"
        $icon = if ($overall -ge 70) { 'Information' } elseif ($overall -ge 55) { 'Warning' } else { 'Error' }
        [void][System.Windows.Forms.MessageBox]::Show($msg, "Laptop Health Check - $($env:COMPUTERNAME)", 'OK', $icon)
    } catch {}
}