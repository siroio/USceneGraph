# USceneGraph for Unity

複数の利用者が必要とするシーンを Additive で一度だけ読み込み、最後の利用者が返すまで維持する。`USceneGraph.Core` が所有権と依存関係を決め、[UnitySceneHost](USceneGraph.Unity/UnitySceneHost.cs) が Unity の実体と結び付ける。対象は Unity 6000.3。標準の Build Scene List と `SceneManager` を使う。

## プロジェクトへの導入

1. Package Manager の **Install package from disk** で、このフォルダーの [package.json](package.json) を選ぶ。パッケージ名は `com.siroio.uscenegraph`。
2. ゲーム側で Assembly Definition を使う場合は `USceneGraph.Core` と `USceneGraph.Unity` を参照する。ビルド処理を含む `USceneGraph.Unity.Editor` は Editor 専用。
3. Bootstrap を起動シーンにして、管理対象のシーンも Build Profiles の Scene List で有効にする。Bootstrap は通常の利用権の対象外に置き、最後まで残す。
4. Enter Play Mode の **Reload Scene** を有効にする。**Reload Domain** は無効でもよい。シーンリロードを無効にした状態では、ホスト生成時に例外で設定を案内する。

### 管理対象シーンの構造

```text
Entry                  有効な唯一のルート。SceneEntry と必要に応じて SceneController
└── Content            SceneEntry.Content Root に指定した直下の唯一の子
    ├── Door           Objects の id を Door にして登録
    └── Game systems   ゲーム用のコンポーネントやオブジェクト
```

- `SceneEntry` の **Objects** に文字列 ID と同じ Content 内の GameObject を登録する。`Required` は、その公開物を失うと提供元を正常に保てない場合だけ有効にする。ID は型にかかわらずシーン内で一意にする。
- Content は編集時に表示してよい。Player には [ビルド処理](USceneGraph.Unity.Editor/SceneEntryProcessor.cs) が Content を無効にしたコピーを渡す。Editor 再生の追加ロードでは [SceneEntry](USceneGraph.Unity/SceneEntry.cs) が実行順 `-32000` で Content を先に無効化する。この実行順を変更せず、ゲーム側のスクリプトはそれより後にする。
- 最初の `Hold` を発行する前に、入口、ルート構造、公開設定、欠落スクリプト、Content 内の `MonoBehaviour.didAwake` を検査する。すでに走った `Awake` の副作用は取り消せない。Entry 自体の `Awake` や `OnEnable` にはゲーム処理を置かない。
- `Hold` はゲーム用ルートを止めてシーンを保持する。Unity のロードは最後まで進め、`allowSceneActivation` を保留しない。シーン全体のライティング設定などへの影響はプロジェクト側で確認する。

## Unity Editor の Scene Graph

**Window → USceneGraph → Scene Graph** を開く。編集時はプロジェクトの宣言を表示し、再生中は実際の `UnitySceneHost` ごとに状態を表示する。グラフは権利の取得・返却を行わない。

### 編集時の準備

1. **Assets → Create → USceneGraph → Scene Catalog** で [SceneCatalogAsset](USceneGraph.Unity/SceneCatalogAsset.cs) を作る。グラフの「新規」からも作成できる。
2. Inspector の `Scenes` に一意な `Key` とシーンアセットを指定する。`Requires` には直接必要なシーンのキーを入れる。たとえば `A` と `B` の両方に `Terrain` を指定する。シーンを移動した場合はアセットを再指定し、Build Scene List と照合する。
3. グラフ上部でカタログを選ぶ。シーンが開かれていなくても [プレビューシーン](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/SceneManagement.EditorSceneManager.OpenPreviewScene.html) を使って順に検査する。編集中のシーンでは未保存の内容を使う。検査はシーンを保存しない。`ExecuteAlways` などの独自処理はプレビュー環境でも副作用が出ないようにする。
4. ゲーム側から `new UnitySceneHost(catalog.Build())` に同じアセットを渡す。コードで `SceneCatalog` を作る構成でも、再生中のグラフは利用できる。実行中のホストには作成時の定義が使われる。

シーンに保存するオブジェクト参照には [SerializedSceneRef<T>](USceneGraph.Unity/SerializedSceneRef.cs) を使う。たとえば次のフィールドを `A` に置き、Inspector で `Scene Key = B`、`Export Id = Door` と設定する。`B` の `SceneEntry.Objects` で `Door` を公開する。

```csharp
[SerializeField] private SerializedSceneRef<GameObject> destination = new();

public IDisposable Watch(SceneScope owner)
{
    return owner.Observe(destination.Value,
        door => { if (door.TryGet(out var value)) Debug.Log(value.name); },
        () => Debug.Log("Door の公開が終了しました"));
}
```

`System`、`UnityEngine`、`USceneGraph`、`USceneGraph.Unity` をインポートする。購読は返り値の `Dispose()` または所有スコープの終了で解除する。保存したフィールドや購読だけでは `B` はロードされない。

### ポートの読み方

