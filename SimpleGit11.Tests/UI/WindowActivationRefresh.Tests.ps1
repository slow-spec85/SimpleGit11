# Run against an existing app with Settings open and the Application tab visible.
# Use -VerifyPageScroll with all Settings tabs visible and a window short enough for the Application tab to scroll out of view.
# Use -VerifyUrlRewriteExpansion with one existing global URL rewrite and the list initially collapsed.
param(
    [Parameter(Mandatory)][ValidateSet('sandbox', 'local')][string]$Target,
    [Parameter(Mandatory)][ValidateRange(1, [int]::MaxValue)][int]$AppPid,
    [Parameter(Mandatory)][ValidateSet('sandbox', 'local')][string]$AppScope,
    [Parameter(Mandatory)][ValidateSet('On', 'Off')][string]$InitialState,
    [ValidateSet('On', 'Off')][string]$InitialBackgroundState = 'On',
    [switch]$VerifyPageScroll,
    [switch]$VerifyUrlRewriteExpansion,
    [switch]$VerifyAiSettings,
    [switch]$AiSignedIn
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if ($AppScope -ne $Target) { throw 'AppScope must match the target of the existing app process.' }
$scopeArgs = @(if ($Target -eq 'sandbox') { '--on'; 'sandbox' })
$toggleId = 'RefreshOnWindowActivationToggle'
$backgroundToggleId = 'BackgroundChangesCheckToggle'
$oppositeState = if ($InitialState -eq 'On') { 'Off' } else { 'On' }
$oppositeBackgroundState = if ($InitialBackgroundState -eq 'On') { 'Off' } else { 'On' }
$originalStateVerified = $false
$originalBackgroundStateVerified = $false
$previousWorkflowId = $env:WINAPP_UI_WORKFLOW_ID
$env:WINAPP_UI_WORKFLOW_ID = [guid]::NewGuid().ToString('N')

function Invoke-SettingsUi([string[]]$Arguments) {
    $global:LASTEXITCODE = $null
    $output = @(& winapp ui @Arguments @scopeArgs -a $AppPid)
    if ($null -eq $LASTEXITCODE -or $LASTEXITCODE -ne 0) {
        throw "winapp ui failed: $($output -join "`n")"
    }
    $output
}

try {
    if ($VerifyAiSettings) {
        Invoke-SettingsUi @('invoke', 'AI', '--action', 'select') | Out-Null
        Invoke-SettingsUi @('wait-for', 'AiEnabledToggle', '--property', 'IsOffscreen', '--value', 'False') | Out-Null
        Invoke-SettingsUi @('wait-for', 'AiModelComboBox') | Out-Null
        Invoke-SettingsUi @('click', 'AiProviderConnectionHeader') | Out-Null
        $visibleAction = if ($AiSignedIn) { 'AiDisconnectButton' } else { 'AiConnectButton' }
        $hiddenAction = if ($AiSignedIn) { 'AiConnectButton' } else { 'AiDisconnectButton' }
        Invoke-SettingsUi @('wait-for', $visibleAction, '--property', 'IsOffscreen', '--value', 'False') | Out-Null
        Invoke-SettingsUi @('wait-for', $hiddenAction, '--gone') | Out-Null
        Invoke-SettingsUi @('wait-for', 'AiCancelConnectButton', '--gone') | Out-Null
        Invoke-SettingsUi @('wait-for', 'AiLimitsHeader') | Out-Null
        if ($AiSignedIn) {
            Invoke-SettingsUi @('scroll-into-view', 'AiRefreshModelsButton') | Out-Null
            $boundsQuery = @('get-property', 'AiRefreshModelsButton', '--property', 'BoundingRectangle', '--json')
            $refreshBounds = (Invoke-SettingsUi $boundsQuery | ConvertFrom-Json).properties.BoundingRectangle
            if (-not $refreshBounds) { throw 'Refresh button bounds are unavailable.' }
            Invoke-SettingsUi @('click', 'AiRefreshModelsButton') | Out-Null
            $updatedBounds = (Invoke-SettingsUi $boundsQuery | ConvertFrom-Json).properties.BoundingRectangle
            if ($updatedBounds -ne $refreshBounds) {
                throw "Refreshing models changed the button bounds from $refreshBounds to $updatedBounds."
            }
            Invoke-SettingsUi @('wait-for', 'AiRefreshModelsButton', '--property', 'HasKeyboardFocus', '--value', 'True') | Out-Null
            Invoke-SettingsUi @('wait-for', 'AiRefreshModelsProgress', '--gone', '--timeout', '600000') | Out-Null
            Invoke-SettingsUi @('wait-for', 'AiRefreshModelsButton', '--property', 'HasKeyboardFocus', '--value', 'True') | Out-Null
        }
        @{ name = 'AI settings show their main toggle'; status = 'PASS' } | ConvertTo-Json
    }

    if ($VerifyUrlRewriteExpansion) {
        Invoke-SettingsUi @('invoke', 'GitGlobalSettingsTab', '--action', 'select') | Out-Null
        Invoke-SettingsUi @('scroll-into-view', 'GlobalUrlRewritesHeader') | Out-Null
        Invoke-SettingsUi @('click', 'GlobalUrlRewritesHeader') | Out-Null
        Invoke-SettingsUi @('wait-for', 'EditGlobalUrlRewriteButton') | Out-Null
        Invoke-SettingsUi @('wait-for', 'RemoveGlobalUrlRewriteButton') | Out-Null
        Invoke-SettingsUi @('scroll', 'SettingsScrollViewer', '--to', 'top') | Out-Null
        @{ name = 'Global URL rewrites expand and expose both rule actions'; status = 'PASS' } | ConvertTo-Json
    }

    Invoke-SettingsUi @('invoke', 'ApplicationSettingsTab', '--action', 'select') | Out-Null
    if ($VerifyPageScroll) {
        try {
            Invoke-SettingsUi @('scroll', 'SettingsScrollViewer', '--to', 'bottom') | Out-Null
            Invoke-SettingsUi @('wait-for', 'ApplicationSettingsTab', '--property', 'IsOffscreen', '--value', 'True') | Out-Null
        } finally {
            Invoke-SettingsUi @('scroll', 'SettingsScrollViewer', '--to', 'top') | Out-Null
        }
        Invoke-SettingsUi @('wait-for', 'ApplicationSettingsTab', '--property', 'IsOffscreen', '--value', 'False') | Out-Null
        @{ name = 'Settings tabs scroll with the page'; status = 'PASS' } | ConvertTo-Json

        $boundsQuery = @('get-property', 'ApplicationSettingsTab', '--property', 'BoundingRectangle', '--json')
        $originalBounds = (Invoke-SettingsUi $boundsQuery | ConvertFrom-Json).properties.BoundingRectangle
        if (-not $originalBounds) { throw 'Application tab bounds are unavailable.' }
        foreach ($tab in 'AppearanceSettingsTab', 'GitGlobalSettingsTab', 'GitLocalSettingsTab', 'SshSettingsTab', 'ApplicationSettingsTab') {
            Invoke-SettingsUi @('invoke', $tab, '--action', 'select') | Out-Null
            Invoke-SettingsUi @('wait-for', $tab, '--property', 'IsSelected', '--value', 'True') | Out-Null
            $bounds = (Invoke-SettingsUi $boundsQuery | ConvertFrom-Json).properties.BoundingRectangle
            if ($bounds -ne $originalBounds) {
                throw "Selecting $tab moved the tabs from $originalBounds to $bounds."
            }
            if ($tab -eq 'GitGlobalSettingsTab') {
                Invoke-SettingsUi @('wait-for', 'SaveGlobalRepositorySettingsButton') | Out-Null
            } elseif ($tab -eq 'GitLocalSettingsTab') {
                Invoke-SettingsUi @('wait-for', 'SaveLocalRepositorySettingsButton') | Out-Null
            } elseif ($tab -eq 'SshSettingsTab') {
                Invoke-SettingsUi @('wait-for', 'SaveGlobalRepositorySettingsButton', '--gone') | Out-Null
                Invoke-SettingsUi @('wait-for', 'SaveLocalRepositorySettingsButton', '--gone') | Out-Null
            }
        }
        @{ name = 'Selecting Settings tabs keeps their position'; status = 'PASS' } | ConvertTo-Json
        @{ name = 'Git settings can be saved from the Git tab only'; status = 'PASS' } | ConvertTo-Json
    }

    Invoke-SettingsUi @('wait-for', $toggleId, '--property', 'ToggleState', '--value', $InitialState) | Out-Null
    $originalStateVerified = $true
    Invoke-SettingsUi @('scroll-into-view', $toggleId) | Out-Null
    Invoke-SettingsUi @('invoke', $toggleId, '--action', 'toggle') | Out-Null
    Invoke-SettingsUi @('wait-for', $toggleId, '--property', 'ToggleState', '--value', $oppositeState) | Out-Null
    Invoke-SettingsUi @('send-keys', 'space', '--target', $toggleId, '--via', 'send-input') | Out-Null
    Invoke-SettingsUi @('wait-for', $toggleId, '--property', 'ToggleState', '--value', $InitialState) | Out-Null
    @{ name = 'Focus refresh setting supports toggle and keyboard input'; status = 'PASS' } | ConvertTo-Json

    Invoke-SettingsUi @('wait-for', $backgroundToggleId, '--property', 'ToggleState', '--value', $InitialBackgroundState) | Out-Null
    $originalBackgroundStateVerified = $true
    Invoke-SettingsUi @('scroll-into-view', $backgroundToggleId) | Out-Null
    Invoke-SettingsUi @('invoke', $backgroundToggleId, '--action', 'toggle') | Out-Null
    Invoke-SettingsUi @('wait-for', $backgroundToggleId, '--property', 'ToggleState', '--value', $oppositeBackgroundState) | Out-Null
    Invoke-SettingsUi @('send-keys', 'space', '--target', $backgroundToggleId, '--via', 'send-input') | Out-Null
    Invoke-SettingsUi @('wait-for', $backgroundToggleId, '--property', 'ToggleState', '--value', $InitialBackgroundState) | Out-Null
    @{ name = 'Background changes check supports toggle and keyboard input'; status = 'PASS' } | ConvertTo-Json
} finally {
    try {
        if ($originalStateVerified) {
            Invoke-SettingsUi @('invoke', $toggleId, '--action', "toggle-$($InitialState.ToLowerInvariant())") | Out-Null
        }
    } finally {
        try {
            if ($originalBackgroundStateVerified) {
                Invoke-SettingsUi @('invoke', $backgroundToggleId, '--action', "toggle-$($InitialBackgroundState.ToLowerInvariant())") | Out-Null
            }
        } finally {
            $env:WINAPP_UI_WORKFLOW_ID = $previousWorkflowId
        }
    }
}
