#requires -Version 7.0
<#
.SYNOPSIS
    Builds DTranslate and publishes it as a GitHub release, which installed copies then offer as an update.
.DESCRIPTION
    Sets the version, runs the tests, builds the exe, packs it, commits and pushes the version, then creates
    the release. The release stays a draft until its zip is uploaded and verified, so the app never sees a
    release without a file. Signs in to GitHub like `git push` does; GH_TOKEN overrides that.
.PARAMETER Version
    The new version, e.g. 1.3.0. By default: the one in Directory.Build.props if it is not released yet,
    otherwise the same with the last number raised by one.
.PARAMETER Notes
    What has changed, shown in the update window. Several strings become a list.
.PARAMETER NotesFile
    A UTF-8 Markdown file to use instead of -Notes.
.PARAMETER DryRun
    Build and check everything, but commit and publish nothing.
.EXAMPLE
    ./scripts/publish-release.ps1 -Notes "Faster startup", "Fixed pasting in Word"
.EXAMPLE
    ./scripts/publish-release.ps1 -Version 1.3.0 -NotesFile notes.md -DryRun
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string[]]$Notes,
    [string]$NotesFile,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = 'diemonic1/DTranslate'
$branch = 'main'
$api = "https://api.github.com/repos/$repo"
$root = [IO.Path]::GetFullPath("$PSScriptRoot/..")
$props = Join-Path $root 'Directory.Build.props'

function Invoke-Git {
    $out = & git -C $root @args
    if ($LASTEXITCODE -ne 0) { throw "Failed: git $args" }
    return $out
}

function Invoke-Dotnet {
    & dotnet @args | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Failed: dotnet $args" }
}

function Get-Token {
    if ($env:GH_TOKEN) { return $env:GH_TOKEN }
    $answer = "protocol=https`nhost=github.com`n`n" | & git -C $root credential fill
    foreach ($line in $answer) {
        if ($line.StartsWith('password=')) { return $line.Substring(9) }
    }
    throw 'Not signed in to GitHub. Run git push once, or set a token in GH_TOKEN.'
}

function Invoke-GitHub([string]$Method, [string]$Url, $Body) {
    $request = @{ Method = $Method; Uri = $Url; Headers = $headers }
    if ($Body) {
        $request.Body = [Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $Body))
        $request.ContentType = 'application/json; charset=utf-8'
    }
    return Invoke-RestMethod @request
}

# $null when there is nothing at this address.
function Find-GitHub([string]$Url) {
    try { return Invoke-GitHub GET $Url }
    catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { return $null }
        throw
    }
}

# --- Before the long part: git and GitHub ---
if ((Invoke-Git branch --show-current) -ne $branch) { throw "Releases are made from the $branch branch." }
if (Invoke-Git status --porcelain -- src tests scripts Directory.Build.props) {
    throw 'There are uncommitted changes in the code. Commit them first.'
}
Invoke-Git fetch --quiet origin $branch
if ([int](Invoke-Git rev-list --count "HEAD..origin/$branch")) { throw "origin/$branch has commits that are not here. Pull them first." }

$headers = @{
    Authorization          = "Bearer $(Get-Token)"
    Accept                 = 'application/vnd.github+json'
    'X-GitHub-Api-Version' = '2022-11-28'
    'User-Agent'           = 'DTranslate'
}
$repository = Invoke-GitHub GET $api
if (-not $repository.permissions.push) { throw "This GitHub account may not publish to $repo." }
if ($repository.private) { Write-Warning "$repo is private: the app cannot see its releases until it is public." }

