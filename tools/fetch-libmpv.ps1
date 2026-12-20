# Downloads the pinned libmpv build and places libmpv-2.dll under lib\libmpv\x64. The build is one of
# zhongfly/mpv-winbuild, unmodified. Those releases are deleted after about a month, so the archive is kept as an
# asset of a release of this repository, tagged libmpv-<date>.
param([string]$Root = (Split-Path $PSScriptRoot -Parent))

$ErrorActionPreference = 'Stop'
$tag = 'libmpv-2026-12-20'
$asset = 'mpv-dev-x86_64-20261220-git-ec87451370.7z'
$sha256 = 'c23ca5e3469922acfdf59c1e8d9c14f8c68cdf54db594299ab833be0d5055d8c'

$dest = Join-Path $Root 'lib\libmpv\x64'
New-Item -ItemType Directory -Force $dest | Out-Null
$work = Join-Path ([System.IO.Path]::GetTempPath()) "libmpv-$tag"
New-Item -ItemType Directory -Force $work | Out-Null
$archive = Join-Path $work $asset

Invoke-WebRequest "https://github.com/lttstore/BiliNative/releases/download/$tag/$asset" -OutFile $archive
$actual = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $sha256) { throw "SHA256 mismatch for ${asset}: $actual" }

& "$env:SystemRoot\System32\tar.exe" -xf $archive -C $work libmpv-2.dll
Copy-Item (Join-Path $work 'libmpv-2.dll') $dest -Force
Write-Output "libmpv-2.dll -> $dest"
