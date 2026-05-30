param(
    [switch]$Fix,
    [switch]$Watch,
    [switch]$RestartCcSwitch,
    [switch]$RestartProxy,
    [switch]$StopConflictingProxy,
    [int[]]$Ports,
    [string]$CcSwitchHome = "$env:USERPROFILE\.cc-switch",
    [string]$CcSwitchExe = "$env:LOCALAPPDATA\Programs\CC Switch\cc-switch.exe",
    [int]$PollSeconds = 3
)

$ErrorActionPreference = "Continue"

function Write-Step {
    param([string]$Message)
    Write-Host ("[{0}] {1}" -f (Get-Date -Format "HH:mm:ss"), $Message)
}

function Test-Admin {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Restart-Elevated {
    if (-not $Fix -or (Test-Admin)) {
        return
    }

    $args = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"")
    if ($Fix) { $args += "-Fix" }
    if ($Watch) { $args += "-Watch" }
    if ($RestartCcSwitch) { $args += "-RestartCcSwitch" }
    if ($RestartProxy) { $args += "-RestartProxy" }
    if ($StopConflictingProxy) { $args += "-StopConflictingProxy" }
    if ($Ports -and $Ports.Count -gt 0) {
        $args += "-Ports"
        $args += ($Ports -join ",")
    }
    $args += "-CcSwitchHome"
    $args += "`"$CcSwitchHome`""
    $args += "-CcSwitchExe"
    $args += "`"$CcSwitchExe`""
    $args += "-PollSeconds"
    $args += "$PollSeconds"

    Write-Step "Admin permission is required for repair actions. Opening an elevated PowerShell window..."
    Start-Process -FilePath "powershell.exe" -Verb RunAs -ArgumentList ($args -join " ")
    exit
}

function Get-CcSwitchPorts {
    if ($Ports -and $Ports.Count -gt 0) {
        return @($Ports | Sort-Object -Unique)
    }

    $dbPath = Join-Path $CcSwitchHome "cc-switch.db"
    $found = @()
    if (Test-Path $dbPath) {
        $python = Get-Command python -ErrorAction SilentlyContinue
        if ($python) {
            $code = "import sqlite3,sys; con=sqlite3.connect(sys.argv[1]); print(','.join(str(x[0]) for x in con.execute('select distinct listen_port from proxy_config where proxy_enabled=1 or enabled=1')))"
            try {
                $raw = & $python.Source -c $code $dbPath 2>$null
                if ($LASTEXITCODE -eq 0 -and $raw) {
                    $found = $raw -split "," | Where-Object { $_ -match "^\d+$" } | ForEach-Object { [int]$_ }
                }
            } catch {
                $found = @()
            }
        }
    }

    if (-not $found -or $found.Count -eq 0) {
        $found = @(15721)
    }

    return @($found | Sort-Object -Unique)
}

function Get-ClashVergePorts {
    $ports = @()
    $base = Join-Path $env:APPDATA "io.github.clash-verge-rev.clash-verge-rev"
    $files = @(
        (Join-Path $base "clash-verge.yaml"),
        (Join-Path $base "clash-verge-check.yaml"),
        (Join-Path $base "config.yaml")
    )

    foreach ($file in $files) {
        if (-not (Test-Path $file)) {
            continue
        }
        try {
            foreach ($line in (Get-Content -Path $file -TotalCount 120 -ErrorAction Stop)) {
                if ($line -match "^\s*(mixed-port|socks-port|redir-port|tproxy-port|port):\s*(\d+)\s*$") {
                    $ports += [int]$Matches[2]
                } elseif ($line -match "^\s*listen:\s*:?\s*(\d+)\s*$") {
                    $ports += [int]$Matches[1]
                } elseif ($line -match "^\s*listen:\s*(?:0\.0\.0\.0|127\.0\.0\.1|\[::\])?:(\d+)\s*$") {
                    $ports += [int]$Matches[1]
                }
            }
        } catch {
            continue
        }
    }

    return @($ports | Where-Object { $_ -gt 0 -and $_ -lt 65536 } | Sort-Object -Unique)
}