[Unity の GraphView](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Experimental.GraphView.GraphView.html) を使う。右側の出力ポートは要求や参照の種別、左側の入力ポートは利用元の名前を示す。ノードの移動と選択、ズーム、接続の描画、全体表示は Unity が担当する。`UnityEditor.Experimental.GraphView` への依存は Editor 専用の [GraphCanvas](USceneGraph.Unity.Editor/GraphCanvas.cs) と [GraphWire](USceneGraph.Unity.Editor/GraphWire.cs) に限定している。

| グラフの表示 | 意味 |
|---|---|
| 必須 | 利用側から必須依存先への宣言。循環は USG001 と実経路で表示する |
| `Run` / `Hold` | 発行済みの取得権、または親シーンが依存先に渡している要求。必須依存に需要があるときは「必須 Run」などのポート名で表示する |
| 予約 | 取得が完了していない要求 |
| 参照 / Require / 監視 | 保存した参照、現在の稼働で成功した `SceneActivation.Require<T>`、スコープの `Observe`。種別と型は詳細欄で確認する |

- **解放されない理由**　対象を選んで「保持の理由」を開く。直接の保持数と起点の数は異なる。共有依存を経由するときは取得権・予約ごとに最短経路の一つを表示する。同じ起点から複数の経路があれば上部の「保持経路」で確認できる。停止・解放処理中や隔離中は、処理番号、経過時間、失敗した段階や例外も確認する。
- **参照元の確認**　「利用元」「利用先」から移動できる。編集時の「参照元を開いて選択」は対象の GameObject を選択する。「必須依存も開く」は選択したシーンと推移的な必須依存を Additive で開く。編集中のシーンを残し、任意参照の先は追加しない。再生前には管理対象シーンを閉じ、Bootstrap を起点にする。
- **移動・絞り込み**　ホイールでズーム、ノードをドラッグして配置し、「選択」「全体」で表示範囲を変更する。「整列」で依存順の初期配置に戻す。接続の定義はカタログや参照元の Inspector で変更する。キー、パス、保持理由、公開 ID で検索できる。60 シーンを超える場合は選択の周辺から始める。表示上限は 150 ノード、450 本。同種の線はまとめ、表示外の件数を下部に出す。検索と詳細欄は表示上限の影響を受けない。

### 調査時の注意

- 再生中は開いているウィンドウで約 0.2 秒ごとにホストを調べる。短い処理は「直近の履歴」で調べる。履歴は Core の設定容量内から対象の直近 16 件を表示する。「表示を固定」は表示だけを止める。「再検査」は固定を解除し、参照フィールドを読み直す。
- 静的な検査対象はシーン内の MonoBehaviour に保存した `SerializedSceneRef<T>` と `SceneEntry.Objects`。実行中は実体の初回検査、検査済みの保存データ、現在の公開契約を使う。コードだけで公開する ID は再生中に確認する。動的に変更した参照フィールドは「再検査」で反映する。任意の C# 変数、文字列での検索、瞬間的なハンドルの貸し出しを網羅するものではない。
- 表示中の操作時刻はサンプル時点の経過時間から補間する。ハンドルの有効性は利用時に `TryGet` で確認する。取得理由は診断表示と履歴に残るため、個人情報を含めない。

## 取得と返却

次は検証用プロジェクトのパスを使った例。ゲームでは Bootstrap でセッションごとにホストを一つ作り、同じ `Runtime.Root` の子をワールドやクエストに渡す。

```csharp
using System.Threading.Tasks;
using UnityEngine;
using USceneGraph;
using USceneGraph.Unity;

public static class TownExample
{
    public static async Task RunAsync()
    {
        var catalog = new SceneCatalog(new[]
        {
            SceneDefinition.ForAsset("Terrain", "Assets/Scenes/Terrain.unity"),
            SceneDefinition.ForAsset("A", "Assets/Scenes/East/Area.unity", "Terrain"),
            SceneDefinition.ForAsset("B", "Assets/Scenes/West/Area.unity", "Terrain"),
            SceneDefinition.ForAsset("Audio", "Assets/Scenes/Audio.unity")
        });

        await using var host = new UnitySceneHost(catalog);
        var app = host.Runtime.Root;
        await using var world = app.CreateChild("World");
        await using var quest = app.CreateChild("Quest");
        await using var audio = await app.AcquireAsync("Audio", SceneMode.Run, "session");

        await using var pin = await quest.AcquireAsync("A", SceneMode.Hold, "quest");
        SceneHandle<GameObject> oldDoor;
        await using (var east = await world.AcquireAsync("A", SceneMode.Run, "player"))
        {
            oldDoor = east.Require<GameObject>("Door");
            if (oldDoor.TryGet(out var door)) Debug.Log(door.name);
            await using var west = await world.AcquireAsync("B", SceneMode.Run, "map");
            Debug.Log(host.Runtime.Explain("Terrain").Owners.Count); // 2
        }

        Debug.Log(oldDoor.TryGet(out _));                  // false
        Debug.Log(host.Runtime.Explain("A").Phase);       // Held
        Debug.Log(host.Runtime.Explain("Terrain").Phase); // Held
    }
}
```

