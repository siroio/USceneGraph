# USceneGraph 1.0.0-rc.6  導入ガイド

Unity 6000.3 用。まず [シーンの準備と Scene Graph](../README.md) に沿って Bootstrap、Scene List、各シーンの SceneEntry を用意する。UI の表示先と転送中も残すプレイヤーは Bootstrap に置く。以下の例は `USceneGraph`、`USceneGraph.Navigation`、`USceneGraph.Streaming`、`USceneGraph.Unity`、`UnityEngine.UIElements` を参照する。

通信を使う場合は [プレイヤーの所有権とロールバック](multiplayer.md) を参照する。

## 保持と参照を分ける

`SceneCatalogAsset` から `catalog.CreateHost()` でホストを作る。`host.Root.RunAsync("Audio")` は起動、`host.Root.HoldAsync("West")` は先読み。返された `ValueTask` を一度だけ `await` し、利用が終わったら取得した `SceneLease` を `DisposeAsync` で返す。既存の `AcquireAsync(key, mode, reason, token)` は引き続き `Task<SceneLease>` を返す。

理由を省略すると呼び出し元のメンバー名が記録される。ゲーム上の目的を残す場合は第 2 引数に渡す。待機を取り消す場合は `token: destroyCancellationToken` も指定できる。取得成立後の返却は利用者か親スコープが行う。

一つのゲームセッションに `UnitySceneHost` を一つ作る。同じ Runtime で起動できる NavigationHost と WorldStream はそれぞれ一つ。各シーンには必要なインターフェイスと子スコープを渡す。ホストやマネージャーの全シーン検索は不要。

| 操作 | シーンの寿命 | オブジェクトの利用 |
|---|---|---|
| `SceneMode.Hold` | Additive 読み込みを維持 | 起動の権利なし |
| `SceneMode.Run` | 依存先も含めて稼働 | 公開後に型付きハンドルで取得 |
| 監視 | 保持の追加なし | 公開されている間だけ利用可能 |

例えば東区画 `A` と西区画 `B` が共通地形 `Terrain` に依存し、クエストが `A` を固定する場合を考える。

1. 東を表示すると `A` と `Terrain` が稼働する。クエストも `A` の Hold を取る。`A` の実体は一つ。
2. 西を先読みすると `B` が Hold になり、地形は東が使っているので稼働を続ける。
3. 西を Run にして東の Run を返すと、`A` はクエストの Hold で残る。西が地形を使っているので、地形は引き続き稼働する。東の前の公開世代のハンドルは失効する。
4. クエストを終了すると東を解放できる。西も返し、他に地形の利用者がいなければ地形を解放する。常駐音は App のスコープを閉じるまで独立して残せる。

`Window → USceneGraph → Scene Graph` で対象を選び、保持理由から所有者へたどる。「保持経路を表示」で直接の保持者から要求の起点まで確認できる。診断画面を開いても所有権は増えない。

毎フレーム同じサービスを参照するときは、画面やクエストの開始時に `Run` を取得し、終了時に一度返却する。`Require` の結果を保持して `TryGet` で有効性を確かめる。長期の監視には `Observe` を使う。診断を更新するときは前回の結果を `runtime.CaptureDiagnostics(previous)` に渡す。`NavigationHost.Inspect()` と `WorldStream.Inspect()` は、変化のない確定済みの結果を内部で再利用する。

## サービスを公開する

Scene Catalog の **Services** に一意の Name、提供シーンの Provider、公開名の Export Id、完全修飾型名の Contract を設定する。Required By に利用側のシーンキーを並べる。必須依存が既にあれば一本にまとめる。提供側は同じ名前・型の必須公開を用意する。SceneEntry の固定の公開と、起動処理での動的な公開に対応する。動的な公開は稼働時にも検査する。

`Audio` が `UnityEngine.AudioSource` を `Mixer` として公開する例。`catalog` は `SceneCatalogAsset.Build()` の戻り値。`activation` は、必須利用者として登録したシーンの開始処理に渡される。

```csharp
var sound = catalog.Service("Sound").Reference<UnityEngine.AudioSource>();
var channel = activation.Require(sound);
if (channel.TryGet(out var mixer)) mixer.volume = 0.65f;
```

