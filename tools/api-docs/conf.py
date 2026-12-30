"""m.css 公式のダークテーマとローカル検索を設定する。"""

from pathlib import Path
import re
from textwrap import dedent
import xml.etree.ElementTree as ET


def wrap_symbol(markup: str) -> str:
    """リンクとコピー時の表記を維持しながら、識別子に折り返し候補を入れる。"""
    parts = re.split(r"(<[^>]+>)", markup)
    boundary = r"(?<=[a-z0-9.])(?=[A-Z])|(?<=&lt;)"
    parts[::2] = [re.sub(boundary, "<wbr>", part) for part in parts[::2]]
    return "".join(parts)


def property_accessors(xml: Path) -> dict[str, str]:
    """型名や検索キーを変えず、プロパティの右側に読み書きの可否を表示する。"""
    accessors = {}
    for file in xml.glob("*.xml"):
        for prop in ET.parse(file).iterfind('.//memberdef[@kind="property"]'):
            parts = []
            for verb in ("get", "set"):
                for modifier in ("", "private", "protected"):
                    if prop.get(f"{modifier}{verb}table") == "yes":
                        parts.append(f"{modifier} {verb};".strip())
                        break
            if parts:
                accessors[prop.get("id").rsplit("_1", 1)[1]] = "{ " + " ".join(parts) + " }"
    return accessors


STYLESHEETS = ["../css/m-dark+documentation.compiled.css"]
WRAP = wrap_symbol
ACCESSORS = property_accessors(Path(__file__).parent / "xml")
LINKS_NAVBAR1 = []
LINKS_NAVBAR2 = [("名前空間", "namespaces", []), ("型一覧", "annotated", [])]
SEARCH_HELP = "型名やメソッド名を入力してください。例 <code>SceneScope</code>、<code>AcquireAsync</code>"
SEARCH_NAME_SIZE_BYTES = 2
M_CODE_FILTERS_PRE = {"C#": dedent}
M_MATH_CACHE_FILE = ""
