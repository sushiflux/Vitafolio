<#
  Looks at the Windows desktop for the end-to-end suite of the real program (frontend\e2e-desktop). READ-ONLY except "close", which asks the
  program's own windows to close (WM_CLOSE, no focus needed). Windows PowerShell 5.1 compatible, console output is ASCII-only JSON.

  -Action foreground                the window that has the focus: hwnd, pid, class, title
  -Action monitor -Pattern NAME     the monitor the program's windows get (scripts\monitor-pick.ps1): Device, Note, Description; fails with only one monitor
  -Action windows -ProcessId N      the visible top-level windows of process N: style bits, owner, minimised, on the primary monitor, taskbar button
  -Action close   -ProcessId N      posts WM_CLOSE to those windows; prints how many
  -Action tree    -ProcessId N      the process and all its descendants: pid, name
  -Action find    -Pattern TEXT     processes (not PowerShell) whose command line contains TEXT: pid, name
  -Action listener -Port N          the listeners on a TCP port: address, pid
  Nothing here moves, resizes or activates a window.
#>
param(
    [Parameter(Mandatory = $true)][ValidateSet('foreground', 'monitor', 'windows', 'close', 'tree', 'find', 'listener')][string]$Action,
    [int]$ProcessId = 0,
    [int]$Port = 0,
    [string]$Pattern = ''
)

$ErrorActionPreference = 'Stop'

# Only plain ASCII leaves this script (window titles can hold any character).
function ConvertTo-AsciiText([string]$Text) {
    if ($null -eq $Text) { return '' }
    return [regex]::Replace($Text, '[^\x20-\x7E]', '?')
}

