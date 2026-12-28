param(
    [switch]$LiveHandoff,
    [string]$Exe = ''
)

$ErrorActionPreference = 'Stop'

if (-not $Exe) {
    $Exe = Get-ChildItem -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist') -Filter '*.exe' |
        Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Exe -or -not (Test-Path -LiteralPath $Exe)) { throw 'Cannot find the built executable under dist.' }
$Exe = (Resolve-Path -LiteralPath $Exe).Path
$Root = Split-Path -Parent $PSScriptRoot
$Settings = Join-Path (Split-Path -Parent $Exe) 'data\settings.ini'
$TaskName = 'SlimeChiChiChi_AdminLaunch'
$Results = Join-Path $PSScriptRoot 'results'
New-Item -ItemType Directory -Force -Path $Results | Out-Null

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "FAIL: $Message" }
    Write-Output "OK $Message"
}

$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Exe))
$manager = $assembly.GetType('SlimeChiChiChi.AdminLaunchManager', $true)
$flags = [Reflection.BindingFlags]'Static,Public,NonPublic'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = New-Object Security.Principal.WindowsPrincipal($identity)
$isAdmin = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

Assert-True (-not $isAdmin) 'admin probe itself is running non-elevated'

$guardArgs = @($null)
$guardOk = $manager.GetMethod('EnsureRegistered', $flags).Invoke($null, $guardArgs)
Assert-True (-not $guardOk -and $guardArgs[0] -match '管理员') 'registration is refused without elevation'

$build = $manager.GetMethod('BuildTaskXml', [Reflection.BindingFlags]'Static,NonPublic')
$directory = Split-Path -Parent $Exe
$user = "$env:USERDOMAIN\$env:USERNAME"
$xml = [string]$build.Invoke($null, @([string]$Exe, [string]$directory, [string]$user))
Assert-True ($xml -match '<RunLevel>HighestAvailable</RunLevel>') 'remembered task requests HighestAvailable'
Assert-True ($xml -match '--elevated-launch') 'remembered task uses the elevated-launch argument'
Assert-True ($xml -match '<Triggers />') 'remembered task has no automatic trigger'
Assert-True ($xml.IndexOf([Security.SecurityElement]::Escape($Exe)) -ge 0) 'remembered task points at this executable'

# Prove the generated XML is accepted by Task Scheduler without registering the
# real HighestAvailable task (registration requires the user's UAC consent).
$schemaXml = $xml.Replace('<RunLevel>HighestAvailable</RunLevel>', '<RunLevel>LeastPrivilege</RunLevel>')
$schemaName = 'SlimeChiChiChi_SchemaProbe_' + $PID
$schemaPath = Join-Path $env:TEMP 'slime-admin-schema-probe.xml'
[IO.File]::WriteAllText($schemaPath, $schemaXml, [Text.Encoding]::Unicode)
try {
    & cmd.exe /c "schtasks /Create /TN $schemaName /XML `"$schemaPath`" /F >nul 2>&1"
    Assert-True ($LASTEXITCODE -eq 0) 'Task Scheduler accepts the generated task XML schema'
}
finally {
    & cmd.exe /c "schtasks /Delete /TN $schemaName /F >nul 2>&1"
    Remove-Item -LiteralPath $schemaPath -ErrorAction SilentlyContinue
}

if ($LiveHandoff) {
    # The handoff test uses a temporary LeastPrivilege task with the real task
    # name and a harmless marker command. It validates settings + Program.Main
    # handoff without needing UAC. The real task must not already exist.
    if (Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -eq '史莱姆吃吃吃' }) {
        throw 'Close the running app before -LiveHandoff.'
    }
    & cmd.exe /c "schtasks /Query /TN $TaskName >nul 2>&1"
    if ($LASTEXITCODE -eq 0) { throw 'A real remembered-admin task already exists; refusing to replace it.' }

    $hadSettings = Test-Path -LiteralPath $Settings
    $originalSettings = if ($hadSettings) { [IO.File]::ReadAllBytes($Settings) } else { $null }
    $marker = Join-Path $Results 'admin-handoff-marker.txt'
    $markerEscaped = [Security.SecurityElement]::Escape($marker)
    $userEscaped = [Security.SecurityElement]::Escape($user)
    $taskXml = @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>SlimeChiChiChi handoff probe</Description></RegistrationInfo>
  <Triggers />
  <Principals><Principal id="Author"><UserId>$userEscaped</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><AllowHardTerminate>true</AllowHardTerminate><StartWhenAvailable>false</StartWhenAvailable><RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable><IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden><RunOnlyIfIdle>false</RunOnlyIfIdle><WakeToRun>false</WakeToRun><ExecutionTimeLimit>PT1M</ExecutionTimeLimit><Priority>7</Priority></Settings>
  <Actions Context="Author"><Exec><Command>C:\Windows\System32\cmd.exe</Command><Arguments>/c echo task-ran &gt; "$markerEscaped"</Arguments></Exec></Actions>
</Task>
"@
    $handoffTaskPath = Join-Path $env:TEMP 'slime-admin-handoff-probe.xml'
    [IO.File]::WriteAllText($handoffTaskPath, $taskXml, [Text.Encoding]::Unicode)
    Remove-Item -LiteralPath $marker -ErrorAction SilentlyContinue
    $launched = $null
    try {
        New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Settings) | Out-Null
        [IO.File]::WriteAllText($Settings,
            "deep=1`r`nremember_admin=1`r`nadmin_launch_target=$Exe`r`n",
            (New-Object Text.UTF8Encoding($false)))
        & cmd.exe /c "schtasks /Create /TN $TaskName /XML `"$handoffTaskPath`" /F >nul 2>&1"
        Assert-True ($LASTEXITCODE -eq 0) 'live: temporary handoff task registered'

        $psi = New-Object Diagnostics.ProcessStartInfo
        $psi.FileName = $Exe
        $psi.WorkingDirectory = $directory
        $psi.UseShellExecute = $false
        $launched = [Diagnostics.Process]::Start($psi)
        $exited = $launched.WaitForExit(8000)
        Assert-True $exited 'live: remembered-admin launcher exits instead of opening a second standard window'
        Assert-True ($launched.ExitCode -eq 0) 'live: remembered-admin launcher returns success'
        for ($i = 0; $i -lt 20 -and -not (Test-Path -LiteralPath $marker); $i++) {
            Start-Sleep -Milliseconds 250
        }
        Assert-True (Test-Path -LiteralPath $marker) 'live: scheduled task actually ran'
        Assert-True ((Get-Content -LiteralPath $marker -Raw).Trim() -eq 'task-ran') 'live: scheduled task action completed'
    }
    finally {
        if ($launched -and -not $launched.HasExited) {
            try { $launched.Kill() } catch { }
        }
        & cmd.exe /c "schtasks /Delete /TN $TaskName /F >nul 2>&1"
        if ($hadSettings) { [IO.File]::WriteAllBytes($Settings, $originalSettings) }
        elseif (Test-Path -LiteralPath $Settings) { Remove-Item -LiteralPath $Settings -Force }
        Remove-Item -LiteralPath $handoffTaskPath,$marker -ErrorAction SilentlyContinue
    }
}

Write-Output 'ADMIN PROBE PASSED'