個別に取得した `SceneLease` から読むときは提供元の Run 権利を使う。別のシーンの権利を流用できない。ゲーム側に長く保存するものは ID とハンドルに限り、使用時に `TryGet` で再確認する。起動・停止フック内で別の取得を待つと USG004 になる。

## UI Toolkit と画面遷移

[Navigation Graph の詳しい使い方](navigation.md) では、ビューの自動登録、既存のクラスの共有、Tree と Stack、複数階層の Back、画面ごとの遷移手順と先読みの設定を説明する。以下は生成を使わずに始める最小例。

1. **Assets → Create → USceneGraph → Navigation Catalog** で作成し、Scene Catalog の Navigation に割り当てる。
2. Inspector に起点の `Home`、遷移先の `Party`、確認用の `Confirm` を登録する。Home と Party の Arguments は `System.Int32`。Confirm には `System.String` と Result の `System.Boolean` を指定する。Result がある定義はダイアログ。共通の音声を使う画面には同じ Session を設定する。
3. アセットをダブルクリックして **Navigation Graph** を開く。Home から Party へポートを接続する。該当する「先読み」と優先度を設定し、Preload Depth を 1 以上にして保存する。先読みは候補を Hold する。深さ・件数・容量の制限はシーン側の先読みと独立している。
4. `UIDocument.rootVisualElement` 配下に画面用のコンテナを設ける。画面ごとに新しい VisualElement を返す。次は引数と結果型が一致する画面ファクトリーを束ねる例。`Home`、`Party`、`Confirm` はゲーム側のメソッド。

```csharp
var catalog = asset.Build();
var bindings = new NavigationBindings()
    .Screen<int>("Home", Home)
    .Screen<int>("Party", Party)
    .Dialog<string, bool>("Confirm", Confirm);
var program = asset.navigation.Bind(bindings, catalog);
var host = new UnitySceneHost(catalog);
var nav = host.StartNavigation(program);
var start = await nav.ResetAsync(program.Screen<int>("Home"), 0);
if (!start.Succeeded) UnityEngine.Debug.LogWarning(start.ToString());
```

画面の選択値はゲーム側で決める。戻る操作で新しいビューが作られた時に復元する。

```csharp
NavigationView Party(ScreenContext context, int initial)
{
    var tree = new VisualElement();
    var slot = new IntegerField("編成")
        { value = context.TryRestore<int>("slot", out var saved) ? saved : initial };
    slot.RegisterValueChangedCallback(e => context.Save("slot", e.newValue));
    tree.Add(slot);
    return new ToolkitScreen(context, screenContainer, tree);
}
```

### 確認画面でほかの操作を止めない

`PresentAsync` で表示を確定させた時点で、UI の変更枠が空く。回答はユーザー操作から `context.AnswerAsync(true)` などで渡す。呼び出し側は次のように所有者の終了やキャンセルも扱う。

```csharp
var modal = await nav.PresentAsync(quest, program.Dialog<string, bool>("Confirm"), "出撃しますか？");
if (!modal.Change.Succeeded) return;
var answer = await modal.Ticket.Result;
if (answer.End != ModalEnd.Answered || !answer.Value) return;
// ここで次の遷移を依頼する。
```

- 各シーンで同じ `INavigation` を使う。通常の履歴は Push・Replace・Back、タブごとの履歴は SelectTab、起点からの再構成は Reset で操作する。確認中も別のダイアログとワールド処理を動かせる。所有者を閉じるとそのモーダルと上に重ねた子が閉じる。
- 競合は `Busy` を返す。無条件の再試行を避ける。ガードが `NeedsConfirmation` を返した場合、回答後に元の `NavigationResult.Stamp` を confirmation として渡す。画面や履歴が既に変わっていれば `Stale` になる。
- 演出は Sequential、Parallel、Immediate から選べる。Open・Close・Restore 内で別の遷移の完了や回答を待たない。キャンセルを無視した演出は表示ツリーから外し、実際に停止するまで専用の権利を保持する。`WhenIdleAsync()` は変更処理を、`WhenReclaimedAsync()` は隔離した処理の回収を待つ。停止しない処理の強制終了は行わない。
- 復元失敗に備え、Bootstrap 上の `NavigationRecovery` に起点への Reset を渡し、起動前に `program.Options.EmergencyDisplay = recovery.Show` とする。通常の単一インスタンス重複は拒否する。復旧時の Reset は破損した画面を先に破棄する。復旧表示は成功後に閉じる。
- 再生中の Scene Graph の「画面」には入力先、処理段階・経過時間、タブ・履歴、先読み、隔離件数が出る。画面の行を押すと直接の保持スコープに移る。直接の保持がなければダイアログの所有者や対象シーンに移る。

