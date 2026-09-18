param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [Parameter(Mandatory = $true)][string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
$desktopExecutable = (Resolve-Path -LiteralPath $Executable).Path
if (Get-Process -Name 'Connector.Desktop' -ErrorAction SilentlyContinue) {
    throw 'Close the existing connector before running this lifecycle test.'
}
$desktopSessionId = (Get-Process -Id $PID).SessionId
$desktopSessionFile = Join-Path $env:LOCALAPPDATA "CCTech/AccWaterConnectorDesktop/session-$desktopSessionId/session.json"
$firstDesktop = $null
$secondDesktop = $null
try {
    $firstDesktop = Start-Process -FilePath $desktopExecutable -WindowStyle Hidden -PassThru
    $sessionReady = $false
    for ($attempt = 0; $attempt -lt 100; $attempt++) {
        if ($firstDesktop.HasExited) { throw 'First desktop exited before becoming ready.' }
        if (Test-Path -LiteralPath $desktopSessionFile) {
            $descriptor = Get-Content -LiteralPath $desktopSessionFile -Raw | ConvertFrom-Json
            if ($descriptor.processId -eq $firstDesktop.Id) { $sessionReady = $true; break }
        }
        Start-Sleep -Milliseconds 200
    }
    if (-not $sessionReady) { throw 'Desktop session did not become ready.' }
    $secondDesktop = Start-Process -FilePath $desktopExecutable -WindowStyle Hidden -PassThru
    if (-not $secondDesktop.WaitForExit(15000)) { throw 'Duplicate launch failed to exit.' }
    if ($secondDesktop.ExitCode -ne 0) { throw 'Duplicate launch failed activation.' }
    $afterActivation = Get-Content -LiteralPath $desktopSessionFile -Raw | ConvertFrom-Json
    if ($afterActivation.processId -ne $firstDesktop.Id) { throw 'Duplicate launch replaced the owner.' }
    $firstDesktop.Refresh()
    if (-not $firstDesktop.CloseMainWindow()) { throw 'Owner window could not close normally.' }
    if (-not $firstDesktop.WaitForExit(15000)) { throw 'Desktop did not shut down normally.' }
    if (Test-Path -LiteralPath $desktopSessionFile) { throw 'Session credential remained after shutdown.' }
    New-Item -ItemType Directory -Path $EvidenceDirectory -Force | Out-Null
    $result = 'PASS: standalone startup; second launch activates owner and exits; normal close stops process and removes session credential.'
    Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'lifecycle-result.txt') -Value $result
    Write-Output $result
}
finally {
    foreach ($testProcess in @($secondDesktop, $firstDesktop)) {
        if ($null -ne $testProcess -and -not $testProcess.HasExited) {
            $testProcess.Kill()
            $testProcess.WaitForExit()
        }
    }
}