function Get-TargetPorts {
    $targets = @()
    foreach ($port in (Get-CcSwitchPorts)) {
        $targets += [pscustomobject]@{
            Port = [int]$port
            Role = "ccswitch"
            ExpectedProcess = "(?i)^cc-switch$"
        }
    }
    foreach ($port in (Get-ClashVergePorts)) {
        $targets += [pscustomobject]@{
            Port = [int]$port
            Role = "proxy"
            ExpectedProcess = "(?i)(clash|verge|mihomo|sing-box|v2ray|xray|nekoray)"
        }
    }

    if (-not $targets -or $targets.Count -eq 0) {
        $targets += [pscustomobject]@{ Port = 15721; Role = "ccswitch"; ExpectedProcess = "(?i)^cc-switch$" }
    }

    return @($targets | Group-Object Port | ForEach-Object {
        $roles = ($_.Group | ForEach-Object { $_.Role } | Sort-Object -Unique) -join "+"
        $expected = ($_.Group | ForEach-Object { $_.ExpectedProcess } | Sort-Object -Unique) -join "|"
        [pscustomobject]@{
            Port = [int]$_.Name
            Role = $roles
            ExpectedProcess = $expected
        }
    } | Sort-Object Port)
}

function Get-ExcludedPortRanges {
    $ranges = @()
    $output = & netsh interface ipv4 show excludedportrange protocol=tcp 2>$null
    foreach ($line in $output) {
        if ($line -match "^\s*(\d+)\s+(\d+)") {
            $ranges += [pscustomobject]@{
                Start = [int]$Matches[1]
                End = [int]$Matches[2]
                Text = $line.Trim()
            }
        }
    }
    return $ranges
}

function Get-PortOwner {
    param([int]$Port)

    $connections = @()
    try {
        $connections = @(Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue)
    } catch {
        $connections = @()
    }

    if (-not $connections -or $connections.Count -eq 0) {
        $netstat = & netstat -ano -p tcp 2>$null
        foreach ($line in $netstat) {
            if ($line -match "^\s*TCP\s+(\S+):$Port\s+\S+\s+LISTENING\s+(\d+)\s*$") {
                $connections += [pscustomobject]@{
                    LocalAddress = $Matches[1]
                    LocalPort = $Port
                    OwningProcess = [int]$Matches[2]
                }
            }
        }
    }

    $owners = @()
    foreach ($connection in $connections) {
        $pidValue = [int]$connection.OwningProcess
        $proc = Get-Process -Id $pidValue -ErrorAction SilentlyContinue
        $owners += [pscustomobject]@{
            LocalAddress = $connection.LocalAddress
            LocalPort = $Port
            Pid = $pidValue
            ProcessName = if ($proc) { $proc.ProcessName } else { "unknown" }
            Path = if ($proc) { $proc.Path } else { "" }
        }
    }

    return $owners
}

function Test-PortCanBind {
    param(
        [string]$Address,
        [int]$Port
    )

    $listener = $null
    try {
        $ip = [System.Net.IPAddress]::Parse($Address)
        $listener = [System.Net.Sockets.TcpListener]::new($ip, $Port)
        $listener.Start()
        return [pscustomobject]@{ Ok = $true; ErrorCode = 0; Message = "bind ok" }
    } catch [System.Net.Sockets.SocketException] {
        return [pscustomobject]@{ Ok = $false; ErrorCode = $_.Exception.ErrorCode; Message = $_.Exception.Message }
    } catch {
        return [pscustomobject]@{ Ok = $false; ErrorCode = -1; Message = $_.Exception.Message }
    } finally {
        if ($listener) {
            $listener.Stop()
        }
    }
}

function Test-TargetPorts {
    $targetPorts = Get-TargetPorts
    $excludedRanges = @(Get-ExcludedPortRanges)
    $results = @()

    foreach ($target in $targetPorts) {
        $owners = @(Get-PortOwner -Port $target.Port)
        $excluded = @($excludedRanges | Where-Object { $target.Port -ge $_.Start -and $target.Port -le $_.End })
        $bind127 = Test-PortCanBind -Address "127.0.0.1" -Port $target.Port
        $bindAny = Test-PortCanBind -Address "0.0.0.0" -Port $target.Port

        $state = "OK"
        if ($excluded.Count -gt 0) {
            $state = "RESERVED"
        } elseif ($owners.Count -gt 0) {
            $ownerNames = ($owners | ForEach-Object { $_.ProcessName }) -join ","
            if ($ownerNames -match $target.ExpectedProcess) {
                $state = ("OK_{0}_LISTENING" -f $target.Role.ToUpperInvariant())
            } else {
                $state = "OCCUPIED"
            }
        } elseif (-not $bind127.Ok -or -not $bindAny.Ok) {
            if ($bind127.ErrorCode -eq 10013 -or $bindAny.ErrorCode -eq 10013) {
                $state = "ACCESS_DENIED_10013"
            } else {
                $state = "BIND_FAILED"
            }
        } else {
            $state = "FREE"
        }

        $results += [pscustomobject]@{
            Port = $target.Port
            Role = $target.Role
            State = $state
            Owners = $owners
            ExcludedRanges = $excluded
            Bind127 = $bind127
            BindAny = $bindAny
        }
    }

    return $results
}

