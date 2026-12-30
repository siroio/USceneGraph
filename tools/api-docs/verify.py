"""公開 API と配布ページの対応を、変換前の Doxygen XML から検査する。"""

from html.parser import HTMLParser
from pathlib import Path
from urllib.parse import unquote, urlsplit
import xml.etree.ElementTree as ET


class Page(HTMLParser):
    """リンク、スクリプト、スタイルシートとページ内の移動先を収集する。"""

    def __init__(self, file: Path):
        """単一の HTML ファイルを読み取り、参照先とアンカーを記録する。"""
        super().__init__()
        self.ids = set()
        self.links = []
        self.feed(file.read_text(encoding="utf-8"))
        self.close()

    def handle_starttag(self, tag, attrs):
        """古い形式の名前付きアンカーにも対応する。"""
        attributes = dict(attrs)
        if attributes.get("id"):
            self.ids.add(attributes["id"])
        if tag == "a" and attributes.get("name"):
            self.ids.add(attributes["name"])
        for key in ("href", "src"):
            if attributes.get(key):
                self.links.append(attributes[key])


def check_links(site: Path, pages: dict[str, Page]) -> int:
    """サブパスへの配置やオフライン閲覧でも解決できるリンクかを調べる。"""
    files = {path.name for path in site.iterdir() if path.is_file()}
    count = 0
    for name, page in pages.items():
        for link in page.links:
            url = urlsplit(link)
            if url.scheme or url.netloc or link in {"#", "#!"}:
                continue
            target = unquote(url.path) or name
            if target not in files:
                raise ValueError(f"{name} → {link}")
            if url.fragment and target in pages and unquote(url.fragment) not in pages[target].ids:
                raise ValueError(f"{name} → {link}")
            count += 1
    return count


def check_api(xml: Path, pages: dict[str, Page]) -> int:
    """公開型、メンバー、列挙値ごとに元の ID でたどれることを確認する。"""
    count = 0
    for item in ET.parse(xml / "index.xml").findall("compound"):
        if item.get("kind") not in {"interface", "class", "struct", "namespace"}:
            continue
        ref = item.get("refid")
        compound = ET.parse(xml / f"{ref}.xml").find("compounddef")
        page = pages.get(f"{ref}.html")
        if compound.get("prot", "public") not in {"public", "protected"}:
            if page:
                raise ValueError(f"非公開型のページがあります。{ref}")
            continue
        if item.get("kind") != "namespace":
            if not page:
                raise ValueError(f"型の説明がありません。{ref}")
            count += 1
        for member in compound.iter("memberdef"):
            if member.get("prot") not in {"public", "protected"}:
                continue
            for symbol in [member, *member.findall("enumvalue")]:
                anchor = symbol.get("id").removeprefix(ref + "_1")
                if not page or anchor not in page.ids:
                    raise ValueError(f"{ref} の {symbol.findtext('name')} へのリンクがありません。")
                count += 1
    return count


def verify_site(xml: Path, site: Path) -> None:
    """テーマ、検索、索引と API 本文を公開前に検査する。"""
    pages = {path.name: Page(path) for path in site.glob("*.html")}
    for index in ("index.html", "annotated.html", "namespaces.html"):
        if index not in pages:
            raise ValueError(f"索引がありません。{index}")
    if "m-dark+documentation.compiled.css" not in pages["index.html"].links:
        raise ValueError("m.css のスタイルシートがありません。")
    if not any(site.glob("searchdata-*.js")):
        raise ValueError("オフライン用の検索データがありません。")
    links = check_links(site, pages)
    symbols = check_api(xml, pages)
    print(f"{len(pages)} pages, {symbols} public symbols, {links} local links")