$source = @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class CvProbe
{
    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int Size; public RECT Monitor; public RECT Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong32(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    private const int GwlExStyle = -20;
    private const uint GwOwner = 4;
    private const uint MonitorDefaultToNearest = 2;
    private const uint WmClose = 0x0010;
    private const long WsExNoActivate = 0x08000000L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExAppWindow = 0x00040000L;

    private static long ExStyle(IntPtr hwnd)
    {
        return IntPtr.Size == 8 ? GetWindowLongPtr64(hwnd, GwlExStyle).ToInt64() : GetWindowLong32(hwnd, GwlExStyle);
    }

    private static string Ascii(string text)
    {
        var builder = new StringBuilder();
        foreach (var c in text ?? string.Empty)
        {
            if (c == '"' || c == '\\') builder.Append('\\').Append(c);
            else if (c >= 0x20 && c <= 0x7E) builder.Append(c);
            else builder.Append('?');
        }
        return builder.ToString();
    }

    private static string Text(IntPtr hwnd, bool className)
    {
        var builder = new StringBuilder(256);
        if (className) GetClassName(hwnd, builder, builder.Capacity); else GetWindowText(hwnd, builder, builder.Capacity);
        return Ascii(builder.ToString());
    }

    public static string Foreground()
    {
        var hwnd = GetForegroundWindow();
        uint pid = 0;
        if (hwnd != IntPtr.Zero) GetWindowThreadProcessId(hwnd, out pid);
        return string.Format("{{\"hwnd\":\"{0}\",\"pid\":{1},\"className\":\"{2}\",\"title\":\"{3}\"}}",
            hwnd.ToInt64(), pid, hwnd == IntPtr.Zero ? string.Empty : Text(hwnd, true), hwnd == IntPtr.Zero ? string.Empty : Text(hwnd, false));
    }

    private static List<IntPtr> TopLevelWindows(uint processId)
    {
        var found = new List<IntPtr>();
        EnumWindows(delegate (IntPtr hwnd, IntPtr lParam)
        {
            uint pid;
            GetWindowThreadProcessId(hwnd, out pid);
            if (pid == processId && IsWindowVisible(hwnd)) found.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static string Windows(uint processId)
    {
        var items = new List<string>();
        foreach (var hwnd in TopLevelWindows(processId))
        {
            var style = ExStyle(hwnd);
            var owner = GetWindow(hwnd, GwOwner) != IntPtr.Zero;
            RECT rect;
            GetWindowRect(hwnd, out rect);
            var info = new MONITORINFO();
            info.Size = Marshal.SizeOf(typeof(MONITORINFO));
            var monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
            var onPrimary = monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info) && (info.Flags & 1) != 0;
            // A taskbar button: no owner, and either forced by WS_EX_APPWINDOW or not a tool window
            var taskbarButton = (style & WsExAppWindow) != 0 || (!owner && (style & WsExToolWindow) == 0);
            items.Add(string.Format(
                "{{\"hwnd\":\"{0}\",\"className\":\"{1}\",\"exStyle\":{2},\"noActivate\":{3},\"toolWindow\":{4},\"hasOwner\":{5},\"taskbarButton\":{6},\"minimized\":{7},\"onPrimaryMonitor\":{8},\"left\":{9},\"top\":{10},\"right\":{11},\"bottom\":{12}}}",
                hwnd.ToInt64(), Text(hwnd, true), style, Bool((style & WsExNoActivate) != 0), Bool((style & WsExToolWindow) != 0), Bool(owner),
                Bool(taskbarButton), Bool(IsIconic(hwnd)), Bool(onPrimary), rect.Left, rect.Top, rect.Right, rect.Bottom));
        }
        return "[" + string.Join(",", items.ToArray()) + "]";
    }

    public static int Close(uint processId)
    {
        var windows = TopLevelWindows(processId);
        foreach (var hwnd in windows) PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
        return windows.Count;
    }

    private static string Bool(bool value) { return value ? "true" : "false"; }
}
'@

function Write-Json($Items) {
    # -InputObject keeps a one-element or empty list a JSON array in Windows PowerShell 5.1
    Write-Output (ConvertTo-Json -InputObject @($Items) -Compress)
}

switch ($Action) {
    'foreground' { Add-Type -TypeDefinition $source; Write-Output ([CvProbe]::Foreground()) }
    'monitor' {
        . (Join-Path $PSScriptRoot '..\..\..\scripts\monitor-pick.ps1')
        Write-Output (ConvertTo-Json -InputObject (Resolve-DevMonitor $Pattern) -Compress)
    }
    'windows' { Add-Type -TypeDefinition $source; Write-Output ([CvProbe]::Windows([uint32]$ProcessId)) }
    'close' { Add-Type -TypeDefinition $source; Write-Output ([CvProbe]::Close([uint32]$ProcessId)) }
    'tree' {
        $all = @(Get-CimInstance Win32_Process | Select-Object ProcessId, ParentProcessId, Name)
        $ids = New-Object System.Collections.Generic.List[int]
        $queue = New-Object System.Collections.Queue
        $queue.Enqueue($ProcessId)
        while ($queue.Count -gt 0) {
            $current = [int]$queue.Dequeue()
            if ($ids.Contains($current)) { continue }
            $ids.Add($current)
            foreach ($child in @($all | Where-Object { $_.ParentProcessId -eq $current })) { $queue.Enqueue([int]$child.ProcessId) }
        }
        $items = @($all | Where-Object { $ids.Contains([int]$_.ProcessId) } | ForEach-Object { [pscustomobject]@{ pid = [int]$_.ProcessId; name = (ConvertTo-AsciiText $_.Name) } })
        Write-Json $items
    }
    'find' {
        if ($Pattern.Length -lt 8) { throw 'Das Suchmuster ist zu kurz (mindestens 8 Zeichen).' }
        $items = @(Get-CimInstance Win32_Process | Where-Object {
                $_.CommandLine -and $_.ProcessId -ne $PID -and $_.Name -notin @('powershell.exe', 'pwsh.exe', 'conhost.exe') -and
                $_.CommandLine.IndexOf($Pattern, [System.StringComparison]::OrdinalIgnoreCase) -ge 0
            } | ForEach-Object { [pscustomobject]@{ pid = [int]$_.ProcessId; name = (ConvertTo-AsciiText $_.Name) } })
        Write-Json $items
    }
    'listener' {
        $items = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue | ForEach-Object { [pscustomobject]@{ address = [string]$_.LocalAddress; pid = [int]$_.OwningProcess } })
        Write-Json $items
    }
}
