"""Makes en/ja/zh -> Korean pairs whose tone is known, with an Apache-2.0 model on a GPU (needs vllm).

  python make_tone.py <model> <out.jsonl> [--limit N]

1. write: the model writes a line in the source language and its Korean, for a genre, a scene and a nuance.
2. real: it translates real chat lines (raw/open/colloquial-to-translate*.jsonl.gz) in the same tone.
3. judge: it grades every pair without seeing how it was made; build_tone.py keeps only the good ones.
"""
import argparse
import gzip
import json
import random
import re
from collections import Counter
from pathlib import Path

HERE = Path(__file__).resolve().parent.parent
LANGS = {"en": "영어", "ja": "일본어", "zh": "중국어(간체)"}

# name: (weight, how the Korean must sound, scenes, nuances)
GENRES = {
    "formal": (1.4, "격식 있는 존댓말. 상황에 맞게 '-습니다/-십시오' 또는 공손한 '-요'를 쓰고 절대 반말로 바꾸지 않는다. 상대를 높이는 '-시-', '드리다', '여쭙다' 등을 자연스럽게 쓴다.",
        "호텔 프런트|병원 접수와 진료|은행 창구|고객센터 전화|식당 예약과 주문|회사 회의|상사에게 보고|거래처 방문|면접|학교 상담|교수와 학생|공항과 기내|부동산 계약|법률 상담|공무원 민원|결혼식 축사|장례식 조문|강연과 발표|방송 인터뷰|경찰 조사|이웃 어른과의 대화|백화점 매장|미용실|택배 문의|여행 안내|처음 만난 사이의 인사",
        "완곡한 거절|조심스러운 반대|깊은 사과|감사|정중한 부탁|안내|확인 질문|위로|축하|망설임|에둘러 하는 지적|안심시키기"),
    "casual": (1.2, "친한 사이의 자연스러운 반말('-어/-야/-지/-네/-거든/-잖아'). 번역투 대명사('그는', '당신')를 피하고 실제 한국인이 말하듯 옮긴다.",
        "룸메이트|형제자매|연인|소꿉친구|학교 쉬는 시간|퇴근길|게임하는 중|단톡방|여행 중|술자리|시험 전날|이사하는 날|운동하는 중|요리하는 중|반려동물|쇼핑|병문안|고민 상담|연애 이야기|돈 이야기|약속에 늦음|영화 본 뒤|아르바이트|가족 저녁 식사",
        "비꼼과 반어|장난 섞인 협박|마지못한 승낙|부끄러워 둘러댐|츤데레|투덜거림|놀림|진심 어린 걱정|들뜸|허세|서운함|어이없음|은근한 자랑|화해"),
    "character": (1.6, "인물의 신분과 성격이 드러나는 한국어 말투. 위엄 있는 '-노라/-느냐/-거라', 신하의 '-옵니다/-사옵니다', 무인의 '-소/-오/-겠소', 노인의 '-구먼/-다네/-게나', 거친 '-냐/-다' 등에서 인물에 맞는 것을 골라 끝까지 유지한다. 원문의 옛말투나 특이한 어미(예: 일본어 わし, じゃ, ござる, 중국어 朕, 在下, 本座, 영어 thou)를 평범한 현대어로 뭉개지 않는다.",
        "왕과 황제|신하와 장군|기사|사무라이와 닌자|무협 고수|도사와 승려|마법사|마왕과 악당|귀족 아가씨|집사와 하녀|노인 현자|늙은 어부|해적|산적|용과 요괴|신과 천사|로봇과 인공지능|용병|상인|공주와 왕자|저승사자|시골 할머니|건달|탐정|어린 제자|후궁과 황후|여관 주인|대장장이",
        "위압적인 명령|조롱|충성 맹세|결투 신청|겸손한 자기소개|비장한 각오|훈계|급보|저주|애원|유언|거래 제안|수수께끼 같은 예언|호탕한 웃음|질투|배신"),
    "novel": (0.9, "소설 지문의 문어체 '-다'(과거 '-었다'). 비유와 리듬을 살리고 설명조로 늘이지 않는다.",
        "비 오는 거리|폐가|기차 안|전쟁터|바닷가 마을|겨울 산|시장 골목|병실|학교 옥상|우주선|오래된 서점|이별 장면|추격 장면|어린 시절 회상|새벽 부엌|장례식|성 안의 연회|사막|숲속|범죄 현장",
        "의인화|1인칭 회한|짧게 끊는 긴장|반전|감정을 숨긴 묘사|쓸쓸함|공포|유머|감각 묘사|비유"),
    "paper": (1.2, "학술 논문의 문어체 '-다'('-하였다/-된다/-로 나타났다'). '-습니다'는 절대 쓰지 않고, 그 분야의 정확한 한국어 용어를 쓴다.",
        "기계학습|의학 임상시험|심리학 실험|경제학|재료공학|생태학|언어학|교육학|천문학|화학 합성|역사학|사회학 설문|법학|농학|로봇공학|유전학|기후과학|통계 방법론|철학|간호학|건축|네트워크 보안",
        "연구 목적|방법 서술|통계 결과|한계|선행 연구 비판|단정하지 않는 해석|기여 요약|향후 과제|정의|비교"),
    "news": (0.6, "신문 기사의 보도체 '-다'('-했다/-밝혔다/-전망이다'). 간결하고 출처 표현을 한국 기사처럼 옮긴다.",
        "선거|증시|기업 실적|사건 사고|날씨와 재해|스포츠 경기|국제 외교|과학 발견|문화 행사|교통|의료 정책|노동 분쟁|기술 신제품|재판|지역 소식|환경|교육",
        "소식통 인용|추정과 전망|사실 전달|당사자 반박|숫자 비교|속보|배경 설명"),
    "mail": (1.0, "업무 메일의 격식체('-습니다/-드립니다/-주시기 바랍니다'). 한국 회사에서 실제로 쓰는 표현으로 옮기고 관용 인사말은 직역하지 않는다.",
        "견적 요청|일정 조율|납기 지연|계약 검토|채용 결과|회의록 공유|세금계산서|서비스 장애|협업 제안|퇴사 인사|휴가 안내|행사 초대|자료 요청|환불 처리|가격 인상 통보|기술 지원|보안 점검|출장 준비",
        "인사말|완곡한 독촉|정중한 거절|사과|첨부 안내|감사|재확인|맺음말|양해 요청"),
    "notice": (1.2, "안내문과 설명서의 공손한 문체('-하십시오/-해 주세요/-습니다'). 금지, 경고, 조건의 뜻을 정확히 지킨다.",
        "지하철|엘리베이터|약 복용법|가전제품 설명서|소프트웨어 설치|개인정보 처리|박물관|수영장|호텔 객실|화재 대피|주차장|식품 보관|은행 앱|게임 점검|배송 조회|항공 수하물|캠핑장|실험실 안전|어린이 놀이기구|회원 탈퇴|충전기와 배터리|도서관|공연장",
        "금지|경고|순서 안내|오류 메시지|공손한 요청|조건과 예외|시간 안내|책임 안내"),
    "slang": (1.3, "인터넷 채팅과 SNS의 반말 말투. 속어, 밈, 줄임말은 글자 그대로 옮기지 말고 한국 네티즌이 실제로 쓰는 같은 느낌의 표현(ㅋㅋ, ㄹㅇ, 미쳤다, 킹받네, 레전드, 멘탈 나감 등)으로 옮긴다. 너무 과하게 넣지는 않는다.",
        "게임 방송 채팅|아이돌 팬 계정|스포츠 중계 채팅|음식 사진|출근길 트윗|신작 게임 후기|고양이 영상 댓글|드라마 실시간 반응|시험 망함|밤샘|주식|패션|요리 실패|새 폰|버그 난 게임|온라인 매칭|여행 사진|밈 계정|헬스|연애 썰",
        "극찬|자조|놀림|도발|황당함|덕질|하소연|웃겨 죽겠음|부러움|반어|응원"),
    "idiom": (1.5, "원문에 관용구, 속담, 사자성어, 유행하는 비유 표현이 반드시 하나 들어간다. 글자 그대로가 아니라 뜻이 통하는 한국어 관용구나 자연스러운 말로 옮긴다. 말투(반말, 존댓말, '-다')는 원문의 관계와 상황에 맞춘다.",
        "직장|가족|학교|장사|정치 뉴스|연애|운동 경기|건강|여행|돈 문제|소문|실수|오랜 친구|경쟁|날씨|이웃|요리|창업|게임|육아",
        "충고|비꼼|한탄|칭찬|경고|체념|격려|놀람|핀잔|변명|자랑"),
    "ad": (0.5, "광고와 홍보 문구. 짧고 리듬 있게, 한국 광고처럼 '-세요', 명사형, 반말 중 어울리는 것을 쓰고 한 문구 안에서 말투를 섞지 않는다.",
        "커피|운동화|여행사|스마트폰|게임 출시|온라인 강의|화장품|배달 앱|자동차|침대|서점|영화|헬스장|은행 카드|편의점|전시회",
        "재치 있는 과장|감성|몰아붙이는 짧은 호흡|혜택 강조|질문으로 시작|말장난"),
}
LENGTHS = ["짧은 한 문장", "짧은 한 문장", "보통 길이의 한두 문장", "보통 길이의 한두 문장", "두세 문장"]
PER = 8

