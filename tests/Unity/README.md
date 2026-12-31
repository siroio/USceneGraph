# Unity 結合試験

[ローカルパッケージ](../../src/README.md) を `file:../../../src` から参照する専用プロジェクト。保存済みの `.unity` ファイルを `SceneManager.LoadSceneAsync` で Additive ロードし、Unity の実体、イベント、GameObject の生存と Core の記録を照合する。モックローダーは使わない。

## 再現手順

Unity 6000.3.21f1 と Unity Test Framework 1.6.0 で確認した。リポジトリのルートから、次のいずれかで実行する。

- **Editor**　`Assets/Scenes/Bootstrap.unity` を単独で開き、Window → General → Test Runner から実行する。通常のグラフ試験は Scene Graph や検索ポップアップを開かない。Unity 自身の再生に伴う Game ビューの切り替えは Editor の設定に従う。作業セットの試験はシーン構成を入れ替えるため、手動実行中はスキップする。全件の検証には次のスクリプトを使う。
- **コマンドライン**　PowerShell と Unity CLI 1.4.0 を使う。`-UnityCli` には CLI の実行ファイルを指定できる。開いているプロジェクトは操作しない。Editor を開いたまま試すには、リポジトリの別コピーで実行する。作業用の `Library`、`Temp`、`UserSettings` はコピーしない。

```powershell
# Windows でデスクトップの分離だけを確認する。Unity は起動しない
./tests/Unity/CheckTestDesktop.ps1

# 通常の自動検証。描画と Windows Player の起動は行わない
./tests/Unity/Verify.ps1

# VerifyPackage.ps1 で作成した単体サンプルを新規展開し、標準の試験に加えて検査する
./tests/Unity/Verify.ps1 -SharedHarborArchive artifacts/ci/SharedHarbor-Unity.zip

# Windows での全試験と StandaloneWindows64 のビルド・実行
./tests/Unity/Verify.ps1 -WindowsPlayer

# NGO の3プロセス通信と EOS の PlayMode 試験だけを隔離して実行
./tests/Unity/Verify.ps1 -MultiplayerOnly

# Windows x64 の Mono Development Build で GC.Alloc を検査する
./tests/Unity/Verify.ps1 -AllocationsOnly

# 通常の Player 試験を Windows x64 の IL2CPP で実行
./tests/Unity/Verify.ps1 -Il2CppOnly

# グラフの操作と描画を追加する
./tests/Unity/Verify.ps1 -CaptureGraphs

# 同じ論理サイズを 150% の UI Toolkit パネルに描画する
./tests/Unity/Verify.ps1 -CaptureGraphs -GraphPanelScale 150

# 任意の Addressables 連携だけを検証する。Windows Player のビルドを含む
./tests/Unity/Verify.ps1 -AddressablesOnly

# 任意の UI 連携と生成したビューのコンパイル・表示を確認する
./tests/Unity/Verify.ps1 -IntegrationsOnly

# 生成・Roslyn・実ビルドの拒否と成功、Editor、Player の一括検証
dotnet restore USceneGraph.sln --locked-mode
dotnet test USceneGraph.sln -c Release --no-restore
$dll = "tools/USceneGraph.Analyzers/bin/Release/netstandard2.0/USceneGraph.dll"
./tests/Unity/Verify.ps1 -CaptureGraphs -WindowsPlayer -Addressables -Integrations -AnalyzerDll $dll
```

[Verify.ps1](Verify.ps1) はリポジトリ配下の `artifacts/unity/reports-<UTC時刻>/` に NUnit XML とログを出力する。テスト実行が 0 件、失敗、スキップのいずれかであれば失敗とする。Windows 版はビルドサポートが必要。作成した Player を `-batchmode -nographics -usgSmoke` で起動し、終了コード 0 と `USG-TEST PASS` の両方を検査する。Player はテスト専用で、ゲーム側のパッケージに含めない。

### Windows でのフォーカス保護

