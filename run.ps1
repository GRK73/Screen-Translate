# 스크립트를 실행합니다. 예: .\run.ps1 prepare_data
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\env.ps1"
$name, $rest = $args
& "$env:ST_FT_HOME\.venv\Scripts\python.exe" "$PSScriptRoot\scripts\$name.py" @rest
exit $LASTEXITCODE
