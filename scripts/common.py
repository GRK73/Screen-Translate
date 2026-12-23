"""Paths and the prompt shared by every script."""
import os
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
HOME = Path(os.environ.get("ST_FT_HOME") or ROOT)
RAW = HOME / "raw"
DATA = HOME / "data"
MODELS = HOME / "models"
RUNS = HOME / "runs"
TOOLS = Path(os.environ.get("ST_FT_TOOLS") or HOME / "tools")

BASE_REPO = "tencent/Hy-MT3-1.8B"
BASE_REVISION = "3e6f986e50bc409f31168973183bf653b236174d"
BASE = MODELS / "Hy-MT3-1.8B"

LLAMA_CPP_REPO = "https://github.com/ggml-org/llama.cpp"
LLAMA_CPP_TAG = "v1.2.0"
LLAMA_CPP = TOOLS / "llama.cpp"

# Must stay identical to PromptStart, Instruction and PromptEnd in the app's LlamaTranslator.cs.
PROMPT_START = "<｜hy_begin▁of▁sentence｜><｜hy_User｜>"
INSTRUCTION = (
    "[Background Information]\n"
    "Text shown on a computer screen: app menus, buttons, web pages, games, chat.\n\n"
    "Please translate the following text into Korean, taking the provided background information into consideration. "
    "Only output the translation.\n\n"
    "[Source Text]\n"
)
PROMPT_END = "<｜hy_Assistant｜>"
END = "<｜hy_place▁holder▁no▁2｜>"


def encode(tokenizer, source, target, max_tokens):
    """Tokenizes in the same pieces as the app. Returns None when the example is too long."""
    def text(value):
        return tokenizer(value, add_special_tokens=False, split_special_tokens=True)["input_ids"]

    prompt = tokenizer(PROMPT_START + INSTRUCTION, add_special_tokens=False)["input_ids"] + text(source)
    prompt.append(tokenizer.convert_tokens_to_ids(PROMPT_END))
    answer = text(target) + [tokenizer.convert_tokens_to_ids(END)]
    if len(prompt) + len(answer) > max_tokens:
        return None
    # The loss covers only the translation and its end token.
    return {"input_ids": prompt + answer, "labels": [-100] * len(prompt) + answer}
