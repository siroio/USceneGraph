# Navigation Graph で画面遷移を設計する

一つのゲームセッションで `UnitySceneHost` と `NavigationHost` を一つずつ起動し、各シーンには同じ `INavigation` を渡す。入力先、履歴、モーダルの所有者はここで決まる。音声や区画は同じ `SceneRuntime` を使う。画面の回答を待つ間もワールドを移動できる。

## 最初の経路を作る

1. [シーンの準備](../README.md) を済ませ、**Assets → Create → USceneGraph → Navigation Catalog** を作る。**Window → USceneGraph → Navigation Graph** で未選択なら **新規** からも作れる。Scene Catalog の Navigation に割り当て、作ったアセットをダブルクリックする。
2. ツールバーで **Tree** を選ぶ。種類を **画面** にし、ID に `Home` を入力して **＋ 追加**。何も選んでいないと起点になる。Home を選択して `Party`、Party を選択して `Battle` を追加する。既存ノード同士は Out から In にドラッグして接続する。
3. Home と Party を複数選択し、種類を **セッション** に変えて `Lobby` を追加する。グループを選び **シーンとサービス → シーンを追加** から `Audio` を追加する。Party に `Terrain`、Battle に `B` を指定する。B が Terrain に依存していると、両方の要求があっても地形は一つで済む。
4. **モーダル** で `Confirm` を追加する。モーダルは `PresentAsync` で開くため、通常画面の線はつながない。確認中に戻る操作を許可するかは **戻るで閉じる** で決める。
5. Home → Party の線を選んで **Cross**、Party → Battle を **OutIn** にする。**グラフ設定** で深さを 1、件数と MiB を正の値にし、Party → Battle の **先読み** を有効にする。**保存** を押す。

画面や子セッションをグループに入れると所属が変わる。中身のあるセッションは GraphView の Group として入れ子で表示する。親をドラッグすると配下の画面も移動する。**詳細** には `Lobby / Team` のように階層を表示する。空のセッションは **グラフ設定** から選び、**親セッション** で移動できる。自分の子の中へ移すと循環するため拒否する。**整列** は経路と所属から座標を再計算する。Unity の Undo で配置を戻せる。

ノード上で先頭の 2 経路まで先読みを切り替えられる。有効な行には優先度も表示する。3 経路以上なら **遷移先をすべて表示** で詳細を開き、目的の行を押して遷移手順、演出 ID、先読みを設定する。6 経路以上は一覧内をスクロールできる。**全遷移先を先読み** がオンの間は全経路に適用され、優先度を変えても各経路のオン・オフ設定は保持される。

**詳細** で選択中の設定を開閉する。幅が 620 px 未満のドックでは下側に表示する。画面の型やビューは **ビューと型**、演出やリソースは **演出と準備データ** にまとめている。検索欄に画面 ID、シーン名、サービス名を入力して Enter で次の一致へ進む。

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

### 複数階層の Back と入力

`await nav.BackAsync(2)` で、現在のタブの有効な戻り先を二つ数える。Home → Party → Battle の場合、Party のビューを作らず Home に戻る。ガードと画面の切り替えは一度。`NavigationIntent.BackSteps` で要求された数を参照できる。確定前に失敗した場合は元の履歴を残す。`returnValue` は最終的な戻り先だけに渡る。

- `0` 以下は `ArgumentOutOfRangeException`。戻り先不足は `Unhandled`。**戻り先にする** を外した画面は数えない。
- モーダルがあるときは 2 以上を `Blocked` とし、未回答の確認を飛び越えない。1 回なら一番上のモーダルの設定に従う。
- `NavigationOptions.Router` には `IRouter` を渡せる。`Allows` は通常の Push と Replace、`BackIndex` は古い順の読み取り専用履歴と要求段数から戻り先の添字を決める。`-1` は未処理。現在位置、範囲外、対象外の画面は `InvalidRoute`。履歴の構築はマップのモードに従う。既定の判定には `program.Map.Allows` と `program.Map.BackIndex` を利用できる。
- 生成された `StartNavigation` は親の VisualElement で `NavigationCancelEvent` を受ける。子が消費したイベントは届かない。最上位で戻れない場合は上位に伝える。独自のキー処理を使う場合は `handleCancel: false`、または `NavigationOptions.BackKeyProvider` に `IBackKeyProvider` を指定する。`WasPressed()` は Tick ごとに一度、新しい押下だけを返す。処理中の入力を予約しない。純 C# の場合はホストを作ったスレッドでフレームごとに `Tick` を呼ぶ。

## 型を生成して接続する

