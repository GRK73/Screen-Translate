# 데이터, 모델, Python 환경의 위치입니다. 다른 곳에 두려면 ST_FT_HOME을 지정하세요.
if (-not $env:ST_FT_HOME) { $env:ST_FT_HOME = $PSScriptRoot }
$env:UV_PROJECT_ENVIRONMENT = "$env:ST_FT_HOME\.venv"
$env:PYTHONUTF8 = '1'
$env:PYTHONDONTWRITEBYTECODE = '1'
