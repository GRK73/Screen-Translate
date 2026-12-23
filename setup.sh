#!/bin/bash
# 리눅스 GPU 서버용 설치 스크립트입니다. 실행: bash setup.sh
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
export ST_FT_HOME="${ST_FT_HOME:-$here}"
export UV_PROJECT_ENVIRONMENT="$ST_FT_HOME/.venv"
mkdir -p "$ST_FT_HOME"/raw/{train,valid,test}
uv sync --project "$here" --extra gpu
"$ST_FT_HOME/.venv/bin/python" "$here/scripts/fetch.py" --model
