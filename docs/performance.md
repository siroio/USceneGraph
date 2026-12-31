# ランタイムの GC 割り当て

シーンが入れ替わらない間の参照、画面の更新、ワールドの観測を毎フレーム使えるようにする。計測はウォームアップ後に行う。最初のロード、バッファの拡張、所有権の変更、画面遷移には割り当てが残る。

## ゲーム側の使い方

- `SceneTimeline` は対戦開始時に用意し、予測中はシーンを変える tick だけを記録する。[.NET のテスト](../tests/USceneGraph.Core.Tests/SceneTimelineTests.cs) では、ウォームアップ後に予測、取り消し、変更のない確定を 10,000 回繰り返し、現在のスレッドで割り当て 0 バイトを要求する。Windows Player でも同じ操作と参加者の照合を各 1,000 回計測する。通信 SDK、実ロード、取得・返却、バッファの作成はこの計測に含まない。
- 画面を開くときに `RunAsync` でシーンを取得し、閉じるときに返却する。利用中は `Require` が返す `SceneHandle<T>` を保存し、`TryGet` でその時点の有効性を確認する。別の所有者がシーンを保持していても、自分の取得を返すとそのハンドルは失効する。
- 所有権が不要なら `TryResolve` で公開物を借りる。公開や取り下げだけを知りたい場合は `Observe` で通知を受ける。
- 失効と同時に処理を止めたいときは `lease.Lifetime` を使う。初めて参照したときにその取得専用のトークンを作る。コールバックは取得時に一度登録し、毎フレームの登録と解除を避ける。
- `WorldObservers` で Transform を追跡している場合は、コンポーネントが毎フレーム位置を送る。自前で更新する場合は次のどちらかを選ぶ。

### 一人分の位置を渡す

```csharp
var point = new WorldPoint(position.x, position.z);
await world.UpdateAsync(point, Time.unscaledTimeAsDouble);
bool ready = world.IsAreaReady(point);
```

`WorldPoint` は値型。座標を送るためだけに配列を作る必要はない。複数人の観測から切り替えると、添字 0 だけが残る。[Shared Harbor の実装](../samples/SharedHarbor/Assets/Harbor/HarborSession.cs) も参照。

### 複数人の位置を渡す

```csharp
private readonly WorldPoint[] _points = new WorldPoint[2];

private Task UpdatePlayersAsync(WorldStream world, Vector3 first, Vector3 second)
{
    _points[0] = new WorldPoint(first.x, first.z);
    _points[1] = new WorldPoint(second.x, second.z);
    return world.UpdateAsync(_points, Time.unscaledTimeAsDouble);
}
```

配列か `List<WorldPoint>` を使い回し、同じ観測者に同じ添字を割り当てる。列挙のみの入力は内部で配列に変換する。観測者数が変わると内部バッファのサイズも変わる。全員を退出させるときは `Array.Empty<WorldPoint>()` を渡す。

診断画面では `snapshot = runtime.CaptureDiagnostics(snapshot)` と前回の結果を渡す。変更のない間は同じスナップショットを返す。`Explain` は物理操作中に経過時間を更新するため、新しい結果を作る。`History` は記録の追加後、次の読み出しで新しい一覧を作る。`NavigationHost.Inspect()` と `WorldStream.Inspect()` も、確定した診断に変化がなければ前回の結果を返す。遷移や準備中の経過時間、観測計画、退出猶予、準備判定の変化は新しい結果に反映する。ゲーム側の `Ready` 判定やログ、文字列整形の割り当ても別途確認する。

## Unity で計測した件数

Unity 6000.3.21f1、Windows x64、Mono Development Build、`-batchmode -nographics`。同じ小規模な Additive シーンを使って変更前後を計測した。値は **メインスレッドで発生した GC.Alloc の合計件数**。バイト数や GC 実行回数とは区別する。

