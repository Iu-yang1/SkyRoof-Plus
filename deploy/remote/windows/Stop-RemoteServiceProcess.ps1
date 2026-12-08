# Dot-source this helper before stopping a managed Station service.
function Stop-RemoteServiceProcess([string]$Name, [int]$TimeoutSeconds = 60) {
    $service = Get-Service -Name $Name
    $instance = Get-CimInstance Win32_Service | Where-Object Name -eq $Name
    $process = $null
    try {
        # SCM can report Stopped before the service process has fully exited.
        # Retain its process handle, not merely its potentially reusable PID.
        if ($instance.ProcessId -gt 0) {
            try {
                $process = [Diagnostics.Process]::GetProcessById([int]$instance.ProcessId)
                $null = $process.Handle
            } catch [ArgumentException] {
                Write-Verbose "Service process exited before its handle could be opened."
            }
        }
        if ($service.Status -ne 'Stopped') {
            Stop-Service -Name $Name
            (Get-Service -Name $Name).WaitForStatus('Stopped', [TimeSpan]::FromSeconds($TimeoutSeconds))
        }
        if ($null -ne $process -and -not $process.WaitForExit($TimeoutSeconds * 1000)) {
            throw "Service $Name reported stopped but PID $($process.Id) did not exit."
        }
    } finally {
        if ($null -ne $process) { $process.Dispose() }
    }
}
