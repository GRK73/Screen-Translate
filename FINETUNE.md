# Screen-Translate 번역 모델 파인튜닝

Hy-MT3 1.8B 원본을 영어, 일본어, 중국어에서 한국어로 LoRA 학습하고, 앱이 쓰는 Q8 GGUF로 바꾸는 환경입니다.

## 폴더

모두 이 폴더 안에 있습니다. 데이터, 모델, 설치된 도구는 `.gitignore`로 GitHub에서 제외됩니다.

| 위치 | 내용 |
|---|---|
| `raw\train` | 71668, 71670, 71671의 TL.zip |
| `raw\valid` | 같은 데이터의 VL.zip |
| `raw\test` | 71411의 en-ko, jp-ko, zh-ko |
| `raw\open` | 공개 데이터. 저장소에는 없으며 출처와 라이선스는 `MODEL.md`에 있습니다 |
| `data` | 정리된 학습 데이터 |
| `models`, `runs` | 원본 모델, 학습 결과 |
| `.venv`, `tools` | Python 환경, GGUF 변환 도구 |

세 데이터의 파일 이름이 모두 TL.zip이면 서로 덮어쓰지 않게 `raw\train\en\TL.zip`, `raw\train\ja\TL.zip`처럼 하위 폴더를 만들어 넣으세요. `.tar`로 받았다면 먼저 풀어 주세요. `.zip.part0`처럼 나뉜 파일은 자동으로 합칩니다.

## 순서

PowerShell에서 이 폴더를 열고 실행합니다. 스크립트 실행이 막히면 그 창에서 `Set-ExecutionPolicy -Scope Process Bypass`를 먼저 실행하세요.

1. `.\setup.ps1` 환경 설치
2. `.\run.ps1 smoke_test` 가짜 문장과 아주 작은 임의 모델로 전체 과정 점검
3. `.\run.ps1 prepare_data` 데이터 정리. 문장은 화면에 내보내지 않고 개수만 보여 줍니다.
4. `.\run.ps1 fetch --model` 원본 모델 받기 (약 3.6GB)
5. `.\run.ps1 train 실험이름` 학습. NVIDIA GPU가 있으면 GPU로, 없으면 CPU로 실행합니다.
6. `.\run.ps1 export 실험이름` 병합하고 Q8 GGUF로 변환

중단된 학습은 `.\run.ps1 train 실험이름 --resume`으로 이어 갑니다. 학습 값은 `train.toml`에서 바꿉니다. CPU로 할 때는 `prepare_data --max-train 3300`처럼 언어별 개수를 줄이세요. 이 PC에서는 1만 건에 약 12시간으로 추정합니다.

기본으로는 원문이 외국어인 문장만 씁니다. 한국어가 원문인 문장도 방향을 뒤집어 쓰려면 `prepare_data --reverse`를 쓰세요. 검증과 테스트로 고른 원문은 학습에서 자동으로 빠집니다.

## 공개 데이터로 학습하고 비교하기 (2026-12-23에 쓴 방법)

1. `.\run.ps1 prepare_open` 공개 데이터를 골라 `data`에 정리
2. `python scripts/filter_data.py` 원본 모델이 어색하다고 본 쌍을 출처마다 10%씩 제외 (GPU 필요)
3. `python scripts/train.py open1`, `python scripts/export.py open1` 학습하고 Q8로 변환
4. `scripts/CompareModels` 앱의 번역 코드로 Q8 모델을 돌려 번역과 속도 기록
5. `python scripts/score.py baseq8 tunedq8 --comet` 점수 계산 (`unbabel-comet`과 GPU 필요)

튜닝 세기를 절반으로 낮추려면 `runs/open1/adapter`를 `runs/half/adapter`로 복사하고, `adapter_config.json`의 `lora_alpha`를 128에서 64로 바꾼 뒤 `export.py half`를 실행합니다. 결과는 `MODEL.md`에 있습니다.

### 말투 데이터를 더하고 Q4_K_M으로 바꾸기 (2026-12-24, 지금 앱의 모델)

1. `python scripts/make_tone.py 모델 runs/tone2/pairs.jsonl` 말투가 분명한 문장을 만들고 채점 (GPU와 `vllm` 필요)
2. `python scripts/build_tone.py runs/tone2/pairs.jsonl` 걸러서 기존 데이터와 합쳐 `data-tone`에 저장
3. `data-tone`으로 위와 같이 학습하고 세기를 절반으로 낮춰 16비트 GGUF로 병합
4. 학습 문장으로 `llama-imatrix`를 돌린 뒤 `llama-quantize`로 변환. 텐서 형식은 공식 파일에 맞춰 토큰 임베딩과 `ffn_down`은 Q6_K, 어텐션은 Q8_0, `ffn_gate`와 `ffn_up`은 Q4_K

## GPU 컴퓨터에서 학습

Tencent 공식 가이드의 1.8B LoRA 최소 사양은 24GB 이상 GPU 1장입니다(길이 8192 토큰 기준. 이 환경은 `train.toml`의 384 토큰, RTX 4090에서 최대 8.2GB 사용).

- Windows: `.\setup.ps1 -Gpu`
- Linux: `bash setup.sh`. 그다음 `PYTHONUTF8=1 .venv/bin/python scripts/train.py 실험이름`

AI-Hub 데이터는 별도 합의 없이 국외로 반출할 수 없습니다. 서버를 빌린다면 국내에 있는 서버인지, 그 서버에 데이터를 올려도 되는지 AI-Hub에 먼저 확인하세요. 데이터와 `data` 폴더는 GitHub나 채팅에 올리지 마세요.

## 앱과 맞춰야 하는 것

`scripts/common.py`의 프롬프트는 앱의 `LlamaTranslator.cs`와 글자까지 같아야 합니다. 앱의 프롬프트를 바꾸면 여기도 바꾸고 다시 학습해야 합니다.
