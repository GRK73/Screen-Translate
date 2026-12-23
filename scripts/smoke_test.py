"""Runs the whole chain with invented sentences and a tiny random model. It says nothing about quality."""
import json
import os
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

import common
import fetch

EN = ["Save", "Open the settings menu.", "Your changes have been saved.", "Connection lost. Try again?", "New game"]
KO = ["저장", "설정 메뉴를 여세요.", "변경 사항이 저장되었습니다.", "연결이 끊겼습니다. 다시 시도할까요?", "새 게임"]


def run(script, *args):
    subprocess.run([sys.executable, str(Path(__file__).with_name(script)), *map(str, args)], check=True)


def live(kind, source, target):
    return {"contentsIdx": "1", "origin_lang_type": kind, "tc_text": source, "tl_trans_text": target}


def raw_data():
    def pack(split, name, content):
        path = common.RAW / split / name
        path.parent.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(path, "w") as archive:
            archive.writestr("a.json", json.dumps(content, ensure_ascii=False))

    pack("train", "en/TL.zip", [live("EN_TO_KO", f"{e} {i}", f"{k} {i}") for i in range(8) for e, k in zip(EN, KO)]
         + [live("KO_TO_EN", "안녕하세요", "Hello"), live("EN_TO_KO", "Held out", "제외할 문장")])
    pack("train", "ja/TL.zip", {"data": [live("JP_TO_KO", "設定を開く", "설정 열기")]})
    pack("valid", "en/VL.zip", [live("EN_TO_KO", "Held out", "제외할 문장"), live("EN_TO_KO", "Close window", "창 닫기")])
    pack("test", "71411.zip", {"sourceText": "Load game", "targetText": "게임 불러오기",
                               "sourceLanguage": "en", "targetLanguage": "ko"})


def tiny_model(target):
    from transformers import AutoConfig, AutoModelForCausalLM
    shutil.copytree(fetch.tokenizer(), target, ignore=shutil.ignore_patterns(".cache"))
    path = target / "config.json"
    config = json.loads(path.read_text(encoding="utf-8"))
    config.update(hidden_size=64, intermediate_size=128, num_hidden_layers=2, num_attention_heads=4,
                  num_key_value_heads=2, head_dim=16, attention_head_dim=16)
    path.write_text(json.dumps(config), encoding="utf-8")
    AutoModelForCausalLM.from_config(AutoConfig.from_pretrained(target)).save_pretrained(target)
    path.write_text(json.dumps(config), encoding="utf-8")


def check_prompt():
    from transformers import AutoTokenizer
    tokenizer = AutoTokenizer.from_pretrained(fetch.tokenizer())
    chat = [{"role": "user", "content": common.INSTRUCTION + EN[1]}, {"role": "assistant", "content": KO[1]}]
    official = tokenizer.apply_chat_template(chat, tokenize=False).removesuffix("<｜hy_place▁holder▁no▁8｜>")
    ours = common.encode(tokenizer, EN[1], KO[1], 1024)
    assert tokenizer.decode(ours["input_ids"]) == official, "prompt differs from the official chat template"
    assert tokenizer.decode([t for t in ours["labels"] if t >= 0]) == KO[1] + common.END


def main():
    if "ST_FT_SMOKE" not in os.environ:
        fetch.converter()
        fetch.tokenizer()
        with tempfile.TemporaryDirectory(prefix="st-smoke-") as folder:
            # Only the results go to a temporary folder; the converter and tokenizer are reused.
            shutil.copytree(common.MODELS / "Hy-MT3-1.8B-tokenizer", Path(folder) / "models" / "Hy-MT3-1.8B-tokenizer")
            environment = dict(os.environ, ST_FT_HOME=folder, ST_FT_TOOLS=str(common.TOOLS),
                               ST_FT_SMOKE="1", PYTHONUTF8="1")
            sys.exit(subprocess.run([sys.executable, __file__], env=environment).returncode)

    check_prompt()
    raw_data()
    run("prepare_data.py")
    rows = [json.loads(line) for line in (common.DATA / "train.jsonl").read_text(encoding="utf-8").splitlines()]
    assert len(rows) == 41 and not any(row["source"] in ("Held out", "Hello") for row in rows)
    base = common.MODELS / "tiny"
    tiny_model(base)
    run("train.py", "smoke", "--base", base, "--max-steps", 2)
    run("export.py", "smoke", "--base", base)

    file = next((common.RUNS / "smoke").glob("*.gguf"))
    keep = os.environ.get("ST_FT_KEEP_GGUF")
    if keep:
        shutil.copy(file, keep)
    print("SMOKE TEST PASSED")


if __name__ == "__main__":
    main()
