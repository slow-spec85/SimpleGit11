# Use the already-open Changes page in folder mode with one staged file at staged-folder-test/File.txt.
param([Parameter(Mandatory)][int]$AppPid)

$ErrorActionPreference = 'Stop'
$folder = 'staged-folder-test'
$file = 'File.txt'
$badge = 'ChangedFileTreeStagedBadge'

function Invoke-ChangesUi([string[]]$Arguments) {
    $output = @(& winapp ui @Arguments -a $AppPid)
    if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $AppPid).MainWindowHandle)
$name = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::NameProperty, $folder)
$type = [System.Windows.Automation.PropertyCondition]::new(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
$condition = [System.Windows.Automation.AndCondition]::new($name, $type)

Invoke-ChangesUi @('wait-for', $file)
$toggle = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
if (-not $toggle) { throw 'Folder toggle is missing.' }
$invoke = $toggle.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
$invoke.Invoke()
Invoke-ChangesUi @('wait-for', $file, '--gone')
Invoke-ChangesUi @('wait-for', $badge, '--property', 'IsOffscreen', '--value', 'False')
$invoke.Invoke()
Invoke-ChangesUi @('wait-for', $file)
'PASS: the collapsed folder shows its staged badge and can be reopened.'