WRITE = """당신은 {name} 원어민 작가이자 한국어 전문 번역가입니다. 화면 번역기의 학습용 예문을 만듭니다.

장면: {scene}
뉘앙스: {nuance}
길이: {length}

{name} 원문 {n}개를 쓰고 각각 한국어로 옮기세요.
- 원문은 {name} 원어민이 실제로 쓰는 자연스러운 글이어야 합니다. 한국어를 번역한 듯한 글은 안 됩니다.
- {n}개는 상황, 인물, 문장 구조, 첫 단어가 서로 달라야 하며, 뻔한 예문은 피하세요.
- 한국어 문체: {style}
- 뜻을 빼거나 더하지 말고, 뉘앙스까지 옮기세요. 한국어만 읽어도 자연스러워야 합니다.
- 설명, 괄호 주석, 말하는 사람 이름은 넣지 마세요. 실존 인물과 실제 상표 이름은 쓰지 마세요.

JSON 배열만 출력하세요: [{{"s": "{name} 원문", "k": "한국어"}}, ...]"""

REAL = """다음은 인터넷 채팅과 댓글에서 가져온 {name} 글입니다. 한국 네티즌이 실제로 쓰는 자연스러운 한국어로 옮기세요.
- 속어, 밈, 사투리, 줄임말은 글자 그대로가 아니라 뜻과 느낌이 같은 한국어로 옮깁니다.
- 말투: {style}
- 뜻을 빼거나 더하지 마세요. 오타투성이거나 앞뒤 맥락 없이는 뜻을 알 수 없는 글은 "k"를 빈 문자열로 두세요.

{lines}

JSON 배열만 출력하세요: [{{"n": 번호, "k": "한국어"}}, ...]"""
STYLES = {"open2ch": "일본 익명 게시판의 사투리 섞인 가벼운 반말. 한국 커뮤니티의 가벼운 반말로 옮긴다.",
          "lccc": "중국 SNS 친구 사이의 가벼운 대화. 자연스러운 반말로 옮긴다. 원문이 您을 쓰면 존댓말로 옮긴다.",
          "goemotions": "레딧 댓글. 가벼운 반말로 옮긴다. 정중한 부탁이나 감사는 존댓말로 옮겨도 된다."}

