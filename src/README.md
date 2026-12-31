# USceneGraph for Unity

複数の利用者が必要とするシーンを Additive で一度だけ読み込み、最後の利用者が返すまで維持する。`USceneGraph.Core` が所有権と依存関係を決め、[UnitySceneHost](USceneGraph.Unity/UnitySceneHost.cs) が Unity の実体と結び付ける。対象は Unity 6000.3。Build Profiles の Scene List と Unity 標準の Addressables を同じカタログで使える。Addressables の導入は任意。

[画面・ワールド・サービス・コード生成の導入ガイド](Documentation~/index.md) に、UI Toolkit への接続、モーダルの待ち方、ワープの安全確認、生成と照合の手順をまとめた。

[通信とロールバック](Documentation~/multiplayer.md) では、プレイヤーの参加・退出、Netcode for GameObjects と EOS の併用、確定した tick でのシーン切り替えを扱う。

[Navigation Graph の設定と実行例](Documentation~/navigation.md) では、ビューの一括生成、起動、入れ子のセッション、型付きの引数、複数階層の Back、独自の遷移と先読み、メモリ予算と失敗時の復元を扱う。既存カタログの既定は Routes。UniTask、VContainer、R3 はそれぞれ任意で利用できる。

## プロジェクトへの導入

1. Package Manager の **Install package from disk** で、このフォルダーの [package.json](package.json) を選ぶ。配布された `.tgz` を使う場合は **Install package from tarball** で指定する。パッケージ名は `com.siroio.uscenegraph`。
2. ゲーム側で Assembly Definition を使う場合は `USceneGraph.Core` と `USceneGraph.Unity` を参照する。画面遷移を使うコードは `USceneGraph.Navigation`、ワールド制御を使うコードは `USceneGraph.Streaming` も追加する。ビルド処理を含む `USceneGraph.Unity.Editor` は Editor 専用。
3. Bootstrap を起動シーンにして、直接組み込むシーンを Build Profiles の Scene List で有効にする。Addressables で配信するシーンは Scene List から外す。Bootstrap は通常の利用権の対象外に置き、最後まで残す。
4. Enter Play Mode の **Reload Scene** を有効にする。**Reload Domain** は無効でもよい。シーンリロードを無効にした状態では、ホスト生成時に例外で設定を案内する。

### 管理対象シーンの構造

管理対象のシーンをアクティブにして、**Tools → USceneGraph → アクティブシーンに SceneEntry を作成** を選ぶ。確認後、既存のルートを順序と姿勢を保って `Content` の下に移す。変更は一度の Undo で戻せる。保存は手動で行う。起動シーンには実行しない。

既に `SceneEntry` がある場合や編集できないルートを含む場合は、変更前に中止する。マルチシーン編集では、ほかのシーンは変更しない。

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

## Addressables のシーンを使う

1. 使用するプロジェクトで Package Manager から `com.unity.addressables` を導入する。連携を有効にする範囲は 2.9.1 以上 3.0.0 未満。検証版は 2.9.1。ゲーム側に追加の asmdef 参照や初期化コードは不要。
2. **Window → Asset Management → Addressables → Groups** で対象シーンをグループに登録する。グループの **Include In Build** と **Include GUIDs in Catalog** を有効にする。カタログにアドレス文字列も含める場合は **Include Addresses in Catalog** を有効にする。
3. Scene Graph の「編集」でシーンを追加すると GUID が入る。既存ノードでは詳細の **シーン設定 → Addressables** をオンにする。「関連操作 → Addressables Groups を開く」で登録先に移れる。チェックはカタログの読み込み方法だけを変える。グループや Scene List からアセットを自動削除しない。
4. Scene Catalog を保存し、Generation Profile がある場合は再生成する。編集時はグループ名・アドレス・GUID で検索できる。二重登録、グループの設定不足、GUID 不一致はノードの警告を確認する。デバッグ専用シーンは通常配布するグループから外す。
5. Player 向けには Addressables のコンテンツをビルドする。今回の検証では **Build Addressables on Player Build** を有効にし、ローカルグループの実ファイルを使った。旧バージョンの Bundle を使い回す場合は、Content の停止処理を反映するため一度クリーンビルドする。

