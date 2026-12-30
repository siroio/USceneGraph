# USceneGraph

複数のシーンが同じ地形や音声を安全に共有するための管理基盤です。[USceneGraph.Core](src/USceneGraph.Core/README.md) は **Unity に依存しない .NET Standard 2.1 ライブラリ** です。ローダーを渡すと、所有者別の取得と返却、必須依存の検査、型付き参照の失効、障害時の回収を実行できます。

[Unity Adapter](src/README.md) は **Unity 6000.3 向けのローカル UPM パッケージ** です。実際の Additive ロード、`Hold` と `Run` の切り替え、型付きオブジェクトの共有、外部アンロード後の失効と回収に対応しています。Unity Editor の [Scene Graph](src/README.md) から必須依存と自動先読みを編集し、再生中の参照や保持理由を追跡できます。同じランタイムの上で [画面遷移](src/USceneGraph.Navigation)、[区画のストリーミング](src/USceneGraph.Streaming)、[型付きキー生成と Roslyn 検査](tools/USceneGraph.Analyzers/README.md) を使えます。

**1.0.0-rc.4** の [Navigation Graph](src/Documentation~/navigation.md) は Unity の GraphView と UI Toolkit を使用します。セッションを入れ子にして編集し、登録コードと不足しているビューをまとめて生成できます。複数画面で同じビュークラスを使うこともできます。再生中は入力中の画面、先読み先、保持スコープと解放を待つ理由を追跡できます。

[Editor UI の比較と検証](docs/editor-ui-review.md) に、狭いドックでの表示、設定の場所、再生中の調べ方と実測結果をまとめています。