JUDGE = """화면 번역기의 학습용 문장을 검수합니다. 한국인 독자의 눈으로 엄격하게 채점하세요.

{lines}

각 번호마다 0~5점:
- m: 뜻이 정확한가 (빠짐, 더해짐, 관용구나 속어의 직역은 크게 감점)
- t: 원문의 높임, 신분, 문체가 한국어에 그대로 살아 있는가 (존댓말 원문이 반말이 되거나 말투가 섞이면 0~2점)
- f: 한국인이 실제로 쓰는 자연스러운 문장인가 (번역투, 어색한 단어, 맞춤법 오류는 감점)

JSON 배열만 출력하세요: [{{"n": 번호, "m": 점수, "t": 점수, "f": 점수}}, ...]"""


def objects(text):
    """Reads a JSON array, or whatever complete objects it holds when the array is broken."""
    found = []
    for part in re.findall(r"\{[^{}]*\}", text):
        try:
            found.append(json.loads(part))
        except json.JSONDecodeError:
            pass
    return found


def write_requests(rng, total):
    weight = sum(genre[0] for genre in GENRES.values())
    for name, (share, style, scenes, nuances) in GENRES.items():
        for lang in LANGS:
            for _ in range(round(total * share / weight / 3 / PER)):
                scene, nuance = rng.choice(scenes.split("|")), rng.choice(nuances.split("|"))
                yield ({"genre": name, "lang": lang, "scene": scene, "nuance": nuance},
                       WRITE.format(name=LANGS[lang], scene=scene, nuance=nuance, length=rng.choice(LENGTHS), n=PER, style=style))


