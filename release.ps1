# Builds ChargeTray and publishes it as a GitHub release (needs the GitHub CLI, gh, signed in).
#   1. bump the version in src\AssemblyInfo.cs
#   2. write what's new into a text file
#   3. powershell -ExecutionPolicy Bypass -File release.ps1 -NotesFile notes.md
# Installed copies find the release on their own and offer the update.
param([Parameter(Mandatory = $true)][string]$NotesFile)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path

& (Join-Path $root 'build.ps1')
$exe = Join-Path $root 'bin\ChargeTray.exe'
$v = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
$ver = "$($v.FileMajorPart).$($v.FileMinorPart).$($v.FileBuildPart)"
$tag = "v$ver"

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null
$setup = Join-Path $dist 'ChargeTray-Setup.exe'
Copy-Item $exe $setup -Force

if (git -C $root tag --list $tag) { throw "Tag $tag already exists: bump the version in src\AssemblyInfo.cs" }
git -C $root tag $tag
git -C $root push origin $tag
gh release create $tag $setup --repo xGRAZx/ChargeTray --title "ChargeTray $ver" --notes-file $NotesFile
if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
Write-Host "Released $tag"
