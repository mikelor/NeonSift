<#
.SYNOPSIS
    Lets an Android phone reach the NeonSift engine running on this machine, over wireless
    debugging or a USB cable, without exposing the engine to the network.

.DESCRIPTION
    The engine listens on loopback only (http://localhost:5310). This script attaches the
    phone to adb and sets up `adb reverse`, which makes the PHONE's own localhost:5310 arrive
    at THIS machine's localhost:5310. The app on the phone can then use the same
    http://localhost:5310 address as the Windows app.

    Nothing is published on the LAN or the internet, no firewall rule is needed, and the
    engine's loopback-only default stays untouched. It starts nothing: run the engine (or the
    Aspire AppHost) yourself.

    Since sprint 11 the NeonSift app on the phone does not use the forwarded port: it pairs
    with the computer over the network, as an installed app does (README, "The Android
    app"). What this script is still for is attaching the phone, so that
    `dotnet build src/NeonSift.Maui -f net11.0-android -t:Run` has somewhere to put the app.

.PARAMETER Mode
    status - show attached phones, forwarded ports and whether the engine is answering.
    wifi   - attach the phone over wireless debugging, then forward the ports.
    usb    - forward the ports to a phone attached by cable.
    stop   - remove the forwarded ports. Leaves the phone attached.

.PARAMETER DeviceAddress
    wifi mode. The phone's address as Settings > Developer options > Wireless debugging shows
    it, for example 192.168.4.37:37429. Leave it out and `wifi` reuses the last address that
    worked, then tries mDNS discovery.

    With -PairingCode this is instead the PAIRING address from the "Pair device with pairing
    code" dialog, which uses a different port from the connect one.

.PARAMETER PairingCode
    wifi mode, first time only. The six-digit code from that dialog. The phone remembers the
    pairing, so it is not needed again.

.PARAMETER Port
    Extra local ports to forward besides the engine's, for example the Aspire dashboard's
    OTLP port so the phone's telemetry reaches the dashboard.

.EXAMPLE
    ./scripts/dev-phone.ps1 wifi -DeviceAddress 192.168.4.37:41235 -PairingCode 123456   # first time
    ./scripts/dev-phone.ps1 wifi -DeviceAddress 192.168.4.37:37429                       # connect
    ./scripts/dev-phone.ps1 wifi                                                         # reconnect
    ./scripts/dev-phone.ps1 usb
    ./scripts/dev-phone.ps1 wifi -Port 19136
    ./scripts/dev-phone.ps1 status
    ./scripts/dev-phone.ps1 stop
#>
param(
    [Parameter(Position = 0)]
    [ValidateSet('status', 'wifi', 'usb', 'stop')]
    [string]$Mode = 'status',

    [string]$DeviceAddress,

    [string]$PairingCode,

    [int[]]$Port = @()
)

$ErrorActionPreference = 'Stop'

$RepoRoot   = Resolve-Path (Join-Path $PSScriptRoot '..')
$EnginePort = 5310
$Ports      = @($EnginePort) + $Port | Select-Object -Unique

# Remembers the last wireless address that worked, so reconnecting is `wifi` with no
# arguments. Git-ignored: it describes one machine's pairing.
$WirelessStatePath = Join-Path $RepoRoot '.dev-phone-wireless.local'

$AddressPattern = '^\d{1,3}(\.\d{1,3}){3}:\d+$'

function Write-Section($text) { Write-Host "`n== $text ==" -ForegroundColor Cyan }
function Write-Ok($text)      { Write-Host "  [ok] $text" -ForegroundColor Green }
function Write-Warn2($text)   { Write-Host "  [!]  $text" -ForegroundColor Yellow }
function Write-Info($text)    { Write-Host "  $text" }

function Test-Adb {
    if (Get-Command adb -ErrorAction SilentlyContinue) { return $true }
    Write-Warn2 "adb not found on PATH. It ships with the Android SDK platform-tools."
    return $false
}

function Test-EngineHealthy {
    try {
        # 127.0.0.1, not localhost: resolving localhost can cost about 2 s when nothing
        # listens on ::1.
        $resp = Invoke-WebRequest -Uri "http://127.0.0.1:${EnginePort}/health" -TimeoutSec 5 -UseBasicParsing
        return $resp.StatusCode -eq 200
    } catch { return $false }
}

function Get-DeviceLines {
    # Physical devices only. An emulator reaches this machine at 10.0.2.2 and does not need
    # any of this.
    $lines = adb devices -l 2>$null | Select-Object -Skip 1 | Where-Object { $_ -match '\S' }
    return @($lines | Where-Object { $_ -match '^\S+\s+device\b' -and $_ -notmatch '^emulator-' })
}

function Get-UnauthorizedSerials {
    # Attached, but the phone has not accepted this machine's debugging key yet.
    $lines = adb devices 2>$null | Select-Object -Skip 1 | Where-Object { $_ -match '^\S+\s+unauthorized\b' }
    return @($lines | ForEach-Object { ($_ -split '\s+')[0] })
}

function Write-UnauthorizedHelp([string[]]$serials) {
    foreach ($serial in $serials) {
        Write-Warn2 "$serial is attached but has not authorised this computer."
    }
    Write-Info "  Unlock the phone and accept the 'Allow USB debugging?' prompt (tick 'Always"
    Write-Info "  allow from this computer'), then re-run. If no prompt appears, toggle"
    Write-Info "  debugging off and on in Developer options, or pair with a code instead."
}

function Get-DeviceSerials {
    return @(Get-DeviceLines | ForEach-Object { ($_ -split '\s+')[0] } | Where-Object { $_ })
}

function Test-IsWirelessSerial([string]$serial) {
    # A wireless phone appears under one of two serial shapes:
    #   192.168.4.28:39011                         an explicit `adb connect`
    #   adb-XXXX-yyyy._adb-tls-connect._tcp        adb's own mDNS auto-connect, which happens
    #                                              while the Wireless debugging screen is open
    return $serial -match $AddressPattern -or $serial -match '_adb-tls-connect\._tcp$'
}

function Get-WirelessSerials {
    return @(Get-DeviceSerials | Where-Object { Test-IsWirelessSerial $_ })
}

function Find-DeviceViaMdns {
    # Best effort. Android advertises _adb-tls-connect._tcp only while the Wireless debugging
    # screen is open on the phone.
    #
    # The older _adb._tcp service ("adb tcpip 5555") is deliberately NOT connected to
    # automatically: anything on the network can advertise it - a TV, a tablet, a set-top
    # box - and this script would then forward the engine's port to it. Find-LegacyAdbServices
    # only reports those so they can be passed with -DeviceAddress on purpose.
    try {
        $lines = adb mdns services 2>$null | Where-Object { $_ -match '_adb-tls-connect\._tcp' }
        foreach ($line in $lines) {
            if ($line -match '(\d{1,3}(?:\.\d{1,3}){3}:\d+)') { return $Matches[1] }
        }
    } catch { }
    return $null
}

function Find-LegacyAdbServices {
    try {
        $lines = adb mdns services 2>$null | Where-Object { $_ -match '\s_adb\._tcp\s' }
        return @($lines | ForEach-Object { if ($_ -match '(\d{1,3}(?:\.\d{1,3}){3}:\d+)') { $Matches[1] } })
    } catch { return @() }
}

function Read-RememberedAddress {
    if (-not (Test-Path $WirelessStatePath)) { return $null }
    try {
        $value = (Get-Content $WirelessStatePath -Raw -ErrorAction Stop).Trim()
        if ($value -match $AddressPattern) { return $value }
    } catch { }
    return $null
}

function Save-RememberedAddress([string]$address) {
    try { [System.IO.File]::WriteAllText($WirelessStatePath, $address, [System.Text.UTF8Encoding]::new($false)) } catch { }
}

function Connect-WirelessDevice {
    # Returns the connected serial, or $null. The connect address is not stable: Android
    # hands out a new port on reboot and often when Wireless debugging is toggled, so a
    # remembered address is a first guess and never a guarantee.
    if ($PairingCode) {
        if (-not $DeviceAddress) {
            Write-Warn2 "-PairingCode needs -DeviceAddress as well."
            Write-Info  "  Use the address from 'Pair device with pairing code'. It is a DIFFERENT"
            Write-Info  "  port from the one on the Wireless debugging screen itself."
            return $null
        }
        Write-Info "Pairing with $DeviceAddress ..."
        $pair = adb pair $DeviceAddress $PairingCode 2>&1 | Out-String
        if ($pair -match 'Successfully paired') { Write-Ok "Paired with $DeviceAddress." }
        else {
            Write-Warn2 "Pairing failed: $($pair.Trim())"
            Write-Info  "  The pairing dialog times out and issues a new code. Reopen it and retry."
            return $null
        }
        # The pairing port is not the connect port, so never carry it forward as one.
        $script:DeviceAddress = $null
        $DeviceAddress = $null
        # After pairing, adb usually auto-connects through mDNS within a moment.
        Start-Sleep -Seconds 2
    }

    $existing = Get-WirelessSerials
    if ($existing.Count -gt 0 -and -not $DeviceAddress) {
        Write-Ok "Already connected wirelessly: $($existing -join ', ')."
        # Remember an address only if it is not on port 5555. That port is the older
        # 'adb tcpip' mode, which TVs and set-top boxes use; remembering one would make a
        # later bare `wifi` reconnect to the wrong device. Pass -DeviceAddress to use one.
        $addressed = @($existing | Where-Object { $_ -match $AddressPattern -and $_ -notmatch ':5555$' })
        if ($addressed.Count -gt 0) { Save-RememberedAddress $addressed[0] }
        return $existing[0]
    }

    $candidates = @()
    if ($DeviceAddress) { $candidates += $DeviceAddress }
    else {
        $remembered = Read-RememberedAddress
        if ($remembered) { $candidates += $remembered }
        $found = Find-DeviceViaMdns
        if ($found -and $found -notin $candidates) { $candidates += $found }
    }

    # "Refused" and "no answer" need opposite fixes, so they are tracked separately.
    $refused = $false
    foreach ($address in $candidates) {
        Write-Info "Connecting to $address ..."
        $result = adb connect $address 2>&1 | Out-String
        # adb connect exits 0 even when it failed, so match the text, not the exit code.
        if ($result -match 'connected to' -and $result -notmatch 'failed|refused|unable') {
            Start-Sleep -Milliseconds 400
            if ($address -in (Get-WirelessSerials)) {
                Write-Ok "Connected to $address."
                Save-RememberedAddress $address
                return $address
            }
            if ($address -in (Get-UnauthorizedSerials)) {
                Write-UnauthorizedHelp @($address)
                return $null
            }
            Write-Warn2 "adb reported a connection to $address but it is not listed as a device."
        } elseif ($result -match 'failed to authenticate') {
            Write-UnauthorizedHelp @($address)
            return $null
        } else {
            if ($result -match 'refused|10061') { $refused = $true }
            Write-Warn2 "Could not connect to ${address}: $($result.Trim())"
        }
    }

    Write-Warn2 "No wireless device connected."
    $legacy = Find-LegacyAdbServices
    if ($legacy.Count -gt 0) {
        Write-Info "  Seen on the network in the older 'adb tcpip' mode (not connected to"
        Write-Info "  automatically, since it may be a TV or another device): $($legacy -join ', ')"
    }
    if ($refused) {
        Write-Info "  The phone answered but is not listening on that port. On the phone, open"
        Write-Info "  Settings > Developer options > Wireless debugging, toggle it OFF and ON,"
        Write-Info "  then read 'IP address & Port' again (it usually changes) and pass it:"
        Write-Info "    .\scripts\dev-phone.ps1 wifi -DeviceAddress 192.168.x.x:NNNNN"
    } else {
        Write-Info "  On the phone: Settings > Developer options > Wireless debugging. The phone"
        Write-Info "  and this machine must be on the same network."
        Write-Info "  Pass the 'IP address & Port' shown there:"
        Write-Info "    .\scripts\dev-phone.ps1 wifi -DeviceAddress 192.168.x.x:NNNNN"
        Write-Info "  First time on this machine, pair first. The pairing dialog shows a"
        Write-Info "  different port from the screen behind it:"
        Write-Info "    .\scripts\dev-phone.ps1 wifi -DeviceAddress 192.168.x.x:PPPPP -PairingCode 123456"
    }
    return $null
}

function Test-ForwardUp([string]$serial, [int]$port) {
    # `adb reverse --list` prints one line per mapping, e.g. "UsbFfs tcp:5310 tcp:5310".
    try {
        $list = adb -s $serial reverse --list 2>$null
        return [bool]($list | Where-Object { $_ -match "tcp:$port\s+tcp:$port" })
    } catch { return $false }
}

function Set-Forwards {
    # Idempotent: adb replaces an existing mapping. Returns how many phones have every port
    # forwarded and verified.
    $serials = Get-DeviceSerials
    if ($serials.Count -eq 0) {
        Write-Warn2 "No Android phone attached, so there is nothing to forward to."
        return 0
    }

    $done = 0
    foreach ($serial in $serials) {
        $allUp = $true
        foreach ($p in $Ports) {
            adb -s $serial reverse "tcp:$p" "tcp:$p" 2>&1 | Out-Null
            # Verify, do not trust the exit code. A missing forward looks exactly like
            # "the engine is down" from the phone.
            if (Test-ForwardUp $serial $p) { Write-Ok "$serial - phone localhost:$p -> this machine." }
            else { Write-Warn2 "$serial - adb reported success for port $p but the mapping is not listed."; $allUp = $false }
        }
        if ($allUp) { $done++ }
    }
    return $done
}

function Remove-Forwards {
    foreach ($serial in (Get-DeviceSerials)) {
        foreach ($p in $Ports) {
            if (-not (Test-ForwardUp $serial $p)) { continue }
            adb -s $serial reverse --remove "tcp:$p" 2>&1 | Out-Null
            Write-Ok "$serial - removed forward for port $p."
        }
    }
}

function Show-Engine {
    if (Test-EngineHealthy) { Write-Ok "Engine is answering on http://localhost:$EnginePort/health." }
    else {
        Write-Warn2 "Nothing is answering http://localhost:$EnginePort/health."
        Write-Info  "  Start it with 'aspire run', or run src/NeonSift.Engine directly."
    }
}

function Show-Status {
    Write-Section "Engine"
    Show-Engine

    Write-Section "Android phones"
    $unauthorized = Get-UnauthorizedSerials
    if ($unauthorized.Count -gt 0) { Write-UnauthorizedHelp $unauthorized }
    $lines = Get-DeviceLines
    if ($lines.Count -eq 0) {
        Write-Warn2 "No phone attached."
        $remembered = Read-RememberedAddress
        if ($remembered) {
            Write-Info "  Last wireless address that worked: $remembered"
            Write-Info "  Reconnect with:  .\scripts\dev-phone.ps1 wifi"
        } else {
            Write-Info "  Attach one with:  .\scripts\dev-phone.ps1 wifi   (or usb)"
        }
        return
    }
    $wireless = Get-WirelessSerials
    foreach ($line in $lines) {
        $serial = ($line -split '\s+')[0]
        $model  = if ($line -match 'model:(\S+)') { $Matches[1] } else { 'unknown model' }
        $how    = if ($serial -in $wireless) { 'wireless' } else { 'usb' }
        Write-Ok "$serial ($model, $how)"
    }

    Write-Section "Forwarded ports (phone localhost -> this machine)"
    foreach ($serial in (Get-DeviceSerials)) {
        foreach ($p in $Ports) {
            if (Test-ForwardUp $serial $p) { Write-Ok "$serial - port $p is forwarded." }
            else { Write-Warn2 "$serial - port $p is NOT forwarded. Run: .\scripts\dev-phone.ps1 $(if ($serial -in $wireless) { 'wifi' } else { 'usb' })" }
        }
    }
}

if (-not (Test-Adb)) { return }

switch ($Mode) {
    { $_ -in @('wifi', 'usb') } {
        if ($Mode -eq 'wifi') {
            Write-Section "Attaching the phone over wireless debugging"
            if (-not (Connect-WirelessDevice)) {
                Write-Section "Done"
                Write-Warn2 "Stopping here: there is no phone to forward to."
                return
            }
        }

        Write-Section "Engine"
        Show-Engine

        Write-Section "Forwarding ports"
        $count = Set-Forwards

        Write-Section "Done"
        if ($count -gt 0) {
            Write-Info "The app on the phone can now use http://localhost:$EnginePort."
            Write-Info ""
            Write-Info "The forward lives in the phone's adb daemon. It survives app restarts and"
            Write-Info "redeploys, but NOT a phone reboot, 'adb kill-server', or pulling the cable."
            Write-Info "If the phone suddenly cannot reach the engine, re-run this first:"
            Write-Info "  .\scripts\dev-phone.ps1 $Mode"
        } elseif ($Mode -eq 'usb') {
            Write-Info "Attach the phone by cable with USB debugging on, then re-run."
        }
    }
    'stop' {
        Write-Section "Removing forwarded ports"
        Remove-Forwards
    }
    'status' { Show-Status }
}
