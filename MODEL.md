# 번역 모델: Hy-MT3-1.8B-half-Q8_0.gguf

앱의 기본 번역 모델입니다. Tencent의 [Hy-MT3-1.8B](https://huggingface.co/tencent/Hy-MT3-1.8B)(Apache License 2.0)를 이 프로젝트에서 고친 것이며, Tencent가 만들거나 보증한 모델이 아닙니다. 모델 가중치는 원본과 같은 Apache License 2.0으로 배포합니다.

[내려받기](https://github.com/GRK73/Screen-Translate/releases/tag/model-1) (1.9GB). 앱은 처음 켤 때 자동으로 받습니다.

## 원본에서 바꾼 것

- 영어, 일본어, 중국어를 한국어로 옮기는 문장 175,108쌍으로 LoRA(rank 64, alpha 128) 학습했습니다.
- 학습 결과를 절반의 세기(alpha 64)로 원본에 합치고, llama.cpp의 Q8_0 GGUF로 바꿨습니다.
- 학습 방법은 [FINETUNE.md](FINETUNE.md)에 있습니다.

## 원본과 비교

같은 Q8 형식으로 앱의 번역 코드에서 쟀습니다. COMET은 100점 만점이고 높을수록 좋습니다.

| 시험 | 원본 | 이 모델 |
|---|---|---|
| 앱 문구·일상 문장 1,200개 (COMET) | 89.04 | 90.24 |
| 일반 글 3,880개 (COMET) | 82.78 | 82.96 |

일반 글에서는 존댓말을 반말로 옮기는 일이 원본보다 늘었습니다. 속도는 원본과 같습니다.

## 학습 데이터

학습 데이터 자체는 배포하지 않습니다. 평가용 문장은 학습에 쓰지 않았습니다. 중복, 미번역, 의미가 크게 다른 쌍을 빼고 줄바꿈과 단축키 표시를 정리했습니다. 라이선스는 각 배포 페이지의 표시를 따랐습니다.

| 출처 | 라이선스 | 학습에 쓴 쌍 | 원본 |
|---|---|---|---|
| tatoeba | CC-BY-2.0-FR | 21,822 | https://downloads.tatoeba.org/exports/ (2026-12-22) |
| koko-korean-5k | CC-BY-4.0 | 18,375 | HF jaylee8864/korean-vocabulary-5000 @ 192de40159 |
| massive | CC-BY-4.0 | 17,915 | https://github.com/alexa/massive (MASSIVE 1.0) |
| unciv | MPL-2.0 | 14,150 | https://github.com/yairm210/unciv @ c9cae270a7 |
| goemotions-ko | Apache-2.0 | 13,578 | HF Horizon-Labs/go-emotions-multilingual @ cc727546c7 |
| vscode | MIT | 10,662 | https://github.com/microsoft/vscode-loc @ 08d3d9bcc3 |
| firefox | MPL-2.0 | 9,839 | https://github.com/mozilla-l10n/firefox-l10n @ b3cd6219ac |
| rocket.chat | MIT | 9,045 | https://github.com/rocketchat/rocket.chat @ 940bdfd1cd |
| home-assistant | Apache-2.0 | 8,950 | PyPI: home_assistant_frontend-20260128.6, homeassistant-2026.2.3 |
| pontoon | MPL-2.0 | 8,880 | https://pontoon.mozilla.org 한국어 번역 메모리 (2026-12-22) |
| civil-comments-ko | CC0-1.0 | 8,846 | HF Horizon-Labs/civil-comments-multilingual @ 46a1a1b77c |
| bluesky | MIT | 8,047 | https://github.com/bluesky-social/social-app @ e7fde45987 |
| globalvoices | CC-BY-3.0 | 6,759 | OPUS GlobalVoices v2018q4 |
| godot | MIT | 6,021 | https://github.com/godotengine/godot-editor-l10n @ 3a8f95561c |
| omnil2l | CC-BY-4.0 | 2,561 | HF kalixlouiis/OmniL2L @ ccf24d1335 |
| playnite | MIT | 2,195 | https://github.com/josefnemec/playnite @ 868b7cff3e |
| zulip | Apache-2.0 | 2,082 | https://github.com/zulip/zulip @ ed7ce2db41 |
| firefox-android | MPL-2.0 | 1,348 | https://github.com/mozilla-l10n/android-l10n @ dcc8e6c097 |
| django_oscar | BSD-3-Clause | 1,131 | PyPI: django_oscar-4.2.1 |
| wagtail | BSD-3-Clause | 572 | PyPI: wagtail-8.1.1 |
| ms-terminal | MIT | 509 | https://github.com/microsoft/terminal @ 0d7bbd04b4 |
| tenegram-ui | CC-BY-4.0 | 495 | HF Schtumpfnagel/tenegram-multilingual-ui @ 33db160f72 |
| airflow | Apache-2.0 | 374 | PyPI: apache_airflow_core-3.4.1 |
| ms-calculator | MIT | 331 | https://github.com/microsoft/calculator @ e6b8a4e94b |
| django_cms | BSD-3-Clause | 305 | PyPI: django_cms-5.1.3 |
| django_allauth | MIT | 264 | PyPI: django_allauth-65.23.3 |
| flask_appbuilder | BSD-3-Clause | 52 | PyPI: flask_appbuilder-5.3.1 |

goemotions-ko와 civil-comments-ko의 한국어는 Qwen3.8-27B가 번역한 것입니다.
