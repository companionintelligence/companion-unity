#!/usr/bin/env pwsh
<#
.SYNOPSIS
  Tests the Companion Scan panel on a Meta Quest 3 with Meta's agent tools (metavr, Meta XR Operator, Tapedeck).

.DESCRIPTION
  Every mode writes a results folder (log, summary.md, results.json, screenshots) under build/device-tests/, which git ignores.
  The app writes its input path to the device log as [xr-input] lines (CompanionRig adds XrInputDiagnostics on headsets);
  this script reads those lines to decide what happened.

  observe  Launch the app, then record the [xr-input] trace while a person presses buttons with the controllers and hands.
           Works with any build. Use it to see where a press is lost: no device, not tracked, ray not over the panel, no click.
  drive    Press the panel's buttons with no one wearing the headset, through Meta XR Operator. First the hand panel: the
           other hand's controller is held in front of the head (its grip pose), the panel must hover above it
           (Companion_Panel), and two squeezes of that grip must hide it and show it again; the eye buffers' render scale
           is checked too. Then Companion_Buttons gives each button's position and an aiming pose,
           openxr_set_controller_pose and openxr_set_controller_input move the -Hand controller and pull the trigger, and
           the [xr-input] click lines confirm the press. Needs a development build (it carries Meta XR Core SDK and the XR
           Operator layer) and -SetupDevice once per headset boot.
  record   Tapedeck: record the person's OpenXR input (head, controllers, hands) while they press buttons, into a .vrs file.
  replay   Tapedeck: replay a recording into a fresh launch and check the same clicks happen. record and replay need an APK
           with the Tapedeck layer (metavr tapedeck bundle-apk); it is re-signed, so it cannot install over a copy signed
           with Unity's debug key: uninstall that first (this deletes the app's data on the headset).

  Device changes are opt-in: -SetupDevice keeps the headset awake off the face and enables XR Operator's tools; -UndoSetup
  hands control back. -Apk installs (with -GrantPermissions, the runtime permissions are granted without prompts).

.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/quest/quest-ui-test.ps1 -Mode observe -Seconds 60
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File tools/quest/quest-ui-test.ps1 -Mode drive -Apk build/quest3-dev/companion-scan-quest3.apk -SetupDevice -Press Settings,Back
#>
param(
  [ValidateSet('observe', 'drive', 'record', 'replay')][string]$Mode = 'observe',
  [string]$Apk = '',
  [string]$Package = 'com.companionintelligence.scan.unity',
  [string]$Activity = 'com.unity3d.player.UnityPlayerGameActivity',
  [string]$Device = '',
  [string]$Out = '',
  [int]$Seconds = 60,
  [string[]]$Press = @('Settings', 'Back'),
  [ValidateSet('right', 'left')][string]$Hand = 'right',
  # drive: press each button by touching it with the controller's tip (Companion_Buttons' poke path) instead of the
  # ray and trigger; both with -Both.
  [switch]$Touch,
  [switch]$Both,
  # drive: a screenshot of each page the presses open (Main, Settings, ...), named after the button pressed.
  [switch]$PageShots,
  # XR Operator's name for the grip ("hand trigger") in openxr_set_controller_input; without it the app's tool toggles.
  [string]$GripComponent = 'Grip',
  [string]$Recording = '',
  [switch]$GrantPermissions,
  [switch]$SetupDevice,
  [switch]$UndoSetup,
  [switch]$NoLaunch
)