| 操作 | 試行 | 変更前 | 変更後 |
|---|---:|---:|---:|
| `TryResolve` 成功 | 1,000 回 | 2,000 | 0 |
| `TryResolve` 未登録の公開 ID | 1,000 回 | 1,000 | 0 |
| `SceneLease.Require` と `TryGet` | 1,000 回 | 2,000 | 0 |
| 依存先の `Require` と `TryGet` | 1,000 回 | 2,000 | 0 |
| 取得済みの `Lifetime` の確認 | 1,000 回 | 0 | 0 |
| 保持理由が変わらないときの `Explain` | 1,000 回 | 9,000 | 0 |
| 記録の追加がないときの `History` | 1,000 回 | 2,000 | 0 |
| 状態が変わらない画面スタックの `Inspect` | 1,000 回 | 39,000 | 0 |
| 状態が変わらないワールドの `Inspect` | 1,000 回 | 14,000 | 0 |
| 同じロードを待つ間に観測点を移動 | 1,000 回 | 5,000 | 0 |
| 起動済みシーンの追加取得と返却（`AcquireAsync`） | 1,000 往復 | 37,000 | 2,000 |
| 同条件で `RunAsync` または `HoldAsync` | 各 1,000 往復 | — | 各 1,000 |
| 同じ操作で毎回失効コールバックを登録 | 1,000 往復 | 46,000 | 12,000 |
| 画面とワールドを起動したまま待機 | 60 フレーム | 60 | 0 |
| 計測器の確認用に作った配列 | 1,000 個 | 1,000 | 1,000 |

[開発用 Player の検査](../tests/Unity/Assets/Fixtures/PlayerAllocations.cs) では、`TryGet`、`TryGetScene`、前回の診断を渡す `CaptureDiagnostics`、`Tick`、同一区画内の停止・移動は変更前後とも各 1,000 回で 0 件だった。新設した一人用の更新も 1,000 回で 0 件だった。`Tick` と待機の試験では `NavigationNode.Update` が実際に呼ばれることも検査する。

[ProfilerRecorder](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Unity.Profiling.ProfilerRecorder.html) で `GC.Alloc` のサンプルを [フレームごとに集計](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Unity.Profiling.ProfilerRecorderOptions.SumAllSamplesInFrame.html) する。この環境の Mono Player では、意図して配列を確保した場合も `GC.GetAllocatedBytesForCurrentThread()` の差分が 0 だった。検査では最初に配列 1,000 個を検出できることを必須とした。

## .NET で計測したバイト数

Windows x64、.NET 9.0.11、Release。値は現在のスレッドで測った **1 回または 1 往復あたりの平均バイト数**。各ケースを 64 回実行してから、同期的に完了するテスト用ローダーで測る。実際の Unity シーン、アセット、描画のコストは含まない。

| 操作 | 試行 | 変更前 | 変更後 |
|---|---:|---:|---:|
| `TryResolve` 成功 / 不成立 | 各 1,000 回 | 88 / 24 | 0 / 0 |
| `Require` と `TryGet` | 1,000 回 | 88 | 0 |
| 変化のない `Explain` / `History` | 各 1,000 回 | 584 / 144 | 0 / 0 |
| 静止中の画面スタック / ワールドの `Inspect` | 各 1,000 回 | 2,144 / 704 | 0 / 0 |
| 同じロードを待つ間に観測点を移動 | 1,000 回 | 296 | 0 |
| 共有中の `Run` を追加取得して返却（`AcquireAsync`） | 1,000 往復 | 1,832 | 208 |
| 同条件で `RunAsync` または `HoldAsync` | 各 1,000 往復 | — | 各 136 |
| 同じ操作で毎回失効コールバックを登録 | 1,000 往復 | 1,976 | 400 |
| 起動済みの 2 区画を交互に移動 | 200 回 | 6,344 | 824 |
| 同じ条件で `TransferAsync` を実行 | 200 回 | 11,335 | 2,351 |
| 共有地形を必要とする区画のロードと解放 | 200 往復 | 14,904 | 6,384 |
| 共通の地形を必要とする 2 区画と親のロードと解放 | 200 往復 | 29,456 | 12,320 |
| 空のビューとライフサイクルを使った Push と Back | 200 往復 | 約 17,700 | 約 10,400 |
| 1,000 定義中 1 件の追加取得、診断更新、返却 | 50 回 | 290,528 | 33,728 |
| 作成済みの 1,000 定義からランタイムを作成して終了 | 20 回 | 696,376 | 248,968 |

履歴を 128 件残す場合と無効にした場合の両方で、同期完了する共有シーンの追加取得は `AcquireAsync` が 208 B、`RunAsync` と `HoldAsync` が各 136 B だった。新しい 2 メソッドは同期完了時に `ValueTask<SceneLease>` に結果を直接格納する。古い参照で新しい取得を操作できないよう、`SceneLease` は毎回新しく作る。

