# USceneGraph.Core

**一つのシーンを複数の所有者で共有し、最後の利用者が離れたときだけ解放する。** Core は依存順序、保持理由、公開物の寿命、非同期処理の競合を管理する。ホストはシーンの物理的な読み込みと後始末を担当する。

ライブラリは .NET Standard 2.1、C# 9、名前空間は `USceneGraph`。Unity と外部パッケージへの依存はない。利用側のプロジェクトから [USceneGraph.Core.csproj](USceneGraph.Core.csproj) を参照する。[テストの実行方法](../../README.md) と [所有権の仕様](../../docs/superpowers/specs/2026-12-28-core-ownership-design.md) も参照。

## ホームとバトルで音声を共有する

`SceneDefinition("Home", "Audio")` は、ホームが音声を必ず必要とする宣言。`Run` は稼働、`Hold` は停止したままでもよい保持を要求する。`Run` が一つでもあれば稼働を続ける。同じシーンから同じ依存先へは、最も強い要求を一つだけ渡す。

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using USceneGraph;

public static class AudioExample
{
    public static async Task PlayAsync(ISceneLoader loader, CancellationToken token)
    {
        var catalog = new SceneCatalog(new SceneDefinition[]
        {
            new SceneDefinition("Audio"),
            new SceneDefinition("Home", "Audio"),
            new SceneDefinition("Battle", "Audio")
        });

        await using var runtime = new SceneRuntime(catalog, loader);
        var ui = runtime.Root.CreateChild("UI");
        var play = runtime.Root.CreateChild("Play");

        var home = await ui.AcquireAsync("Home", SceneMode.Run, "visible", token);
        var keep = await ui.AcquireAsync("Home", SceneMode.Hold, "return", token);
        var battle = await play.AcquireAsync("Battle", SceneMode.Run, "playing", token);

        Console.WriteLine(runtime.Explain("Audio").Owners.Count); // 2
        await home.DisposeAsync();
        Console.WriteLine(runtime.Explain("Audio").Phase); // Active
        await battle.DisposeAsync();
        Console.WriteLine(runtime.Explain("Audio").Phase); // Held
        await keep.DisposeAsync();
        Console.WriteLine(runtime.Explain("Audio").Phase); // Absent
    }
}
```

同じ例を [SharedAudioTrace](../../tests/USceneGraph.Core.Tests/ScenarioTests.cs) で実行できる。[テスト用ローダー](../../tests/USceneGraph.Core.Tests/TestLoader.cs) に実際の読み込みの代わりとなる処理を渡し、ロード・稼働・停止・解放を各1回と検査する。

- `SceneRuntime` ごとにカタログと管理状態が独立する。アプリの実行環境につき一つ作り、常駐音が必要なら `runtime.Root` で Audio の `Run` を持つ。
- `SceneScope` は利用者の終了単位。`DisposeAsync` で子孫の新規取得を遮断し、待機を取り消し、購読を外し、子から順に利用権を返す。上の例も途中で例外があれば `runtime` がまとめて回収する。
- `SceneLease` は成功した要求ごとに一つ返る。返却すると即座に無効になり、返却が必要にした停止・解放と依存先の回収を待つ。二重返却は同じ結果を返す。他の所有者が残るシーンの将来の解放は待たない。
- 取得トークンは待機中だけ有効。取得成功後の利用期限は `lease.Lifetime` で監視する。全員が取り消した後も、開始済みの物理ロードを追跡し、再利用か回収を行う。
- `Stopping` 中に `Run` が来た場合は停止後に再稼働する。`Unloading` 開始後の要求は次のロード世代を待つ。

## 自動先読みを使う

`WithPreload` の引数はシーン単体の見積もり MiB、優先度、先読み対象の順。`Requires` の依存順には影響しない。先読みの往復は許可し、自己参照・重複・存在しないキーはカタログ生成時に拒否する。

```csharp
var catalog = new SceneCatalog(new[]
{
    new SceneDefinition("A", "Terrain").WithPreload(8, 0, "B"),
    new SceneDefinition("B", "Terrain").WithPreload(8, 5, "Audio"),
    new SceneDefinition("Terrain").WithPreload(32),
    new SceneDefinition("Audio").WithPreload(3)
}, new ScenePreloadLimits(depth: 2, maxScenes: 2, budgetMiB: 16));

