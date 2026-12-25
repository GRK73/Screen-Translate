# Starts the app like a user would and drives it with real key presses.
param([string]$App, [string]$Models, [string]$Picture, [string]$Shots)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -Namespace Win -Name Input -MemberDefinition @'
[DllImport("user32.dll")] public static extern void keybd_event(byte key, byte scan, uint flags, System.UIntPtr extra);
[DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
'@

$data = "$env:LOCALAPPDATA/ScreenTranslate"
$log = "$data/log.txt"
# The log of an earlier run would look like this one being ready already.
Remove-Item "$data/feedback.jsonl", $log -ErrorAction Ignore
New-Item -ItemType Directory -Force $data, $Shots | Out-Null
if (-not (Test-Path "$data/models")) { New-Item -ItemType Junction -Path "$data/models" -Target (Resolve-Path $Models) | Out-Null }

function Wait-Until([scriptblock]$Condition, [int]$Seconds, [string]$What) {
    $end = (Get-Date).AddSeconds($Seconds)
    while (-not (& $Condition)) {
        if ((Get-Date) -gt $end) {
            Save-Screen 'timeout'
            Get-Content $log | Where-Object { $_ -match 'Hotkey|Ready|Capture|Stats|Exception|^ ' }
            "App running: $(-not $process.HasExited), exit code: $($process.ExitCode)"
            Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = (Get-Date).AddMinutes(-5) } -ErrorAction Ignore |
                Where-Object Message -match 'ScreenTranslate' | Select-Object -First 3 | ForEach-Object Message
            throw "Timed out: $What"
        }
        [System.Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 100
    }
}
function Pause([int]$Milliseconds) { $resume = (Get-Date).AddMilliseconds($Milliseconds); Wait-Until { (Get-Date) -gt $resume } 60 'pause' }
function Press([char]$Key) {
    foreach ($k in 0x11, 0x12, [byte]$Key) { [Win.Input]::keybd_event($k, 0, 0, [UIntPtr]::Zero) }
    foreach ($k in [byte]$Key, 0x12, 0x11) { [Win.Input]::keybd_event($k, 0, 2, [UIntPtr]::Zero) }
}
function Save-Screen([string]$Name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    [System.Drawing.Graphics]::FromImage($image).CopyFromScreen(0, 0, 0, 0, $b.Size)
    $image.Save("$Shots/$Name.png")
}
function Count-Log([string]$Text) { @(Select-String -Path $log -Pattern $Text -SimpleMatch -CaseSensitive).Count }

$process = Start-Process $App -PassThru
try {
    Wait-Until { (Test-Path $log) -and (Count-Log 'Ready') -eq 1 } 120 'engine ready'
    Pause 500
    Save-Screen '1-main-window'

    $form = New-Object System.Windows.Forms.Form -Property @{ FormBorderStyle = 'None'; WindowState = 'Maximized'; TopMost = $true }
    $form.BackgroundImage = [System.Drawing.Image]::FromFile((Resolve-Path $Picture))
    $form.BackgroundImageLayout = 'None'
    $form.Show()
    [Win.Input]::SetCursorPos(100, 141) | Out-Null   # "Export selected layers"
    Pause 1000

    Press 'T'
    Wait-Until { (Count-Log 'TranslationStats') -eq 1 } 90 'first translation'
    Pause 600

    Press 'B'
    Wait-Until { Test-Path "$data/feedback.jsonl" } 10 'bad translation saved'
    Get-Content "$data/feedback.jsonl" -Encoding utf8

    Press 'T'
    Wait-Until { (Count-Log 'LiveStats') -eq 1 } 10 'translation off'

    Press 'T'
    Wait-Until { (Count-Log 'TranslationStats') -eq 2 } 30 'second translation'
    Press 'T'
    Wait-Until { (Count-Log 'LiveStats') -eq 2 } 10 'translation off again'
    Select-String -Path $log -Pattern 'TranslationStats|LiveStats|Capture:' | ForEach-Object Line
    if ($process.HasExited) { throw 'The app exited unexpectedly.' }

    # Quit while the translation is on.
    Press 'T'
    Wait-Until { (Count-Log 'TranslationStats') -eq 3 } 30 'third translation'
    Press 'Q'
    Wait-Until { $process.HasExited } 15 'quit'
    if ($process.ExitCode -ne 0) { throw "The app quit with $($process.ExitCode)." }
    if (Select-String -Path $log -Pattern 'Exception') { throw 'The log contains an exception.' }
}
finally {
    if (-not $process.HasExited) { $process.Kill() }
}
