# 通信連携とロールバックの結合試験

[利用ガイド](../../../src/Documentation~/multiplayer.md) の構成を Windows で検査する。ルートで次を実行する。

```powershell
./tests/Unity/Verify.ps1 -MultiplayerOnly
```

検査用の SDK は新規プロジェクトにだけ追加する。EOS Plugin for Unity 6.3.2 の tarball を OpenUPM から取得し、[Run.ps1](Run.ps1) の SHA-256 と照合する。ダウンロード済みなら `-EosPackage パス` で指定できる。SDK と Unity の依存解決後、ゲームの通信は同じ PC 内のループバックで行う。Unity Cloud の設定と Epic アカウントは不要。

## 検証する構成

- [ProjectVersion.txt](../ProjectSettings/ProjectVersion.txt) の `m_EditorVersion: 6000.3.21f1` を使う。通常の [manifest.json](../Packages/manifest.json) にはネットワーク SDK を追加しない。
- 検証用プロジェクトで Unity Package Manager が解決した `Packages/manifest.json` は `"com.unity.netcode.gameobjects": "2.13.0"`。同じプロジェクトの `Packages/packages-lock.json` は `"com.unity.transport"` に対して `"version": "2.7.4"` を記録した。
- 既存の GameObject、Additive シーン、SceneEntry をそのまま使うため、Unity の接続例には Netcode for GameObjects（NGO）を使う。テストでは `NetworkManager.StartServer` と `StartClient` でサーバーとクライアントを分離する。`NetworkVariable` はサーバーだけが書き込み、準備完了の送信者は受信側の RPC 情報から得る。
- 公式パッケージの `Runtime/Connection/NetworkConnectionManager.cs` は `ClientConnected` と `ClientDisconnected` をサーバーに通知する。`Documentation~/basics/scenemanagement/using-networkscenemanager.md` に従い、同期シーンは NGO の管理に置く。`Runtime/SceneManagement/NetworkSceneManager.cs` の `VerifySceneBeforeLoading` を使ってローカルのシーンを途中参加時の同期から除く。
- 検証専用プロジェクトには Multiplayer Play Mode と Pipeline がない。フォーカスを奪わないよう、PlayerSettings の `runInBackground` を有効にした Windows Development Build を非入力デスクトップで動かす。起動時に `TestDesktop.IsolatedRun()` を確認する。

## 通信ごとの担当

NGO の接続番号と EOS の製品ユーザー ID の対応は、ゲームが認証済みの対応表から決める。ロビーの在籍は対戦可能な状態を保証しない。開始条件には必要人数と全員の同じラウンドの準備完了を使う。開始後に参加した人には現在の状態を渡し、既に開始したラウンドを再実行しない。

予測時に副作用のある Unity API を呼ばない。ゲーム側が確定したと判断した単調増加の tick だけを受け取って端末内の所有権を更新する。この例は NGO にロールバック機能を追加しない。

## 何を検査するか

[NetworkMatch](NetworkMatch.cs) と [ReadySignal](ReadySignal.cs) は一つの Windows ビルドを専用サーバー、先行参加、途中参加の順で起動する。通常通信と、Unity Transport の送信遅延 45 ms、揺らぎ 6 ms、パケット損失率 2% を設定した通信で同じ試験を行う。設定値は実測の往復時間や個々の実行の損失率とは異なる。

1. サーバーが東エリアと共有地形を Additive で開く。参加者は NGO の同期からそれらが除かれたことを確認し、各自で開く。
2. 最初のラウンド開始を先行参加者が確認してから、もう一人を接続する。途中参加者が進行中の状態を受け取る。
3. 体力 1 の相手が倒されると予測し、退出と結果画面を予約する。相手が送った tick 200 の防御入力をサーバーが受理したら予測を破棄し、体力 1 で戦闘を続ける。`SceneManager.sceneLoaded` で東、西、地形をそれぞれ 1 回、結果画面を 0 回と確認する。
4. 2 人が 2 ラウンドに送った準備報告 12 件のうち、重複と古い報告を除く 4 件が有効になる。開始は各ラウンド 1 回。順に切断し、音声の保持数が 2、1、0 と変化する。

ログは `artifacts/unity/reports-*/NGO-*.log` に残る。`EOS-PlayMode.xml` は [EosLobbyTests](EosLobbyTests.cs) の結果。EOS のネイティブ SDK が生成したテスト用 ID と手動で与えた通知を使用する。実際の NGO ホストを停止しても、同じ ID のロビー在籍が残る間は Audio が有効なことを確認する。Epic へのログイン、実ロビーの作成・通知配送、外部ネットワーク、実ゲームの入力同期や物理演算は試験範囲外。