function Show-Diagnosis {
    param([object[]]$Results)

    foreach ($result in $Results) {
        Write-Step ("Port {0} ({1}): {2}" -f $result.Port, $result.Role, $result.State)
        if ($result.Owners.Count -gt 0) {
            foreach ($owner in $result.Owners) {
                Write-Host ("  listener: {0}:{1} pid={2} process={3} path={4}" -f $owner.LocalAddress, $owner.LocalPort, $owner.Pid, $owner.ProcessName, $owner.Path)
            }
        }
        if ($result.ExcludedRanges.Count -gt 0) {
            foreach ($range in $result.ExcludedRanges) {
                Write-Host ("  excluded: {0}-{1}" -f $range.Start, $range.End)
            }
        }
        if ($result.State -match "^OK_.+_LISTENING$") {
            Write-Host "  expected listener is active; skipped bind-failure details because the port is already in use normally."
        } elseif ($result.State -eq "FREE") {
            Write-Host "  port is currently free; this is not a bind-conflict problem."
        } elseif ($result.State -eq "ACCESS_DENIED_10013" -or $result.State -eq "BIND_FAILED") {
            if (-not $result.Bind127.Ok) {
                Write-Host ("  bind 127.0.0.1 failed: {0} {1}" -f $result.Bind127.ErrorCode, $result.Bind127.Message)
            }
            if (-not $result.BindAny.Ok) {
                Write-Host ("  bind 0.0.0.0 failed: {0} {1}" -f $result.BindAny.ErrorCode, $result.BindAny.Message)
            }
        }
    }
}

function Stop-ProxyOwners {
    param([object[]]$Results)

    $proxyPattern = "(?i)(clash|verge|mihomo|sing-box|v2ray|xray|nekoray|hysteria|trojan)"
    $pids = @()
    foreach ($result in $Results) {
        foreach ($owner in $result.Owners) {
            if ($owner.ProcessName -match $proxyPattern) {
                $pids += $owner.Pid
            }
        }
    }

    foreach ($pidValue in ($pids | Sort-Object -Unique)) {
        $proc = Get-Process -Id $pidValue -ErrorAction SilentlyContinue
        if ($proc) {
            Write-Step ("Stopping conflicting proxy process pid={0} name={1}" -f $pidValue, $proc.ProcessName)
            Stop-Process -Id $pidValue -Force -ErrorAction Continue
        }
    }
}

function Repair-Ports {
    param([object[]]$Results)

    if (-not (Test-Admin)) {
        Write-Step "Repair skipped: not running as Administrator."
        return
    }

    foreach ($result in $Results) {
        foreach ($range in $result.ExcludedRanges) {
            Write-Step ("Trying to remove excluded TCP port {0}" -f $result.Port)
            & netsh interface ipv4 delete excludedportrange protocol=tcp startport=$result.Port numberofports=1 | Out-Host
        }
    }

    if ($StopConflictingProxy) {
        Stop-ProxyOwners -Results $Results
    }

    $winnat = Get-Service -Name WinNAT -ErrorAction SilentlyContinue
    if ($winnat) {
        Write-Step "Restarting WinNAT service to release stale NAT/excluded-port state..."
        Restart-Service -Name WinNAT -Force -ErrorAction Continue
        Start-Sleep -Seconds 2
    } else {
        Write-Step "WinNAT service not found; skipping WinNAT restart."
    }
}

