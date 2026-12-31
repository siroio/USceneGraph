# 通信とロールバック

`SceneSession<TPlayer>` が対戦中の所有者を管理し、`SceneTimeline` が確定したシーン変更を反映します。片方だけでも使えます。どちらも Unity や通信 SDK に依存しません。名前空間は `USceneGraph.Multiplayer` です。

| したいこと | 参照するアセンブリ | この版での検証環境 |
|---|---|---|
| プレイヤーの所有権、開始判定、予測の修正 | USceneGraph.Core、USceneGraph.Multiplayer | .NET 9、Unity 6000.3.21f1 |
| NGO のサーバーまたはホストで接続を追う | 上記と USceneGraph.Netcode、Unity.Netcode.Runtime | Netcode for GameObjects 2.13.0 |
| EOS ロビーの在籍を追う | 共通の2本と USceneGraph.EOS、com.Epic.OnlineServices | [EOS Plugin for Unity](https://github.com/EOS-Contrib/eos_plugin_for_unity) 6.3.2 |

SDK は必要なものだけ導入します。NGO アダプターは 2.13.0 以上 3.0 未満、EOS アダプターは `com.playeveryware.eos` 6.3.2 以上 7.0 未満で有効です。`EOS_DISABLE` 定義中は EOS アダプターも無効です。最小構成の Unity プロジェクトで EOS プラグインを使う場合は UnityWebRequest モジュールを有効にします。

## 予測が外れたとき

たとえば体力が残り1の相手に攻撃が当たり、試合が終わると予測します。防御入力が遅れて届いたら、予測した退出と結果画面の表示を両方取り消します。

```csharp
await using var arena = new SceneTimeline(host.Root, capacity: 64, name: "Arena");
arena.Set(199, "East");
await arena.ConfirmThroughAsync(199);

arena.Release(200);
arena.Set(201, "Result");

arena.RollbackFrom(200);
arena.Set(200, "West");
await arena.ConfirmThroughAsync(201);
```

`East`、`West`、`Result` をローカルのカタログに登録した例です。`Result` のロード回数は 0 です。西側の用意ができるまで東側が残り、共通の必須依存も維持されます。Shared Harbor サンプルの `RollbackHarborExample` は東西の港だけで同じ操作を試せます。

| ゲーム側の処理 | シーン側で行う操作 |
|---|---|
| 予測した状態が変わる | `Set(tick, key)` または `Release(tick)` で記録する。先読みは `SceneMode.Hold` を指定 |
| 入力の訂正を受け取る | 再計算の最初に `RollbackFrom(firstInvalidTick)` を呼ぶ。指定 tick を含む未確定の末尾が消える |
| 保存したゲーム状態から再計算する | 新しい順序で同じ記録処理を繰り返す。同じ tick では最後の指定が有効 |
| 再計算の対象から外れた範囲を受け取る | シミュレーションの外で `await ConfirmThroughAsync(lastConfirmedTick)` を呼ぶ |
| 切断、試合終了 | タイムラインか親スコープを閉じる。未確定の記録は破棄される |

**確定する tick はゲームが決めます。** 最新の予測 tick を渡すと、その時点まで巻き戻せなくなります。入力の送受信、状態の保存と復元、物理演算、勝敗の決定はゲームと既存のネットコードが担当します。再計算中に Unity のロードや UI 遷移を直接呼ばないでください。[Unity の予測と再シミュレーションの解説](https://docs.unity3d.com/Packages/com.unity.netcode@1.14/manual/prediction.html) も参照できます。

- tick は 0 以上の増加する `long` です。通信側の番号が周回する場合は事前に通し番号へ変換します。リセットする場合は別のタイムラインを作ります。
- `capacity` は予測と反映待ちの変更件数の合計です。変更のない tick は消費しません。上限時は上書きせず例外になります。最大の巻き戻し幅に、ロード待ち中の変更数も加味してください。
- 一つのタイムラインで直接保持するのは一つのシーンです。対戦エリアと観戦 UI のように寿命が違う用途は分けます。予測に依存しない常駐シーンは通常の `RunAsync` で保持できます。
- `ConfirmedThrough` は確定済みの境界です。ロード完了は戻り値を待って確認します。反映中に複数の確定通知が重なると、同じ処理で順に反映します。古い通知で巻き戻ることはありません。
- 取得に失敗すると直前のシーンを保持します。原因を取り除いた後、同じ確定番号で再試行できます。元のシーンの返却失敗は呼び出し元へ伝わり、取得済みの新しいシーンは保持されます。

## NGO の接続と開始判定

サーバーまたはホストを起動した直後に接続します。切断、準備完了、ラウンド変更、購読解除は Unity のメインスレッドで処理します。次の変数は対戦中ずっと保持します。

```csharp
await using var match = new SceneSession<ulong>(host.Root);
await using var peers = match.BindNetcode(manager);
match.BeginRound(1);
```

ゲームが受け取ったロード完了 RPC の `RpcParams` から送信者を特定します。ラウンド番号はロードを始めたときの値を返します。

```csharp
if (peers.TryGet(rpc.Receive.SenderClientId, out var player))
    player.TryMarkReady(roundAtLoadStart);
```

`await peers.WhenSettled` でそれまでの通知の失敗と返却完了を確認し、サーバーで `match.TryStart(1, minimumPlayers: 2)` が成功したときだけ開始を配信します。準備報告はロード完了の合図です。操作の妥当性や対戦結果の検証は引き続きサーバーが行います。

- プレイヤー数は接続元をまたいだユニークな人数です。同じラウンドでは一人を一度だけ数えます。準備完了を伝えた最後の接続が切れると、その人の報告を取り消します。
- 開始後の途中参加者にはゲーム側で現在のラウンドと進行状態を同期します。全員の準備がそろい直しても同じラウンドは再開しません。次回は `BeginRound(2)` のように番号を増やします。
- `BindNetcode` は接続済みの参加者も取り込みます。サーバー停止で購読を外します。分散権限モードには対応しません。

### 同じシーンの二重ロードを防ぐ

同期するシーンとその中の NetworkObject は [NGO の統合シーン管理](https://docs.unity3d.com/Packages/com.unity.netcode.gameobjects@2.13/manual/basics/scenemanagement/scene-management-overview.html) に任せます。端末ごとに管理する音声、UI、背景だけを USceneGraph のカタログに入れます。NGO のシーン管理が有効なら、途中参加が起きる前にサーバーにフィルターを登録します。

```csharp
using var filter = manager.SceneManager.ExcludeLocalScenes(host.Runtime.Catalog);
```

既存の `VerifySceneBeforeLoading` が拒否したシーンも同期されません。ビルド内の同名シーンはビルド番号で区別します。ビルド番号のないシーンは名前で判定するため、名前が重複する構成ではゲーム側で検証処理を設定してください。ローカル専用シーンを起動シーンや NGO の同期対象に含めないでください。

## NGO と EOS を同じユーザーとして扱う

ゲーム側で認証した NGO の接続番号と EOS の製品ユーザー ID の対応表を `verifiedUsers` とします。EOS のログインとロビー参加が済んだら、同じ対戦に二つの接続元を登録します。

```csharp
await using var match = new SceneSession<ProductUserId>(host.Root);
await using var peers = match.BindNetcode(manager, id => verifiedUsers[id]);
await using var members = match.BindEosLobby(lobbyInterface, lobbyId, localUser);
```

`ProductUserId` は `Epic.OnlineServices` の型です。`BindEosLobby` は通知を購読してから現在のメンバーを取り込みます。EOS の終了前に購読を解除してください。既に [EOS の通知](https://dev.epicgames.com/docs/epic-online-services/multiplayer/lobbies-and-sessions/lobby-interface/lobbies-guide/get-notified-about-lobby-events) をゲームが管理している場合は、`BindEosLobby` の代わりに次のように接続します。

```csharp
await using var lobby = new EosLobbyScenes<ProductUserId>(match, lobbyId, localUser, id => id);
foreach (var id in currentMembers) lobby.Members.Join(id);
lobby.OnMemberStatus(ref info);
```

`OnMemberStatus` にはゲーム側の通知コールバックからイベントごとに `info` を渡します。ロビー ID が一致しない通知は無視されます。

| 操作 | 同じ人の接続数 | その人の `Scope` で取得した Audio |
|---|---:|---|
| ロビーに参加し Audio を取得 | 1 | 起動 |
| 同じ ID で NGO に参加 | 2 | 同じ実体を保持 |
| NGO が切断 | 1 | ロビーの在籍中は維持 |
| ロビーも退出 | 0 | その人の保持を返却。他の利用者がいなければ解放 |

ロビーの全員が参加者に数えられます。観戦者や待機者を開始判定に含めたくない場合は、対戦参加者とロビーのセッションを分けます。通信から受け取った自己申告のユーザー ID やシーン名をそのまま使わず、認証済みの対応表とローカルのカタログで解決します。

## ほかの通信ライブラリをつなぐ

```csharp
await using var match = new SceneSession<string>(host.Root);
await using var source = match.CreateSource<int>(id => verifiedPlayers[id]);
var link = source.Join(connectionId);
var audio = await link.Scope.RunAsync("Audio", "対戦音声");
await source.LeaveAsync(connectionId, link);
```

非同期の処理を始める前に `link` を保存し、完了時にも同じ接続を使います。番号が再利用されても、古い接続の終了が新しい参加者を解放することはありません。同期イベントには `NotifyJoined` を使えます。イベントから待てないエラーは `WhenSettled` と終了時に通知されます。解決できない ID を受け取った場合は対応表と認証を確認してください。

Scene Graph では `Match/Player-1` のような経路と取得理由を確認できます。外部のユーザー ID は自動で表示しません。シーンのライフサイクル内で確定や返却の完了を待つと循環待ちになるため、通信処理はシーンの外に置きます。
