# USceneGraph Roslyn Analyzer 1.0.0-rc.6

Unity 6000.3 用の任意導入ツール。生成したシーン一覧とゲーム側の C# をコンパイル時に検査する。対象は .NET Standard 2.0、Microsoft.CodeAnalysis.CSharp 4.3.1。DLL 名は追加ファイルの識別に使うため、`USceneGraph.dll` のまま使う。

## Unity への導入

1. 同じ版の USceneGraph UPM パッケージを導入し、管理シーンを Build Profiles の Scene List または任意の Addressables Groups に登録する。Scene Catalog と関連するシーンを保存する。
2. ゲームの実行用 asmdef のフォルダーで **Assets → Create → USceneGraph → Generation Profile** を作成。Catalog と Target Namespace を指定し、Require Analyzer をオフにして保存する。Inspector の **生成** を押し、Unity の再コンパイルを待つ。生成プロファイルはプロジェクト内で一つだけ有効にする。
3. 信頼できる配布元の DLL を Assets の外に展開する。プロファイルの **Analyzer DLL を導入…** で `USceneGraph.dll` を選ぶ。`Assets/USceneGraphAnalyzer/USceneGraph.dll` にコピーし、PluginImporter で通常のプラグインとしての読み込みを無効にし、`RoslynAnalyzer` ラベルを設定する。別のバイナリは自動で上書きしない。
4. 再コンパイル後に **Roslyn の適用範囲を確認** を押す。Assemblies 欄が空なら、Editor コンパイルに含まれる Assets 配下のソースを持つアセンブリを検査する。明示した場合は各アセンブリに DLL と追加ファイルが届いていることを検査する。この欄は導入確認の対象を決める。Unity が DLL を適用する範囲を制限する欄ではない。
5. ビルド時にも必須にするには Require Analyzer と Active For Build を有効にして保存・再生成し、**照合** を実行する。生成物 4 個、各メタファイル、プロファイル、導入した DLL とそのメタファイルをプロジェクトで共有する。生成物は UTF-8 / LF を維持する。Analyzer を外す場合は先に Require Analyzer を解除し、保存・再生成してから Project ウィンドウで DLL を削除する。

## 診断と直し方

| ID | 判定 | 対応 |
|---|---|---|
| USG001 | 必須依存の循環 | 主位置と関連行から閉路をたどり、保持不要な辺を監視に変更するか、共通依存を分ける |
| USG002 | 自分自身への必須依存 | その辺を外す |
| USG003 | 未定義のシーンキー | キー、登録、対象ビルドの定義を照合する |
| USG004 | ライフサイクルでの追加取得、通信に伴う確定・退出・終了待ち | 必須依存は SceneActivation から参照する。対戦の確定と退出はシーンの外で処理する |
| USG005 | 定数指定で管理シーンを直接ロードまたはアンロード | ゲームコードからは SceneScope を通す |
| USG006 | 取得結果の破棄の疑い。警告 | 返却する変数か、明示的な所有スコープで寿命を管理する |
| USG007 | サービスの必須利用者から提供元への保持が不足 | 提供元と必須利用者を確認し、再生成する |
| USG008 | 実行時の待機循環 | Core で登録した待機の経路を確認する。Roslyn の判定対象外 |
| USG009 | 解析入力の不足・重複・形式不正、ビルド時の生成物不一致 | 原本を直して生成し、照合する |

`Generated/Scenes.USceneGraph.additionalfile` の行番号は、Generation Profile の **グラフで表示** から該当シーンへたどれる。原本の変更は Inspector または GraphView から行う。生成物への直接編集は次の生成で失われる。`SceneSources.json` は原本と行番号、`SceneManifest.json` は対象と入力、出力のハッシュを記録する。

Unity の解析ではゲーム側の Assets を対象とし、外部パッケージだけのコンパイルを除外する。USG004 は対象型のメソッドをシンボルで調べる。USG005 は SceneManager に渡す定数のパス、シーン名、ビルド番号と、`Addressables.LoadSceneAsync` に渡す定数の GUID またはアドレスを検査する。アドレスの検査はグループがアドレスをカタログに出力する場合に限る。登録や変更の後は再生成する。ローダーの実装は対象から除外する。USG006 は式文と明示的な破棄が対象。動的な文字列、リフレクション、任意のラッパーを経由する呼び出し、全経路での返却保証は検査できない。実行時の寿命検査と組み合わせる。

## ソースからの作成と検証

リポジトリのルートで実行する。配布するバイナリは `bin/Release/netstandard2.0/USceneGraph.dll` のみ。

```powershell
dotnet restore USceneGraph.sln --locked-mode
dotnet test USceneGraph.sln -c Release --no-restore
$dll = "tools/USceneGraph.Analyzers/bin/Release/netstandard2.0/USceneGraph.dll"
./tests/Unity/Verify.ps1 -AnalyzerOnly -AnalyzerDll $dll
```

最後のコマンドは専用の検証プロジェクトを作り、導入、複数アセンブリへの配布、意図的な USG001〜007・009、修正後の再コンパイルを検査する。Windows で `-WindowsPlayer` を追加すると、古い生成物による実ビルド拒否も検査する。`./tests/Unity/Verify.ps1 -AddressablesOnly -AnalyzerDll $dll` では専用プロジェクトに Addressables を導入し、実際のコンパイラで GUID とアドレスの直接ロードを検査する。
