"""Doxygen の C# XML から m.css 用の公開 API を取り出す。"""

from pathlib import Path
import re
import xml.etree.ElementTree as ET


VISIBLE = {"public", "protected"}
TYPES = {"class", "struct", "interface"}
GROUPS = {"property": "プロパティ", "event": "イベント"}
LABELS = {"templateparam": "型引数", "param": "引数", "exception": "例外"}
NAMESPACES = {
    "USceneGraph": "シーンの共有、所有スコープ、保持理由と解放の状態を管理します。",
    "USceneGraph::Navigation": "画面やモーダルの遷移、戻り値、履歴と先読みを扱います。",
    "USceneGraph::Streaming": "複数の観測点に応じてワールドの区画を読み込み、解放します。",
    "USceneGraph::Multiplayer": "通信ごとの参加者を同じ所有者に結び付け、確定した tick のシーン変更を反映します。",
    "USceneGraph::Unity": "Unity の Additive シーン、カタログと公開オブジェクトを管理します。",
    "USceneGraph::Unity::Editor": "グラフの編集、再生中の追跡とコード生成を Unity Editor に統合します。",
    "USceneGraph::Analyzers": "シーンの依存関係と呼び出し方を Roslyn で検査します。",
    "SharedHarbor": "東港と西港が地形と音声サービスを共有する Unity サンプルです。",
}


def split_inherited_docs(member: ET.Element) -> None:
    """inheritdoc の入れ子になった概要文から引数・戻り値の説明を分離する。"""
    brief = member.find("briefdescription")
    nested = brief.findall("para/para")
    if nested:
        brief[:] = nested[:1]
        member.find("detaileddescription").extend(nested[1:])


def parameter_table(params: ET.Element) -> None:
    """m.css が変数や C# の型引数で扱えない説明を Doxygen の表に直す。"""
    title = LABELS[params.get("kind")]
    items = params.findall("parameteritem")
    params.clear()
    params.tag = "table"
    header = ET.SubElement(params, "row")
    heading = ET.SubElement(header, "entry", thead="yes", colspan="2")
    ET.SubElement(heading, "para").text = title
    for item in items:
        row = ET.SubElement(params, "row")
        key = ET.SubElement(row, "entry", thead="no")
        ET.SubElement(key, "para").text = item.findtext("parameternamelist/parametername")
        value = ET.SubElement(row, "entry", thead="no")
        value.extend(item.find("parameterdescription"))


def adapt_member(member: ET.Element) -> None:
    """検索とアンカーには Doxygen が発行した元のメンバー ID を使う。"""
    split_inherited_docs(member)
    kind = member.get("kind")
    if kind in GROUPS:
        member.set("kind", "variable")
        for params in member.iter("parameterlist"):
            parameter_table(params)
    elif kind == "function" and member.findtext("type", "").startswith("override "):
        member.set("virt", "non-virtual")


def adapt_sections(compound: ET.Element) -> None:
    """非公開メンバーを除外し、プロパティとイベントに個別の見出しを付ける。"""
    for section in compound.findall("sectiondef"):
        for member in section.findall("memberdef"):
            if member.get("prot") in VISIBLE:
                adapt_member(member)
            else:
                section.remove(member)
        if not section.findall("memberdef"):
            compound.remove(section)
        elif section.get("kind") in GROUPS:
            ET.SubElement(section, "header").text = GROUPS[section.get("kind")]
            ET.SubElement(section, "description")
            section.set("kind", "user-defined")


def adapt_generics(compound: ET.Element) -> None:
    """Screen-2-g のような XML 名を Screen<T, TResult> に戻す。"""
    parameters = compound.find("templateparamlist")
    if parameters is not None:
        names = [param.findtext("declname") or param.findtext("type") for param in parameters]
        name = compound.find("compoundname")
        name.text = re.sub(r"-\d+-g$", "", name.text) + "<" + ", ".join(names) + ">"
        compound.remove(parameters)
    for params in compound.findall('.//parameterlist[@kind="templateparam"]'):
        parameter_table(params)


def is_documented(compound: ET.Element) -> bool:
    """外部ライブラリの using だけで出現する空の名前空間を除く。"""
    if compound.get("kind") == "namespace":
        return any(child.tag in {"innernamespace", "innerclass", "sectiondef"} for child in compound)
    return compound.get("prot", "public") in VISIBLE


def prepare(xml: Path, output: Path) -> None:
    """非公開の XML を配布せず、描画用の一時ディレクトリに公開分だけを書き出す。"""
    index = ET.parse(xml / "index.xml")
    contents = {}
    for item in index.findall("compound"):
        if item.get("kind") not in TYPES | {"namespace", "page"}:
            continue
        ref = item.get("refid")
        tree = ET.parse(xml / f"{ref}.xml")
        compound = tree.find("compounddef")
        if not is_documented(compound):
            continue
        compound.attrib.pop("language", None)
        if item.get("kind") == "interface":
            item.set("kind", "class")
            compound.set("kind", "class")
        if item.get("kind") == "namespace":
            brief = compound.find("briefdescription")
            if not len(brief):
                name = compound.findtext("compoundname")
                ET.SubElement(brief, "para").text = NAMESPACES.get(name, name.replace("::", "."))
        adapt_sections(compound)
        adapt_generics(compound)
        contents[ref] = item, tree

    output.mkdir()
    index.getroot()[:] = [item for item, _ in contents.values()]
    index.write(output / "index.xml", encoding="utf-8")
    for ref, (_, tree) in contents.items():
        compound = tree.find("compounddef")
        for child in list(compound):
            if child.get("refid") and child.get("refid") not in contents:
                compound.remove(child)
        tree.write(output / f"{ref}.xml", encoding="utf-8")
