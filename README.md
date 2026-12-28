# USceneGraph

複数の Unity シーンで、画面の履歴、共有オブジェクト、広いワールドの読み込みを扱うためのシーン管理基盤。現在は **設計と実行可能な検証モデル** を収録しています。Unity 用のランタイム、UPM パッケージ、Editor 拡張は未実装です。

1. [全体設計と 19 の受け入れ条件](docs/superpowers/specs/2026-12-28-uscenegraph-design.md) で UI・ワールド・Editor の役割を確認できます。
2. [Core の所有権と障害復旧](docs/superpowers/specs/2026-12-28-core-ownership-design.md) に、複数の利用者がいるときの保持・停止・解放の例があります。
3. [画面遷移と依存検証](docs/superpowers/specs/2026-12-28-navigation-validation-design.md) で先読みと並行演出、Roslyn の循環検出、実行中の待ち合わせを扱います。
4. [検証モデルの実行方法と試験範囲](verification/README.md) から、Unity を開かずにルールを確認できます。

```sh
dotnet restore verification/USceneGraph.Specs/USceneGraph.Specs.csproj --locked-mode
dotnet test verification/USceneGraph.Specs/USceneGraph.Specs.csproj -c Release --no-restore
```

[検査用のシーン一覧](verification/USceneGraph.Specs/Scenes.USceneGraph.additionalfile) の末尾に `requires Terrain Town` を加えてテストすると、Roslyn が `Terrain → Town → Terrain` の循環と該当する 2 行を報告します。試した後にその行を外すと、任意参照を残したまま検査が通ります。

## どこから確認するか

| 困っていること | 設計上の方針 | 全体設計 |
|---|---|---|
| シーンをまたいでダイアログを出すと、閉じる操作が実行できない | 全シーンで UI の変更窓口を共有し、表示完了と回答完了を分ける | 第 5 節 |
| 他シーンの扉や音声マネージャを安全に使いたい | 利用中は保持する参照と、存在する間だけ監視する参照を使い分ける | 第 3・4 節 |
| 広いワールドで必要な区画だけ残したい | 周辺区画、転送先、イベントによる固定を別々に追跡する | 第 6 節 |
| 複数シーンをまとめて編集し、特定地点から再生したい | 作業セットと起動設定を分け、編集状態に戻れるようにする | 第 7 節 |
| 解放されないシーンの原因を探したい | 依存先、参照元、実際の保持者をグラフで区別する | 第 7・8 節 |

## 例　港町の区画 A が残っている理由

太線は現在の利用者、実線は必須依存、破線は参照を表します。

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

この関係を Editor でたどり、関係するシーンをまとめて開いて再現できることを目指します。

設計の出発点は [Sumzap Engineering Blog の Unity ナビゲーション基盤の記事](https://tech.sumzap.co.jp/entry/unity-navigation-framework-design-and-implementation)です。
