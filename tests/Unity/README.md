# Unity 結合試験

[ローカルパッケージ](../../src/README.md) を `file:../../../src` から参照する専用プロジェクト。保存済みの `.unity` ファイルを `SceneManager.LoadSceneAsync` で Additive ロードし、Unity の実体、イベント、GameObject の生存と Core の記録を照合する。モックローダーは使わない。

## 再現手順

Unity 6000.3.21f1 と Unity Test Framework 1.6.0 で確認した。リポジトリのルートから、次のいずれかで実行する。

- **Editor**　Unity Hub で `tests/Unity` を開く。`Assets/Scenes/Bootstrap.unity` を単独で開き、Window → General → Test Runner で EditMode と PlayMode をそれぞれ Run All する。再生設定の試験ではドメインリロードやシーンリロードの設定を一時的に切り替え、終了時に元に戻す。
- **コマンドライン**　このプロジェクトを開いている Editor を閉じる。Unity CLI 1.4.0 が `unity` コマンドとして使える環境で、PowerShell から以下を実行する。パスを明示する場合の `-UnityCli` には Unity CLI の実行ファイルを渡す。

```powershell
# Editor での全試験
./tests/Unity/Verify.ps1

# Windows での全試験と StandaloneWindows64 のビルド・実行
./tests/Unity/Verify.ps1 -WindowsPlayer
```

[Verify.ps1](Verify.ps1) はリポジトリ配下の `artifacts/unity/reports-<UTC時刻>/` に NUnit XML とログを出力する。テスト実行が 0 件、失敗、スキップのいずれかであれば失敗とする。Windows 版はビルドサポートが必要。作成した Player を `-batchmode -nographics -usgSmoke` で起動し、終了コード 0 と `USG-TEST PASS` の両方を検査する。Player はテスト専用で、ゲーム側のパッケージに含めない。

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
| E5 | [編集と再生](Assets/Tests/Editor/AuthoringTests.cs) でマルチシーン編集とドメインリロードなしの連続再生を確認。通常の Play Mode と Player でも初回 Run 前の Awake は 0 回。編集用の有効状態を変えない |
| Windows Player | [PlayerSmoke](Assets/Fixtures/PlayerSmoke.cs) で実ビルドの Hold、同名区画の同時稼働、共有参照、最後の返却を検査。その後、テスト用 Bootstrap を意図的に外し、最後のシーンの解放拒否、隔離、Bootstrap 復元、同世代の再試行を確認 |

これらは小規模な実シーンでの機能試験。実ゲーム負荷でのピークメモリ、フレーム時間、実端末の性能、Addressables、UI 遷移と組み合わせた長時間試験は含まない。