var preview = catalog.PlanPreloads(new SceneKey[] { "A" });
await using var runtime = new SceneRuntime(catalog, loader);
var east = await runtime.Root.AcquireAsync("A", SceneMode.Run, "arrival");
await runtime.WhenIdleAsync(); // 試験で先読みの完了まで待つ
var before = runtime.Explain("B");
var west = await runtime.Root.AcquireAsync("B", SceneMode.Run, "travel");
await east.DisposeAsync();
Console.WriteLine(before.InstanceId == west.InstanceId); // True
await runtime.SetPreloadLimitsAsync(ScenePreloadLimits.Disabled);
await runtime.WhenIdleAsync();
Console.WriteLine(runtime.Explain("B").Phase); // Active
await west.DisposeAsync();
```

- 深さの既定値は 0。起点は直接 `Run` を発行済みの全シーン。共有依存による稼働、`Hold`、購読、未成立の予約は起点にならない。起点集合と上限が変わったときに [計画](ScenePreload.cs) を再計算する。カタログ内の必須依存に循環があれば従来どおり起動できない。
- 距離、優先度の降順、キーの昇順で候補を選ぶ。距離は短い方を優先する。既に起点の必須依存に含まれる分と選択済みの依存先は追加費用に含めない。件数は選ぶ候補の数で、ロードされる依存先の総数とは異なる。追加分の見積もり未設定、上限超過は `ScenePreload.State` に残す。
- [実行](SceneRuntime.Preloads.cs) では既存のロード枠を共有し、未発行の自動要求より `Run` を先に処理する。開始済みの物理ロードは中断しない。先読み用の取得や解放はライフサイクルフックから呼び出さない。通常のゲーム進行では `WhenIdleAsync` を待たずに次の要求を出せる。
- `SceneSnapshot.Preload` は先読みの判断と、代表起点・距離を返す。`SceneDemand.Preload` は自動取得にだけ付く。手動で同名のスコープを作っても区別できる。候補が重なる場合も自動要求はキーごとに一つに保つ。消費された `Hold` は `Run` 成立後に返す。
- 上限はホストごとに変更可能。対象外の自動取得だけを返す。実メモリやロード・解放が重なる瞬間のピークは別途測定する。障害、キャンセル、同時取得の動作は [先読み試験](../../tests/USceneGraph.Core.Tests/PreloadTests.cs) で確認できる。

## 他シーンのサービスとオブジェクト

提供側は `ISceneInstance.ActivateAsync` 内で `activation.Publish<IMixer>("Mixer", mixer, required: true)` を呼ぶ。全候補の検査と稼働開始の成功後にまとめて公開する。ID はシーン内で一意。契約型は完全一致で照合するので、インターフェースで取り出すなら登録時にも型を明示する。

| 用途 | 使う API | 寿命 |
|---|---|---|
| Home が必ず Audio を使う | `activation.Require<IMixer>("Audio", "Mixer")` | カタログ上の直接依存のみ。正常な停止処理の終了まで |
| 画面が独自に Audio を保持する | Audio の `Run` を取得し `lease.Require<IMixer>("Mixer")` | その利用権が有効な間。自分の `Hold` では取得不可 |
| あれば一度だけ使う | `scope.TryResolve(new SceneRef<IMixer>("Audio", "Mixer"), out var handle)` | その時点の公開と所有者の生存中。保持を増やさない |
| 地図で宝箱の出現と消失を追う | `scope.Observe(new SceneRef<Chest>("A", "Chest"), onAvailable, onLost)` | 購読の破棄またはスコープ終了まで。ロードを要求しない |

`SceneHandle<T>` は使用直前に `TryGet(out var value)` で検査する。`await` をまたいで読み出したオブジェクトを使い続けない。停止して再稼働すると同じ物理シーンでも古いハンドルは復活しない。`Observe` は既に公開中なら登録時にも通知できる。購読者の例外は `History()` に記録する。

ホストで破棄を検出したら、その稼働時の `activation.WithdrawAsync("Mixer")` で知らせる。開始処理中なら、任意の候補は公開対象から外し、必須の候補を失った場合は開始を巻き戻す。既に稼働中の任意の公開物なら、その ID だけが失効する。`required: true` の公開物は提供元の稼働に必須のため、利用権と必須依存元も失効する。生存判定の `isAlive` は公開時と参照時に検査する。定期的な巡回は行わない。

## ローダーが守る契約

[ISceneLoader と ISceneInstance](ISceneLoader.cs) がホストとの境界。依存先を先に準備し、停止時は依存元から処理する。依存元の物理解放が確認できるまで、依存先を最低でも `Hold` に保つ。

| 処理 | ホストが保証すること |
|---|---|
| `ISceneLoader.LoadAsync` | `request.InstanceId` と物理ハンドルを対応付け、未稼働の実体を返す。例外を返すなら物理実体を残さない。取得後に失敗し得るローカル検査は `Validate` に置く |
| `ISceneInstance.Validate` | `Hold` 発行前にも必要なエントリーを同期的に検査する。失敗時も `UnloadAsync` できること |
| `ActivateAsync` | 稼働ごとの準備と公開候補の登録を行う。稼働トークンが取り消されたら関連処理を止める |
| `DeactivateAsync` | 未完了の初期化も含めて回収する。稼働トークンは既にキャンセル済み。終了用トークンで待機する |
| `UnloadAsync` | ロードした実体だけを解放し、物理的な消失を確認してから成功を返す。キーだけで別世代を解放しない |

実体は `ActivateAsync` に渡された `SceneActivation` をその稼働中だけ保存できる。実体や稼働中の必須の公開物が消失した場合は `activation.Loss` に最初の障害元の `InstanceId`、`Phase`、`InnerException` が入る。キャンセルの通知や `DeactivateAsync` で読み、消えた依存先を必要としない後始末を行う。途中のシーンが消えて呼び出し元のいない回収が発生した場合は `runtime.DisposeAsync()` が結果を引き受ける。

直接の依存先が複数あるときは、`Hold` と `Run` それぞれの準備が整った逆順で利用権を返す。他の利用者が残る実体は維持する。独立した処理は並行できるため、物理的な終了の順序まで保証したい場合は必須依存として宣言する。

スレッドに制約があるホストは、実行環境の作成時に `new SceneRuntimeOptions { SynchronizationContext = mainContext }` を渡す。指定したコンテキスト上でローダーの呼び出しと購読通知を行い、参照の読み出しも同じコンテキストに制限する。未指定なら実行スレッドは固定されない。ホストは最終回収までイベントの配送を継続し、フックや通知で同期的に待たない。ハングしたスレッドを Core から強制終了する機能はない。

| 設定 | 既定値 | 用途 |
|---|---|---|
| `MaxConcurrentLoads` | 1 | 物理ロードの同時実行上限。依存待ちと稼働・停止・解放は枠を使わない |
| `OperationTimeout` | 60 秒 | 操作ごとに中止を要求するまでの時間。`Timeout.InfiniteTimeSpan` で無効 |
| `CancellationGracePeriod` | 5 秒 | 中止要求から応答がなければ隔離するまでの猶予 |
| `HistoryCapacity` | 128 件 | 診断履歴の上限。0 で履歴を無効化 |
| `SynchronizationContext` | `null` | ホストが管理する実行先 |

## 障害を検出し、回収する

- **取得失敗**　`SceneOperationException` の `Path`、`Phase`、`InstanceId`、`InnerException` を確認する。失敗の通知後にも巻き戻しは続き得る。開始に失敗しても、巻き戻しが成功した場合は他者の `Hold` が残る。旧世代が `Hold` だけを伝えている間は、次世代の予約に別の利用者の開始失敗を伝えない。
- **外部アンロード**　ホストが保存した世代で `await runtime.ReportUnloadedAsync(instanceId)` を呼ぶ。古い世代、別環境、通常の解放中の通知は `false`。受理した場合は消えた実体を再解放せず、影響を受けた利用権の `Loss` に経路を残す。依存元の稼働もキャンセルし、無関係なシーンを維持する。
- **実体の破損**　シーンがまだ存在し、入口や必須の管理機能を失ったときは `await runtime.ReportFaultAsync(instanceId, cause)` を呼ぶ。依存元の権利を失効させ、依存元から順に停止し、壊れた実体にも `UnloadAsync` を実行する。通知の受理と回収完了は別なので、回収後を確認するには `WhenIdleAsync()` と `Explain` を使う。
- **回収失敗**　`DisposeAsync` で `SceneCleanupException.Failures` を検査する。停止に失敗した場合は依存を `Run`、解放に失敗した場合は `Hold` で維持する。隔離中と再試行中の新規取得は `SceneUnavailableException.Blocker` で原因をたどれる。
- **再試行**　`runtime.Explain(key)` で `RetryPhase` と `CanRetryCleanup` を調べる。ホストでも同じ実体に対する再実行が安全だと確認した上で `await runtime.RetryCleanupAsync(snapshot.InstanceId)` を呼ぶ。旧操作が返るまで再実行できない。既に失効した利用権は再発行しない。
- **応答がない場合**　未完了のロードは隔離後も枠を保持する。全枠が応答不能なら未開始のロードは失敗する。`WhenIdleAsync` はイベントと進行中の実処理がすべて終わるまで待つため、隔離後も未応答の操作があると完了しない。障害監視側で待つ時間を制限する。

## 循環検出と診断

1. `SceneCatalog` が読み込み前に必須依存を検査する。`SceneCatalogException.Issues` には循環の実経路（USG001）、自己依存（002）、未定義（003）、空の一覧・キーやアセット ID・直接依存の重複（009）が入る。`SceneDefinition.ForAsset` で物理アセットの識別子を明示できる。識別子は大文字小文字を区別する。
2. 同じ実行環境のライフサイクルフックから追加取得、終了、`WhenIdleAsync` を呼ぶと USG004 で拒否する。非同期の呼び出し元を `AsyncLocal` で追跡する。通常の実行コンテキストの伝播が前提となる。
3. 拡張処理同士で完了を待つ場合は、待機する区間を `using (runtime.Waits.Enter("UI#1", "World#2")) { await ready; }` のように登録する。逆方向の経路があれば `SceneWaitCycleException`（USG008）でその辺だけを拒否する。操作ごとに一意な名前を使う。未登録の Task や外部ロックは検出対象外。
4. `Explain(key)` で `Phase` と `Target`、直接の保持者 `Owners`、未成立の要求 `Pending`、購読者数と直近の障害を確認する。依存経由なら `Parent` をたどる。`History()` は要求・権利・世代・稼働・処理の ID、理由、時刻、操作時間などを記録する。物理ロード前の要求は `RequestId` で追い、成功した世代は `Granted` で確認する。理由には個人情報やセーブデータを含めない。

5. [`CaptureDiagnostics(previous)`](SceneRuntimeSnapshot.cs) で全シーン、公開契約、参照と履歴を同じ時点の値として読み取る。`previous` は省略可能。同じ Runtime で変更がなければ渡したインスタンスが戻る。`OperationElapsed` は採取時点の値。新たな権利を作らず、公開物の値を渡さず、生存確認のコールバックも呼ばない。
6. `SceneRuntimeOptions.TrackDependencyReads` を有効にすると、稼働単位で成功した `SceneActivation.Require<T>` の参照先を記録する。購読はスコープ別に収録する。参照の記録は保持条件に影響しない。履歴容量を 0 にしても現在の状態を確認できる。

[検証モデルの Roslyn 解析器](../../verification/README.md) は別プロジェクトで動く。Core の利用だけでコンパイル時の診断が有効になることはない。

## 競合テストを再現する

リポジトリのルートで一度 `dotnet restore USceneGraph.sln --locked-mode` を実行する。[InterleavingTests](../../tests/USceneGraph.Core.Tests/InterleavingTests.cs) は 5 シーンの共有地形と 9 シーンの港湾で、既定では各構成の正常系・障害系それぞれ 64 シード × 128 回の操作選択を行う。大きな試験は PowerShell で次のように実行する。

```powershell
$env:USG_STRESS_SEEDS = '32768'
dotnet test tests/USceneGraph.Core.Tests -c Release --no-restore --filter "FullyQualifiedName~InterleavingTests"
Remove-Item Env:USG_STRESS_SEEDS
```

失敗メッセージにはシード、手順位置、直近の操作を含む。この試験は手動で完了を配送する。[別スレッドからの同時要求](../../tests/USceneGraph.Core.Tests/ConcurrencyTests.cs) と [期限超過](../../tests/USceneGraph.Core.Tests/TimeoutTests.cs) は別に検査している。
