# Navigation Graph で画面遷移を設計する

一つのゲームセッションで `UnitySceneHost` と `NavigationHost` を一つずつ起動し、各シーンには同じ `INavigation` を渡す。入力先、履歴、モーダルの所有者はここで決まる。音声や区画は同じ `SceneRuntime` を使う。画面の回答を待つ間もワールドを移動できる。

## 最初の経路を作る

1. [シーンの準備](../README.md) を済ませ、**Assets → Create → USceneGraph → Navigation Catalog** を作る。Scene Catalog の Navigation に割り当て、作ったアセットをダブルクリックする。
2. ツールバーで **Tree** を選ぶ。種類を **画面** にし、ID に `Home` を入力して **＋ 追加**。何も選んでいないと起点になる。Home を選択して `Party`、Party を選択して `Battle` を追加する。既存ノード同士は Out から In にドラッグして接続する。
3. Home と Party を複数選択し、種類を **セッション** に変えて `Lobby` を追加する。グループを選び **必要なシーン** に `Audio` を追加する。Party に `Terrain`、Battle に `B` を指定する。B が Terrain に依存していると、両方の要求があっても地形は一つで済む。
4. **モーダル** で `Confirm` を追加する。モーダルは `PresentAsync` で開くため、通常画面の線はつながない。確認中に戻る操作を許可するかは **戻るで閉じる** で決める。
5. Home → Party の線を選んで **Cross**、Party → Battle を **OutIn** にする。**グラフ設定** で深さを 1、件数と MiB を正の値にし、Party → Battle の **先読み** を有効にする。**保存** を押す。

画面をグループにドラッグすると所属が変わる。右の **詳細** でも変更できる。空のセッションは **グラフ設定** から選べる。セッションの階層は **親セッション** で指定する。GraphView の Group には直接所属する画面を収め、グループ名には `Lobby / Team` のように親からの経路を表示する。親子関係の循環や重複した ID は、アセットの更新前に拒否する。設定変更は Unity の Undo に対応する。

### どこへ進めてどこへ戻るか

| モード | Push / Replace の許可 | Back |
|---|---|---|
| Routes | 明示した接続。既存カタログの既定 | 訪問順。起点と単一画面を再訪したときは重複部分を整理する |
| Tree | 接続、起点、許可したショートカット | 遷移元にかかわらず定義された親へ戻る |
| Stack | 同じマップの任意の通常画面 | 訪問順。同じ画面への再訪でその位置から積み直す |

- Tree の親は入ってくる線が 1 本なら自動で決まる。複数のときは **Tree の親** を指定する。セッションの親は共有期間を、Tree の親は戻り先を決める。遷移の往復は許可するが、親だけをたどって循環する定義は拒否する。
- Tree の `Global` はすべての通常画面、`Scoped` は指定した画面とその子孫からの直接移動を許可する。未訪問の親へ戻る際は `defaultArguments` を使う。既定値では開けない画面には生成関数を登録するか、**戻り先にする** を外す。親への移動に不要な画面のビューやシーンは生成しない。
- `SelectTabAsync` はタブ単位で履歴を保持する。`ResetAsync` は起点からやり直す。`HistoryCapacity` は診断ログの件数で、Back の深さとは独立している。
- スクリプトで編集するときは Editor 専用の `USceneGraph.Unity.Editor.NavigationGraphAuthoring` を使う。例は `var edit = new NavigationGraphAuthoring(asset); edit.Add("Shop", "Home", session: "Lobby"); edit.Save();`。再生中は読み取り専用。

## 型を生成して接続する

