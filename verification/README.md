# USceneGraph の設計を実行する

Unity を起動せずに、シーンの保持数、状態遷移、依存エラー、画面の切り替え条件を確認するための .NET 9 / NUnit プロジェクト。ローダーの完了順や失敗をテスト側で指定できる。Unity 用パッケージへの参照や Unity のプロジェクト設定変更は不要。

ここでは設計上の規則を独立したモデルで試す。加えて [ProductAnalyzerTests](USceneGraph.Specs/ProductAnalyzerTests.cs) から [配布用 Analyzer](../tools/USceneGraph.Analyzers/README.md) を実行し、シンボル、定数、生成した追加ファイルの診断を検査する。[USceneGraph.Core のライブラリ](../src/USceneGraph.Core/README.md) と [ライブラリに対するテスト](../tests/USceneGraph.Core.Tests) は別に用意している。両方の試験は [ルートの手順](../README.md) で実行できる。

## 実行方法

.NET 9 SDK とランタイムを用意し、リポジトリのルートで実行する。初回は NuGet パッケージの取得が必要。バージョンは [ロックファイル](USceneGraph.Specs/packages.lock.json) で固定している。

```sh
dotnet restore verification/USceneGraph.Specs/USceneGraph.Specs.csproj --locked-mode
dotnet test verification/USceneGraph.Specs/USceneGraph.Specs.csproj -c Release --no-restore
```

港町の保持者だけを確認する場合は次のコマンドを使う。

```sh
dotnet test verification/USceneGraph.Specs/USceneGraph.Specs.csproj -c Release --no-restore --filter "FullyQualifiedName~ExplainTown" --logger "console;verbosity=detailed"
```

```text
A + B | Terrain Active | B@1 Run, A@1 Run
leave A | Terrain Active | B@1 Run, A@1 Hold
leave B | Terrain Held | A@1 Hold
quest complete | Terrain Absent |
```

`A@1` は A のロード世代 1 を表す。A は World と Quest が共有しているが、Terrain に渡す要求は一つ。B からも離れた時点で、A を保持する Quest のために Terrain が残る。行内の保持者の順番は契約に含めない。

## 自分の依存関係で循環を試す

[Scenes.USceneGraph.additionalfile](USceneGraph.Specs/Scenes.USceneGraph.additionalfile) を編集すると、C# を変更せずに検査できる。先頭は `version 1`、次の行からは空白で区切った `scene ID`、`requires 利用側 依存先`、`observe 参照元 参照先`、`route 遷移元 遷移先` を記入する。ID は空白を含まない文字列で、大文字と小文字を区別する。

```sh
dotnet test verification/USceneGraph.Specs/USceneGraph.Specs.csproj -c Release --no-restore --filter "FullyQualifiedName~ValidateEditableCatalog" --logger "console;verbosity=detailed"
```

同梱の例は `Load order: Terrain -> Town` で成功する。末尾に `requires Terrain Town` を一行追加して実行すると、循環を検出して以下の診断とともにテストが失敗する。6 行目を外せば、5 行目の任意参照を残したまま再び通る。

```text
USG001 必須依存が循環しています (Terrain -> Town -> Terrain)  Scenes.USceneGraph.additionalfile  lines 6, 4
```

このファイルは `ValidateEditableCatalog` 用の入力で、他の試験は各ケース固有の定義を使う。Unity のシーンファイルは変更しない。

## 何を試せるか