# --- Version ---
$originalProps = [IO.File]::ReadAllText($props)
$current = [regex]::Match($originalProps, '<Version>([^<]+)</Version>').Groups[1].Value
if (-not $Version) {
    $Version = $current
    if (Find-GitHub "$api/git/ref/tags/v$current") {
        $v = [Version]$current
        $Version = "$($v.Major).$($v.Minor).$($v.Build + 1)"
    }
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "The version must look like 1.2.3, not $Version." }
$tag = "v$Version"
if (Find-GitHub "$api/git/ref/tags/$tag") { throw "$tag is already on GitHub." }
$latest = Find-GitHub "$api/releases/latest"
if ($latest -and [Version]$latest.tag_name.TrimStart('v', 'V') -ge [Version]$Version) {
    throw "The latest release, $($latest.tag_name), is not older than $tag. The app would not offer this update."
}

# --- What has changed ---
if ($Notes -and $NotesFile) { throw 'Use either -Notes or -NotesFile.' }
if ($NotesFile) {
    $text = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $NotesFile).ProviderPath)
}
else {
    if (-not $Notes -and -not [Console]::IsInputRedirected) {
        Write-Host "What has changed in $Version? One item per line, an empty line ends."
        $Notes = @(while ($line = Read-Host '-') { $line })
    }
    $text = if ($Notes.Count -gt 1) { ($Notes | ForEach-Object { "- $_" }) -join "`n" } else { "$Notes" }
}
$text = $text.Trim()
if (-not $text) { throw 'No description of the changes. Pass it in -Notes or -NotesFile.' }

# --- Build ---
$zipName = "DTranslate_$tag.zip"
$zip = Join-Path $root "publish/$zipName"
$committed = $false
try {
    if ($Version -ne $current) {
        [IO.File]::WriteAllText($props, $originalProps.Replace("<Version>$current</Version>", "<Version>$Version</Version>"))
    }
    Invoke-Dotnet test $root --nologo
    Invoke-Dotnet publish "$root/src/DTranslate" -c Release -o "$root/publish" --nologo

    $exe = Join-Path $root 'publish/DTranslate.exe'
    $exeVersion = (Get-Item -LiteralPath $exe).VersionInfo.FileVersion
    if ($exeVersion -ne "$Version.0") { throw "The exe has version $exeVersion instead of $Version.0." }
    Get-ChildItem "$root/publish" -Filter 'DTranslate_v*.zip' | Remove-Item
    Compress-Archive -LiteralPath $exe -DestinationPath $zip

    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    Write-Host "`nRelease: $tag ($repo)"
    Write-Host "File:    $zipName, $([Math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)) MB"
    Write-Host "Notes:`n$text`n"
    if ($DryRun) {
        Write-Host 'Everything is ready; nothing was published.'
        return
    }

    if ($Version -ne $current) {
        Invoke-Git commit --quiet -m "Version $Version" -- Directory.Build.props
    }
    $committed = $true
}
finally {
    if (-not $committed) { [IO.File]::WriteAllText($props, $originalProps) }
}
Invoke-Git push --quiet origin $branch
$commit = Invoke-Git rev-parse HEAD

# --- Publish ---
$release = Invoke-GitHub POST "$api/releases" @{
    tag_name         = $tag
    target_commitish = "$commit"
    name             = "DTranslate $Version"
    body             = $text
    draft            = $true
}
try {
    Write-Host 'Uploading...'
    $uploadUrl = $release.upload_url -replace '\{.*$', ''
    $asset = Invoke-RestMethod -Method POST -Uri "${uploadUrl}?name=$zipName" -Headers $headers -InFile $zip -ContentType 'application/zip'
    if ($asset.digest -and $asset.digest -ne "sha256:$hash") { throw 'The uploaded file is damaged: its checksum differs.' }
    $published = Invoke-GitHub PATCH $release.url @{ draft = $false; make_latest = 'true' }
}
catch {
    # It may have been published even if the answer was lost. A finished release is not deleted.
    $state = try { Invoke-GitHub GET $release.url } catch { $null }
    if ($state -and $state.draft) {
        Invoke-GitHub DELETE $release.url | Out-Null
        Write-Warning 'Not published; the draft was deleted. Run the script again.'
    }
    else {
        Write-Warning "Check the release yourself: https://github.com/$repo/releases"
    }
    throw
}
Write-Host "Published: $($published.html_url)"
