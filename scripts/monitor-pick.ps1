<#
  The choice of the monitor for the windows of the Windows program in development and test runs (dot-sourced by dev-common.ps1 and by the probe of
  the desktop end-to-end suite). The same rule as src\Cv.Desktop\Ui\DevMonitor.cs, but decided BEFORE the program starts, so no window can ever
  open on the main screen:
    - "auto", an empty value, a missing key: the largest landscape screen that is not the main screen (the largest other one when none is landscape)
    - a device name (\\.\DISPLAY3): that screen - but never the main screen and never one that does not exist: then the automatic pick, with a note
    - any other value (a monitor id such as MONITOR\ABC1234): passed on unchanged, the program resolves it with the same rule
    - no screen besides the main screen: an error, nothing starts
  Device names change when monitors are plugged in or Windows renumbers them (two identical monitors cannot be told apart by id), so "auto" is the
  recommended value. Windows PowerShell 5.1 compatible, console output German and ASCII-only.
#>

# Returns an object with Device (the value for CV_DEV_MONITOR), Note (why the named monitor was not used, or $null) and Description (for the console).
function Resolve-DevMonitor([string]$Named) {
    Add-Type -AssemblyName System.Windows.Forms
    $screens = @([System.Windows.Forms.Screen]::AllScreens)
    $others = @($screens | Where-Object { -not $_.Primary })
    if ($others.Count -eq 0) {
        throw 'Es ist nur ein Bildschirm angeschlossen: das Fenster wuerde auf dem Hauptbildschirm oeffnen. Es wird nichts gestartet. Bitte einen zweiten Bildschirm anschliessen.'
    }

    $pool = @($others | Where-Object { $_.WorkingArea.Width -gt $_.WorkingArea.Height })
    if ($pool.Count -eq 0) { $pool = $others }
    $auto = $null
    foreach ($screen in $pool) {
        # The first of equally large screens wins (Windows' order), like DevMonitor.Fallback
        if ($null -eq $auto -or ($screen.WorkingArea.Width * $screen.WorkingArea.Height) -gt ($auto.WorkingArea.Width * $auto.WorkingArea.Height)) { $auto = $screen }
    }

    $name = if ($Named) { $Named.Trim() } else { '' }
    $chosen = $auto
    $note = $null
    $passOn = $false
    if ($name -and $name -ne 'auto') {
        if ($name.StartsWith('\\.\')) {
            $found = @($screens | Where-Object { $_.DeviceName -ieq $name }) | Select-Object -First 1
            if ($null -eq $found) {
                $note = "Der Bildschirm $name aus dev.local.json (devMonitor) existiert nicht; es wird $($auto.DeviceName) verwendet. Empfohlen: devMonitor auf 'auto' setzen."
            }
            elseif ($found.Primary) {
                $note = "Der Bildschirm $name aus dev.local.json (devMonitor) ist jetzt der Hauptbildschirm und wird nie verwendet; es wird $($auto.DeviceName) verwendet. Empfohlen: devMonitor auf 'auto' setzen."
            }
            else { $chosen = $found }
        }
        else { $passOn = $true }
    }

    $size = "$($chosen.WorkingArea.Width)x$($chosen.WorkingArea.Height) bei $($chosen.WorkingArea.X),$($chosen.WorkingArea.Y)"
    if ($passOn) {
        return [pscustomobject]@{ Device = $name; Note = $note; Description = "Monitor-Kennung $name (das Programm loest sie auf, nie der Hauptbildschirm; sonst $($auto.DeviceName), $size)" }
    }
    return [pscustomobject]@{ Device = $chosen.DeviceName; Note = $note; Description = "$($chosen.DeviceName), $size" }
}
