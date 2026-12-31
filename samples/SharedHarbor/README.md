# Shared Harbor

東港の灯台と西港の風車を別々の Additive シーンに置き、二つの島と橋は `Terrain` で共有しています。港の建物が消えたとき、**シーンが解放されたのか、先読みで残っているのか**を Game ビューで見分けられます。

## 再生する

1. Unity Hub で `Assets`、`Packages`、`ProjectSettings` がある **SharedHarbor** フォルダーを追加します。確認したバージョンは **Unity 6000.3.21f1** です。
2. **Tools → Shared Harbor → デモシーンを開く** を選び、再生します。直接開く場合は [Bootstrap.unity](Assets/Scenes/Bootstrap.unity) だけを開いてください。
3. 右側の **地形　Terrain** を選び、**地図で西港を表示** をオフにします。西港の建物が消え、地形の保持数は 2 から 1 に変わります。東港の灯台、島と橋は残ります。

![起動時の二つの港と、Terrain の二つの保持元](Guide/Home.png)

リポジトリ版の [manifest.json](Packages/manifest.json) は `Packages` から相対パス `../../../src` で USceneGraph を参照します。単体配布の Unity プロジェクト ZIP は `Packages/com.siroio.uscenegraph` に同じパッケージを同梱しています。追加のシーン登録、コード生成、Addressables の設定は不要です。

## 先読みと解放を追う

**西港　West** の行を押すと、一覧の下に直接の保持元が表示されます。各行の数値は物理シーン数ではなく、そのシーンへの取得件数です。以下は東港から始め、移動せずに操作した場合です。

| 操作 | West の状態 | 西港を保持するもの | Terrain の保持数 |
|---|---|---|---|
| 起動直後 | Run | 地図 `Map` | 2 |
| 地図で西港を表示をオフ | 未ロード | なし | 1 |
| 編成へ | Hold | `Navigation/Preload` | 2 |
| 第 2 隊 → 出撃を確認 → 出撃 | Run | `Battle` | 2 |
| 編成に戻る | Hold | `Navigation/Preload`。第 2 隊の選択も復元 | 2 |
| 戻る | 未ロード | なし | 1 |
| 終了して解放 | 未ロード | なし。起動シーンだけが残る | 0 |

`Hold` はロード済みで `Content` が停止中、`Run` は `Content` が稼働中です。先読み時に西港の建物が見えないのは正常です。[先読み中の Game ビュー](Guide/Preload.png) と [同時点の Scene Graph](Guide/PreloadGraph.png) で確認できます。

**もう一つの試し方**　東港で地図をオフにし、編成から **出撃を確認** まで進みます。まだ回答せず **西港へ移動** を押します。確認画面を保ったまま West が Run に切り替わり、East はクエストの Hold だけで残ります。**東港を帰還地点として保持** をオフにすると East が解放されます。**鐘を鳴らす** は音声シーンが公開したサービスを呼び出し、取得件数を増やしません。

## Unity Editor で理由を調べる

再生中に **Tools → Shared Harbor → Scene Graph** を開き、`Terrain` を選び、**保持経路を表示** を押します。起動時の**直接の保持元は 2 件**、そこに至る**経路は 3 本**です。現在地とクエストが同じ East を使い、East が一度だけ Terrain を保持するためです。

![Terrain の直接の保持元と、現在地・地図・クエストからの保持経路](Guide/Owners.png)

[地図をオフにした後](Guide/AfterMap.png) は `Map → West` が消え、`Terrain` の直接の保持は 1 件、起点は 2 件になります。右側の **経路** で 1 本ずつ確認できます。**絞り込み解除** で全体に戻ります。

**Ctrl / Cmd + F** で検索します。`East` のように複数件が一致する場合は **F3** と **Shift + F3** で移動できます。

| 試したいこと | 手順 |
|---|---|
| 画面遷移と先読み | **Tools → Shared Harbor → Navigation Graph** を開きます。編集時は [Party → Battle の先読み](Guide/Routes.png)、再生時は [入力先と保持理由](Guide/Tracking.png) を確認できます。`Confirm` は `PresentAsync` で開くモーダルです。 |
| シーンをまとめて編集 | 再生を止めて **Tools → Shared Harbor → 港の作業セット** から **追加で開く** を選びます。[East、West と必須の Terrain](Guide/Workset.png) が開きます。ゲームを再開するときは **前の構成に戻す…** または **デモシーンを開く** で Bootstrap だけに戻します。 |
| シーン単体の確認 | 再生前の Scene Graph で `East` を選んで **テスト再生**。カメラと海だけの [Preview.unity](Assets/Scenes/Preview.unity) が起点です。East に **Hold を追加** してから `West` の **ここへ移動** を試せます。 |
| デバッグ用シーン | デモ再生中に Scene Graph の `DebugBuoys` を選び、**デバッグ追加** と **デバッグ解除** を試します。浮標がある間は Terrain の保持数が 1 増えます。通常の Player にこのシーンは含めていません。 |