| 試験 | 内容 | 関連する設計 |
|---|---|---|
| [OwnershipTests](USceneGraph.Specs/OwnershipTests.cs) | 同時取得、待機と発行済みの区別、二重返却、親終了、停止・解放中の再取得、部分失敗、隔離、外部消失 | S1〜S5、W1・W3 のうち Core の規則 |
| [ScenarioTests](USceneGraph.Specs/ScenarioTests.cs) | 港町の追跡、World と Debug の終了後に共有地形が消失して復旧する例、取得と終了の全順序と途中完了の組み合わせ、固定シードのイベント列 | S4、直接の依存元、最終状態、終了後の残存数 |
| [CatalogTests](USceneGraph.Specs/CatalogTests.cs) | 自己依存、閉路、未定義、壊れた定義、ダイヤモンド、許容する往復 | E3 の依存グラフ部分、USG001・002・003・009 |
| [AnalyzerTests](USceneGraph.Specs/AnalyzerTests.cs) | CSharpCompilation に追加ファイルと C# ソースを入力し、実際の Roslyn の診断位置を検査 | USG001 の関連行、USG002・003 の定義位置、USG004 の直接呼び出し、USG009 の欠落・重複 |
| [ProtocolTests](USceneGraph.Specs/ProtocolTests.cs) | 待機の循環、古い実行環境からの通知、先読み破棄中の並行演出、失敗時の候補回収 | USG008、S3・U5 の一部 |
| [ModalGateTests](USceneGraph.Specs/ModalGateTests.cs) | 表示中の再入、回答待ち、同種の重複、古い応答、Reset、要求元の終了と必須シーンの消失の競合 | U1〜U4 のうち確認画面の変更権限と結果 |

[全体設計](../docs/superpowers/specs/2026-12-28-uscenegraph-design.md) の ID は試験が関連する箇所を示す。各 ID に含まれる Unity での動作まで合格したという意味ではない。

### 順序とグラフの網羅範囲

- 4 シーン間の自己辺を除く有向辺は 12 本。全 4,096 グラフで、強連結成分の検出を別方式の推移閉包と照合する。報告された全辺の行番号と方向、非循環時にはロード順を検査する。自己辺は別例で検査する。
- 港町の 3 要求を各一回開始・終了する。開始が終了より先という制約で 90 順序。最初の 5 操作後に処理を完了させるか保留するかを各 2 通りとし、最後は必ず完了させる。計 2,880 通り。途中で終了する未成立の要求は取り消す。
- 別に 64 シード × 128 回の操作選択で、完了の個別配送や重複通知を混ぜる。シードと位置から失敗を再現できる。これらの数は試験内の列挙数で、すべての非同期実行の網羅を意味しない。

### ケースを追加するには

[Model.cs](USceneGraph.Specs/Model.cs) の `Acquire` で要求を作る。`Finish(key, phase, success)` で現在の処理を一つ完了させる。`Operations` から操作を退避して `Complete` で遅延・重複を再現できる。`Drain` は残りをすべて成功完了し、未成立の要求に対して進める仕事がなければ失敗する。権利の状態と `Explain`、`State`、`Loads` を照合する。

[Catalog.cs](USceneGraph.Specs/Catalog.cs) の入力例は [依存検証の仕様](../docs/superpowers/specs/2026-12-28-navigation-validation-design.md) を参照。[ReviewAnalyzer.cs](USceneGraph.Specs/ReviewAnalyzer.cs) は追加ファイルと試験用の型定義を使う解析器。[Protocol.cs](USceneGraph.Specs/Protocol.cs) と [ModalGate.cs](USceneGraph.Specs/ModalGate.cs) は順序の検査に必要なイベントだけを実行する。

## 検証モデルの範囲と Core の検査

[Core 仕様](../docs/superpowers/specs/2026-12-28-core-ownership-design.md) の要求から権利への移行を一つの Ticket、ローダーを同時読込枠 1 の手動イベントで表現する。外部消失は安定状態に注入し、初期化失敗は安全に巻き戻せたものとして扱う。履歴を全件保存し、各操作でグラフを再計算するため、性能比較や実装へのそのままの転用には適さない。

依存先の解放失敗は隔離状態と再取得の可否を検査する。`DisposeAsync` の例外集約、終了待ちとタイムアウト、実際の Unity シーン、MonoBehaviour、スレッドや Task の実行順、画面の描画、Editor と asmdef への導入、アセットからの生成・差分検査、実機負荷は対象外。

[Core の試験](../tests/USceneGraph.Core.Tests) では非同期ローダー、例外集約、期限超過、スレッド間の配送、処理途中の外部消失も検査する。Unity では同じ再現条件を実シーンに適用し、Play Mode とビルドで照合する。