たとえば東西の `Area.unity` を別グループまたは別アドレスに置き、両方から Scene List の `Terrain` を必須にする。東を `HoldAsync` で先読みし、東西を `RunAsync` で起動する。東の `Hold` と `Run` はシーンを一つ共有し、`Run` がなくなると Content だけが停止する。東の最後の要求を返すと東のシーンが解放され、西が使う地形は残る。共有 Bundle が解放される時点は Addressables 側の参照数とグループのパック方法にもよる。

[AddressableDelivery](USceneGraph.Addressables/AddressableDelivery.cs) が Unity の [LoadSceneAsync](https://docs.unity3d.com/Packages/com.unity.addressables@2.9/manual/LoadingScenes.html) で Additive ロードし、返却された `Scene` と元のフルパスを照合する。シーンの activation は完了させ、`SceneEntry` で Content の起動を制御する。`Hold` は Bundle のダウンロードだけを行う処理ではない。シーン単位のハンドルは Adapter に任せ、ゲームから手動で `Addressables.Release` しない。

## Unity Editor の Scene Graph

**Window → USceneGraph → Scene Graph** を開く。編集時はプロジェクトの宣言を表示し、再生中は実際の `UnitySceneHost` ごとに状態を表示する。通常の表示と追跡は取得・返却を行わない。明示的な「テスト再生」だけが専用ホストを作る。

### グラフ内を移動する

- Scene Graph と Navigation Graph では **Ctrl / Cmd + F** で検索欄に移る。**F3** で次の一致、**Shift + F3** で前の一致へ移る。
- Scene Graph では一致したシーンの隣接ノードも描画する。巡回と一致件数は検索に直接一致したものだけが対象。**Enter** で検索を確定し、**↓** で一覧に移る。
- 再生中の「直接の保持」は、対象シーンを保持する要求の件数。複数の利用者が同じシーンを経由して依存先を保持する場合は、「保持の理由と経路」で各起点を確認できる。

### 編集時の準備

1. **Assets → Create → USceneGraph → Scene Catalog** で [SceneCatalogAsset](USceneGraph.Unity/SceneCatalogAsset.cs) を作る。Scene Graph で未選択なら「新規」、選択中なら「カタログ → 新規作成…」でも作成できる。
2. カタログをダブルクリックすると、書き込み可能な場合は編集状態で開く。**＋ シーン** で名前やフォルダーを検索するか、Project からシーンをドロップする。キーは一意にする。シーンを移動した場合はアセットを再指定し、Scene List または Addressables Groups と照合して再生成する。
3. 別のカタログに切り替えるときは左上のアセット欄で選ぶ。シーンが開かれていなくても [プレビューシーン](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/SceneManagement.EditorSceneManager.OpenPreviewScene.html) を使って順に検査する。編集中のシーンでは未保存の内容を使う。検査はシーンを保存しない。`ExecuteAlways` などの独自処理はプレビュー環境でも副作用が出ないようにする。
4. ゲーム側から同じアセットの `catalog.CreateHost()` を呼ぶ。コードで `SceneCatalog` を作る構成でも、再生中のグラフは利用できる。実行中のホストには作成時の定義が使われる。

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

### 一覧から選ぶ

Scene Graph の **一覧** で [Unity の MultiColumnListView](https://docs.unity3d.com/6000.3/Documentation/Manual/UIE-uxml-element-MultiColumnListView.html) に切り替える。列見出しを押して並べ替え、境界をドラッグして列幅を変えられる。グラフの 150 ノードの表示上限に関係なく、全件から検索に直接一致する行を表示する。長いパスは末尾を優先し、マウスを重ねると全体が見える。

- **検索**　Scene Graph 内で `Ctrl+F`（macOS は `Cmd+F`）を押す。キーやパスのほか、`DoorLink.destination` のような保存参照のフィールド名や、保持元のパス、取得理由でも絞り込める。検索欄から `↓` で一覧に移り、上下キーで行を選び、`Enter` でグラフに移動する。ダブルクリックや **グラフで表示** も使える。
- **編集時**　「開いている」「未保存」「問題あり」で絞り込める。「必須」は直接の必須依存の件数。`Ctrl`（macOS は `Cmd`）または `Shift` を押しながら行を選び、**作業セットに追加** を押す。保存済みの作業セットを選択中ならそのアセットを編集し、未選択なら下書きに追加する。どちらも開いているシーンはそのまま。**＋ シーン** でカタログに新しく登録したシーンはグラフで自動配置する。
- **再生中**　ロード済み・処理中、保持中（`Hold`）、予約、自動先読み、スコープ、問題の有無で絞り込める。シーン行の `←` は直接の保持元、スコープ行の `→` は保持先。同じ保持元から複数の要求がある場合は件数を併記する。「保持」列は成立した要求の数で、予約と監視は含めない。調査中に選択が変わらないよう、一覧を開くと Run の追跡を止める。
- **元の一覧に戻る**　グラフで同じシーンを選んだまま **一覧** を押すと、検索語と選択を復元する。詳細欄で依存先をたどった場合は、パンくずで元のシーンを選ぶと絞り込みも復元する。

### グラフから編集する

「詳細」で選択中のシーンと作業セットを開閉する。幅が 800 px 未満のドックでは詳細がグラフの下に移る。境界をドラッグすると配分を変更できる。長いキーは先頭と末尾を残して省略する。ポインターを重ねると全文を確認できる。

- **接続**　接続元を選び、詳細の「必須依存」か「先読み」で「＋ 追加…」を押す。既存のキーや未登録のシーンを検索して選ぶ。登録と接続は一度の Undo で戻せる。「解除」はその接続だけを外す。必須依存と先読みはそれぞれ 6 件以上になると 5 行のスクロール一覧に切り替わる。
- **グラフ上の操作**　シーンの右クリックからも接続先を選べる。右の出力ポートを同じ種類の左の入力ポートへドラッグしてもよい。重複、自己参照、必須依存の循環は候補から除く。先読みの往復は可能。保存参照や観測した利用関係は読み取り専用。
- **詳細**　「シーン設定」を開き、キー、シーン、デバッグ専用、見積もり、優先度を変更する。グラフを縮小しても入力欄の大きさは変わらない。キー変更は同じカタログ内の必須依存と先読みの参照先に反映する。シーンに保存した `SerializedSceneRef` やコード中のキーは個別に更新する。ノード削除はカタログの登録と接続だけを外し、シーンファイルは残す。
- **グループ**　複数選択してグラフのフィルターと同じ段にある「グループ → 選択をまとめる」を使い、タイトルをダブルクリックして名前を変える。グループは編集上の分類で、ロードや保持を発生させない。「関連操作 → グループを開く」で全メンバーと必須依存を Additive で開く。「グループ → グループから外す」で選択したノードだけを外せる。
- **保存**　編集はカタログに即時反映する。Unity の Undo / Redo に対応し、「保存」は選択したカタログだけを書き出す。位置とグループは Editor 専用の共有設定。閲覧・再生中の移動は保存しない。「編集中」をオフにすると閲覧に切り替わる。

### 作業セットで複数シーンを編集する

1. グラフで複数のシーンを選び、詳細の **作業セット → 選択を追加** を押す。右クリックの「作業セットに追加」も使える。「取り込み」から現在の選択、選択中のグループ、開いている登録シーンでまとめて置き換えられる。
2. **編集先** で Active Scene を選ぶ。必須依存はカタログから再計算し、共通の地形などは一度だけ加える。参照線や先読み候補は自動追加しない。行の「外す」はセットから外す操作で、シーンアセットは残る。
3. **追加で開く** で今の構成を維持し、不足分だけを開く。**切り替える…** では閉じるシーンを確認できる。共通のシーンは未保存の編集とともに保持する。閉じるシーンに変更があれば Unity が保存の要否を確認する。キャンセルすると構成は変わらない。
4. **保存…** で [SceneWorkset](USceneGraph.Unity.Editor/SceneWorkset.cs) を作成できる。保存内容はカタログ、選択したシーンと編集先のアセット参照。シーンキーを変更しても参照は維持される。既存セットの編集は Undo に対応する。Project でセットをダブルクリックすると、対象のカタログと差分を確認できる。
5. **テスト再生** では編集先を `Run` で取得する。管理シーンを編集したまま試す場合は「設定 → テスト起点」に管理対象外の起動シーンを指定する。再生中の保持や解放は実行中のホストが管理する。

**前の構成に戻す…** は、直近の構成変更前の順序、ロード状態、Active Scene に一度だけ戻す。[復元情報](USceneGraph.Unity.Editor/WorksetSession.cs) は Unity の [SessionState](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/SessionState.html) に保存し、再生やスクリプトの再コンパイル後も同じ Editor セッションで使える。破棄したシーンの編集内容は復元できない。新規シーンは先に保存する。操作中に構成やカタログが変わった場合は再確認を求め、開く途中に失敗した場合は元の構成への復帰を試みる。

### 自動先読み

[参考記事の自動 Preload](https://tech.sumzap.co.jp/entry/unity-navigation-framework-design-and-implementation#%E8%87%AA%E5%8B%95-Preload) を、同時に複数の稼働シーンがある場合にも使えるようにした。

1. `A → B → Audio` の「先読み」をつなぎ、`A` と `B` の「必須」を `Terrain` につなぐ。
2. ツールバーの「設定」を開き、深さを `2`、件数を `2`、予算を `16` MiB にする。既定の深さは `0` で無効。各ノードの「シーン設定 → 見積もり (MiB)」で `B` は `8`、`Audio` は `3` と入力する。数値は説明用で、実機で計測した値を使う。
3. `A` を選ぶと、詳細の「先読みの見積もり」に追加分 `11 / 16 MiB` が表示される。展開すると候補ごとの距離、採否、追加量を確認できる。共通の `Terrain` は `A` の稼働に必要なため二重に計上しない。新たに必要な依存先を含め、見積もりが `0` の場合は候補から外し、理由を表示する。
4. ゲーム側は通常どおり `Run` を取得する。直接の `Run` が成立した各シーンから、宣言した先読みだけを幅優先でたどり、距離の短い順、優先度の高い順、キーの昇順で選ぶ。複数の起点から同じ候補に到達しても `App/AutoPreload` の `Hold` は一つ。ノードには最短の代表起点を表示する。再生中に候補を選ぶと「先読み範囲内の Run」に、範囲内の各 `Run` からの最短経路を一つずつ表示する。経路数と実際の保持数は区別する。
5. 先読み済みの `B` を `Run` で取得すると同じ実体を使う。移動前の `Run` は移動先の取得成功後に返す。範囲外になった候補の自動 `Hold` だけを返し、手動の `Run` や `Hold` は維持する。失敗した候補は計画から一度外れるまで自動再試行しない。通常の取得は別途試せる。

予算は自動先読みの追加見積もりに対する上限。実メモリや解放中の一時的な重複は制限しない。処理の詳細と稼働中の上限変更は [Core の先読み](USceneGraph.Core/README.md) を参照。

### 選んだシーンでテスト再生する

「設定」の「テスト起点」に管理対象外の `Bootstrap` を設定し、ノードを選んで「テスト再生」を押す。Unity の [playModeStartScene](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/SceneManagement.EditorSceneManager-playModeStartScene.html) を今回だけ使用し、元の指定を復元する。複数のシーンを開いている状態から試せる。起点を未指定にすると通常の再生設定を使う。既に開いている管理対象のシーンはローダーが二重取得を拒否する。テスト用の Additive ロードには保存済みのシーン内容が使われる。

- 既存のゲーム用ホストがある場合、テスト起動を中止して通常の観察に切り替える。
- 専用ホストで「ここへ移動」を押すと、対象を `Run` で取得後に元の `Run` を返す。失敗時は元のシーンを維持する。「Hold を追加」「Hold を返却」で手動の固定も試せる。
- 「テスト用ホストを閉じる」でテストの取得を終了する。Unity の再生停止で元の編集状態とシーン選択に戻る。

### Editor スクリプトから設定する

Editor 専用アセンブリから `USceneGraph.Unity.Editor` を参照する。次は `A` と `Terrain` を登録済みのカタログに西区画を追加する例。

```csharp
using UnityEditor;
using UnityEngine;
using USceneGraph.Unity;
using USceneGraph.Unity.Editor;

static class WorldAuthoring
{
    public static void AddWest(SceneCatalogAsset asset, SceneAsset west)
    {
        var graph = new SceneGraphAuthoring(asset);
        graph.AddScene(west, new Vector2(370, 220), "B");
        graph.SetGroup(new[] { "A", "B" }, "World");
        graph.Connect("B", "Terrain", SceneLink.Required);
        graph.Connect("A", "B", SceneLink.Preload);
        graph.SetEstimate("B", 8, 5);
        graph.SetLimits(1, 2, 16);
        graph.Save();
    }
}
```

### ポートの読み方

[Unity の GraphView](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Experimental.GraphView.GraphView.html) を使う。閲覧時は右側の出力ポートが要求や参照の種別、左側の入力ポートが利用元の名前を示す。同じ列で上下に隣接するノード間の参照は、見出しを避けて下側の出力と上側の入力を結ぶ場合がある。ノードの移動と選択、ズーム、接続の描画、全体表示は Unity が担当する。検索に [SearchWindow](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Experimental.GraphView.SearchWindow.html)、現在位置の確認に [MiniMap](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/Experimental.GraphView.MiniMap.html) を使う。実装は Editor 専用の [グラフ](USceneGraph.Unity.Editor/GraphCanvas.cs)、[ポートと線](USceneGraph.Unity.Editor/GraphWire.cs)、[検索候補](USceneGraph.Unity.Editor/SceneGraphSearch.cs)、[接続と入力欄](USceneGraph.Unity.Editor/GraphPanel.Authoring.cs) を参照。

| グラフの表示 | 意味 |
|---|---|
| 必須 | 利用側から必須依存先への宣言。循環は USG001 と実経路で表示する |
| `Run` / `Hold` | 発行済みの取得権、または親シーンが依存先に渡している要求。必須依存に需要があるときは「必須 Run」などのポート名で表示する |
| 先読み | 自動先読みを許可した導線。実際の保持は `App/AutoPreload` の予約と `Hold` で確認する |
| 予約 | 取得が完了していない要求 |
| 参照 / Require / 監視 | 保存した参照、現在の稼働で成功した `SceneActivation.Require<T>`、スコープの `Observe`。種別と型は詳細欄で確認する |

- **再生中の初期表示**　実際の取得、予約、必須依存先に渡る要求を表示する。「必須」「先読み」「参照」で宣言や参照線を追加できる。監視だけのスコープも名前で検索できる。
- **解放されない理由**　対象を選ぶと詳細に「直接の保持元」と「保持の理由」が出る。「保持経路を表示」で選択したシーンへの要求だけに絞り、「絞り込み解除」で戻る。直接の保持元の数と起点の数は異なる。共有依存を経由するときは取得権・予約ごとに最短経路の一つを表示する。同じ起点から複数の経路がある場合もグラフ上で確認できる。停止・解放処理中や隔離中は、処理番号、経過時間、失敗した段階や例外も確認する。
- **1 件だけ追う**　「保持の理由」の **経路** でその要求の最短経路を一つ表示する。取得番号は理由にポインターを重ねると確認でき、同じ経路の要求が複数ある場合は一覧にも表示する。個別の経路ではシーンの監視数をノードのツールチップで確認できる。同じスコープから同じシーンへの取得が複数あっても、要求 ID で区別し、予約から取得成立まで追跡する。必須依存のモードは依存元の要求を集約した結果なので、起点の `Hold` と依存先への `Run` が同時に見えることがある。要求を返却すると残っている経路の表示に戻る。**全経路を表示** でも戻せる。個別経路の配置はカタログに保存しない。
- **参照元の確認**　「利用元」「利用先」から移動できる。編集中は「保存参照」を開く。編集時の「参照元を開いて選択」は対象の GameObject を選択する。「関連操作 → 必須依存も開く」は選択したシーンと推移的な必須依存を Additive で開く。編集中のシーンを残し、任意参照の先は追加しない。複数シーンを開いた状態でテスト再生するときは起動用の Bootstrap を指定する。
- **移動・絞り込み**　狭いウィンドウでは選択したシーンを中心に表示する。「全体表示」で全体に合わせ、下部の倍率をクリックすると等倍に戻る。「ミニマップ」で現在位置を確認できる。ホイールでズームし、ノードをドラッグして配置する。「整列」で依存順の初期配置に戻す。キー、パス、グループ名、保持理由、公開 ID で検索できる。60 シーンを超える場合は選択の周辺から始める。表示上限は 150 ノード、450 本。同種の線はまとめ、表示外の件数を下部に出す。検索と詳細欄は表示上限の影響を受けない。

保持理由の「起点」やインスペクター内のリンクから移動すると、パンくずに移動元が残る。元のシーン名を押すと選択、検索語、保持経路の絞り込みを復元する。ホストを切り替えた場合や対象が消えた場合は以前の経路を取り除く。

### 調査時の注意

- ホストが複数あるときだけ切り替え欄を表示する。「再生中」にポインターを重ねるとホストの完全な ID を読める。選択シーンの世代と起動 ID は「実行情報」、画面の遷移ログは「画面 → 遷移履歴」で確認する。
- 「追跡 ON」は選択中のホストで現在有効な直接の `Run` のうち、最後に成立したシーンを選ぶ。画面外なら Unity の選択フレームを使う。別のノードを選んだり検索すると追跡を停止する。追跡ボタンで再開できる。
- 再生中は開いているウィンドウで約 0.2 秒ごとにホストを調べる。短い処理は「直近の履歴」で調べる。履歴は Core の設定容量内から対象の直近 16 件を表示する。「表示を固定」は表示だけを止める。「再検査」は固定を解除し、参照フィールドを読み直す。
- 静的な検査対象はシーン内の MonoBehaviour に保存した `SerializedSceneRef<T>` と `SceneEntry.Objects`。実行中は実体の初回検査、検査済みの保存データ、現在の公開契約を使う。コードだけで公開する ID は再生中に確認する。動的に変更した参照フィールドは「再検査」で反映する。任意の C# 変数、文字列での検索、瞬間的なハンドルの貸し出しを網羅するものではない。
- 表示中の操作時刻はサンプル時点の経過時間から補間する。ハンドルの有効性は利用時に `TryGet` で確認する。取得理由は診断表示と履歴に残るため、個人情報を含めない。

## 取得と返却

次は検証用プロジェクトのパスを使った例。ゲームでは Bootstrap でセッションごとにホストを一つ作り、同じ `host.Root` の子をワールドやクエストに渡す。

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
        var app = host.Root;
        await using var world = app.CreateChild("World");
        await using var quest = app.CreateChild("Quest");
        await using var audio = await app.RunAsync("Audio", "session");

        await using var pin = await quest.HoldAsync("A", "quest");
        SceneHandle<GameObject> oldDoor;
        await using (var east = await world.RunAsync("A", "player"))
        {
            oldDoor = east.Require<GameObject>("Door");
            if (oldDoor.TryGet(out var door)) Debug.Log(door.name);
            await using var west = await world.RunAsync("B", "map");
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
- アセット ID は拡張子と大文字小文字を含めたフルパス。Addressables の場合もパスと GUID の両方が必要。Editor の「デバッグ専用」は配信グループにも Scene List にもない検証用アセットを再生中に読み込める。別システムのロード済み・ロード中シーンは引き取らない。独自のローダーと同じパスを同時に管理しない。Active Scene は切り替えず、返却時は保持した `Scene` の実体を指定する。
- 要求元のキャンセルはその要求だけを取り消す。Unity に提出済みのロードを最後まで追跡し、残る要求がゼロなら公開せずに解放する。`WhenIdleAsync()` で進行中の操作の収束を待てる。
- `Runtime.Explain(key)` で保持者、待機者、失敗理由、回収可否を調べる。`host.TryGetScene(instanceId, out var scene)` は診断用で、権利を追加しない。外部アンロード時は `lease.Loss.Path` に依存経路が残る。復旧後は新しい権利を取得する。
- 解放できない場合は `SceneCleanupException` を受け取る。最後のシーンを解放しようとした場合など、原因を取り除き `CanRetryCleanup` と対象世代を確認してから `await host.Runtime.RetryCleanupAsync(id)` を呼ぶ。
- 通常終了時には `await host.DisposeAsync()` で回収を待つ。再生停止時にも古い所有権を閉じるが、終了時の非同期フックの完了には明示的な終了処理が必要。

リモートカタログの更新方針、同じシーンの複製配置、独立した物理ワールドの分離は対象外。配布用 Roslyn Analyzer は任意導入で、パッケージ本体には DLL を格納しない。