## 最小コード

[SharedTerrainExample.RunAsync](Assets/Harbor/SharedTerrainExample.cs) の本体です。`catalog` は [Harbor.asset](Assets/Data/Harbor.asset)、`show` は状態を受け取る `Action<SceneSnapshot>` です。Unity のメインスレッド上で、デモと同時に別のホストを起動しないようにします。

```csharp
await using var host = catalog.CreateHost();
var world = host.Root.CreateChild("World");
var map = host.Root.CreateChild("Map");

var east = await world.RunAsync("East", "プレイヤーの現在地");
var west = await map.RunAsync("West", "地図で西港を表示");
show(host.Runtime.Explain("Terrain")); // 2 件。物理シーンは 1 つ。

await east.DisposeAsync();
show(host.Runtime.Explain("Terrain")); // 1 件。West が使用中。

await west.DisposeAsync();
show(host.Runtime.Explain("Terrain")); // 0 件。最後の依存が外れて解放。
```

この例だけを実行するには Unity の **Window → General → Test Runner → PlayMode** で `TwoPortsUseOneTerrainUntilBothReturn` を実行します。保持数は `2 → 1 → 0`、`SceneManager` で数える Terrain の実体は `1 → 1 → 0` です。

## 遅れて届いた入力で移動を取り消す

Unity の Test Runner で PlayMode の `OnlyConfirmedPortChangesReachUnity` を実行します。[RollbackHarborExample.cs](Assets/Harbor/RollbackHarborExample.cs) は通信 SDK を使わずに、予測の修正と実際の Additive ロードの境界を示します。

西港への移動と退出を予測しても、東港と地形は残ります。遅れて届いた「東港に残る」という入力で両方の予測を破棄します。次の移動が確定したときだけ西港をロードし、同じ地形を引き継ぎます。最後に退出が確定すると両方を解放します。

## コードを読む順番

1. [HarborSession.cs](Assets/Harbor/HarborSession.cs) で一つの `UnitySceneHost` を作り、現在地、地図、クエスト、常駐音の寿命を分けています。[World.asset](Assets/Data/World.asset) が東西の区画を定義します。
2. [HarborPier.cs](Assets/Harbor/HarborPier.cs) は Terrain の係留地点 `DockE` と `DockW` を `activation.Require` で読みます。[HarborBell.cs](Assets/Harbor/HarborBell.cs) は `IHarborBell` を公開し、呼び出し側は `TryResolve` と `TryGet` で有効性を確かめます。
3. [HarborScreens.cs](Assets/Harbor/HarborScreens.cs) で [Routes.asset](Assets/Data/Routes.asset) に各画面を登録します。モーダルの回答は表示処理の完了後に待ちます。`Save` と `TryRestore` で編成番号を復元します。
4. [HarborDemo.cs](Assets/Harbor/HarborDemo.cs) は [UI Toolkit の画面](Assets/Harbor/UI/Harbor.uxml) に操作を接続します。[SceneLedger.cs](Assets/Harbor/SceneLedger.cs) は診断スナップショットを表示するだけで、新たな所有権を取得しません。

[EditMode テスト](Assets/Tests/Editor/HarborCatalogTests.cs) は配布対象と必須依存の循環 `USG001` を検証します。[PlayMode テスト](Assets/Tests/SharedHarborTests.cs) は実際の Additive ロード、参照失効、先読み、確認中の移動、再開を検証します。通常の再生と同様に **Reload Scene** を有効にします。

日本語には OS のフォントを利用します。文字が欠ける場合は [HarborDemo.cs](Assets/Harbor/HarborDemo.cs) の候補を確認してください。画面は Unity の [UI Document](https://docs.unity3d.com/6000.3/Documentation/Manual/UIE-create-ui-document-component.html) と [Panel Settings](https://docs.unity3d.com/6000.3/Documentation/Manual/UIE-Runtime-Panel-Settings.html) を使っています。