$ErrorActionPreference = 'Stop'
# `powershell -File … -Press Settings,Back` passes one string; split it here so both forms work.
$Press = @($Press | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
if (-not $Out) { $Out = Join-Path $repo ("build/device-tests/quest3-{0}-{1}" -f $Mode, (Get-Date -Format 'yyyyMMdd-HHmmss')) }
New-Item -ItemType Directory -Force $Out | Out-Null
$transcript = Join-Path $Out 'run.log'
$results = [ordered]@{ mode = $Mode; package = $Package; started = (Get-Date).ToString('o'); steps = @(); verdict = 'unknown' }

function Write-Step([string]$text) { $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $text; Write-Host $line; Add-Content $transcript $line }

# Call metavr's own script through node when npm installed it, so JSON arguments do not pass through a .cmd shim.
$script:metavrJs = $null
$metavrCommand = Get-Command metavr -ErrorAction SilentlyContinue
if (-not $metavrCommand) { Write-Host 'metavr is not installed (npm install -g @meta-quest/metavr, or see Meta''s install guide).'; exit 2 }
if ($metavrCommand.Source -match '\.(ps1|cmd)$') {
  $candidate = Join-Path (Split-Path $metavrCommand.Source) 'node_modules/@meta-quest/metavr/bin/metavr.js'
  if (Test-Path $candidate) { $script:metavrJs = $candidate }
}

# A plain function: every argument, "-n" style flags included, reaches metavr as given.
function Invoke-Metavr {
  $all = @()
  if ($script:Device) { $all += @('--device', $script:Device) }
  $all += $args
  # Windows PowerShell stops a script when a program writes to a redirected error stream, unless it is told to continue.
  $ErrorActionPreference = 'Continue'
  if ($script:metavrJs) { $output = & node $script:metavrJs @all 2>&1 | ForEach-Object { "$_" } | Out-String }
  else { $output = & metavr @all 2>&1 | ForEach-Object { "$_" } | Out-String }
  $code = $LASTEXITCODE
  Add-Content $transcript ("> metavr {0}`n{1}" -f ($args -join ' '), $output.TrimEnd())
  return [pscustomobject]@{ Exit = $code; Text = $output }
}

# An XR Operator tool's answer: the JSON the tool returned, unwrapped from the MCP content list if metavr kept it.
function ConvertFrom-ToolResult([string]$text) {
  $start = $text.IndexOf('{'); $end = $text.LastIndexOf('}')
  if ($start -lt 0 -or $end -le $start) { return $null }
  $value = $text.Substring($start, $end - $start + 1) | ConvertFrom-Json -ErrorAction SilentlyContinue
  if ($value -and $value.content) { $inner = ($value.content | Where-Object { $_.type -eq 'text' } | Select-Object -First 1).text; if ($inner) { return ConvertFrom-ToolResult $inner } }
  if ($value -and $value.result -is [string]) { return ConvertFrom-ToolResult $value.result }
  return $value
}

function Add-Result([string]$name, [bool]$passed, [string]$detail) {
  $script:results.steps += [ordered]@{ name = $name; passed = $passed; detail = $detail }
  Write-Step ("{0} {1}: {2}" -f ($(if ($passed) { 'PASS' } else { 'FAIL' })), $name, $detail)
}

# metavr's configured adb when it has one.
$script:adb = $null
function Get-Adb {
  if (-not $script:adb) {
    $configured = ((Invoke-Metavr config get adb-path).Text -split "`r?`n" | Where-Object { $_ -match 'adb' -and (Test-Path ($_.Trim().Trim('"'))) } | Select-Object -First 1)
    $script:adb = if ($configured) { $configured.Trim().Trim('"') } else { 'adb' }
  }
  return $script:adb
}

# Horizon OS logs so much that the app's lines leave the device's log buffer within seconds, so the Unity log is
# streamed to a file for the whole run (adb logcat).
$script:logStream = $null
$script:unityLog = Join-Path $Out 'unity.log'
function Start-UnityLogStream {
  $streamArgs = @()
  if ($script:Device) { $streamArgs += @('-s', $script:Device) }
  $streamArgs += @('logcat', '-v', 'time', '-s', 'Unity:V')
  $script:logStream = Start-Process -FilePath (Get-Adb) -ArgumentList $streamArgs -RedirectStandardOutput $script:unityLog -NoNewWindow -PassThru
}
function Stop-UnityLogStream { if ($script:logStream -and -not $script:logStream.HasExited) { Stop-Process -Id $script:logStream.Id -ErrorAction SilentlyContinue } }

function Get-UnityLog {
  if (-not (Test-Path $script:unityLog)) { return @() }
  # Copy first: the stream keeps the file open for writing.
  $copy = "$($script:unityLog).read"
  Copy-Item $script:unityLog $copy -Force
  Get-Content $copy
}

function Get-XrInputLines { Get-UnityLog | Where-Object { $_ -match '\[xr-input\]' } }

# What the display shows, straight to this PC. Never `metavr capture screenshot`: that saves the picture in the headset's
# gallery, which Horizon OS uploads to the signed-in Meta account while its photo and video sync is on. The output is
# read as bytes, since PowerShell's own redirection turns a program's output into text, which breaks a PNG.
function Save-Screenshot([string]$name) {
  $file = Join-Path (Convert-Path -LiteralPath $Out) ("{0}.png" -f $name)
  $start = New-Object System.Diagnostics.ProcessStartInfo
  $start.FileName = Get-Adb
  $start.Arguments = $(if ($script:Device) { "-s $($script:Device) " }) + 'exec-out screencap -p'
  $start.UseShellExecute = $false
  $start.RedirectStandardOutput = $true
  $capture = [System.Diagnostics.Process]::Start($start)
  $answer = New-Object System.IO.MemoryStream
  $capture.StandardOutput.BaseStream.CopyTo($answer)
  $capture.WaitForExit()
  $bytes = $answer.ToArray()
  if ($bytes.Length -gt 8 -and [BitConverter]::ToString($bytes, 0, 8) -eq '89-50-4E-47-0D-0A-1A-0A') {
    [System.IO.File]::WriteAllBytes($file, $bytes)
    Write-Step "screenshot $file"
  }
  else { Write-Step "screenshot failed: $([System.Text.Encoding]::UTF8.GetString($bytes).Trim())" }
}

# ── Device ──────────────────────────────────────────────────────────────────────────────────────────────────────────
$listing = (Invoke-Metavr device list --format json).Text
$devices = @($listing | ConvertFrom-Json -ErrorAction SilentlyContinue)
if ($devices.Count -eq 0) { Write-Step 'No headset connected. Plug the Quest 3 in by USB with developer mode on, and allow USB debugging in the headset.'; exit 2 }
if (-not $Device) {
  if ($devices.Count -gt 1) { Write-Step 'More than one device: pass -Device <serial>.'; exit 2 }
  $first = $devices[0]
  $script:Device = @($first.serial, $first.id, $first.device, $first.name) | Where-Object { $_ } | Select-Object -First 1
}
[void](Invoke-Metavr device info --format json)
$results.device = $Device
Write-Step "device $Device"
foreach ($q in @('battery', 'controllers')) { [void](Invoke-Metavr device $q --format json) }

if ($UndoSetup) {
  [void](Invoke-Metavr shell am broadcast -a com.oculus.vrpowermanager.automation_disable)
  [void](Invoke-Metavr shell setprop debug.oculus.experimentalEnabled 0)
  [void](Invoke-Metavr shell setprop debug.meta_xr_operator.request_capture_permission 0)
  Write-Step 'Device setup undone: the proximity sensor is back in control, XR Operator experimental features off.'
  exit 0
}
if ($SetupDevice) {
  # Meta's "Using Meta XR Operator with Meta Quest" setup, without its capture-consent property: that shows a
  # screen-share dialog at app start, which takes focus (and blocks launches) until someone wearing the headset
  # answers it. Screenshots come from adb instead (Save-Screenshot). None of this survives a reboot.
  [void](Invoke-Metavr shell am broadcast -a com.oculus.vrpowermanager.prox_close)
  [void](Invoke-Metavr shell setprop debug.oculus.experimentalEnabled 1)
  [void](Invoke-Metavr shell setprop debug.meta_xr_operator.request_capture_permission 0)
  Write-Step 'Device setup: awake off the face (prox_close), XR Operator experimental features on. Undo with -UndoSetup.'
}

# ── Install and launch ──────────────────────────────────────────────────────────────────────────────────────────────
if ($Apk) {
  $installArgs = @('app', 'install', '--replace')
  if ($GrantPermissions) { $installArgs += '--grant-permissions' }
  $installArgs += (Resolve-Path $Apk).Path
  $r = Invoke-Metavr @installArgs
  Add-Result 'install' ($r.Exit -eq 0) ($r.Text.Trim() -split "`n" | Select-Object -Last 1)
  if ($r.Exit -ne 0) { exit 1 }
}
$app = (Invoke-Metavr app info $Package --format json).Text | ConvertFrom-Json -ErrorAction SilentlyContinue
if (-not $app) { Write-Step "$Package is not installed; pass -Apk."; exit 2 }

function Start-App {
  [void](Invoke-Metavr shell logcat -c)
  if (-not $script:logStream) { Start-UnityLogStream }
  $r = Invoke-Metavr app launch $Package --cold-start --wait-for-idle --wait-timeout 30 --verify
  $blocked = (Invoke-Metavr log -n 400).Text -split "`r?`n" | Where-Object { $_ -match 'Launch is blocked because' } | Select-Object -Last 1
  if ($blocked) { Write-Step ("Horizon OS held the launch: " + ($blocked -replace '^.*Launch is blocked because:\s*', '') + " Someone wearing the headset has to answer that dialog (or the Guardian prompt).") }
  Add-Result 'launch' ($r.Exit -eq 0 -and -not $blocked) ($(if ($r.Exit -eq 0 -and -not $blocked) { 'focused, no crash in the first seconds' } elseif ($blocked) { 'held behind an OS dialog' } else { $r.Text.Trim() }))
  # The rig checks its UI wiring 3 s after start.
  $deadline = (Get-Date).AddSeconds(20)
  do { Start-Sleep -Seconds 2; $lines = Get-XrInputLines } until (($lines -match 'wiring checked') -or (Get-Date) -gt $deadline)
  $warn = $lines | Where-Object { $_ -match 'wiring:' }
  Add-Result 'ui-wiring' (($lines -match 'wiring checked').Count -gt 0 -and $warn.Count -eq 0) ($(if ($warn) { ($warn -join ' / ') } elseif ($lines -match 'wiring checked') { 'one EventSystem, XR UI module, both rays registered' } else { 'no [xr-input] lines: is this a build with XrInputDiagnostics?' }))
}

if ($Mode -in @('observe', 'drive') -and -not $NoLaunch) { Start-App }
elseif (-not $script:logStream) { Start-UnityLogStream }

# ── Modes ───────────────────────────────────────────────────────────────────────────────────────────────────────────
switch ($Mode) {
  'observe' {
    Save-Screenshot 'start'
    Write-Step "Now put the headset on and press panel buttons with each controller, then with each hand (pinch), for $Seconds s."
    Start-Sleep -Seconds $Seconds
    Save-Screenshot 'end'
    $lines = Get-XrInputLines
    $lines | Set-Content (Join-Path $Out 'xr-input.log')
    $clicks = @($lines | Where-Object { $_ -match '\] click ' })
    $panelMoves = @($lines | Where-Object { $_ -match '\] panel (shown|hidden)' })
    if ($panelMoves) { Write-Step ("hand panel: " + (($panelMoves | ForEach-Object { ($_ -split '\] panel ')[1] }) -join ' / ')) }
    $devicesSeen = @($lines | Where-Object { $_ -match 'device (added|present|removed|disconnected|reconnected)' })
    $follows = @($lines | Where-Object { $_ -match 'hand follows' })
    $over = @($lines | Where-Object { $_ -match 'over (?!-)' })
    $focus = @($lines | Where-Object { $_ -match 'focus (lost|gained)' })
    Add-Result 'xr-devices' ($devicesSeen.Count -gt 0) ("{0} device events; last: {1}" -f $devicesSeen.Count, ($devicesSeen | Select-Object -Last 1))
    Add-Result 'hand-tracked' ($follows.Count -gt 0 -and -not ($follows[-1] -match 'none tracked')) ($(if ($follows) { $follows[-1] } else { 'no hand ever followed a tracked device' }))
    Add-Result 'ray-over-panel' ($over.Count -gt 0) ("{0} state lines with the ray over a UI element" -f $over.Count)
    Add-Result 'clicks' ($clicks.Count -gt 0) ("{0} clicks: {1}" -f $clicks.Count, (($clicks | ForEach-Object { ($_ -split '\] click ')[1] }) -join '; '))
    if ($focus) { Write-Step ("focus changes: " + ($focus -join ' / ')) }
  }

  'drive' {
    $detect = Invoke-Metavr xroperator detect
    $tools = $detect.Text
    $tools | Set-Content (Join-Path $Out 'xr-operator-tools.txt')
    $hasInput = $tools -match 'openxr_set_controller_input'
    $hasButtons = $tools -match 'Companion_Buttons'
    Add-Result 'xr-operator' ($detect.Exit -eq 0 -and $hasInput -and $hasButtons) ($(if ($detect.Exit -ne 0) { 'no XR Operator layer answered: use a development build and -SetupDevice' } elseif (-not $hasButtons) { 'Meta tools present, Companion_Buttons missing: is the app focused, and a development build?' } else { 'controller input and Companion tools available' }))
    if ($detect.Exit -ne 0 -or -not $hasInput) { break }

    function Get-Buttons { ConvertFrom-ToolResult (Invoke-Metavr xroperator call Companion_Buttons).Text }
    # One trigger pull: XR Operator holds the value for hold_duration, then releases it.
    function Invoke-TriggerPull {
      $json = @{ hand = $Hand; component = 'Trigger'; value = 1.0; auto_release = $true; hold_duration = 0.3 } | ConvertTo-Json -Compress
      Invoke-Metavr xroperator call openxr_set_controller_input --args $json
    }
    # The hand panel's state (Companion_Panel); with -toggle, do what that hand's grip does.
    function Get-Panel([string]$toggle = '') {
      $panelArgs = if ($toggle) { @{ toggle = $toggle } | ConvertTo-Json -Compress } else { '{}' }
      ConvertFrom-ToolResult (Invoke-Metavr xroperator call Companion_Panel --args $panelArgs).Text
    }
    # One squeeze of a grip: through XR Operator's controller input when it takes the component, else the app's own tool.
    $script:gripByInput = $tools -match [regex]::Escape($GripComponent)
    function Invoke-GripSqueeze([string]$squeezeHand) {
      if ($script:gripByInput) {
        $json = @{ hand = $squeezeHand; component = $GripComponent; value = 1.0; auto_release = $true; hold_duration = 0.3 } | ConvertTo-Json -Compress
        $r = Invoke-Metavr xroperator call openxr_set_controller_input --args $json
        if ($r.Exit -eq 0 -and $r.Text -notmatch '"isError":\s*true') { return "XR Operator $GripComponent input" }
        $script:gripByInput = $false
      }
      [void](Get-Panel $squeezeHand)
      return 'Companion_Panel toggle'
    }

    # The hand panel: hold the other hand's controller at chest height in front of the head (its grip pose), so the
    # panel hovers above it; then squeeze that grip twice (hide, show) and read the panel's state after each.
    $panelHand = if ($Hand -eq 'right') { 'left' } else { 'right' }
    $first = Get-Buttons
    if ($first -and $first.head) {
      $side = if ($panelHand -eq 'left') { -0.15 } else { 0.15 }
      # OpenXR space: -Z is forward.
      $gripAt = @(($first.head[0] + $side), ($first.head[1] - 0.45), ($first.head[2] - 0.40))
      $pose = @{ hand = $panelHand; pose_type = 'grip'; base_space = 'stage'; position = $gripAt; orientation = @(0, 0, 0, 1) } | ConvertTo-Json -Compress
      [void](Invoke-Metavr xroperator call openxr_set_controller_pose --args $pose)
      Start-Sleep -Milliseconds 900
    }
    $panel = Get-Panel
    if ($panel -and ($panel.state -ne 'on_hand' -or $panel.hand -ne $panelHand)) { [void](Invoke-GripSqueeze $panelHand); Start-Sleep -Milliseconds 700; $panel = Get-Panel }
    if ($panel) {
      Add-Result 'panel-on-hand' ($panel.state -eq 'on_hand' -and $panel.hand -eq $panelHand) ("state {0} on the {1} hand" -f $panel.state, $panel.hand)
      $scale = if ($panel.render -match 'display scale ([0-9.]+)') { [double]$Matches[1] } else { 0 }
      Add-Result 'render-scale' ($scale -ge 1.2) $panel.render
      $how = Invoke-GripSqueeze $panelHand; Start-Sleep -Milliseconds 700; $hidden = Get-Panel
      $how2 = Invoke-GripSqueeze $panelHand; Start-Sleep -Milliseconds 700; $shown = Get-Panel
      Add-Result 'grip-toggle' ((-not $hidden.shown) -and $shown.shown -and $shown.state -eq 'on_hand') ("by {0}: hidden={1}, then shown={2} ({3})" -f $how, (-not $hidden.shown), $shown.shown, $shown.state)
      Save-Screenshot 'panel-on-hand'
    }
    else {
      Add-Result 'panel-on-hand' $false 'Companion_Panel did not answer: a build without the hand panel?'
    }

    Save-Screenshot 'before'
    # One aim pose for the -Hand controller, in the app's tracking space (OpenXR's stage space for the rig's floor origin).
    function Set-AimPose($pose) {
      $json = @{ hand = $Hand; pose_type = 'aim'; base_space = 'stage'; position = $pose.position; orientation = $pose.orientation } | ConvertTo-Json -Compress
      $r = Invoke-Metavr xroperator call openxr_set_controller_pose --args $json
      return ($r.Exit -eq 0 -and $r.Text -notmatch '"isError":\s*true')
    }
    # A touch: the controller's tip from 5 cm in front of the button's face to 1 cm through it in small steps, then back
    # out, as a fingertip would (XR Interaction Toolkit's poke needs the tip to move into the face).
    function Invoke-Touch($path) {
      $from = $path.from.position; $to = $path.to.position; $steps = 6
      $positions = @(0..$steps | ForEach-Object { $t = $_ / $steps; ,@(0, 1, 2 | ForEach-Object { $from[$_] + ($to[$_] - $from[$_]) * $t }) })
      foreach ($p in @($positions) + @($positions[($steps - 1)..0])) {
        if (-not (Set-AimPose @{ position = $p; orientation = $path.from.orientation })) { return $false }
        Start-Sleep -Milliseconds 120
      }
      return $true
    }
    $ways = if ($Both) { @('ray', 'touch') } elseif ($Touch) { @('touch') } else { @('ray') }
    foreach ($label in $Press) {
      foreach ($way in $ways) {
        $buttons = Get-Buttons
        $target = @($buttons.buttons | Where-Object { $_.label -eq $label -or $_.path -like "*/$label" }) | Select-Object -First 1
        if (-not $target) { Add-Result "$way $label" $false 'not on the panel now'; continue }
        $before = @(Get-XrInputLines | Where-Object { $_ -match '\] click ' }).Count
        if ($way -eq 'touch') {
          $path = if ($Hand -eq 'right') { $target.pokeRight } else { $target.pokeLeft }
          if (-not $path) { Add-Result "touch $label" $false 'Companion_Buttons gave no poke path: a build from before touch?'; continue }
          # Start well clear of the panel, then come in.
          [void](Set-AimPose $path.from); Start-Sleep -Milliseconds 500
          if (-not (Invoke-Touch $path)) { Add-Result "touch $label" $false 'setting the controller pose failed'; continue }
          Start-Sleep -Milliseconds 900
        }
        else {
          $aim = if ($Hand -eq 'right') { $target.aimRight } else { $target.aimLeft }
          # The rig's rays follow the aim pose (not the grip, XR Operator's default).
          if (-not (Set-AimPose $aim)) { Add-Result "ray $label" $false 'setting the controller pose failed'; continue }
          Start-Sleep -Milliseconds 600
          [void](Invoke-TriggerPull); Start-Sleep -Milliseconds 1200
        }
        $clicks = @(Get-XrInputLines | Where-Object { $_ -match '\] click ' })
        $new = $clicks | Select-Object -Skip $before
        $state = (Invoke-Metavr xroperator call Companion_InputState).Text.Trim()
        $expectBy = if ($way -eq 'touch') { 'Poke' } else { 'Hand' }
        $hit = @($new | Where-Object { $_ -match [regex]::Escape($target.path.Split('/')[-1]) -and $_ -match $expectBy })
        Add-Result "$way $label" ($hit.Count -gt 0) ($(if ($new) { $new -join ' / ' } else { "no click; $state" }))
        Save-Screenshot ("after-" + $way + "-" + $label)
        if ($PageShots) { Save-Screenshot ("page-after-" + $label) }
      }
    }
    # The hands: is each one's outline drawn, and what does its touch point follow?
    $hands = ConvertFrom-ToolResult (Invoke-Metavr xroperator call Companion_Hands).Text
    if ($hands) {
      $hands | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $Out 'hands.json')
      Write-Step ("hands: left {0}, right {1}; outline shader {2}" -f ($hands.left | ConvertTo-Json -Compress), ($hands.right | ConvertTo-Json -Compress), $hands.outlineShader)
    }
    # Hand the controllers back to the physical devices.
    [void](Invoke-Metavr xroperator call openxr_release_input_devices)
    Get-XrInputLines | Set-Content (Join-Path $Out 'xr-input.log')
  }

  'record' {
    $vrs = Join-Path $Out 'session.vrs'
    $r = Invoke-Metavr tapedeck record --package $Package --activity "$Package/$Activity" --input-only --duration-ms ($Seconds * 1000)
    Add-Result 'tapedeck-record' ($r.Exit -eq 0) ($r.Text.Trim() -split "`n" | Select-Object -Last 1)
    Write-Step "Recording for $Seconds s: press the panel's buttons now."
    Start-Sleep -Seconds ($Seconds + 2)
    $r = Invoke-Metavr tapedeck stop --pull $vrs --package $Package
    Add-Result 'tapedeck-pull' ((Test-Path $vrs)) $vrs
    Get-XrInputLines | Set-Content (Join-Path $Out 'xr-input-recorded.log')
  }

  'replay' {
    if (-not $Recording -or -not (Test-Path $Recording)) { Write-Step 'replay needs -Recording <file.vrs> from a record run.'; exit 2 }
    $expected = @()
    $recordedLog = Join-Path (Split-Path $Recording) 'xr-input-recorded.log'
    if (Test-Path $recordedLog) { $expected = @(Get-Content $recordedLog | Where-Object { $_ -match '\] click ' } | ForEach-Object { (($_ -split '\] click ')[1] -split ' by ')[0] }) }
    [void](Invoke-Metavr shell logcat -c)
    $r = Invoke-Metavr tapedeck replay --package $Package --activity "$Package/$Activity" --recording (Resolve-Path $Recording).Path
    Add-Result 'tapedeck-replay' ($r.Exit -eq 0) ($r.Text.Trim() -split "`n" | Select-Object -Last 1)
    Start-Sleep -Seconds $Seconds
    $clicks = @(Get-XrInputLines | Where-Object { $_ -match '\] click ' } | ForEach-Object { (($_ -split '\] click ')[1] -split ' by ')[0] })
    Add-Result 'replayed-clicks' ($expected.Count -gt 0 -and (@($expected | Where-Object { $clicks -notcontains $_ }).Count -eq 0)) ("expected [{0}], got [{1}]" -f ($expected -join '; '), ($clicks -join '; '))
    Get-XrInputLines | Set-Content (Join-Path $Out 'xr-input-replayed.log')
  }
}

# ── Report ──────────────────────────────────────────────────────────────────────────────────────────────────────────
Stop-UnityLogStream
$failed = @($results.steps | Where-Object { -not $_.passed })
$results.verdict = if ($results.steps.Count -eq 0) { 'nothing ran' } elseif ($failed.Count -eq 0) { 'pass' } else { 'fail' }
$results.finished = (Get-Date).ToString('o')
$results | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $Out 'results.json')
$md = @("# Quest 3 UI test: $Mode", '', "Device $Device, package $Package, $(Get-Date -Format 'yyyy-MM-dd HH:mm')", '', '| Step | Result | Detail |', '| --- | --- | --- |')
foreach ($s in $results.steps) { $md += ('| {0} | {1} | {2} |' -f $s.name, $(if ($s.passed) { 'pass' } else { 'FAIL' }), ($s.detail -replace '\|', '/')) }
$md += ''; $md += "Verdict: **$($results.verdict)**. The [xr-input] lines are in xr-input*.log; every metavr call and its output is in run.log."
$md | Set-Content (Join-Path $Out 'summary.md')
Write-Step "verdict $($results.verdict); results in $Out"
if ($results.verdict -eq 'fail') { exit 1 }
exit 0
