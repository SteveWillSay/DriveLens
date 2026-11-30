<#
.SYNOPSIS
    Retakes the README screenshots in docs\screenshots.

.DESCRIPTION
    Starts DriveLens with --demo (made-up drives, folders and SMART data, so nothing from this
    PC is on screen) and --background (so it doesn't take the keyboard), walks it through each
    screen with Windows UI Automation, and saves a picture of its window after each step.
    Only the copy of DriveLens this script starts is touched, and it is closed at the end.

.EXAMPLE
    .\tools\take-screenshots.ps1 -Exe C:\build\bin\DriveLens\release_win-x64\DriveLens.exe
#>
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [string]$OutDir,
    [int]$Width = 1480,
    [int]$Height = 917
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing

if (-not ('DriveLensShot' -as [type])) {
    Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Runtime.InteropServices;
public static class DriveLensShot {
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    // Asks the window to draw itself into a bitmap, so it works while the window is behind others.
    public static Bitmap Capture(IntPtr h) {
        RECT r; GetWindowRect(h, out r);
        var bmp = new Bitmap(r.R - r.L, r.B - r.T);
        using (var g = Graphics.FromImage(bmp)) {
            IntPtr dc = g.GetHdc();
            PrintWindow(h, dc, 2);
            g.ReleaseHdc(dc);
        }
        return bmp;
    }
}
'@
}

$AE = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]
$Kind = [System.Windows.Automation.ControlType]

function Find($root, [string]$name, $type) {
    $byName = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    $byType = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $type)
    $root.FindFirst($Scope::Descendants, (New-Object System.Windows.Automation.AndCondition($byName, $byType)))
}

function Need($root, [string]$name, $type) {
    for ($i = 0; $i -lt 80; $i++) {
        $found = Find $root $name $type
        if ($found) { return $found }
        Start-Sleep -Milliseconds 250
    }
    throw "Couldn't find '$name' in the DriveLens window."
}

function Press($root, [string]$name) {
    (Need $root $name $Kind::Button).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 400
}

function Choose($root, [string]$name, $type) {
    (Need $root $name $type).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 400
}

function Expand($window, [string]$row) {
    $list = Need $window 'Folders' $Kind::List
    Press (Need $list $row $Kind::ListItem) 'Expand or collapse'
}

function Capture($window) { [DriveLensShot]::Capture([IntPtr]$window.Current.NativeWindowHandle) }

function Save($window, [string]$name) {
    Start-Sleep -Milliseconds 700                     # let the last change finish drawing
    $bitmap = Capture $window
    $path = Join-Path $OutDir $name
    $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bitmap.Dispose()
    "saved $name"
}

function IsDark($window) {
    $bitmap = Capture $window
    $pixel = $bitmap.GetPixel(200, 12)                # a spot on the title bar
    $bitmap.Dispose()
    ($pixel.R + $pixel.G + $pixel.B) / 3 -lt 128
}

$Exe = (Resolve-Path $Exe).Path
if (-not $OutDir) { $OutDir = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) '..\docs\screenshots' }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path

$process = Start-Process -FilePath $Exe -ArgumentList '--demo', '--background' -PassThru
try {
    $ofProcess = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $process.Id)
    $window = $null
    for ($i = 0; $i -lt 80 -and -not $window; $i++) {
        Start-Sleep -Milliseconds 250
        $window = $AE::RootElement.FindFirst($Scope::Children, $ofProcess)
    }
    if (-not $window) { throw 'The DriveLens window never appeared.' }

    $transform = $window.GetCurrentPattern([System.Windows.Automation.TransformPattern]::Pattern)
    $transform.Move(60, 60)
    $transform.Resize($Width, $Height)

    # The sample scan of C: is selected at startup; wait for its folders to arrive.
    $folders = Need $window 'Folders' $Kind::List
    Need $folders 'Users' $Kind::ListItem | Out-Null
    Start-Sleep -Milliseconds 800
    if (-not (IsDark $window)) { Press $window 'Switch theme' }

    # Storage: the folder list above the map, opened a couple of levels, with a folder selected.
    Expand $window 'Users'
    Expand $window 'Alex'
    Choose $folders 'Videos' $Kind::ListItem
    Save $window 'storage.png'

    # Drive health: a healthy NVMe drive.
    Choose $window 'Drive health' $Kind::RadioButton
    $disks = Need $window 'Physical disks' $Kind::List
    Need $disks 'Contoso NV7 Pro 1TB' $Kind::ListItem | Out-Null
    Save $window 'drive-health.png'

    # The rest are in the light theme. Drive health: a hard disk with a Caution verdict.
    Press $window 'Switch theme'
    Choose $disks 'Fabrikam DT02 2TB' $Kind::ListItem
    Save $window 'drive-health-caution.png'

    # Storage: the breakdown by file type.
    Choose $window 'Storage' $Kind::RadioButton
    Choose $window 'File types' $Kind::RadioButton
    Save $window 'file-types.png'

    # Storage: search results across the whole scan.
    Choose $window 'Folders' $Kind::RadioButton
    (Need $window 'Search' $Kind::Edit).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('invoice')
    $byId = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, 'SearchStatus')
    for ($i = 0; $i -lt 80; $i++) {
        Start-Sleep -Milliseconds 250
        $status = $window.FindFirst($Scope::Descendants, $byId)
        if ($status -and $status.Current.Name -like '*match*' -and $status.Current.Name -notlike '*so far*') { break }
    }
    Save $window 'search.png'
}
finally {
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
}