A の `Run` と `Hold` は別の利用権。同じ A が Terrain に出す要求は一つで、最も強いモードを使う。B が離れた後、A の最後の `Run` を返すと A と Terrain は `Held` になる。再び `Run` を取得すると同じ物理シーンで公開世代だけが進む。最後の `Hold` を返すと A、Terrain の順に解放する。Audio は独立して維持できる。

## コンポーネントやマネージャーを公開する

[SceneController](USceneGraph.Unity/SceneController.cs) を継承し、Entry と同じオブジェクトに一つだけ置く。`SceneExports.Publish<T>` は所属シーンと Unity の生存判定を検査する。T には GameObject、Component、またはそのコンポーネントが実装するインターフェースを指定できる。取得側には同じ型を指定する。

```csharp
using UnityEngine;
using USceneGraph.Unity;

public sealed class AudioController : SceneController
{
    [SerializeField] private AudioSource source;

    public override void RegisterExports(SceneExports exports)
    {
        exports.Publish("Mixer", source, required: true);
    }
}
```

- `Run` の所有者は `audio.Require<AudioSource>("Mixer")` で参照を取得する。`Hold` からの取得は拒否する。使用直前と `await` の後で必ず `TryGet` を呼ぶ。取り出した生のオブジェクトは失効させられない。
- ほかのシーンが必須の場合は `SceneDefinition.ForAsset` で直接の依存を宣言し、`InitializeAsync` で `activation.Require<ITerrain>("Terrain", "Service")` のように取得する。循環はカタログ構築時に拒否する。フック内で `AcquireAsync` や解放完了を待たない。
- 保持しない参照には `scope.TryResolve` または `scope.Observe` を使う。`new SceneRef<GameObject>("A", "Door")` が対象を表す。監視は対象のロードや保持を要求しない。購読は `Dispose` またはスコープ終了で解除する。
- 公開後は明示登録した対象だけを `LateUpdate` で確認する。任意の対象が消えたらその ID だけを取り下げる。必須の対象、入口、管理コントローラーを失った場合は依存元の権利も失効し、まだ存在するシーンを回収する。Content 自体の有効状態は Adapter が管理する。外部から切り替えて稼働状態と矛盾した場合も障害として扱う。表示制御が必要な場合はその下の子を使う。

## 起動と停止の順序

| 段階 | Content | コントローラーと公開 |
|---|---|---|
| 読み込み・Hold | 無効 | 読み込み世代を確定し、入口を検査する |
| 開始 | 無効 | `RegisterExports` で公開候補を登録し、`InitializeAsync` で依存を取得する |
| 稼働 | 有効 | `ActivateAsync` が成功し、公開検査が終わってから外部へ公開する |
| 停止 | 有効 | 先に公開を取り消し、稼働トークンをキャンセルして `DeactivateAsync` を呼ぶ |
| 待機・解放 | 無効 | `TerminateAsync` の後に Hold へ戻す。需要がなければ実体をアンロードする |

各開始処理が途中で失敗した場合も、着手済みの段階の後始末を呼ぶ。登録処理ではリソースを確保しない。停止に失敗した場合は実体と依存先を隔離状態で維持し、再試行時には失敗した段階から続ける。フックは渡されたトークンに応答し、副作用を伴う後始末を安全に再試行できるようにする。

## 運用上の境界

- ホストの作成と Unity オブジェクトの参照は Play 中のメインスレッドで行う。通常の取得・返却はワーカーからも依頼できる。Unity のスレッドで `.Wait()` や `.Result` による同期ブロックを行わない。
- アセット ID は拡張子と大文字小文字を含めた有効なビルドパス。別システムのロード済み・ロード中シーンは引き取らない。独自のローダーと同じパスを同時に管理しない。Active Scene は切り替えず、返却時は保持した `Scene` の実体を指定する。
- 要求元のキャンセルはその要求だけを取り消す。Unity に提出済みのロードを最後まで追跡し、残る要求がゼロなら公開せずに解放する。`WhenIdleAsync()` で進行中の操作の収束を待てる。
- `Runtime.Explain(key)` で保持者、待機者、失敗理由、回収可否を調べる。`host.TryGetScene(instanceId, out var scene)` は診断用で、権利を追加しない。外部アンロード時は `lease.Loss.Path` に依存経路が残る。復旧後は新しい権利を取得する。
- 解放できない場合は `SceneCleanupException` を受け取る。最後のシーンを解放しようとした場合など、原因を取り除き `CanRetryCleanup` と対象世代を確認してから `await host.Runtime.RetryCleanupAsync(id)` を呼ぶ。
- 通常終了時には `await host.DisposeAsync()` で回収を待つ。再生停止時にも古い所有権を閉じるが、終了時の非同期フックの完了には明示的な終了処理が必要。

Navigation、ストリーミング範囲の決定、Addressables はこのパッケージの現時点の範囲外。
