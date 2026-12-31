# USceneGraph

複数のシーンが使う地形や音声を Additive で一度だけ読み込み、最後の利用者が手放すと解放します。Unity の Scene Graph で、**誰が、何のために保持しているか**を再生中に確認できます。

[コード例](#コード例) · [導入手順](#自分のプロジェクトに導入する) · [機能別ガイド](#機能別ガイド) · [MIT](LICENSE)

## サンプルを動かす

1. リポジトリ全体を取得し、Unity Hub で [`samples/SharedHarbor`](samples/SharedHarbor) を開きます。動作確認は Unity 6000.3.21f1 です。
2. **Tools → Shared Harbor → デモシーンを開く** を選び、再生します。
3. **Tools → Shared Harbor → Scene Graph** で `Terrain` を選び、[保持経路を表示](samples/SharedHarbor/Guide/Owners.png) を押します。

[ゲーム画面](samples/SharedHarbor/Guide/Home.png) で **地図で西港を表示** をオフにすると、西港の建物が消えます。東港が使う島と橋は残ります。

| 操作 | 地形を直接保持するシーン | 保持数 |
| --- | --- | ---: |
| 再生直後 | 東港と西港 | 2 |
| [西港の表示をオフ](samples/SharedHarbor/Guide/AfterMap.png) | 東港 | 1 |
| 終了して解放 | なし | 0 |

現在地とクエストは同じ東港を使います。地形までの経路が 3 本あっても、東港から地形への保持は 1 件です。

## コード例

サンプルの [Harbor.asset](samples/SharedHarbor/Assets/Data/Harbor.asset) には、`East` と `West` の必須依存として `Terrain` を登録済みです。次の例は、ほかの利用者がいない状態で実行します。

```csharp
await using var host = catalog.CreateHost();
var east = await host.Root.RunAsync("East", "現在地");
var west = await host.Root.RunAsync("West", "地図");

Debug.Log(host.Runtime.Explain("Terrain").Owners.Count); // 2
await west.DisposeAsync();
Debug.Log(host.Runtime.Explain("Terrain").Owners.Count); // 1
await east.DisposeAsync();
Debug.Log(host.Runtime.Explain("Terrain").Owners.Count); // 0
```

`RunAsync` は起動、`HoldAsync` は先読みです。用途を省略すると呼び出し元のメソッド名がグラフに表示されます。ゲームではホストをセッション中共有し、利用者ごとに `host.Root.CreateChild("Map")` でスコープを分けられます。

[スコープを分けて東港から返す例](samples/SharedHarbor/Assets/Harbor/SharedTerrainExample.cs) · [デモの実装](samples/SharedHarbor/Assets/Harbor/HarborSession.cs) · [操作ガイド](samples/SharedHarbor/README.md)

## 自分のプロジェクトに導入する

1. Package Manager の **Install package from disk** で [`src/package.json`](src/package.json) を選びます。
2. 起動シーンはそのまま残し、[管理対象シーン](src/README.md#プロジェクトへの導入) ごとに **Tools → USceneGraph → アクティブシーンに SceneEntry を作成** を実行して保存します。
3. **Assets → Create → USceneGraph → Scene Catalog** でカタログを作ります。ダブルクリックで [Scene Graph](src/README.md#編集時の準備) を開き、シーンをドロップして必須依存をつなぎます。

## 機能別ガイド

- [画面遷移と先読み](src/Documentation~/navigation.md)
- [ワールドの読み込みとワープ](src/Documentation~/index.md#ワールドの読み込みとワープ)
- [Netcode・EOS とロールバック](src/Documentation~/multiplayer.md) · [予測を取り消す例](samples/SharedHarbor/Assets/Harbor/RollbackHarborExample.cs)
- [別のシーンのコンポーネントを使う](src/README.md#コンポーネントやマネージャーを公開する)
- [複数のシーンをまとめて編集する](src/README.md#作業セットで複数シーンを編集する)

<details>
<summary>開発者向けの資料とテスト</summary>

[Core](src/USceneGraph.Core/README.md) · [設計](docs/superpowers/specs/2026-12-28-uscenegraph-design.md) · [GC 計測](docs/performance.md) · [API リファレンスの生成](docs/api-reference.md) · [Unity のテスト](tests/Unity/README.md) · [検証範囲](docs/release-verification.md)

.NET 9 SDK、Node.js、PowerShell 7.2 以降で、Unity を起動せずにテストとパッケージ検査を実行できます。

```sh
pwsh -File tools/VerifyPackage.ps1
```

作成された `artifacts/ci/SharedHarbor-Unity.zip` は、展開先の `SharedHarbor` だけで開けます。

設計の参考にした [Sumzap Engineering Blog の記事](https://tech.sumzap.co.jp/entry/unity-navigation-framework-design-and-implementation)

</details>