上記の例では Home、Party、Battle と Lobby の引数を `System.Int32`、Battle の戻り値を `System.Boolean` にする。Confirm は **引数型を生成** を有効にし、回答型を `System.Boolean` にする。[Generation Profile](index.md#コード生成とビルド検査) を設定し、保存して **C# 生成** を押す。プロファイルが有効なとき、生成物が古いままではビルドできない。

ツールバーの **生成設定** から **Project Settings → USceneGraph** に移動できる。プロファイルと出力先、Scene Graph、Navigation Graph を確認できる。ビルドに使うプロファイルはプロジェクト全体で 1 件だけ有効にする。

C# 生成後、画面の **ビューの雛形を作成** を押すと、プロファイルと同じフォルダーに `Nav_Home.cs` などを一度だけ作成する。既存のファイルは上書きしない。既定の雛形には `SceneBindings.Nav_Home.CreateView(context, arguments, parent)` がある。`parent` には UIDocument 内の画面表示用 VisualElement を渡す。雛形を使うときの登録例は `SceneBindings.Nav_Home.Bind(views, (c, args) => SceneBindings.Nav_Home.CreateView(c, args, parent));`。自作する場合はプロファイルの **View Template** にプロジェクトで管理する TextAsset を指定する。`#NAMESPACE#`、`#SCRIPTNAME#`、`#ARGUMENTS#` を含める。テンプレートは新規作成時にだけ使う。

```csharp
// Home, Party, Battle, Confirm はゲーム側のビュー生成メソッド。
var catalog = asset.Build();
var views = new NavigationBindings();
SceneBindings.BindSession_Lobby(views, null);
SceneBindings.Nav_Home.Bind(views, Home);
SceneBindings.Nav_Party.Bind(views, Party);
SceneBindings.Nav_Battle.Bind(views, Battle);
SceneBindings.Nav_Confirm.Bind(views, Confirm);
var program = asset.navigation.Bind(views, catalog);
var host = new UnitySceneHost(catalog);
var nav = host.StartNavigation(program);

var session = SessionValues.For(SceneBindings.Session_Lobby(program), 1);
var home = await nav.ResetAsync(SceneBindings.Screen_Home(program), 0, sessions: session);
if (!home.Succeeded) return;
var next = await nav.PushAsync(SceneBindings.Nav_Home.Next.To_Party(program), 3);
```

`Nav_Home.Next.All(program)` は定義上の接続先を返す。実際に入れるかはルーターとガードが判定する。生成した `View` を継承することも、`ToolkitScreen` を返すこともできる。生成ファイルの外で同じアセンブリ、同じ名前空間の partial 型を拡張する。

```csharp
public static partial class SceneBindings
{
    public static partial class Nav_Confirm
    {
        public sealed partial class Parameter
        {
            public string Question { get; set; } = "";
        }
    }
}
```

- **セッション**　`SessionValues.For(...).With(...)` で複数のセッションに別々の値を渡せる。同じ定義と共有キーを持つ共通の祖先は再利用される。プレイヤーやステージの ID ごとに作り直す場合は `BindSession_Lobby(views, createLobby, identity: id => id)` のように値型か文字列のキーを指定する。共有中の引数を差し替える用途には使わない。
- **通常画面**　編成番号は `context.Save("slot", value)`、再作成時は `context.TryRestore<int>("slot", out var slot)`。Battle から `await SceneBindings.Screen_Battle(program).ReturnAsync(context, true)` で戻る。受け側は `context.TryGetResult<bool>(out var won)` で結果を読む。古い画面のコールバックは `Stale` になる。
- **モーダル**　`PresentAsync` の完了時点で遷移の処理枠が空く。表示成功後に `Ticket.Result` を待つ。回答は `context.AnswerAsync(true)` で返す。所有スコープを閉じた場合は `ModalEnd.OwnerEnded` と区別する。[確認画面の例](index.md#確認画面でほかの操作を止めない) も参照。
- **競合**　処理中に別の遷移を依頼すると `Busy` が返る。ガードが `NeedsConfirmation` を返したら、確認後に同じ要求へ `confirmation: result.Stamp` を渡す。スタンプが古ければ入力を取り直す。表示、終了、準備のコールバックから同じホストの待機完了を待たない。

## 読み込む順番と画面演出

| 手順 | 実行順。括弧内は並行 | 選ぶ目安 |
|---|---|---|
| Default / Sequential | 覆う → 読込 → 閉じる → 開く → 覆いを外す | 旧画面を残して復元に備える |
| Default / Parallel | 覆う → 読込 →（閉じる、開く）→ 覆いを外す | 開閉だけを重ねる |
| Cross | （覆う、読込）→（閉じる、開く、覆いを外す） | メニュー間の切り替え。閉じ終わるまで旧画面を保持する |
| OutIn | 覆う → 閉じる → 旧画面を返却 → 読込 → 開く → 覆いを外す | 大きな画面同士の同時保持を減らす |

`Push` と `Replace` の直接接続に手順があれば最優先し、次に新規に入る最上位のセッション、最後にグラフの設定を使う。`Immediate` は時間のかかる開閉と覆いの演出を省略する。前後のフックと表示状態の変更は実行する。

**演出 ID** を指定した場合は、`Bind` より前に `views.Effect("Fade", () => new ToolkitFade(overlay, UnityEngine.Color.black, 0.15f));` のように登録する。`overlay` は Bootstrap に置く UI Toolkit の前面レイヤー。接続、入場セッション、移動先画面の順で ID を解決する。独自の順序が必要なら `StartNavigation` の前に設定する。

```csharp
var battle = SceneBindings.Screen_Battle(program);
var prepareTogether = new TransitionRecipe(
    TransitionStep.Cover | TransitionStep.Load,
    TransitionStep.Close,
    TransitionStep.Open,
    TransitionStep.Reveal);
program.Options.ResolveTransition = intent => intent.To == battle ? prepareTogether : null;
```

`null` は設定した手順に戻す。工程の重複や欠落、読込前の Open は拒否する。`Release` は Cover と Close の両方を終え、Load に入る前に単独で実行する。モーダルを開く場合、モーダルが残る場合、緊急復旧時には旧画面を先に捨てる手順を避ける。

OutIn は他の保持者がいるシーンを残しても予算に入るかを事前検査し、旧画面を返してから再検査する。遷移先の準備に失敗したら、確定前の履歴と保存値から元のビューを作り直す。ゲーム固有の選択値は変更時か Close で保存する。サーバーへの送信などの副作用を巻き戻す機能はない。復元にも失敗したときに備え、Bootstrap に `NavigationRecovery` を置き、`program.Options.EmergencyDisplay` に `Show` を登録する。

## シーンと画面データの先読み

- 接続ごとの **先読み**、または発信元の **全遷移先を先読み** で対象を選ぶ。深さ、件数、先読み MiB のどれかが 0 なら自動先読みは無効。遷移の確定後、深さが浅い順、優先度の高い順、画面 ID の順で予算内の候補を選ぶ。往復の辺があっても同じ画面の展開は一度だけ。
- シーンは `Hold` で準備する。使用時は同じシーンの `Run` を取得する。自動先読みを解除しても、音声、ワールド、別の画面、手動の固定などの保持者が残っていれば破棄されない。Scene Catalog のシーン単位の先読みは別に設定できる。
- 画面データには **準備データ MiB** と `prepare` の両方を指定する。`SceneBindings.Nav_Party.Bind(views, Party, prepare: () => new PartyData())` としたら、`PartyData : ScreenResource` の `LoadAsync(CancellationToken)` と `DisposeAsync()` に準備と返却を書く。画面は `context.Resource` を読む。読み込み途中の要求も共有される。
- 共有単位はホスト内の**画面定義**。マスター一覧など、引数やプレイヤーに依存せず共有できるデータを置く。毎回異なる編成 ID や個人データは画面や共有キーを指定したセッションに置く。
- 未使用の先読みは予算と件数に収まり、明示した辺をたどって到達可能な間は保持できる。使用済みはさらに **使用後の距離** 以内に限る。例として Party が先読み済みで、Details → Party に線がある場合、距離 1 なら Party → Details → Party の間は同じ実体を使える。ショートカットや Back の操作だけでは距離を縮めない。Stack にも明示した線の距離を使用する。
- 例外的に長く残す画面は `await using var pin = await nav.PreloadAsync(SceneBindings.Screen_Battle(program), token);` とする。要求ごとに返却する。最後の固定が外れるまで距離や自動先読みの無効化では手放さない。シーン喪失やホストの終了で `pin.IsValid` は false になる。
- `MaxResidentMiB` は共有依存を重複させずに集計したランタイムの常駐シーンと画面準備データの見積もり。カタログの常駐上限 0 は無制限。有限の上限にはシーンの見積もりが必要。件数上限は自動取得するシーンと準備データの合計に効く。解放中の瞬間ピーク、他の利用者の同時取得、実メモリ量を保証しない。
- **読込優先度を調整** は既定で無効。有効にすると Unity の `Application.backgroundLoadingPriority` を本取得中は High、先読みのみなら BelowNormal にし、対象の要求がすべて終わると元に戻す。プロセス全体に作用するため、他の箇所で同じ設定を変える場合は調整する。

## 画面やセッションに処理を持たせる

`Bind` の `lifecycle` に `NavigationNode` を作る関数を渡す。セッションは親から準備し、不要になった子から終了する。`NodeContext` にはそのノードのスコープ、取得権、引数、親のコンテキストが入る。セッションを共有して画面を切り替えても、共通部分の初期化は繰り返さない。

| 開始 | トークンが終了する境界 | 用途 |
|---|---|---|
| Standby | Release | スコープへの登録 |
| LoadAsync | UnloadAsync | そのインスタンス固有の素材 |
| InitializeAsync | Terminate | 初期化やバインド |
| Activate | Deactivate | 入力やイベント購読 |

有効な間は `Update`、初期化後から終了までは `UpdateAlways` が呼ばれる。モーダルの背面では画面の `ActiveToken` がキャンセルされ、入力が戻ると新しいトークンになる。ビューの `OpenAsync`、`CloseAsync`、`RestoreAsync` にはそれぞれの演出期間だけ有効なトークンが渡る。UnitySceneHost がフレームを進める。Unity を使わない実行環境では所有スレッドから `nav.Tick(deltaTime)` を呼ぶ。

`nav.Transition` と `nav.Lifecycle` で遷移と各段階の時刻・結果を観察できる。毎フレームの更新失敗は連続している間に 1 件だけ通知される。`WhenIdleAsync()` は画面の変更完了、`WhenReclaimedAsync()` はタイムアウトした処理の回収まで待つ。終了時は `await host.DisposeAsync();` で所有権を返す。キャンセルを無視するユーザー処理は強制停止できない。

## 再生中に残っている理由を調べる

1. Navigation Graph の **追跡** を有効にする。入力先が移れば選択と表示が追従する。別の画面を調べるときは追跡を切る。同じカタログが複数のホストで使われている場合はツールバーでホストを選ぶ。
2. **詳細** でタブ、入力先、モーダル所有者、直近の処理、準備中・準備済み・使用済み・失敗、固定数と距離を読む。上部に処理段階、待ち時間、常駐見積もり、データの再利用数が出る。
3. シーンのボタンから Scene Graph に移り **保持経路を表示**。例えば Battle を閉じても B をワールドが利用中なら、その要求が残る。Lobby を離れても Bootstrap が Audio を取得していれば音声は残る。履歴だけが残った画面には直接の取得権がない。
4. 画面の往復とシーンの必須依存の循環は別々に検査する。必須依存はカタログと Roslyn で検査し、実行中の準備処理同士の待ち合わせには `USG008` と経路を返す。任意の Task や外部ロックの循環を網羅する仕組みではない。

## 任意のライブラリ

利用するライブラリと対応する asmdef をゲーム側から参照する。アダプターの名前空間は `USceneGraph.Navigation`。パッケージの有無を asmdef の Version Defines で判定する。

| 今回の検証版 | 参照 | 使い方 |
|---|---|---|
| UniTask 2.5.10 | `USceneGraph.UniTask`、`UniTask` | `UniTaskNavigationNode` の `OnLoadAsync`、`UniTaskNavigationView` の `OnOpenAsync` などを実装する |
| VContainer 1.20.0 | `USceneGraph.VContainer`、`VContainer` | `new NavigationContainer(root, (builder, context) => …)` をセッション等の生成関数から返す。`NavigationContainer.For(context)` でそのスコープを使う |
| R3 1.3.0 | `USceneGraph.R3`、`R3.Unity`、R3 のマネージド DLL | `nav.Transitions()` と `nav.NodeEvents()` を購読し、購読者の終了時に Dispose する |

R3 は Unity パッケージと NuGet 側の R3 および依存 DLL を導入する。Override References を使うアセンブリは `R3.dll`、`Microsoft.Bcl.TimeProvider.dll`、`Microsoft.Bcl.AsyncInterfaces.dll` を明示する。各パッケージの対応範囲は該当 asmdef を参照。

## RC.2 から移行する場合

既存の遷移定義は Routes のまま始められる。起点・単一画面の再訪で過去の重複分が整理される。新規 Navigation Catalog の **使用後の距離** は 1。コードから作る `NavigationOptions` は従来の解放を維持するため既定で 0。新しい運用では値を明示する。`INavigation` を独自に実装している場合はセッション引数と手動先読みの追加に合わせる。プロファイルの **生成** で古い出力を更新し、`host.StartNavigation(program)` でカタログの設定と演出の対応をまとめて適用する。
