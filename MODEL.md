# 번역 모델: Hy-MT3-1.8B-tone-Q4_K_M.gguf

앱의 기본 번역 모델입니다. Tencent의 [Hy-MT3-1.8B](https://huggingface.co/tencent/Hy-MT3-1.8B)(Apache License 2.0)를 이 프로젝트에서 고친 것이며, Tencent가 만들거나 보증한 모델이 아닙니다. 모델 가중치는 원본과 같은 Apache License 2.0으로 배포합니다.

[내려받기](https://github.com/GRK73/Screen-Translate/releases/tag/model-2) (1.35GB). 앱은 처음 켤 때 자동으로 받습니다. 0.1 버전이 쓰던 Q8 모델은 [model-1](https://github.com/GRK73/Screen-Translate/releases/tag/model-1)에 있습니다.

## 원본에서 바꾼 것

- 영어, 일본어, 중국어를 한국어로 옮기는 문장 약 22만 쌍으로 LoRA(rank 64, alpha 128) 학습했습니다. 이전 모델의 데이터에 대사, 메일, 논문, 안내문, SNS처럼 말투가 분명한 문장 약 4만 7천 쌍을 더했습니다.
- 학습 결과를 절반의 세기(alpha 64)로 16비트 원본에 합치고, 학습 문장으로 만든 중요도 행렬(imatrix)을 써서 llama.cpp의 Q4_K_M GGUF로 바꿨습니다. 텐서별 형식은 Tencent의 공식 Q4_K_M과 같습니다.
- 학습 방법은 [FINETUNE.md](FINETUNE.md)에 있습니다.

## 비교

앱의 번역 코드로 CPU에서 쟀습니다. COMET은 100점 만점이고 높을수록 좋습니다. 말투는 직접 쓴 240문장을 모델 이름을 가리고 AI가 채점한 값이며, 사람이 평가한 것이 아닙니다.

| 시험 | 원본 Q8 | 이전 모델 (Q8) | 이 모델 (Q4_K_M) |
|---|---|---|---|
| 앱 문구·일상 문장 400개 (COMET) | 89.34 | 90.34 | 90.32 |
| 일반 글 1,000개 (COMET) | 82.45 | 82.72 | 82.77 |
| 말투 240문장 (6점 만점) | - | 4.82 | 4.98 |
| 글 60개 번역 시간 | - | 63.7초 | 36.6초 |
| 실제 앱, 글 하나 번역 완료 | - | 2.0초 | 1.7초 |
| 실제 앱, 글 6개 번역 완료 | - | 8.1초 | 6.1초 |

60개는 네 번, 실제 앱은 세 번씩 번갈아 잰 중간값입니다. GPU 속도는 따로 재지 않았습니다. 같은 스레드 수로 비교하면 이전 모델보다 약 28% 빠릅니다. 업무 메일, 안내문, SNS 말투는 이전 모델보다 나아졌고 친구 대사, 뉴스, 관용구는 조금 나빠졌습니다. 인터넷 속어와 관용구는 아직 자주 틀립니다.

## 학습 데이터

학습 데이터 자체는 배포하지 않습니다. 평가용 문장은 학습에 쓰지 않았습니다. 중복, 미번역, 의미가 크게 다른 쌍을 빼고 줄바꿈과 단축키 표시를 정리했습니다. 라이선스는 각 배포 페이지의 표시를 따랐습니다.

| 출처 | 라이선스 | 학습에 쓴 쌍 | 원본 |
|---|---|---|---|
| tone-written | Apache-2.0 | 36,915 | Gemma 4 26B-A4B가 원문과 한국어를 함께 작성 |
| tatoeba | CC-BY-2.0-FR | 21,303 | https://downloads.tatoeba.org/exports/ (2026-12-22) |
| koko-korean-5k | CC-BY-4.0 | 17,747 | HF jaylee8864/korean-vocabulary-5000 @ 192de40159 |
| massive | CC-BY-4.0 | 16,937 | https://github.com/alexa/massive (MASSIVE 1.0) |
| unciv | MPL-2.0 | 14,147 | https://github.com/yairm210/unciv @ c9cae270a7 |
| goemotions-ko | Apache-2.0 | 13,545 | HF Horizon-Labs/go-emotions-multilingual @ cc727546c7 |
| vscode | MIT | 10,659 | https://github.com/microsoft/vscode-loc @ 08d3d9bcc3 |
| firefox | MPL-2.0 | 9,835 | https://github.com/mozilla-l10n/firefox-l10n @ b3cd6219ac |
| rocket.chat | MIT | 9,043 | https://github.com/rocketchat/rocket.chat @ 940bdfd1cd |
| home-assistant | Apache-2.0 | 8,949 | PyPI: home_assistant_frontend-20260128.6, homeassistant-2026.2.3 |
| pontoon | MPL-2.0 | 8,880 | https://pontoon.mozilla.org 한국어 번역 메모리 (2026-12-22) |
| civil-comments-ko | CC0-1.0 | 8,842 | HF Horizon-Labs/civil-comments-multilingual @ 46a1a1b77c |
| bluesky | MIT | 8,044 | https://github.com/bluesky-social/social-app @ e7fde45987 |
| globalvoices | CC-BY-3.0 | 6,742 | OPUS GlobalVoices v2018q4 |
| godot | MIT | 6,021 | https://github.com/godotengine/godot-editor-l10n @ 3a8f95561c |
| tone-lccc | MIT | 3,665 | 원문은 HF silver/lccc @ 5bd582fa28, 한국어는 Gemma 4 26B-A4B |
| tone-open2ch | Apache-2.0 | 3,492 | 원문은 https://github.com/1never/open2ch-dialogue-corpus @ a8ccdf2cff, 한국어는 Gemma 4 26B-A4B |
| tone-goemotions | Apache-2.0 | 3,367 | 원문은 HF google-research-datasets/go_emotions @ add492243f, 한국어는 Gemma 4 26B-A4B |
| omnil2l | CC-BY-4.0 | 2,547 | HF kalixlouiis/OmniL2L @ ccf24d1335 |
| playnite | MIT | 2,195 | https://github.com/josefnemec/playnite @ 868b7cff3e |
| zulip | Apache-2.0 | 2,080 | https://github.com/zulip/zulip @ ed7ce2db41 |
| firefox-android | MPL-2.0 | 1,346 | https://github.com/mozilla-l10n/android-l10n @ dcc8e6c097 |
| django_oscar | BSD-3-Clause | 1,131 | PyPI: django_oscar-4.2.1 |
| wagtail | BSD-3-Clause | 572 | PyPI: wagtail-8.1.1 |
| ms-terminal | MIT | 509 | https://github.com/microsoft/terminal @ 0d7bbd04b4 |
| tenegram-ui | CC-BY-4.0 | 494 | HF Schtumpfnagel/tenegram-multilingual-ui @ 33db160f72 |
| airflow | Apache-2.0 | 374 | PyPI: apache_airflow_core-3.4.1 |
| ms-calculator | MIT | 331 | https://github.com/microsoft/calculator @ e6b8a4e94b |
| django_cms | BSD-3-Clause | 305 | PyPI: django_cms-5.1.3 |
| django_allauth | MIT | 264 | PyPI: django_allauth-65.23.3 |
| flask_appbuilder | BSD-3-Clause | 52 | PyPI: flask_appbuilder-5.3.1 |

goemotions-ko와 civil-comments-ko의 한국어는 Qwen3.8-27B가 번역한 것입니다. 이름이 tone으로 시작하는 쌍은 [Gemma 4 26B-A4B](https://huggingface.co/google/gemma-4-26B-A4B-it)(Apache-2.0)로 만들고, 같은 모델로 채점해 점수가 낮은 것을 뺐습니다.
