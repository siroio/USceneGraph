# API リファレンスの生成と公開

C# の XML ドキュメントコメントと [API ガイド](api.md) を、[Doxygen 1.18.0](https://www.doxygen.nl/download.html) と [m.css](https://mcss.mosra.cz/documentation/doxygen/) で検索可能な HTML にします。Core、Navigation、Streaming、Unity、Editor、任意の連携、Roslyn アナライザー、Shared Harbor の公開 API が対象です。Unity の起動や参照 DLL の用意は不要です。

## すぐに読む

手元の `artifacts/reference/index.html` を開きます。共有するときは `artifacts/USceneGraph-API.zip` を渡します。受け取った側はフォルダー全体を展開して `index.html` を開くと、オフラインでも検索できます。

**型一覧** から `SceneScope` を開くか、検索欄に `RunAsync` や `HoldAsync` と入力すると、引数や返却方法を確認できます。検索欄は `T` キーでも開けます。

## 初回の準備

Python 3.12 と Doxygen 1.18.0 を使います。Windows は公式の x64 ZIP に含まれる `doxygen.exe` を `artifacts/tools/doxygen-1.18.0/` に置けます。ほかの場所にある場合は、環境変数 `DOXYGEN` に実行ファイルの絶対パスを指定するか、PATH にある `doxygen` を使います。1.13.1 では `Screen<T>` と `Screen<T, TResult>` が同じページにまとまるため、公開用と同じ版を推奨します。

リポジトリ直下で [Python の依存パッケージ](../tools/api-docs/requirements.txt) を仮想環境に入れます。

### Windows / PowerShell

```powershell
python -m venv artifacts/tools/mcss-venv
.\artifacts\tools\mcss-venv\Scripts\python.exe -m pip install --only-binary=:all: -r tools/api-docs/requirements.txt
```

### macOS / Linux

```sh
python3 -m venv artifacts/tools/mcss-venv
artifacts/tools/mcss-venv/bin/python -m pip install --only-binary=:all: -r tools/api-docs/requirements.txt
```

## 更新する

```sh
python tools/api-docs/build.py
```

`python3` で Python を起動する環境では `python3 tools/api-docs/build.py` とします。初回は [公式の m.css](https://github.com/mosra/m.css/commit/0a460a7a9973a41db48f735e7b49e4da9a876325) を取得します。以後は `artifacts/tools` の ZIP を SHA-256 で照合して再利用します。数式を使っていないため、数式描画ツールの `Warning: libgs not found` が出ても Ghostscript の追加は不要です。

1. [生成スクリプト](../tools/api-docs/build.py) が [Doxyfile.check](../Doxyfile.check) で公開型や引数などの説明漏れを検査し、[Doxyfile](../Doxyfile) から XML を生成します。
2. m.css の Doxygen テーマは C/C++ 向けのため、[変換処理](../tools/api-docs/csharp.py) が公開 API を抽出し、インターフェース、プロパティ、イベント、型引数、継承コメントを描画用に整理します。表示には公式のダークテーマをそのまま使います。C# の宣言と日本語の見出しは生成時にテンプレートで調整します。
3. [出力検査](../tools/api-docs/verify.py) で変換前の XML とページのアンカーを照合し、内部リンクと検索データを確認します。成功すると `artifacts/reference` と `artifacts/USceneGraph-API.zip` を更新します。この二つは生成専用です。

## GitHub Pages に公開する

[API documentation](../.github/workflows/api-docs.yml) は手動実行です。通常の push では公開されません。

1. ワークフローを既定のブランチに反映します。
2. GitHub で **Actions → API documentation → Run workflow** を開きます。初回は公開のチェックを外して実行し、成功した実行の `github-pages` アーティファクトをダウンロードして確認できます。ZIP 内の `artifact.tar` も展開してから `index.html` を開きます。
3. 公開する場合は **Settings → Pages → Build and deployment → Source** で **GitHub Actions** を選びます。
4. 確認したリビジョンで同じワークフローを実行し、**GitHub Pages に公開する** を有効にします。公開用ジョブの出力にサイトの URL が表示されます。

ワークフローは Linux 版の公式配布物を SHA-256 で照合してから実行します。公開権限はデプロイ用ジョブに限ります。バージョンを変更するときは配布 URL、展開パス、[公式のチェックサム](https://www.doxygen.nl/download.html) を一緒に更新します。

## 宣言に残す情報

- 型には役割と寿命、メソッドには操作の結果と副作用、メンバーには単位や未設定時の意味を書きます。
- 引数、型引数、戻り値には `param`、`typeparam`、`returns` を使います。例外や所有権の注意点は `exception` と `remarks` に記載します。
- インターフェースの実装と説明が一致する場合は `<inheritdoc/>` を使います。`partial` で分割した型の説明は一か所に置きます。
- 本文の逐語的な説明は避けます。処理の順序に意味がある場合は、メソッド名と宣言の説明で伝えます。

.NET 用の 3 ライブラリとアナライザーでは、リリースビルド時にも DLL と同じ場所に XML を生成します。`dotnet test USceneGraph.sln -c Release` では、公開メンバーのコメント漏れや引数名の不一致をコンパイラーの警告として検出し、エラーとして扱います。

コメントだけを検査する場合は `doxygen Doxyfile.check` を実行します。警告が出たら、表示されたファイル名と行番号から宣言を修正してください。検査用の `artifacts/reference-check` は GitHub Pages への公開対象から外れます。

詳しい設定は [Doxygen の XML コメント](https://www.doxygen.nl/manual/xmlcmds.html) と [GitHub Pages のワークフロー](https://docs.github.com/en/pages/getting-started-with-github-pages/using-custom-workflows-with-github-pages) を参照してください。
