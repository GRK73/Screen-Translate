# 환경을 설치합니다. NVIDIA GPU가 있는 컴퓨터에서는: .\setup.ps1 -Gpu
param([switch]$Gpu)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\env.ps1"
New-Item -ItemType Directory -Force "$env:ST_FT_HOME\raw\train", "$env:ST_FT_HOME\raw\valid", "$env:ST_FT_HOME\raw\test" | Out-Null
$extra = if ($Gpu) { 'gpu' } else { 'cpu' }
uv sync --project "$PSScriptRoot" --extra $extra
if ($LASTEXITCODE) { throw "uv sync failed" }
& "$env:UV_PROJECT_ENVIRONMENT\Scripts\python.exe" "$PSScriptRoot\scripts\fetch.py"
if ($LASTEXITCODE) { throw "fetch failed" }
