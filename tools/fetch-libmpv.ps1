# Downloads the pinned libmpv build (zhongfly/mpv-winbuild) and places libmpv-2.dll under lib\libmpv\x64.
param([string]$Root = (Split-Path $PSScriptRoot -Parent))

$ErrorActionPreference = 'Stop'
$tag = '2026-11-15-3d73d07e6c'
$asset = 'mpv-dev-x86_64-20261115-git-3d73d07e6c.7z'
$sha256 = '70eaceeb9164d1faf127a313e67125077ada8682a61b174be12954a5cece4045'

$dest = Join-Path $Root 'lib\libmpv\x64'
New-Item -ItemType Directory -Force $dest | Out-Null
$work = Join-Path ([System.IO.Path]::GetTempPath()) "libmpv-$tag"
New-Item -ItemType Directory -Force $work | Out-Null
$archive = Join-Path $work $asset

Invoke-WebRequest "https://github.com/zhongfly/mpv-winbuild/releases/download/$tag/$asset" -OutFile $archive
$actual = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $sha256) { throw "SHA256 mismatch for ${asset}: $actual" }

& "$env:SystemRoot\System32\tar.exe" -xf $archive -C $work libmpv-2.dll
Copy-Item (Join-Path $work 'libmpv-2.dll') $dest -Force
Write-Output "libmpv-2.dll -> $dest"
