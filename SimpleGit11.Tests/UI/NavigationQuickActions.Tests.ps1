# Use the already-open app with a local repository containing the supplied commit.
# Run once with the pane open and once with a collapsed pane using -CollapsedPane.
# Use -CheckCreationDialogs with a staged change and no unfinished Git operation.
# Add -CheckTagAiEditor with the AI plugin enabled to check its tag message controls.
# Use -CheckVisibilitySetting with Settings already open and the navigation pane expanded.
# With -ExpectedSynchronizationCounts, list any zero-count directions in -ExpectedHiddenSynchronizationCounts.
param(
    [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$AppPid,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{40}([0-9a-fA-F]{24})?$')][string]$CommitHash,
    [switch]$CollapsedPane,
    [switch]$CheckCreationDialogs,
    [switch]$CheckTagAiEditor,
    [switch]$CheckVisibilitySetting,
    [string]$ExpectedSynchronizationCounts,
    [ValidateSet('Incoming', 'Outgoing')][string[]]$ExpectedHiddenSynchronizationCounts = @()
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$window = (Get-Process -Id $AppPid).MainWindowHandle
if (-not $window) { throw 'The app must already have an open window.' }
$root = [System.Windows.Automation.AutomationElement]::FromHandle($window)
$previousWorkflow = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString('N')

function Invoke-QuickActionUi([string[]]$Arguments) {
    $output = @(& winapp ui @Arguments -a $AppPid)
    if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
}

function Find-Control([string]$Id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    $control = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($control) { return $control }

    $process = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $AppPid)
    $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Children, $process)
    foreach ($popup in $windows) {
        $control = $popup.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($control) { return $control }
    }
}

function Assert-SelectedNavigationItem([string]$Id) {
    $item = Find-Control $Id
    if (-not $item) { throw "Navigation item not found: $Id" }
    $selection = $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    if (-not $selection.Current.IsSelected) { throw "Navigation item is not selected: $Id" }
}

function Invoke-NavigationAction([string]$Item, [string]$Button, [string]$MenuItem) {
    if ($CollapsedPane) {
        Invoke-QuickActionUi @('send-keys', 'shift+f10', '--target', $Item, '--via', 'send-input')
        Invoke-QuickActionUi @('invoke', $MenuItem)
    } else {
        Invoke-QuickActionUi @('click', $Button)
    }
}

function Get-ControlBounds([string]$Id) {
    $control = Find-Control $Id
    if (-not $control -or $control.Current.IsOffscreen) { throw "Control is not visible: $Id" }
    $control.Current.BoundingRectangle
}

function Assert-TagMessageField {
    $messageId = 'TagCreateMessageTextBox'
    $toggleId = 'TagCreateAnnotatedToggleSwitch'
    Invoke-QuickActionUi @('wait-for', $messageId, '--gone')
    Invoke-QuickActionUi @('invoke', $toggleId, '--action', 'toggle-on')
    Invoke-QuickActionUi @('wait-for', $messageId, '--property', 'IsOffscreen', '--value', 'False')
    if ($CheckTagAiEditor) {
        Invoke-QuickActionUi @('wait-for', 'AiGenerate', '--property', 'IsOffscreen', '--value', 'False')
        Invoke-QuickActionUi @('wait-for', 'AiContext', '--gone')
    }
    $field = Find-Control $messageId
    $value = $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $initialHeight = (Get-ControlBounds $messageId).Height
    $maxHeight = 2 * $initialHeight
    $pixelTolerance = 3
    $line = "Tag message`r`n"
    $cases = @(
        @{ Text = $line * 5 + 'Last line'; Min = $initialHeight + $pixelTolerance; Max = $maxHeight - $pixelTolerance }
        @{ Text = $line * 20; Min = $maxHeight - $pixelTolerance; Max = $maxHeight + $pixelTolerance }
        @{ Text = ''; Min = $initialHeight - $pixelTolerance; Max = $initialHeight + $pixelTolerance }
    )
    foreach ($case in $cases) {
        $value.SetValue($case.Text)
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            $height = (Get-ControlBounds $messageId).Height
            if ($height -ge $case.Min -and $height -le $case.Max) { break }
            Start-Sleep -Milliseconds 50
        } while ($timer.ElapsedMilliseconds -lt 2000)
        if ($height -lt $case.Min -or $height -gt $case.Max) {
            throw "Tag message height was $height px, expected $($case.Min) to $($case.Max) px."
        }
    }
    Invoke-QuickActionUi @('invoke', $toggleId, '--action', 'toggle-off')
    Invoke-QuickActionUi @('wait-for', $messageId, '--gone')
}