function Restart-CcSwitchApp {
    if (-not $RestartCcSwitch) {
        return
    }

    Write-Step "Restarting CC Switch..."
    Get-Process -Name "cc-switch" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction Continue
    Start-Sleep -Seconds 2
    if (Test-Path $CcSwitchExe) {
        Start-Process -FilePath $CcSwitchExe
    } else {
        Write-Step ("CC Switch exe not found: {0}" -f $CcSwitchExe)
    }
}

function Restart-ProxyApp {
    if (-not $RestartProxy) {
        return
    }

    Write-Step "Restarting Clash Verge / proxy core..."
    Get-Process -Name "clash-verge", "verge-mihomo", "verge-mihomo-alpha" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction Continue
    Start-Sleep -Seconds 2

    $candidates = @(
        "E:\Clash Verge\clash-verge.exe",
        "$env:LOCALAPPDATA\Programs\Clash Verge\clash-verge.exe",
        "$env:LOCALAPPDATA\Programs\Clash Verge Rev\clash-verge.exe"
    )
    $exe = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($exe) {
        Start-Process -FilePath $exe
    } else {
        Write-Step "Clash Verge exe not found; start your proxy app manually."
    }
}

function Invoke-CheckAndRepair {
    Write-Step "Checking target proxy bindings..."
    $results = @(Test-TargetPorts)
    Show-Diagnosis -Results $results

    $bad = @($results | Where-Object { $_.State -notmatch "^OK" -and $_.State -ne "FREE" })
    if ($bad.Count -eq 0) {
        Write-Step "No bind problem detected for target ports."
        return
    }

    if (-not $Fix) {
        Write-Step "Problem detected. Re-run with -Fix to repair automatically."
        return
    }

    Repair-Ports -Results $bad
    Restart-CcSwitchApp
    Restart-ProxyApp

    Write-Step "Re-checking after repair..."
    $after = @(Test-TargetPorts)
    Show-Diagnosis -Results $after
}

function Watch-LogAndRepair {
    Write-Step "Watching CC Switch and Clash Verge logs"
    Write-Step "Press Ctrl+C to stop."

    $lengthByPath = @{}
    $lastRepairAt = [datetime]::MinValue

    while ($true) {
        Start-Sleep -Seconds $PollSeconds

        $logPaths = @()
        $ccLog = Join-Path $CcSwitchHome "logs\cc-switch.log"
        if (Test-Path $ccLog) {
            $logPaths += $ccLog
        }
        $proxyLogDir = Join-Path $env:APPDATA "io.github.clash-verge-rev.clash-verge-rev\logs"
        if (Test-Path $proxyLogDir) {
            $logPaths += @(Get-ChildItem -Path $proxyLogDir -Filter "*.log" -File -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName })
        }

        foreach ($logPath in ($logPaths | Sort-Object -Unique)) {
            $item = Get-Item $logPath -ErrorAction SilentlyContinue
            if (-not $item) {
                continue
            }

            if (-not $lengthByPath.ContainsKey($logPath)) {
                $lengthByPath[$logPath] = $item.Length
                continue
            }

            $lastLength = [int64]$lengthByPath[$logPath]
            if ($item.Length -lt $lastLength) {
                $lastLength = 0
            }
            if ($item.Length -eq $lastLength) {
                continue
            }

            $stream = [System.IO.File]::Open($logPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
            try {
                $stream.Seek($lastLength, [System.IO.SeekOrigin]::Begin) | Out-Null
                $reader = [System.IO.StreamReader]::new($stream)
                $newText = $reader.ReadToEnd()
            } finally {
                if ($reader) { $reader.Dispose() }
                $stream.Dispose()
            }
            $lengthByPath[$logPath] = $item.Length

            if ($newText -match "(?i)(os error 10013|bind.*10013|address.*bind|地址绑定失败|启动路由服务失败|启动代理服务器失败)") {
                $secondsSinceRepair = ([datetime]::Now - $lastRepairAt).TotalSeconds
                if ($secondsSinceRepair -lt 30) {
                    Write-Step "Bind error detected, but repair is in cooldown."
                    continue
                }
                Write-Step ("Bind error detected in log: {0}" -f $logPath)
                Invoke-CheckAndRepair
                $lastRepairAt = [datetime]::Now
            }
        }
    }
}

Restart-Elevated

if ($Watch) {
    Watch-LogAndRepair
} else {
    Invoke-CheckAndRepair
}