共有中の取得を返してもシーンの状態が変わらず、完了を待つ呼び出し元がいなければ、返却用の完了通知を個別に作らない。失効コールバックを登録する試験では同じデリゲートを使い回し、返却時に一度だけ通知されたことを確認する。

区画移動と転送は両方の区画をクエストで固定する。別の [1 万区画の試験](../tests/USceneGraph.Core.Tests/WorldScaleTests.cs) では観測者 2 人で、停止時の更新と近傍移動時の更新・準備確認がそれぞれ 1,000 回の合計で 0 B だった。

## 64 区画のメモリを確認する

[Addressables の Windows Player](../tests/Unity/AddressablesProbe/DeliveryPlayer.cs) では、2 人で 64 区画を移動し、[各区画](../tests/Unity/AddressablesProbe/CellContent.cs) のメッシュ、テクスチャ、128 個の配置物が読み込まれたことを確かめる。`settledMemory` に移動開始前、移動完了時の最大、解放後を出力する。測定にはほかの常駐データも含まれる。

- `managed` は `GC.GetTotalMemory(false)` で取得する。強制 GC は行わない。
- `unity` は [Profiler.GetTotalAllocatedMemoryLong](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Profiling.Profiler.GetTotalAllocatedMemoryLong.html) で取得する。読み込み中の瞬間最大値、プロセス全体の使用量、GPU メモリは別途計測する。
- 解放できたかは、初期状態とのシーン数、Bundle 数の差と、[FindObjectsOfTypeAll](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Resources.FindObjectsOfTypeAll.html) で検出した検査用メッシュ、テクスチャの残数がすべて 0 であることを検査する。

## unsafe を使うかどうか

配布パッケージで `unsafe` を有効にする必要はない。テスト専用の作業コピーで `WorldPoint` の X・Z を一致する配列同士で比較し、通常の添字、`ReadOnlySpan<WorldPoint>`、`fixed` で固定したポインターの 3 通りを試した。先に末尾の要素だけが違う場合も検査した。

| 観測点数 | 通常配列 | ReadOnlySpan | fixed |
|---:|---:|---:|---:|
| 1 | 7.21 ns | 22.14 ns | 9.38 ns |
| 2 | 11.13 ns | 26.09 ns | 12.21 ns |
| 16 | 65.67 ns | 74.02 ns | 58.34 ns |
| 64 | 221.12 ns | 229.93 ns | 201.99 ns |

Unity Mono Development Build で 10 万回を 9 組実行したときの、配列 1 組の比較時間の中央値。割り当ては別に測り、すべての条件で 1,000 回あたり 0 件だった。多人数ではポインターが速い例もあったが、対象は座標の比較だけで、観測の更新全体の処理時間は別途測る必要がある。共有取得やロード中に残る割り当ての主因は寿命や非同期処理を管理するオブジェクトで、座標配列を固定しても減らない。

## 再現手順

リポジトリのルートで実行する。Unity 検証は [テスト用プロジェクトの手順](../tests/Unity/README.md) に従い、開いていない作業コピーを使う。

```powershell
dotnet restore USceneGraph.sln --locked-mode
dotnet test tests/USceneGraph.Core.Tests -c Release --no-restore --filter "FullyQualifiedName~AllocationTests|FullyQualifiedName~WorldScaleTests" --logger "console;verbosity=detailed"
./tests/Unity/Verify.ps1 -AllocationsOnly
```

- [.NET の試験](../tests/USceneGraph.Core.Tests/AllocationTests.cs) は定常処理を 0 B、所有権の変更や遷移を Release 時に各ケースの上限以下とする。計測対象の処理が別のスレッドに移る場合は失敗とする。
- 開発用 Player は `artifacts/unity/reports-*/Player.log` に `USG-TEST Alloc` を出力する。共有取得と返却は平均 3 件以下、毎回失効コールバックを登録する場合は平均 14 件以下。待機と定常処理は 0 件。通常の配布用パッケージには計測用コードを含めない。
- ロードや解放には世代ごとの寿命、完了通知、失敗時の復旧に必要な情報を確保する。以前のハンドルやトークンが新しい所有者を指さないよう、公開済みの取得は使い回さない。
- この測定の対象は管理ヒープ。ネイティブメモリ、GPU、他のスレッド、実ゲームのコールバックや IL2CPP の挙動は、対象端末で別に確認する。