上記の例では Home、Party、Battle の **ビューと型** と Lobby のセッション設定で引数を `System.Int32`、Battle の戻り値を `System.Boolean` にする。Confirm は **引数型を生成** を有効にし、回答型を `System.Boolean` にする。[Generation Profile](index.md#コード生成とビルド検査) を設定し、保存して **C# 生成** を押す。プロファイルが有効なとき、生成物が古いままではビルドできない。

ツールバーの **C# 生成 → 生成設定** から **Project Settings → USceneGraph** に移動できる。対象のプロファイルを一つに特定できない場合は **生成設定** を直接表示する。プロファイルと出力先、Scene Graph、Navigation Graph を確認できる。ビルドに使うプロファイルはプロジェクト全体で 1 件だけ有効にする。

**C# 生成 → 登録コードと不足ビューを生成** を選ぶ。`Generated/SceneBindings.g.cs` の登録コードを更新し、同じアセンブリのプロファイルの隣に `Nav_Home.cs` などを一度だけ作る。既存のビューは変更しない。画面単位の **ビューと型 → ビューの雛形を作成** と、既存ビューを使う **登録コードのみ更新** も選べる。ダブルクリックで開くのはノードのタイトル部分。

`asset` は SceneCatalogAsset、`root` は UIDocument の画面表示先。`SceneBindings` はプロファイルの名前空間から参照する。以下はゲームの起動から終了まで同じホストを保持する例。

```csharp
await using var host = new UnitySceneHost(SceneBindings.CreateCatalog());
var program = SceneBindings.StartNavigation(host, asset.navigation, root);
var nav = host.Navigation;
var session = SessionValues.For(SceneBindings.Session_Lobby(program), 1);
var home = await nav.ResetAsync(SceneBindings.Screen_Home(program), 0, sessions: session);
if (!home.Succeeded) throw new InvalidOperationException(home.ToString());

var next = await nav.PushAsync(SceneBindings.Nav_Home.Next.To_Party(program), 3);
if (!next.Succeeded) throw new InvalidOperationException(next.ToString());
await RunGameAsync(); // アプリ側のゲーム進行。スコープ終了時に host を破棄する。
```

組み立てだけ行う場合は `SceneBindings.CreateNavigation(asset.navigation, catalog, root)` を使い、`program.Options` を設定してから `host.StartNavigation(program, root)` で起動する。

- **既存のビューを共有**　詳細の **ビューと型 → ビューの C#** に MonoScript を割り当てる。公開された `NavigationView` 派生クラスで、`(ScreenContext, 引数型, VisualElement)` の公開コンストラクターが必要。例として通常クエストとイベントクエストに同じ `QuestView` を割り当て、引数で出し分けられる。クラスは生成先から参照できるランタイムアセンブリに置く。割り当て時に型を調べ、Player では直接コンストラクターを呼ぶ。
- **差し替え**　`configure: views => SceneBindings.Nav_Party.Bind(views, Party)` で任意の画面だけ自作できる。続いて `static partial void ConfigureNavigation(NavigationBindings bindings, VisualElement parent)` を呼び、未登録のセッションと画面だけを生成コードで補う。共通フックでは `bindings.HasScreen` と `HasSession` で登録済みか判定する。画面データの準備、ライフサイクルや演出 ID の登録もこの段階で行う。登録が足りない場合は起動前に例外になる。
- **起動前の設定**　`static partial void ConfigureProgram(NavigationProgram program)` と `beforeStart` の順でガードやルーターを設定できる。フックは同じ名前空間、同じアセンブリの `partial class SceneBindings` に書く。
- **テンプレート**　プロファイルの **View Template** に C# の TextAsset を指定する。`#NAMESPACE#`、`#SCRIPTNAME#`、`#ARGUMENTS#` は必須。生成する画面の partial 型で `#REGISTER#` を使うと、`CreateView(context, arguments, parent)` を自動登録するメソッドに置換する。既存テンプレートにこの行がなければ `configure` 等で登録する。雛形はタイトル表示のみ。実際の UI とゲーム進行はビューに実装する。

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

手順の優先順は呼び出しの `TransitionRequest`、ホストの `ResolveTransition`、Push / Replace の接続、新規に入る最上位のセッション、グラフの設定。`Immediate` は時間のかかる開閉と覆いの演出を省略する。前後のフックと表示状態の変更は実行する。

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

1 回だけ手順を変える場合は `transition` を指定する。`Before` と `After` は変更後のレシピを返し、元のレシピは変えない。次の例では Cover と Load の並列グループが両方終わってからゲーム側の準備を待つ。

```csharp
var plan = TransitionRecipe.Cross.After(TransitionStep.Load,
    (intent, token) => PrepareBattleAsync(token));
var result = await nav.PushAsync(battle, 1,
    transition: new TransitionRequest(plan, new ToolkitFade(overlay, Color.black, 0.15f)));
if (result.Succeeded)
    await nav.BackAsync(2, transition: TransitionRequest.Immediate);
```

`ITransition.Plan(NavigationIntent)` で毎回別のレシピも選べる。非同期フックは入力や履歴を直接変更せず、渡されたキャンセルに従う。各フックにも `EffectTimeout` が適用される。失敗時は履歴を確定せず、遅れて完了した処理は確定できない。モーダル表示中のリセットやモーダルを開くときに OutIn を指定した場合、背面と回答先を保護するため逐次実行に切り替える。Release とその前後の処理は省き、他のフックは残す。モーダルを閉じるときは既存の画面が下にあるため、指定したレシピの Cover、Close、Reveal だけを実行する。`Immediate` は演出を省くが、データの準備やレシピに追加した処理は省かない。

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

### ゲームの状況で先読み先を変える

`IPreloadStrategy` は各接続に対して整数の優先度か `null` を返す。戦闘予約や通信状態で絞るときに使う。設定中は選択処理を置き換えるので、グラフのチェックを尊重する場合は `candidate.Preload` も判定する。深さ、件数、容量、重複防止はホスト側で引き続き適用する。

```csharp
sealed class ReservedBattle : IPreloadStrategy
{
    private readonly ScreenDefinition _battle;
    public ReservedBattle(ScreenDefinition battle) => _battle = battle;

    public int? Priority(ScreenDefinition current, Route candidate, int depth) =>
        candidate.To == _battle ? 100 : candidate.Preload ? (int?)candidate.Priority : null;
}
```

`await nav.SetPreloadStrategyAsync(new ReservedBattle(battle))` で再評価する。`null` でグラフの規則に戻す。戦闘の予約を取り消した場合は Battle の評価を `null` にする。スコア計算は 1 回の遷移で複数回行われることがあるため、副作用を持たせない。変更時の評価に失敗したら元の計画を保持する。画面の確定後に評価が失敗した場合は診断に記録し、自動取得だけを返却する。

`nav.Inspect().PreloadReasons` に、要求元の画面 ID（`RequestedBy`）、対象の画面 ID、シーン、保持スコープ、最短距離、優先度が入る。たとえば Home → Party → Battle を 2 手先まで先読みした場合、Battle の要求元は Party。要求元と優先度が `null` の場合は再利用に備えた保持を表す。一つのシーンを複数の画面のために保持する場合は同じ `ScopeId` が複数行に現れる。実際のシーン数は `Preloads.Count` で確認する。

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
2. **詳細** で入力中の画面、モーダルの所有者、先読みの要求元と保持の理由を調べる。例えば Battle の先読みでは、まず Party → Battle と優先度、次に B の所有者と Terrain の依存元が分かる。スコープ ID、取得 ID や計測値は **識別子と計測値**、直近の処理は **直近の遷移** を展開して確認する。上部にはタブや遷移状況、常駐見積もりを表示し、**画面一覧** からは他の画面を選べる。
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

## RC.3 から移行する場合

1. パッケージと Analyzer のバージョンをそろえ、**C# 生成 → 登録コードのみ更新** を実行する。生成したファイルを手編集しない。
2. 手書きの `asset.navigation.Bind(views, catalog)` は引き続き使える。自動登録に切り替えるときは、以前の雛形を `configure` で登録するか、画面の partial 型に `static partial void Register(NavigationBindings bindings, VisualElement parent) => Bind(bindings, (c, a) => CreateView(c, a, parent));` を加える。既存の C# ファイルは一括生成でも変更しない。
3. `INavigation` を実装するモックや中継クラスは末尾の `TransitionRequest` と段数付きの `BackAsync` に対応させる。`BackAsync(default)` は曖昧になるため `BackAsync(token: default)` と書く。`ResolveTransition` の戻り値は `ITransition`。`TransitionRecipe` はそのまま返せる。ビルド済み DLL は新しいシグネチャで再コンパイルする。
4. 自前で戻る入力を処理している場合は生成した `StartNavigation` に `handleCancel: false` を渡す。既存の `host.StartNavigation(program)` は入力先を指定しないため、入力を自動登録しない。

## RC.2 から移行する場合

既存の遷移定義は Routes のまま始められる。起点・単一画面の再訪で過去の重複分が整理される。新規 Navigation Catalog の **使用後の距離** は 1。コードから作る `NavigationOptions` は従来の解放を維持するため既定で 0。新しい運用では値を明示する。`INavigation` を独自に実装している場合はセッション引数と手動先読みの追加に合わせる。プロファイルの **生成** で古い出力を更新し、`host.StartNavigation(program)` でカタログの設定と演出の対応をまとめて適用する。