`-AllocationsOnly` は [開発用 Player](Assets/Fixtures/PlayerAllocations.cs) で、Unity の `GC.Alloc` マーカーをメインスレッドに限定して記録する。最初に配列を 1,000 個確保し、検出件数が一致しなければ失敗する。参照、変更のない Core・画面スタック・ワールドの診断、画面更新、区画をまたがない移動、同じロードの待機中の移動をそれぞれ 1,000 回実行する。さらに有効な画面とワールドがある状態で 60 フレーム測る。これらの件数は 0、共有の取得と返却は 1 往復あたり平均 3 件以下、毎回失効コールバックを登録する場合は平均 14 件以下とする。[計測条件と評価](../../docs/performance.md) を参照。

[WindowsTestDesktop.cs](WindowsTestDesktop.cs) は各プロセスに専用の [Windows デスクトップ](https://learn.microsoft.com/en-us/windows/win32/winstation/desktops) を割り当てる。入力中のデスクトップは切り替えない。作成や確認に失敗した場合は検証を停止する。Editor、PlayMode、Windows Player でも [デスクトップ名と入力状態](Assets/Fixtures/TestDesktop.cs) を照合する。各ログに `verified non-input desktop` が残る。デスクトップの分離は画面と入力を対象とする。CPU、メモリ、GPU は共有する。

通常は `-nographics` を付け、描画可能な環境で手動実行したときもグラフ試験は UI ツリーを画面に接続しない。実ウィンドウでの操作試験は `-CaptureGraphs` を指定し、バッチ実行と入力を受け取らない専用デスクトップの両方を確認した場合だけ行う。検索は Unity の `ISearchWindowProvider` に選択を渡し、ポップアップの表示やキーボードフォーカスに依存しない。

## Netcode と EOS

[通信試験](MultiplayerProbe/NETWORKING.md) は通常通信と遅延・損失ありの通信で、途中参加、入力の訂正、シーンの実ロード回数、最終退出による解放を検査する。別プロジェクトでは EOS のネイティブ ID と NGO ホストを併用する。通常の試験に加える場合は `-Multiplayer` を付ける。

## Addressables と Scene List の混在

`-Addressables` と `-AddressablesOnly` は Windows 用。[Run.ps1](AddressablesProbe/Run.ps1) が `artifacts/addr-xxxxxxxx` に検証プロジェクトを作る。テスト用の元プロジェクトに Addressables を追加しない。公式 UPM で `com.unity.addressables@2.9.1` を解決するため、キャッシュがなければパッケージ取得が必要になる。検証時も入力デスクトップは使用しない。

1. [Builder](AddressablesProbe/Builder.cs) が Unity の AssetDatabase と Groups を使って同名の東西シーンと 8×8 の 64 区画を登録する。「Include GUIDs in Catalog」を外した状態と、デバッグ専用シーンが配布対象に残る状態で生成が止まることを確かめる。
2. `-AnalyzerDll` がある場合は実際の生成データと [誤用例](AddressablesProbe/Bad.cs) をコンパイルする。管理対象の GUID とアドレスの 2 か所だけに USG005 を要求する。誤用を取り除いてから再コンパイルする。
3. [Play Mode](AddressablesProbe/PlayMode.cs) で東西の区別、Hold から初回起動、地形の共有と解放を確認する。
4. [Windows Player](AddressablesProbe/DeliveryPlayer.cs) では `Pack Separately` のローカル Bundle を読み込む。異なるアセットを返す誤った GUID の回収、2 人の移動、転送の競合、クエストの固定、外部アンロード、キャンセルを試す。シーン数と `AssetBundle.GetAllLoadedAssetBundles()` の件数を初期化後の基準と照合する。`maxSettledScenes` は各移動が収束した時点の追加シーン数の最大値。ロード途中のピークは含まない。

[各区画の地形](AddressablesProbe/CellContent.cs) は 9,409 頂点、18,432 三角形、512 × 512 の RGBA32 テクスチャ 1 枚と 128 個の配置物を持つ。`content=64` は全区画の実体を照合した記録。`settledMemory` の単位はバイトで、移動直前、各移動の確定時点 64 回の最大値、解放後をそれぞれ示す。`managed` は `GC.GetTotalMemory(false)`、`unity` は `Profiler.GetTotalAllocatedMemoryLong()` で測る。両者は合算しない。解放時に強制 GC は行わず、検査用のメッシュとテクスチャがどちらも 0 個であることを別途確認する。

[1 万区画の .NET 試験](../USceneGraph.Core.Tests/WorldScaleTests.cs) は 2 人の経路、共有、返却、近傍探索の候補数を調べる。この試験は現在のスレッドの割り当てバイト数を測る。Addressables の通常版 Player は同一区画での移動と準備判定を 1,000 回検査する。GC の件数は専用の開発用 Player で測る。

## UniTask・VContainer・R3 とコード生成

Windows で `-IntegrationsOnly` または `-Integrations` を指定する。[専用スクリプト](IntegrationProbe/Run.ps1) が `artifacts/nav-xxxxxxxx` に別プロジェクトを作る。OpenUPM の UniTask 2.5.10、VContainer 1.20.0、R3 1.3.0 は SHA-256 を照合する。NuGet の R3 と依存 DLL は [ロックファイル](IntegrationProbe/Dependencies/packages.lock.json) で復元する。初回はネットワークと .NET SDK が必要。

Unity Package Manager で 3 パッケージを追加し、Confirm のビュー雛形を作成する。二重生成でファイルが変化しないことを検査する。再コンパイル後に [結合試験](IntegrationProbe/PlayMode.cs) が同じビューの作成・表示・終了、UniTask のフレーム待機、親子コンテナとセッションの共有、R3 の購読解除を調べる。標準の検証プロジェクトにはパッケージや雛形を残さない。

同じ試験の中で `Install.PrepareMissing` が未作成のビューだけを追加し、`Install.PrepareScale` が合計 102 画面を組み立てる。最後の 2 画面は [同じ C# クラス](Assets/Fixtures/SharedTaskView.cs) に異なる値を渡す。`Integration-Scale.log` と `Integration-PlayMode.xml` を確認する。

## 実機で同じ遷移を確認する

[GeneratedNavigationOnTarget](Assets/Tests/PlayMode/JourneyTests.cs) を `TargetNavigation` カテゴリで選べる。保存済みの [検証アセット](Assets/Fixtures/Resources/USceneGraphPlayerProbe.asset) から共通音声と区画の共有、型付きの画面遷移、回答、2 階層戻り、転送、解放を実行する。検証アセットはテストプロジェクト内だけにある。

対象プラットフォームの Unity モジュール、SDK、検証専用端末を用意する。作業用と別のテストプロジェクトで Build Profiles の対象を変更し、SceneGeneration の **生成** を実行して対象別のマニフェストを更新する。Unity Test Framework で対象の Player を選び、[公式のコマンドライン引数](https://docs.unity.com/ja-jp/engine/6000.3/manual/programming-environment/test-framework-introduction/reference-command-line) なら Android で `-runTests -testPlatform Android -testCategory TargetNavigation -testResults <XMLの絶対パス>` を使う。実機でアプリが起動するため、通常の配布検証では自動実行しない。

結果に `USG-TEST Target navigation passed platform=Android` が記録されたこと、追加シーン数が実行前まで戻ったことを確認する。Editor 内の PlayMode や Windows の結果は実機試験と区別する。実ゲームの実機性能は同じ端末の Profiler で別に評価する。

## 画面遷移とワールドを一緒に試す

1. Bootstrap を単独で再生し **Tools → USceneGraph Demo → Journey → デモ開始**。**Scene Graph を開く** から詳細の「画面」と「ワールド」を切り替える。画面タブでは「遷移履歴」で履歴に切り替えられる。**Navigation Graph を開く** で同じカタログの画面遷移を追跡できる。画面は [JourneySession](Assets/Fixtures/JourneySession.cs) で UI Toolkit に結び付けている。
2. **編成へ** で数値を変更し **出撃を確認**。確認を閉じる前に **西区画へ** を押す。画面の Confirm 行は保持元の Quest に、ワールドの B 行は実際のシーンへ移動する。**出撃 → 編成に戻る** で選択値を確認し、**終了して解放**。
3. 編集モードで [Navigation](Assets/Scenes/Navigation.asset) を開く。Tree の Home → Party では Cross、Party → Battle では OutIn が選ばれている。線を選択して手順を確認し、画面を選択して戻り先、先読み、必要なシーンを編集できる。**C# 生成 → 生成設定** でプロファイルを確認できる。[サンプル](Assets/Fixtures/JourneySession.cs) は Lobby にセッション引数を、[Confirm](Assets/Fixtures/JourneyParameters.cs) に確認文を渡し、Battle から結果を返す。[World Map](Assets/Scenes/WorldMap.asset) を選ぶと Scene ビューで区画を編集できる。
4. [Generation Profile](Assets/Fixtures/SceneGeneration.asset) が [ZoneDemo](Assets/Scenes/ZoneDemo.asset) を参照する。生成物は StandaloneWindows64 用。別ターゲットでは保存後に **生成**。バッチで `-PrepareDemo` を指定すると、不足したデモ用アセットの作成と生成処理をテスト前に行う。専用のコピーで使う。
5. `-AnalyzerDll` は [専用の検査プロジェクト](AnalyzerProbe/Run.ps1) をレポート配下に作る。元のプロジェクトには DLL を導入しない。`-AnalyzerOnly` は解析の検証後に終了する。`-WindowsPlayer` と併用すると意図的に `SceneSources.json` のバイト列を変え、ビルドが USG009 で拒否されることも確かめる。

[DebugOverlay](Assets/Scenes/DebugOverlay.unity) は Scene List に含めない。再生中にシーンを選んで **デバッグ追加** を押すと `EditorDebug` の保持が増える。**デバッグ解除** やウィンドウ終了で、その分だけが消える。[PreviewTests](Assets/Tests/Editor/PreviewTests.cs) はこの間もゲーム側の地形が同一世代のまま残ることを確認する。

## 作業セットで東西の区画を編集する

[WorldEditing.asset](Assets/Scenes/WorldEditing.asset) をダブルクリックして、`A` と `B` の間で共有する `Terrain` が一つだけ追加されることを確認する。「追加で開く」では `Bootstrap` が残り、「切り替える…」では閉じる対象になる。「編集先」は `B`。テスト再生を停止すると編集時の構成に戻り、「前の構成に戻す…」で作業セットを反映する前に戻せる。先読み候補や参照だけのシーンは追加されない。

## World で先読みと引き継ぎを検証する

1. `Bootstrap.unity` を単独で開き、[World.asset](Assets/Scenes/World.asset) をダブルクリックする。編集状態で開くので、必須と先読みのポート、`World` と `Common` のグループを確認する。`A` を選んで詳細の「先読みの見積もり」を開くと、 `B` が 1 段、`Audio` が 2 段と表示される。`Terrain` は必須のため先読みの追加分には含めない。
2. **テスト再生** で `A` を起動する。通常のゲーム用ホストが既にある場合はテスト用の取得を開始しない。テスト用ホストの `App/Preview` による `Run` と `App/AutoPreload` の `Hold` を確認する。
3. `A` の **Hold を追加** を押す。`B` を選んで **ここへ移動** を押すと、`B` は同じ世代で `Held` から `Active` に変わり、`A` は `App/Pin` によって残る。`A` の **Hold を返却** で `A` が消えても `Terrain` は `B` が使っている。
4. **テスト用ホストを閉じる** で取得を終了し、Unity の再生を停止する。編集時に `A` の **関連操作 → グループを開く (World)** を試すと `A`、`B`、`Terrain` が追加され、`Audio` は開かない。`World.asset` はテスト起点に `Bootstrap` を指定しているため、複数シーンを開いたまま「テスト再生」できる。通常再生では従来の起動設定を使う。

[グラフ編集](Assets/Tests/Editor/GraphInteractionTests.cs)、[標準の検索・ドラッグと Undo](Assets/Tests/Editor/GraphGestureTests.cs)、[テスト用ホスト](Assets/Tests/Editor/PreviewTests.cs)、[実シーンでの先読み](Assets/Tests/PlayMode/PreloadTests.cs) を個別に実行できる。Windows Player でも `A → B → Audio` の二段先読み、`B` の初回起動、先読み停止後の保持、起動シーンだけに戻ることを検査する。

## 一覧と保持経路を確認する

[World.asset](Assets/Scenes/World.asset) で「一覧」を開き、`Area.unity` を検索する。キー列を降順に並べ替え、西側の `B` を選んで「グラフで表示」を押す。再度「一覧」を押したときも同じ行が選ばれる。`A` と `B` を選んで「作業セットに追加」を押すと、`Terrain` が一度だけ加わり、現在開いているシーンは変わらない。

再生時のデモでは、`Terrain` の「保持の理由」で `App/Quest` の **経路** を押す。`Quest → A → Terrain` の 3 ノードになり、`Quest` の `Hold` と `A` 全体の `Run` を別々に確認できる。[取得と返却の試験](Assets/Tests/Editor/LiveGraphTests.cs) では、同じスコープから 2 件取得し、一方を返却した後に同じ経路の別の要求へ切り替わらないことも確認する。

## Scene Graph を操作する

1. **Window → USceneGraph → Scene Graph** で [Town.asset](Assets/Scenes/Town.asset) を選ぶ。`A` の出力「必須」が `Terrain` に、「参照 Door」が `B` に接続されていることを確認する。右側の「保存参照」を開くと `Entry/Content/Door` の [DoorLink.destination](Assets/Fixtures/DoorLink.cs) をたどれる。
2. 「関連操作 → 必須依存も開く」を試すと `A` と `Terrain` が追加で開く。再生時は管理シーンが既にロードされていないよう、`Bootstrap.unity` だけを開いた状態に戻す。
3. Play に入り、**Tools → USceneGraph Demo** の各項目を順に実行する。`Terrain` で「保持経路を表示」を押し、返却のたびに「保持の理由」から経路が消えることを確認する。`HUD` を検索して、監視だけでは解放を妨げないことを確認する。[デモ](Assets/Editor/OwnershipDemo.cs) と [メニューの自動試験](Assets/Tests/Editor/GraphDemoTests.cs) はこのプロジェクトだけに含める。

| 操作 | Terrain の状態 | 保持の理由 |
|---|---|---|
| 1 Start | Active | World → A、Quest → A、Map → B の 3 件。直接の保持元は A と B |
| 2 Release World | Active | A は Hold に移り、B が Run を要求し続ける |
| 3 Release Map | Held | Quest → A → Terrain だけが残る |
| 4 Release Quest | Absent | HUD の監視を残して A と地形が解放される。Audio は Active |
| 5 Stop | ホスト終了 | Audio も解放される |

`-CaptureGraphs` はグラフィックスデバイスが必要。[グラフ試験](Assets/Tests/Editor/GraphWindowTests.cs) は Unity の `GraphView`、`Node`、`Port`、`Edge` と診断データを照合する。Windows の専用デスクトップではポートのドラッグ、詳細からの接続、再検査中の解除、`MiniMap` の切り替え、一覧の並べ替え、検索欄からの移動と決定、複数ホストの切り替えも試す。キーとポインターのイベントは試験用パネル内だけに送る。

[描画試験](Assets/Tests/Editor/GraphCapture.cs) では実際の UI Toolkit パネルを RenderTexture に描き、`artifacts/unity/graph-*.png` に保存する。[Verify.ps1](Verify.ps1) が今回の実行で更新された 42 枚を検査する。撮影中だけ [Player Loop の更新](https://docs.unity3d.com/6000.3/Documentation/ScriptReference/EditorApplication.QueuePlayerLoopUpdate.html) を要求し、子画面の高さが増減したときに親のセッション枠も追従することを調べる。タイトルは表示領域内に実際に文字が描画されたか、長い名前が隣のノードや「表示」ボタンを隠さないかも確認する。Editor 専用のミニマップは画像保存のパネルでのみ無効にする。通常の `-nographics` はネイティブウィンドウを開かず、描画を必要としない UI ツリーと状態の更新を検査する。

`-GraphPanelScale` は `100`（既定）、`125`、`150`、`200` を指定できる。例えば `150` の場合、840 × 540 のドックは 1260 × 810 の PNG になり、`artifacts/unity/panel-150/` に保存される。変更するのはオフスクリーン描画の `PanelSettings.scale` と描画先の解像度だけ。OS と Unity Editor の倍率は変わらない。

| 確認すること | 主な画像名（`graph-` と `.png` を省略） |
| --- | --- |
| 初回のカタログ作成、同名ファイル、長いキーと接続口 | `empty-scene`、`empty-navigation`、`list-compact`、`scene-labels`、`scene-links` |
| シーンの編集、8 件の必須依存、設定の開閉、作業セットの差分 | `authoring`、`scene-hub`、`docked`、`docked-settings`、`workset-compact` |
| 幅 480 px の縦配置と 660 px の横配置 | `scene-narrow`、`live-narrow`、`navigation-narrow`、`navigation-compact` |
| 画面の編集、型指定、入れ子、9 経路のスクロール | `navigation-edit`、`navigation-options`、`navigation-sessions`、`navigation-hub` |
| モーダルの所有者、先読み、計測値と履歴 | `navigation`、`navigation-preload`、`navigation-trace`、`stack`、`stack-history` |
| 保持元と経路、複数の先読み起点、停止失敗 | `list-live`、`owners`、`origin`、`route-compact`、`sources`、`blocked` |

`sources` は `Audio` の自動 `Hold` 一つに対して `A` と `B` の二つの `Run` が先読み範囲に入る例。`blocked` は `A` の停止失敗を意図的に発生させ、直接の利用者がいなくても `Terrain` を返せない理由を示す。試験後に回収を再試行する。[Editor UI の評価基準と比較](../../docs/editor-ui-review.md) も参照。

## 実際に読み込むシーン

| キー | アセット | 役割 |
|---|---|---|
| 起動用 | [Bootstrap](Assets/Scenes/Bootstrap.unity) | 通常は最後まで残す Active Scene |
| Audio | [Audio](Assets/Scenes/Audio.unity) | 常駐の AudioSource を Mixer として公開 |
| A | [East/Area](Assets/Scenes/East/Area.unity) | World、Quest、Debug の共有対象。Terrain に依存 |
| B | [West/Area](Assets/Scenes/West/Area.unity) | A と同名の別シーン。Terrain に依存 |
| Terrain | [Terrain](Assets/Scenes/Terrain.unity) | インターフェース経由で地形サービスを公開 |
| Plain | [Plain](Assets/Scenes/Plain.unity) | コントローラーなしの最小構成。外部による Content の切り替えを検出 |
| NoEntry / TwoEntries | [MissingEntry](Assets/Scenes/MissingEntry.unity) / [DuplicateEntry](Assets/Scenes/DuplicateEntry.unity) | 入口がない場合と重複する場合の検査 |

[FixtureBuilder](Assets/Editor/FixtureBuilder.cs) で作成したアセットと Build Scene List を同梱している。通常の試験で再生成は不要。テストでは音声クリップの再生や描画品質を評価しない。

## 共有と解放の判定

[共有試験](Assets/Tests/PlayMode/SharingTests.cs) は同時ロード枠を 1 にする。Unity の `sceneLoaded` と `sceneUnloaded` に届くパスと、各シーンの実体を検査する。

| 操作後 | A | B | Terrain | Audio | 起動用を含む実体数 |
|---|---|---|---|---|---|
| World と Debug が A を Run、Quest が A を Hold、Map が B を Run | Active | Active | Active | Active | 5 |
| World 終了 | Active | Active | Active | Active | 5 |
| Debug 終了 | Held | Active | Active | Active | 5 |
| Map 終了 | Held | Absent | Held | Active | 4 |
| Quest 終了 | Absent | Absent | Absent | Active | 2 |
| セッション終了 | Absent | Absent | Absent | Absent | 1 |

A の所有者は 3 件でも、Terrain に対する A の要求は 1 件。A と B は同じ `ITerrain` を受け取る。World と Debug は同じ扉を参照するが、World が終了すると World のハンドルだけが失効する。

## 検証範囲

| 対象 | 試験と観察点 |
|---|---|
| S1〜S4 | [所有者と競合](Assets/Tests/PlayMode/OwnershipTests.cs) で片方・全員のキャンセル、解放中の再取得、旧世代通知、外部アンロード、別スレッドからの要求を調べる |
| S5 | [起動・停止・参照消失](Assets/Tests/PlayMode/LifecycleTests.cs) で開始途中の失敗、公開前の中断、停止失敗からの再試行、管理ルートや必須コンポーネントの破棄を調べる |
| 実体の識別 | [識別試験](Assets/Tests/PlayMode/IdentityTests.cs) で不正なパス、外部ロードとの競合、同じアセットの別実体、早過ぎる Awake を検出する |
| W1・W3 | [再稼働](Assets/Tests/PlayMode/AdditiveTests.cs) と [境界往復](Assets/Tests/PlayMode/RepeatedLoadsTests.cs) で 100 周、各周 3 回の再稼働を実行。ロードと解放が各 301 回、扉の公開と失効が各 400 回。各周で区画・地形の権利と待機要求、扉の購読を回収する |
| E1 | [作業セット](Assets/Tests/Editor/SceneWorksetTests.cs) で必須依存の共有、未保存の変更の保護、キャンセル、差分の再検査、操作失敗時の復帰、未ロードのシーンを含む順序と編集先の復元を検証 |
| E5 | [編集と再生](Assets/Tests/Editor/AuthoringTests.cs) でマルチシーン編集とドメインリロードなしの連続再生を確認。通常の Play Mode と Player でも初回 Run 前の Awake は 0 回。編集用の有効状態を変えない |
| 依存と参照 | [保存データの検査](Assets/Tests/Editor/SceneIndexTests.cs)、[必須循環・参照型の診断](Assets/Tests/Editor/GraphDocumentTests.cs)、[大規模カタログの表示](Assets/Tests/Editor/GraphLayoutTests.cs) を確認 |
| 保持理由 | [実ホストの切替](Assets/Tests/Editor/LiveGraphTests.cs) で予約、保持経路、監視、隔離、回収後の消滅を確認。グラフ表示による追加取得がないことを確認 |
| Windows Player | [PlayerSmoke](Assets/Fixtures/PlayerSmoke.cs) で実ビルドの Hold、同名区画の同時稼働、共有参照、最後の返却を検査。その後、テスト用 Bootstrap を意図的に外し、最後のシーンの解放拒否、隔離、Bootstrap 復元、同世代の再試行を確認 |

[JourneySmoke](Assets/Fixtures/JourneySmoke.cs) で共有地形と常駐音、画面の復元、転送の競合と予算超過を検査する。[PlayerSoak](Assets/Fixtures/PlayerSoak.cs) は 100 周の遷移と転送、各周の保持・回収、最初の 10 周分の弱参照、フレーム時間とメモリの参考値を記録する。小規模な実シーンを使う描画なしの Windows Player での機能試験。実ゲームの負荷、GPU、対象端末の性能や長時間の安定性は別に評価する。