def real_requests(rng, each):
    rows = {}
    for file in ("colloquial-to-translate", "colloquial-to-translate-hf"):
        with gzip.open(HERE / "raw/open" / f"{file}.jsonl.gz", "rt", encoding="utf-8") as lines:
            for line in lines:
                row = json.loads(line)
                if row["origin"] in STYLES and 6 <= len(row["src"]) <= 200:
                    rows.setdefault(row["origin"], []).append(row)
    for origin, found in rows.items():
        found = rng.sample(found, min(each, len(found)))
        for start in range(0, len(found), PER):
            part = found[start:start + PER]
            lang = part[0]["src_lang"]
            lines = "\n".join(f"{i}. {row['src']}" for i, row in enumerate(part, 1))
            yield ({"genre": "real", "origin": origin, "lang": lang, "lines": [row["src"] for row in part]},
                   REAL.format(name=LANGS[lang], style=STYLES[origin], lines=lines))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("model")
    parser.add_argument("out", type=Path)
    parser.add_argument("--written", type=int, default=44000)
    parser.add_argument("--real", type=int, default=5000, help="lines per source of real chat")
    parser.add_argument("--memory", type=float, default=0.92)
    args = parser.parse_args()
    from vllm import LLM, SamplingParams
    llm = LLM(args.model, max_model_len=4096, gpu_memory_utilization=args.memory, max_num_seqs=256,
              limit_mm_per_prompt={"image": 0, "audio": 0, "video": 0}, trust_remote_code=False)
    rng = random.Random(20261224)

    def ask(prompts, temperature):
        outs = llm.chat([[{"role": "user", "content": prompt}] for prompt in prompts],
                        SamplingParams(temperature=temperature, top_p=0.95, max_tokens=2000, seed=1),
                        chat_template_kwargs={"enable_thinking": False})
        return [out.outputs[0].text for out in outs]

    asked = [*write_requests(rng, args.written), *real_requests(rng, args.real)]
    rows = []
    for (info, _), text in zip(asked, ask([prompt for _, prompt in asked], 1.0)):
        for item in objects(text):
            korean = item.get("k")
            source = item.get("s")
            if "lines" in info:
                n = item.get("n")
                source = info["lines"][n - 1] if isinstance(n, int) and 1 <= n <= len(info["lines"]) else None
            if isinstance(source, str) and isinstance(korean, str) and source.strip() and korean.strip():
                rows.append({"lang": info["lang"], "source": " ".join(source.split()), "target": " ".join(korean.split()),
                             "genre": info["genre"], "origin": info.get("origin", "written"),
                             "scene": info.get("scene", ""), "nuance": info.get("nuance", "")})
    print("pairs", len(rows), Counter(row["genre"] for row in rows), flush=True)
    save(args.out, rows)

    # Shuffled, so that one request does not hold eight variants of the same scene.
    rng.shuffle(rows)
    parts = [rows[start:start + 10] for start in range(0, len(rows), 10)]
    prompts = [JUDGE.format(lines="\n\n".join(f"{i}. 원문: {row['source']}\n   한국어: {row['target']}"
                                              for i, row in enumerate(part, 1))) for part in parts]
    for part, text in zip(parts, ask(prompts, 0.0)):
        for item in objects(text):
            n = item.get("n")
            if isinstance(n, int) and 1 <= n <= len(part) and all(isinstance(item.get(k), (int, float)) for k in "mtf"):
                part[n - 1]["grade"] = [item[k] for k in "mtf"]
    save(args.out, rows)
    print("graded", sum("grade" in row for row in rows), Counter(tuple(row.get("grade", [])) for row in rows).most_common(12))


def save(path, rows):
    with path.open("w", encoding="utf-8", newline="\n") as out:
        for row in rows:
            out.write(json.dumps(row, ensure_ascii=False) + "\n")


if __name__ == "__main__":
    main()
