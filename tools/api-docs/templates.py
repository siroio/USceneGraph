"""m.css の標準テンプレートに日本語の見出しと C# 表記を適用する。"""

from pathlib import Path
import shutil


HEADINGS = {
    "Contents": "目次",
    "Classes": "型一覧",
    "Namespaces": "名前空間",
    "Base classes": "基底型",
    "Derived classes": "派生型",
    "Public types": "公開型",
    "Public variables": "フィールド",
    "Public static variables": "静的フィールド",
    "Constructors, destructors, conversion operators": "コンストラクター・変換",
    "Public functions": "メソッド",
    "Protected functions": "保護されたメソッド",
    "Public static functions": "静的メソッド",
    "Parameters": "引数",
    "Returns": "戻り値",
    "Exceptions": "例外",
    "Enums": "列挙型",
    "Enumerators": "列挙値",
    "Enum documentation": "列挙型の詳細",
    "Function documentation": "メソッドの詳細",
    "Variable documentation": "メンバーの詳細",
}


def localize(source: str) -> str:
    """生成前の見出しにだけ訳語を適用し、API の説明やコード例を保つ。"""
    for label, translation in HEADINGS.items():
        source = source.replace(f">{label}<", f">{translation}<")
    for item in ("class", "compound", "i"):
        source = source.replace(
            "{{ " + item + ".kind }}",
            "{{ 'interface' if " + item + ".url.startswith('interface_') else " + item + ".kind }}",
        )
    for field in (
        "compound.breadcrumb[-1][0]", "i.name", "exception", "param.name", "param.type_name",
        "func.type", "func.name", "var.type", "var.name", "value.name",
    ):
        source = source.replace("{{ " + field + " }}", "{{ WRAP(" + field + ") }}")
    return (
        source.replace('<html lang="en">', '<html lang="ja">')
        .replace('id="m-navbar-brand" class="m-col-t-8 ', 'id="m-navbar-brand" class="m-col-t-7 ')
        .replace("m-col-t-4 m-hide-m m-text-right", "m-col-t-5 m-hide-m m-text-right")
        .replace("joiner('::')", "joiner('.')")
        .replace("::<wbr/>", ".<wbr/>")
        .replace("{{ name }}</a>", "{{ WRAP(name) }}</a>")
        .replace("{{ prefix }}", "{{ WRAP(prefix|replace('::', '.')) }}")
        .replace("{{ class.name }}", "{{ WRAP(class.name|replace('::', '.')) }}")
        .replace("              Reference\n", "              メンバー\n")
        .replace('title="Search"', 'title="検索"')
        .replace(" to search, ", " で検索、")
        .replace(" to close</div>", " で閉じる</div>")
        .replace("Sorry, nothing was found.", "該当する API がありません。")
    )


def prepare(theme: Path, output: Path) -> None:
    """公式の --templates に渡す差分だけを一時ディレクトリへ用意する。"""
    shutil.copytree(Path(__file__).with_name("templates"), output)
    for path in (theme / "documentation/templates/doxygen").glob("*.html"):
        if (output / path.name).exists():
            continue
        source = path.read_text(encoding="utf-8")
        translated = localize(source)
        if translated != source:
            (output / path.name).write_text(translated, encoding="utf-8")
