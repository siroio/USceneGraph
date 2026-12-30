"""Doxygen の検査と m.css による C# リファレンスの生成を一度に行う。"""

from hashlib import sha256
import os
from pathlib import Path, PurePosixPath
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory
from urllib.request import urlopen
from zipfile import ZipFile

import csharp
import templates
from verify import verify_site


HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
OUTPUT = ROOT / "artifacts"
TOOLS = OUTPUT / "tools"
REVISION = "0a460a7a9973a41db48f735e7b49e4da9a876325"
SHA256 = "4b8e843bcc6d3ec28e4853b88618aa826316a49b0a8042fc8cb274c9fa8a4d41"


def generator_file(name: str) -> bool:
    """公式サイトやテストデータを展開せず、Doxygen 用ファイルを選ぶ。"""
    path = PurePosixPath(name).relative_to(f"m.css-{REVISION}")
    return path.parent.as_posix() in {
        "css", "documentation", "documentation/templates/doxygen", "plugins",
    } or path.name == "COPYING"


def unpack_theme(work: Path) -> Path:
    """公式の固定リビジョンをキャッシュし、展開前に毎回照合する。"""
    archive = TOOLS / f"mcss-{REVISION}.zip"
    if archive.exists():
        data = archive.read_bytes()
    else:
        url = f"https://codeload.github.com/mosra/m.css/zip/{REVISION}"
        with urlopen(url, timeout=60) as response:
            data = response.read()
    if sha256(data).hexdigest() != SHA256:
        raise ValueError(f"m.css の SHA-256 が一致しません。{archive}")
    if not archive.exists():
        archive.write_bytes(data)
    theme = work / f"m.css-{REVISION}"
    with ZipFile(archive) as files:
        files.extractall(work, members=[name for name in files.namelist() if generator_file(name)])
    return theme


def generate_xml(work: Path) -> None:
    """検査は未記載の型も対象にし、公開データだけを別途生成する。"""
    local = TOOLS / "doxygen-1.18.0" / "doxygen.exe"
    doxygen = os.environ.get("DOXYGEN") or (local if local.is_file() else "doxygen")
    subprocess.run([doxygen, "Doxyfile.check"], cwd=ROOT, check=True)
    config = f'@INCLUDE = Doxyfile\nOUTPUT_DIRECTORY = "{work.relative_to(ROOT).as_posix()}"\n'
    subprocess.run([doxygen, "-"], cwd=ROOT, input=config, encoding="utf-8", check=True)
    csharp.prepare(work / "xml", work / "public")
    settings = (ROOT / "Doxyfile").read_text(encoding="utf-8")
    settings += "\nOUTPUT_DIRECTORY = .\nXML_OUTPUT = public\n"
    (work / "Doxyfile").write_text(settings, encoding="utf-8")


def render(work: Path, theme: Path) -> None:
    """ローカルと CI の両方で m.css の公式ジェネレーターを使う。"""
    local = TOOLS / "mcss-venv" / ("Scripts/python.exe" if os.name == "nt" else "bin/python")
    python = local if local.is_file() else sys.executable
    shutil.copyfile(HERE / "conf.py", work / "conf.py")
    templates.prepare(theme, work / "templates")
    subprocess.run([
        python, "-X", "utf8", theme / "documentation/doxygen.py", "conf.py",
        "--no-doxygen", "--sort-globbed-files", "--templates", "templates",
        "--index-pages", "annotated", "namespaces",
    ], cwd=work, check=True)
    shutil.copyfile(theme / "COPYING", work / "reference/mcss-LICENSE.txt")


def publish_local(work: Path) -> None:
    """検査済みのファイルだけで閲覧用ディレクトリと配布 ZIP を更新する。"""
    site = OUTPUT / "reference"
    previous = work / "previous"
    archive = Path(shutil.make_archive(str(work / "USceneGraph-API"), "zip", work / "reference"))
    if site.exists():
        site.rename(previous)
    try:
        (work / "reference").rename(site)
        archive.replace(OUTPUT / archive.name)
    except OSError:
        if site.exists():
            site.rename(work / "reference")
        if previous.exists():
            previous.rename(site)
        raise
    print(site / "index.html")


def main() -> None:
    """途中で失敗した場合は公開済みのフォルダーを変更しない。"""
    TOOLS.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=OUTPUT, prefix="api-") as directory:
        work = Path(directory)
        theme = unpack_theme(work)
        generate_xml(work)
        render(work, theme)
        verify_site(work / "xml", work / "reference")
        publish_local(work)


if __name__ == "__main__":
    main()