try {
    if ($CheckVisibilitySetting) {
        $toggleId = 'ShowNavigationQuickActionsToggle'
        $toggle = Find-Control $toggleId
        if (-not $toggle) { throw 'Open Settings before checking navigation button visibility.' }
        $pattern = [System.Windows.Automation.TogglePattern]$toggle.GetCurrentPattern(
            [System.Windows.Automation.TogglePattern]::Pattern)
        $initialState = $pattern.Current.ToggleState
        $buttons = @('OpenRepositoryFolderButton', 'QuickCommitButton', 'FindCommitButton',
            'QuickCreateBranchButton', 'QuickCreateTagButton', 'QuickSynchronizeButton')
        try {
            Invoke-QuickActionUi @('invoke', $toggleId, '--action', 'toggle-on')
            foreach ($button in $buttons) {
                Invoke-QuickActionUi @('wait-for', $button, '--property', 'IsOffscreen', '--value', 'False')
            }
            Invoke-QuickActionUi @('invoke', $toggleId, '--action', 'toggle-off')
            foreach ($button in $buttons) {
                Invoke-QuickActionUi @('wait-for', $button, '--gone')
            }
            Invoke-QuickActionUi @('invoke', $toggleId, '--action', 'toggle-on')
            foreach ($button in $buttons) {
                Invoke-QuickActionUi @('wait-for', $button, '--property', 'IsOffscreen', '--value', 'False')
            }
            'PASS: All six quick action buttons follow the setting immediately.'
        } finally {
            if ($pattern.Current.ToggleState -ne $initialState) { $pattern.Toggle() }
        }
        return
    }

    Invoke-QuickActionUi @('invoke', 'RepositoryNavigationItem', '--action', 'select')
    if ($ExpectedSynchronizationCounts) {
        $id = if ($CollapsedPane) { 'SynchronizationNavigationItem' } else { 'QuickSynchronizeButton' }
        Invoke-QuickActionUi @('wait-for', $id)
        $control = Find-Control $id
        if (-not $control.Current.Name.EndsWith($ExpectedSynchronizationCounts, [StringComparison]::Ordinal)) {
            throw "Expected synchronization counts in the accessible name of $id."
        }
        if (-not $CollapsedPane) {
            $bounds = Get-ControlBounds $id
            if ($CheckCreationDialogs) {
                Invoke-QuickActionUi @('wait-for', 'ChangesNavigationCount')
                $changesBounds = Get-ControlBounds 'ChangesNavigationCount'
            }
            foreach ($direction in @('Incoming', 'Outgoing')) {
                $counter = "QuickSynchronization${direction}Count"
                $arrow = "QuickSynchronization${direction}Arrow"
                if ($direction -in $ExpectedHiddenSynchronizationCounts) {
                    Invoke-QuickActionUi @('wait-for', $counter, '--gone')
                    Invoke-QuickActionUi @('wait-for', $arrow, '--gone')
                    continue
                }
                Invoke-QuickActionUi @('wait-for', $counter, '--property', 'IsOffscreen', '--value', 'False')
                $counterBounds = Get-ControlBounds $counter
                if (-not $bounds.Contains($counterBounds)) { throw "$counter extends beyond the synchronization button." }
                $arrowBounds = Get-ControlBounds $arrow
                $arrowCenterY = $arrowBounds.Top + $arrowBounds.Height / 2
                if ($arrowBounds.Left -lt $counterBounds.Left -or $arrowBounds.Right -gt $counterBounds.Right -or
                    $arrowCenterY -lt $counterBounds.Top -or $arrowCenterY -gt $counterBounds.Bottom) {
                    throw "$arrow must appear inside $counter."
                }
                if ($CheckCreationDialogs -and [Math]::Abs($counterBounds.Height - $changesBounds.Height) -gt 2) {
                    throw "$counter must match the height of the Changes badge."
                }
            }
        }
    }
    if (-not $CollapsedPane) {
        $rightmostButtons = [ordered]@{
            RepositoryNavigationItem = 'OpenRepositoryFolderButton'
            ChangesNavigationItem = 'QuickCommitButton'
            HistoryNavigationItem = 'FindCommitButton'
            BranchesNavigationItem = 'QuickCreateTagButton'
            SynchronizationNavigationItem = 'QuickSynchronizeButton'
        }
        foreach ($item in $rightmostButtons.Keys) {
            $itemBounds = Get-ControlBounds $item
            $buttonBounds = Get-ControlBounds $rightmostButtons[$item]
            $scale = $buttonBounds.Height / 28
            $rightInset = $itemBounds.Right - $buttonBounds.Right
            if ([Math]::Abs($rightInset - 10 * $scale) -gt 2 -or $buttonBounds.Left -lt $itemBounds.Left) {
                throw "Rightmost action does not match the leading icon inset: $($rightmostButtons[$item])"
            }
        }
        if ((Get-ControlBounds 'QuickCreateBranchButton').Right -gt (Get-ControlBounds 'QuickCreateTagButton').Left) {
            throw 'The branch and tag shortcuts overlap.'
        }
        if ($CheckCreationDialogs) {
            Invoke-QuickActionUi @('wait-for', 'ChangesNavigationCount')
            if ((Get-ControlBounds 'ChangesNavigationCount').Right -gt (Get-ControlBounds 'QuickCommitButton').Left) {
                throw 'The change count must be to the left of the commit shortcut.'
            }
        }
    }

    if ($CheckCreationDialogs) {
        $creationActions = @(
            @{ Item = 'ChangesNavigationItem'; Action = 'QuickCommit'; Input = 'CommitMessageTextBox' }
            @{ Item = 'BranchesNavigationItem'; Action = 'QuickCreateBranch'; Input = 'BranchCreateNameTextBox' }
            @{ Item = 'BranchesNavigationItem'; Action = 'QuickCreateTag'; Input = 'TagCreateNameTextBox' }
        )
        foreach ($action in $creationActions) {
            Invoke-NavigationAction $action.Item "$($action.Action)Button" "$($action.Action)MenuItem"
            Invoke-QuickActionUi @('wait-for', $action.Input)
            if ($action.Action -eq 'QuickCreateTag') {
                Assert-TagMessageField
            }
            Invoke-QuickActionUi @('invoke', 'CloseButton')
            Invoke-QuickActionUi @('wait-for', $action.Input, '--gone')
            Assert-SelectedNavigationItem 'RepositoryNavigationItem'
        }
    }

    Invoke-NavigationAction 'HistoryNavigationItem' 'FindCommitButton' 'FindCommitMenuItem'
    Invoke-QuickActionUi @('wait-for', 'FindCommitQuery')
    $initialQuery = Get-ControlBounds 'FindCommitQuery'
    Invoke-QuickActionUi @('send-keys', $CommitHash, '--via', 'send-input', '--verbatim')
    Invoke-QuickActionUi @('send-keys', 'enter', '--via', 'send-input')
    Invoke-QuickActionUi @('wait-for', 'CopyFoundCommitHashButton', '--property', 'IsEnabled', '--value', 'True')
    $query = Get-ControlBounds 'FindCommitQuery'
    $results = Get-ControlBounds 'FindCommitResults'
    $copy = Get-ControlBounds 'CopyFoundCommitHashButton'
    $open = Get-ControlBounds 'OpenFoundCommitButton'
    if ([Math]::Abs($initialQuery.Width - $query.Width) -gt 2 -or
        $results.Right -gt $query.Right + 2 -or
        $open.Right -gt $query.Right + 2) {
        throw 'Search results must fit in the original window width without horizontal overflow.'
    }

    $resultsElement = Find-Control 'FindCommitResults'
    $scroll = $null
    if ($resultsElement.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern, [ref]$scroll) -and
        $scroll.Current.HorizontallyScrollable) {
        throw 'Search results must not scroll horizontally.'
    }
    if (-not $CollapsedPane) {
        $scale = (Get-ControlBounds 'FindCommitButton').Width / 28
        $queryCenter = $query.Left + $query.Width / 2
        $actionsCenter = ($copy.Left + $open.Right) / 2
        if ([Math]::Abs($initialQuery.Width / $scale - 522) -gt 3 -or
            [Math]::Abs($queryCenter - $actionsCenter) -gt 2) {
            throw 'The search window must retain its fixed width and centered actions.'
        }
        if ($results.Top - $query.Bottom -gt 8 * $scale) {
            throw 'The search results must sit directly below the search field.'
        }
    }
    Assert-SelectedNavigationItem 'RepositoryNavigationItem'
    Invoke-QuickActionUi @('invoke', 'OpenFoundCommitButton')
    Invoke-QuickActionUi @('wait-for', 'CommitRangePageTitle')
    Assert-SelectedNavigationItem 'HistoryNavigationItem'
    Invoke-QuickActionUi @('wait-for', 'HistoryCommitDetailsToggleButton')
    Invoke-QuickActionUi @('invoke', 'HistoryCommitDetailsToggleButton', '--action', 'toggle-on')
    Invoke-QuickActionUi @('wait-for', 'HistoryCommitDetailsTitle')
    'PASS: Quick actions stayed on the current page until a found commit was opened.'
} finally {
    $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflow
}
