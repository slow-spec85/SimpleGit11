# Use an already-open app on the Changes page in folder mode for a disposable repository.
# Leave an untracked file at ignore-folder-test/nested/generated.txt and no other changes.
param(
    [Parameter(Mandatory)][int]$AppPid,
    [Parameter(Mandatory)][string]$RepositoryPath
)

$ErrorActionPreference = 'Stop'
$folder = 'ignore-folder-test'
$file = "$folder/nested/generated.txt"
$status = git -C $RepositoryPath status --porcelain=v1 --untracked-files=all
if ($LASTEXITCODE -ne 0 -or $status -cne "?? $file") {
    throw "Expected a disposable repository with only $file untracked."
}

function Invoke-ChangesUi([string[]]$Arguments) {
    $output = @(& winapp ui @Arguments -a $AppPid)
    if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
}

Invoke-ChangesUi @('wait-for', 'ChangedFilesTree')
Invoke-ChangesUi @('click', $folder, '--right')
Invoke-ChangesUi @('wait-for', 'IgnoreFolderMenuItem', '--property', 'IsEnabled', '--value', 'True')
Invoke-ChangesUi @('invoke', 'IgnoreFolderMenuItem')
Invoke-ChangesUi @('wait-for', $folder, '--gone')

$rule = "/$folder/"
if ((Get-Content -LiteralPath (Join-Path $RepositoryPath '.gitignore')) -cnotcontains $rule) {
    throw "Expected the directory rule $rule in .gitignore."
}
git -C $RepositoryPath check-ignore --quiet -- $file
if ($LASTEXITCODE -ne 0) { throw "Git did not ignore $file." }
if (-not (Test-Path -LiteralPath (Join-Path $RepositoryPath $file) -PathType Leaf)) {
    throw "The untracked file disappeared from disk."
}
'PASS: the folder menu added a directory rule and refreshed the changes tree.'
