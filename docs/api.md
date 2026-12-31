# USceneGraph API ガイド

USceneGraph は複数の利用者が同じ Unity シーンを使うときに、ロード、起動、停止、解放の順序を管理します。

## 共有と解放

ゲームセッションごとに @ref USceneGraph.Unity.UnitySceneHost "UnitySceneHost" を一つ作り、利用者ごとに @ref USceneGraph.SceneScope "SceneScope" を分けます。カタログの `CreateHost()` で作ったホストの `Root` が起点です。起動は `RunAsync`、先読みは `HoldAsync` を使います。両メソッドを一度だけ `await` して受け取る @ref USceneGraph.SceneLease "SceneLease" は一回分の取得です。利用者が自分の分を返却すると、残った要求のうち最も強いモードに合わせてシーンの状態が変わります。

| 要求 | シーンの状態 |
|---|---|
| Run | ロードしてコンテンツを起動 |
| Hold | ロードしたままコンテンツを停止 |
| None | 進行中の処理が完了すると解放 |

モードを動的に指定する場合や複数の待機を `Task.WhenAll` で束ねる場合は、従来の `AcquireAsync` も使えます。

## 東港と西港が一つの地形を共有する例

@ref SharedHarbor.SharedTerrainExample "SharedTerrainExample" から抜粋した例です。カタログでは両方の港から `Terrain` へ必須依存を設定しています。`show` は地形の状態を受け取る関数です。

@dontinclude SharedTerrainExample.cs
@skip await using var host
@until await west.DisposeAsync();
@line show(host.Runtime.Explain

| 観測した時点 | 地形の直接の保持元 | 地形の実体数 |
|---|---|---|
| 両方の港の取得後 | East と West | 1 |
| 東港を返却した後 | West | 1 |
| 西港も返却した後 | なし | 0 |

この例は、ほかの利用者がシーンを取得していない状態で実行します。サンプルのメイン画面ではクエストも東港を保持するため、プレイヤーが移動しただけでは東港が残る場合があります。

## ロールバック中のシーン変更

@ref USceneGraph.Multiplayer.SceneTimeline "SceneTimeline" に予測を記録し、入力が修正されたら `RollbackFrom` で指定した tick 以降を取り消します。ゲームが確定した範囲だけを `ConfirmThroughAsync` で反映します。

@dontinclude RollbackHarborExample.cs
@skip await using var ports
@until await ports.ConfirmThroughAsync(102);

## 目的から探す

| 目的 | 主な型 |
|---|---|
| 所有権と参照 | @ref USceneGraph.SceneRuntime "SceneRuntime" 、 @ref USceneGraph.SceneScope "SceneScope" 、 @ref USceneGraph.SceneLease "SceneLease" |
| Unity への接続 | @ref USceneGraph.Unity.UnitySceneHost "UnitySceneHost" 、 @ref USceneGraph.Unity.SceneEntry "SceneEntry" 、 @ref USceneGraph.Unity.SceneController "SceneController" |
| 画面とモーダル | @ref USceneGraph.Navigation.NavigationHost "NavigationHost" 、 @ref USceneGraph.Navigation.ScreenContext "ScreenContext" |
| ワールド | @ref USceneGraph.Streaming.WorldStream "WorldStream" 、 @ref USceneGraph.Streaming.WorldIndex "WorldIndex" |
| 対戦と参加者 | @ref USceneGraph.Multiplayer "Multiplayer" の SceneSession と SceneConnections |
| 通信との連携 | @ref USceneGraph.Multiplayer.NetcodeScenes "NetcodeScenes" 、 @ref USceneGraph.Multiplayer.EosScenes "EosScenes" |
| 実行時の診断 | @ref USceneGraph.SceneRuntimeSnapshot "SceneRuntimeSnapshot" 、 @ref USceneGraph.SceneSnapshot "SceneSnapshot" |
| Editor | @ref USceneGraph.Unity.Editor.SceneGraphWindow "SceneGraphWindow" 、 @ref USceneGraph.Unity.Editor.NavigationGraphWindow "NavigationGraphWindow" |
| シーンと画面の設定 | @ref USceneGraph.Unity.SceneCatalogAsset "SceneCatalogAsset" 、 @ref USceneGraph.Unity.NavigationCatalogAsset "NavigationCatalogAsset" |
| 依存関係の静的検査 | @ref USceneGraph.Analyzers.SceneGraphAnalyzer "SceneGraphAnalyzer" 、 @ref USceneGraph.Unity.Editor.AnalyzerIntegration "AnalyzerIntegration" |
| 任意の連携 | @ref USceneGraph.Navigation.UniTaskNavigationNode "UniTask" 、 @ref USceneGraph.Navigation.NavigationObservables "R3" 、 @ref USceneGraph.Navigation.NavigationContainer "VContainer" |
| 動作例 | @ref SharedHarbor.HarborSession "HarborSession" 、 @ref SharedHarbor.HarborScreens "HarborScreens" |

## 表示が似ている型の使い分け

| 型 | 使いどころ |
|---|---|
| `Screen<T>` | 引数を渡して通常画面を開く |
| `Screen<T, TResult>` | 通常画面で選んだ値を `ReturnAsync` で戻り先へ届ける |
| `Dialog<T, TResult>` | モーダルを重ね、回答とキャンセルを区別する |

## ワールドの位置を送る

観測者が一人のときは @ref USceneGraph.Streaming.WorldStream "WorldStream" に座標を直接渡せます。

```csharp
var point = new USceneGraph.Streaming.WorldPoint(position.x, position.z);
await world.UpdateAsync(point, UnityEngine.Time.unscaledTimeAsDouble);
bool ready = world.IsAreaReady(point);
```

複数人のときは `WorldPoint[]` を一度作り、同じ添字を同じ観測者に使います。一人用に切り替えると添字 0 の観測者だけが残ります。全員を退出させるときは空の配列を渡してください。

## 保持が続くとき

`SceneRuntime.Explain` で対象の `Owners` と `Pending` を確認します。必須依存の所有者は親シーンです。親をたどると地図、クエスト、先読みなどの起点が分かります。`TryResolve` は既存の公開物を借りるだけなので、取得件数を増やしません。
