# 화면 번역기

화면에 보이는 영어 · 일본어 · 중국어를 읽어서 **원래 자리에 한국어로** 바꿔 보여 주는 Windows 프로그램입니다.
글자 인식과 번역이 모두 내 PC에서 돌아가며, 화면 내용은 밖으로 나가지 않습니다.

> 1단계 시제품입니다. 단축키를 누른 순간의 화면 한 장을 번역합니다.

## 사용법

1. `ScreenTranslate.exe`를 실행합니다. 처음 한 번은 모델 약 2GB를 내려받습니다.
2. "준비됐습니다"가 뜨면 단축키를 씁니다.

| 조작 | 동작 |
|---|---|
| `Ctrl + Alt + T` | 마우스가 있는 모니터 번역 켜기 / 끄기 |
| 번역문에 마우스 올리기 | 원문 보기 |
| `Ctrl + Alt + B` | 마우스가 가리키는 번역을 오역으로 저장 |

창을 닫아도 작업 표시줄 알림 영역에 남아 있습니다. 끝내려면 아이콘을 오른쪽 클릭하세요.

필요 사양: Windows 10 2004 이상(64비트), 메모리 8GB 이상. 그래픽카드(Vulkan)가 있으면 켤 때마다 그래픽카드와 CPU에 짧은 문장을 하나씩 번역시켜 보고 더 빠른 쪽을 씁니다. 쓰는 도중 그래픽카드에 오류가 나거나 게임 등으로 CPU보다 느려지면, 끝난 번역은 두고 나머지를 CPU로 이어서 번역합니다. 그래픽카드가 없으면 CPU로 돌립니다.

## 파일 위치

`%LOCALAPPDATA%\ScreenTranslate`

- `models\` 내려받은 모델
- `feedback.jsonl` 저장한 오역. `corrected`에 올바른 번역을 적으면 파인튜닝 데이터로 쓸 수 있습니다.
- `log.txt` 마지막 실행 기록

## 동작 방식

화면 캡처 → 글자 위치 찾기 → 글자 읽기 → 한국어 제외 → 줄을 문단으로 묶기 → 용어 사전 / 저장된 번역 / 모델 → 원래 자리에 표시

- 짧은 메뉴와 버튼은 [용어 사전](src/ScreenTranslate.Core/Translation/glossary.tsv)에서 바로 바꿉니다.
- 마우스와 가까운 글부터 번역하고, 끝나는 대로 하나씩 표시합니다.

| 폴더 | 내용 |
|---|---|
| `src/ScreenTranslate.Core` | 인식 · 묶기 · 번역 엔진 (운영체제와 무관) |
| `src/ScreenTranslate.App` | Windows 앱: 단축키, 캡처, 투명 창 |
| `src/ScreenTranslate.Cli` | 스크린샷 파일로 엔진을 시험하는 개발용 도구 |
| `tests` | 테스트 |

## 직접 빌드

[.NET 10 SDK](https://dotnet.microsoft.com/download)가 필요합니다.

```bash
dotnet publish src/ScreenTranslate.App -c Release -o publish/ScreenTranslate
```

## 사용한 모델

- 글자 인식: [PP-OCRv6 / PP-OCRv5](https://huggingface.co/PaddlePaddle) (Apache 2.0)
- 번역: [Tencent Hy-MT3](https://huggingface.co/tencent/Hy-MT3-1.8B-GGUF) (Apache 2.0)