## Scene List と Addressables を併用する

共通地形 `Terrain` を Scene List に置き、東西の区画 `East` と `West` を [Addressables Groups に登録](../README.md#addressables-のシーンを使う)する。グラフで両方から `Terrain` へ「必須」を張る。同名のシーンも、GUID とパスの組が違えば別の実体として扱う。次の例の `quest` と `player` は同じホストで作った別スコープ。

```csharp
await using (var west = await player.RunAsync("West", "隣の区画"))
{
    await using (var pin = await quest.HoldAsync("East", "帰り道"))
    {
        await using (var east = await player.RunAsync("East", "現在地"))
        {
            UnityEngine.Debug.Assert(pin.InstanceId == east.InstanceId);
            UnityEngine.Debug.Assert(host.Runtime.Explain("Terrain").Owners.Count == 2);
        }
        // クエストが東を保持する。ほかに Run がなければ東の Content は停止する。
    }
    // 東を解放。西と地形は引き続き稼働する。
}
```

実際のワールドでは `WorldStream` が観測点に応じて取得と返却を行う。上の明示的な取得は共有を確かめるための例。ゲームが追加で残したい区画だけ `PinAsync` を使う。別々の所有者が同じ区画を開いても Addressables のロードハンドルは物理シーンにつき一つ。`Require` で得た参照の有効期間は取得元の利用権に従う。

## ワールドの読み込みとワープ

**Assets → Create → USceneGraph → World Map** で作成し、Scene Catalog の World に指定する。Area の Key はシーンキー、Bounds は左下 X・Z と幅・奥行き。座標の判定は最小端を含み最大端を除く。範囲が重なる区画はすべて判定対象。Scene ビューでは点で区画を選択し、中央のハンドルで移動、辺のハンドルで拡縮できる。Inspector から周辺区画を作業セットの下書きに追加できる。開く前に依存先と編集先を確認する。

Bootstrap に `WorldObservers` を付け、World Map と追跡する Transform を設定する。コードから設定する場合の例。

```csharp
observers.Configure(asset.world, player);
var world = observers.Bind(host);
await observers.SampleAsync();
var pin = await world.PinAsync(quest, "A", SceneMode.Hold, "Portal");
var move = await observers.TransferAsync(0, destination, 2f);
if (move.Arrived) UnityEngine.Debug.Log("移動確定");
await pin.DisposeAsync();
```

- `Bind` はホストに WorldStream を登録する。同じホストで `StartWorld` と二重に起動しない。LateUpdate で現在位置を送る。無効化時は観測要求をすぐに取り下げ、クエストの固定は維持する。差し替え時は `await observers.UnbindAsync()` を呼ぶ。
- 侵入半径 ≤ 離脱半径にする。離脱後に猶予時間を与えると境界での往復による再読込を減らせる。先読み半径は 0 で無効、有効なら離脱半径以上。複数の観測点の要求はまとめる。セル幅は実際の区画の大きさに合わせる。
- `Bind(host, ready)` の ready で地形、衝突判定などの利用条件を渡せる。`IsAreaReady` は現在の状態を再評価する。診断表示は最後の結果を使い、ゲームの判定を実行しない。`IsVisible` は表示対象の判定。実際の描画や AI の切り替えはゲーム側で行う。
- 転送は旧位置を維持したまま、移動先と安全半径内を Hold → Run にする。`TransferAsync` の check で追加の非同期検証を行える。確認後に足場を再検査し、成功時だけ Transform を移す。後の転送が先の要求を取り消す。保存や報酬は `Arrived` 後に行う。
- 物理移動や独自ループには `WorldStream.UpdateAsync(points, timeSeconds)` と `TransferAsync` の tryMove を使う。時間は単調非減少、観測点の順序は固定。tryMove は同期的に移動を確定させる。失敗時は位置を変えず false を返す。Ready や移動確定中に自分の完了を待たない。
- 観測者が一人なら `await world.UpdateAsync(new WorldPoint(x, z), timeSeconds)` で位置を直接渡せる。複数人からこの呼び出しに切り替えると、添字 0 だけが残る。複数人なら `WorldPoint[]` または `List<WorldPoint>` の同じインスタンスを使い回す。列挙だけの入力は配列に変換する。全員を退出させるには `Array.Empty<WorldPoint>()` を渡す。
- `MaxResidentMiB` は登録した見積もりと共有依存から行う受け入れ判定。World Map 上の 0 は制限なし。転送では新旧の同時保持を含める。停止中に UI など別の利用者が予算を使うと、次の観測で先読みや猶予中の保持を返せる。別の要求元と予算枠を排他的に予約する機能はない。実際のメモリは対象端末で測定する。

## 再生中にデバッグシーンだけを追加する

1. Scene Catalog に検証用シーンを登録し、Scene Graph の「編集」で **デバッグ専用** を有効にする。通常ビルドの Scene List と Addressables のビルド対象から外す。依存先として通常の地形や音声などを指定できる。逆に通常シーンからデバッグ専用シーンへの必須依存は通常ビルドでエラーになる。
2. Editor で `asset.CreateHost()` を起動する。再生中に Scene Graph の対象ホストを選び、デバッグ専用ノードの **デバッグ追加** を押す。Scene List にない場合は EditorSceneManager.LoadSceneAsyncInPlayMode を使う。`EditorDebug` の Run が記録される。
3. **デバッグ解除** かウィンドウを閉じる操作でそのウィンドウの要求を返す。他のウィンドウやゲーム側の要求は残る。観察だけで自動取得することはない。
4. `Build(false)` または通常の生成物 `SceneBindings.CreateCatalog()` にはデバッグ専用シーンを含めない。生成プロファイルの Include Debug は開発ビルド用。デバッグ専用シーンは開発用の Scene List に登録して使う。通常ビルドではオフにし、デバッグ専用シーンを Scene List から外して再生成する。

## コード生成とビルド検査

1. **Assets → Create → USceneGraph → Generation Profile** をゲームの実行用 asmdef と同じフォルダーに作る。Catalog と Target Namespace を設定する。出力コードが参照する型をその asmdef から参照できるようにする。Active For Build はプロジェクト全体で一つにする。
2. 変更したシーン、カタログ、プロファイルを保存し、Inspector の **生成** を押す。隣の `Generated` に `SceneBindings.g.cs`、`Scenes.USceneGraph.additionalfile`、`SceneSources.json`、`SceneManifest.json` を生成する。同じ入力での再生成はファイルを書き換えない。
3. `SceneBindings.CreateCatalog()`、`SceneBindings.Scene_A`、`SceneBindings.Service_Sound`、`SceneBindings.Screen_Party(program)` などを利用できる。Unity でのビュー作成・バインドやワールドの観測は引き続きゲーム側で行う。
4. **照合** で生成物をチェックする。シーン一覧・ビルド対象・原本を変更した場合は再生成する。Active For Build で古い出力、複数の有効なプロファイル、通常ビルドへのデバッグ定義混入をビルド前に拒否する。生成物は UTF-8 / LF で Git に保存し、チェックアウトで改行を変換しない。
5. 任意の Roslyn 解析を使う場合、別配布の `USceneGraph.dll` を **診断と Roslyn → Analyzer DLL を導入…** から選ぶ。再コンパイル後に **Roslyn の適用範囲を確認**。有効にするアセンブリを確認してから Require Analyzer を設定し、保存・再生成する。診断行は **グラフで表示** からたどれる。ファイルの重複や欠落は USG009。

## 終了

画面・転送などの要求を止め、`await host.DisposeAsync()` で終了する。Bootstrap の復旧表示も Dispose する。Unity のメインスレッドで処理し、同期ブロックを避ける。ホストを破棄する前にシーンを直接アンロードしない。