[Addressables](src/README.md#addressables-のシーンを使う) も任意で使えます。たとえば共通地形は Scene List、東西の区画は Addressables に登録し、同じカタログから取得できます。シーンの保持者や先読みの理由はどちらも Scene Graph で確認できます。既存の Scene List だけの構成もそのまま動きます。

## API リファレンス

[初回の準備](docs/api-reference.md) を済ませて、リポジトリ直下で `python tools/api-docs/build.py` を実行します。`artifacts/reference/index.html` から公開 API と Shared Harbor の使用例を検索できます。Doxygen 1.18.0 と [m.css](https://mcss.mosra.cz/documentation/doxygen/) を使い、GitHub Pages とオフラインで同じ内容を読めます。

## Unity で動かす

- 最初に試すなら [Shared Harbor](samples/SharedHarbor/README.md) を Unity 6000.3.21f1 で開き、**Tools → Shared Harbor → デモシーンを開く** から再生します。東西の港が地形を共有する様子、画面遷移による先読み、保持元と解放を Game ビューと Scene Graph で確認できます。[最小のコード例](samples/SharedHarbor/Assets/Harbor/SharedTerrainExample.cs) だけを読むこともできます。
- 既存プロジェクトには Package Manager の **Install package from disk** から [src/package.json](src/package.json) を指定します。[シーン構成と利用例](src/README.md) を参照してください。
- 開発用の Journey デモと自動検証には [tests/Unity](tests/Unity) を使います。[Verify.ps1](tests/Unity/Verify.ps1) は Windows では検証専用の非入力デスクトップを使用します。[実行方法](tests/Unity/README.md) に、開発中の Editor と分けて試す手順があります。

東西の区画が共通の地形を利用し、常駐の音声も読み込む試験では、起動シーンを含めて 5 シーンが同時に存在します。西区画、東区画、地形を返却しても音声は使用できます。セッション終了後は起動シーンだけが残ります。

ほかのプロジェクト向けにローカル配布用のアーカイブを作る場合は、リポジトリのルートで `npm pack ./src --offline --ignore-scripts` を実行し、生成された `.tgz` を Package Manager の **Install package from tarball** で指定します。

## 開発用デモ Journey を試す

[Bootstrap.unity](tests/Unity/Assets/Scenes/Bootstrap.unity) だけを開いて再生し、**Tools → USceneGraph Demo → Journey** で **デモ開始** を押します。**Scene Graph を開く** でグラフを横に置きます。ゲームに組み込む場合のコードは [導入ガイド](src/Documentation~/index.md) にあります。

| 操作 | 確認すること |
|---|---|
| ホーム → 編成へ | 共通セッション `Lobby` が音声を保持します。西区画 `B` はバトルの候補として先読みされます。 |
| 編成番号を変え、出撃を確認 | 「画面」タブの `Confirm` が入力先です。行を押すと所有スコープをグラフで確認できます。 |
| 確認を開いたまま「西区画へ」 | 「ワールド」タブから `B` の保持元に移れます。東区画 `A` はクエストの `Hold` で残り、共通地形 `Terrain` は一つです。 |
| 出撃 → 編成に戻る | 編成番号が復元されます。バトルを閉じても現在地 `B` は稼働中です。 |
| 終了して解放 | クエストと常駐音を含めて保持を返し、Bootstrap だけに戻ります。 |

Journey の再生中に `DebugOverlay` ノードを選ぶと、**デバッグ追加** と **デバッグ解除** で検証用シーンを開閉できます。Build Profiles の Scene List には登録していません。`EditorDebug` の要求を返しても、ゲーム側が使用中の地形は残ります。

編集時は [Navigation.asset](tests/Unity/Assets/Scenes/Navigation.asset) をダブルクリックして遷移と先読みを編集できます。[WorldMap.asset](tests/Unity/Assets/Scenes/WorldMap.asset) を選ぶと、Scene ビューで区画の移動・サイズ変更、周辺の作業セット作成ができます。[生成プロファイル](tests/Unity/Assets/Fixtures/SceneGeneration.asset) を有効にしている場合は、変更を保存したら Navigation Graph の **C# 生成** で更新してください。サンプルは [生成した画面を登録するコード](tests/Unity/Assets/Fixtures/JourneySession.cs) と [確認ダイアログの引数](tests/Unity/Assets/Fixtures/JourneyParameters.cs) に分かれています。

## 一覧から目的のシーンを探す

1. **Window → USceneGraph → Scene Graph** で [World.asset](tests/Unity/Assets/Scenes/World.asset) を選び、**一覧** を押します。`Area.unity` で検索すると、同名の東区画 `A` と西区画 `B` がパス付きで並びます。
2. `B` をダブルクリックするか、選択して **グラフで表示** を押すと、そのシーンと周辺のつながりを確認できます。もう一度 **一覧** を押すと、元の検索と選択に戻ります。
3. `A` と `B` を複数選択して **作業セットに追加** を押すと、必須の `Terrain` を含む構成を確認できます。シーンを開く操作は別に行います。

## 東西の区画をまとめて編集する

1. [検証プロジェクト](tests/Unity) で [Bootstrap.unity](tests/Unity/Assets/Scenes/Bootstrap.unity) を開き、[WorldEditing.asset](tests/Unity/Assets/Scenes/WorldEditing.asset) をダブルクリックします。Scene Graph の「作業セット」に追加予定のシーンと編集先が表示されます。この時点では Hierarchy の構成は変わりません。
2. **追加で開く** を押すと、東区画 `A`、西区画 `B`、共有する `Terrain` が開きます。`Bootstrap` は残り、編集先は `B` です。先読み候補の `Audio` は開きません。
3. **テスト再生** で編集先の `B` を試せます。再生を停止すると編集していた構成に戻り、**前の構成に戻す…** で追加前の `Bootstrap` だけに戻せます。**切り替える…** を使う場合は、セット外で閉じるシーンを確認できます。

## グラフで先読みを試す

1. [検証プロジェクト](tests/Unity) で [Bootstrap.unity](tests/Unity/Assets/Scenes/Bootstrap.unity) を単独で開き、[World.asset](tests/Unity/Assets/Scenes/World.asset) をダブルクリックします。
2. `A` を選ぶと、詳細の「先読みの見積もり」に `B` と `Audio` の追加見積もりが合計 11 MiB と表示されます。「先読み」の「＋ 追加…」で接続先を検索できます。未登録のシーンもその場で登録して接続できます。深さ・件数・予算は上部の「設定」にあります。
3. `A` の「テスト再生」を押します。`A` と共通地形は稼働し、`B` と `Audio` は自動で `Hold` されます。`B` を選び「ここへ移動」を押すと、先ほど読み込んだ実体がそのまま稼働します。
4. 元の `A` を残したいときは、移動前に `A` で「Hold を追加」を押します。移動後に `A` の保持理由を確認し、「Hold を返却」で解放できます。Unity の再生を停止すると、再生前に選んでいたシーンに戻ります。

[参考記事の自動 Preload](https://tech.sumzap.co.jp/entry/unity-navigation-framework-design-and-implementation#%E8%87%AA%E5%8B%95-Preload) をシーンの共有に適用しています。複数の `Run` の起点から最短距離を計算し、共通の候補は一つの自動 `Hold` で保持します。自動先読みは既定で無効です。

## グラフで解放されない理由を調べる

1. [検証プロジェクト](tests/Unity) で `Assets/Scenes/Bootstrap.unity` を単独で開き、[Town.asset](tests/Unity/Assets/Scenes/Town.asset) をダブルクリックします。 `A` と `B` は `Terrain` を必須とし、`A` の `DoorLink.destination` は `B` の扉を参照します。
2. Play に入り、**Tools → USceneGraph Demo → 1 Start** を選びます。`Terrain` を選択すると、直接の保持元 2 件に対して、`World`、`Quest`、`Map` から来た 3 件の理由が表示されます。**保持経路を表示** で全経路を確認し、`App/Quest` の行の **経路** を押すと、その要求だけを追えます。`Quest` 自身の要求は `Hold` ですが、`World` も `A` を使っている間は `A → Terrain` の要求が `Run` です。**全経路を表示** でほかの保持理由も確認できます。
3. **2 Release World** と **3 Release Map** を順に選ぶと、`App/Quest → A → Terrain` の `Hold` だけが残ります。**4 Release Quest** で監視中の `HUD` を残して地形が解放されます。**5 Stop** で音声を含むデモを終了します。

デモメニューは検証プロジェクト専用です。導入先のゲームでは実際の `UnitySceneHost` を自動検出します。[カタログと参照の設定](src/README.md) と [検証の手順](tests/Unity/README.md) を参照してください。

## Unity なしで動かす

リポジトリのルートで .NET 9 SDK とランタイムを使います。初回はテスト用パッケージの復元が必要です。

```sh
dotnet restore USceneGraph.sln --locked-mode
dotnet test USceneGraph.sln -c Release --no-restore
```

音声シーンをホームとバトルで共有する [SharedAudioTrace](tests/USceneGraph.Core.Tests/ScenarioTests.cs) だけを動かすと、誰が音を稼働・保持しているかを順に表示します。

```sh
dotnet test tests/USceneGraph.Core.Tests -c Release --no-restore --filter "FullyQualifiedName~SharedAudioTrace" --logger "console;verbosity=detailed"
```

```text
observe      | Audio Absent |
home         | Audio Active | Home Run
both         | Audio Active | Battle Run, Home Run
hide home    | Audio Active | Battle Run, Home Hold
exit battle  | Audio Held   | Home Hold
release home | Audio Absent |
```

ホームが画面用の `Run` と復帰用の `Hold` を持っていても、音声側ではホーム1件と数えます。バトルを終了すると音声は停止し、最後の `Hold` を返すと解放されます。監視だけの利用者は音声を保持しません。

## 毎フレームの割り当てを抑える

観測者が一人なら `await world.UpdateAsync(position, timeSeconds)` に直接 `WorldPoint` を渡せます。複数なら `WorldPoint[]` を使い回します。シーンを使い続ける間は取得を保持し、公開物には `SceneHandle<T>.TryGet` でアクセスします。

[計測結果と再現手順](docs/performance.md) に、Unity Player の `GC.Alloc` 件数と .NET の割り当て量、遷移やロードで残るコストをまとめています。

## 配布前の検査

[検証スクリプト](tools/VerifyRelease.ps1) は Windows でコミット済みのソースを別フォルダーに展開し、UPM の tarball と Analyzer の ZIP を作成して、その配布物を Unity で検査します。Windows x64 の IL2CPP も実行するには `-Il2Cpp` を付けます。[検査手順と対応表](docs/release-verification.md) を参照してください。

## 実装と設計資料

1. [Core の使い方とローダー契約](src/USceneGraph.Core/README.md) と [実装に対するテスト](tests/USceneGraph.Core.Tests) を参照できます。
2. [全体設計と 19 の受け入れ条件](docs/superpowers/specs/2026-12-28-uscenegraph-design.md) で UI・ワールド・Editor の役割を確認できます。
3. [Core の所有権と障害復旧](docs/superpowers/specs/2026-12-28-core-ownership-design.md) に、複数の利用者がいるときの保持・停止・解放の例があります。
4. [画面遷移と依存検証](docs/superpowers/specs/2026-12-28-navigation-validation-design.md) で先読みと並行演出、Roslyn の循環検出、実行中の待ち合わせを扱います。
5. [独立した検証モデル](verification/README.md) では、設計上の規則や Roslyn の検査を試せます。

検証モデルの [検査用のシーン一覧](verification/USceneGraph.Specs/Scenes.USceneGraph.additionalfile) の末尾に `requires Terrain Town` を加えてテストすると、試験用の Roslyn 解析器が `Terrain → Town → Terrain` の循環と該当する 2 行を報告します。試した後にその行を外すと、任意参照を残したまま検査が通ります。

## どこから確認するか

| 困っていること | 設計上の方針 | 全体設計 |
|---|---|---|
| シーンをまたいでダイアログを出すと、閉じる操作が実行できない | 全シーンで UI の変更窓口を共有し、表示完了と回答完了を分ける | 第 5 節 |
| 他シーンの扉や音声マネージャを安全に使いたい | 利用中は保持する参照と、存在する間だけ監視する参照を使い分ける | 第 3・4 節 |
| 広いワールドで必要な区画だけ残したい | 周辺区画、転送先、イベントによる固定を別々に追跡する | 第 6 節 |
| 複数シーンをまとめて編集し、特定地点から再生したい | 作業セットと起動設定を分け、編集状態に戻れるようにする | 第 7 節 |
| 解放されないシーンの原因を探したい | 依存先、参照元、実際の保持者をグラフで区別する | 第 7・8 節 |

## 例　港町の区画 A が残っている理由

この説明図では太線は現在の利用者、実線は必須依存、破線は参照を表します。Unity の GraphView では出力ポート名で区別します。

```mermaid
flowchart LR
    P["プレイヤー周辺"] ==>|保持| B["区画 B"]
    Q["クエスト 42"] ==>|イベント中だけ保持| A["区画 A"]
    M["マップ UI"] -.->|宝箱を監視| A
    A -->|必須依存| T["共通地形"]
    B -->|必須依存| T
    App["アプリ"] ==>|起動中保持| S["音声シーン"]
    M -.->|音声サービスを利用| S
```

プレイヤーはすでに B に移動しています。マップは A の宝箱を非表示にします。A をメモリに残しているのはクエストです。クエストが終わると A は解放され、B が使う地形と常駐の音声は残ります。

編集時はグラフの「関連操作 → 必須依存も開く」で、選択したシーンと必須依存を追加で開けます。

設計の出発点は [Sumzap Engineering Blog の Unity ナビゲーション基盤の記事](https://tech.sumzap.co.jp/entry/unity-navigation-framework-design-and-implementation)です。
