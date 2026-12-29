# 1.0.0-rc.2 の検証範囲

## 配布するファイルを使って検査する

Windows、PowerShell 7.2 以上、Git、.NET 9 ランタイムと対応 SDK、npm、tar、Unity CLI、Unity 6000.3.21f1 と Windows ビルドサポートを用意する。リポジトリのルートで次を実行する。初回の依存復元にネットワークが必要な場合がある。

```powershell
./tools/VerifyRelease.ps1 -UnityCli unity
```

[検証スクリプト](../tools/VerifyRelease.ps1) は作業ツリーがクリーンなときに限り HEAD をソース ZIP にし、新しい `artifacts/rc-xxxxxxxx` に展開する。これ以降の操作はそのコピーの中で行う。元の Unity プロジェクトや、作業中の Editor は操作しない。

1. ロックファイルを使って復元し、.NET の全テストを実行する。UPM 用に `src` をパックし、ファイル一覧を照合する。
2. Analyzer DLL と使い方を ZIP にし、展開した DLL のハッシュを確認する。検証用 Unity プロジェクトの依存を作成した tarball に切り替える。
3. [Unity テスト](../tests/Unity/README.md) でコンパイラ診断を再現して修正し、古い生成物によるビルド拒否を確認する。EditMode、PlayMode、GraphView の操作・描画、通常ビルド、Windows Player を実行する。Windows の Unity と Player は入力を受けない専用デスクトップのみで実行する。
4. 別の検証プロジェクトに Addressables 2.9.1 を導入する。生成、誤設定の拒否、実コンパイラでの直接ロード検査、Play Mode、ローカル Bundle を使う Windows Player の順に確認する。
5. 両プロジェクトの Editor が報告した UPM の供給元が `LocalTarball` であることを確認する。`package` 内に UPM、ソース ZIP、Roslyn ZIP がそろい、`verification-1.0.0-rc.2` に SHA256SUMS、検査ログの抜粋、テスト結果、グラフの画像が残る。外部への公開は行わない。

## 受け入れ条件と確認箇所

[全体設計の 19 条件](superpowers/specs/2026-12-28-uscenegraph-design.md) に対する主な検査を示す。

| 条件 | 注目点 | 主な検査 |
|---|---|---|
| S1・S2 | 取得競合・キャンセル・依存先の共有・ロード枠 1 | [所有権](../tests/USceneGraph.Core.Tests/OwnershipTests.cs)、[並行処理](../tests/USceneGraph.Core.Tests/ConcurrencyTests.cs)、[実シーン共有](../tests/Unity/Assets/Tests/PlayMode/SharingTests.cs) |
| S3〜S5 | 世代の失効、外部アンロード、失敗の隔離と回収 | [参照](../tests/USceneGraph.Core.Tests/ExportTests.cs)、[復旧](../tests/USceneGraph.Core.Tests/RecoveryTests.cs)、[Unity の実体](../tests/Unity/Assets/Tests/PlayMode/IdentityTests.cs) |
| U1〜U4 | 一つの変更窓口、二段の確認、履歴、所有者の終了 | [Navigation](../tests/USceneGraph.Core.Tests/NavigationTests.cs)、[画面の実操作](../tests/Unity/Assets/Tests/Editor/JourneyTests.cs) |
| U5 | 表示と復元の失敗、単一画面の再作成、音声の継続 | [障害注入](../tests/Unity/Assets/Tests/PlayMode/JourneyFailureTests.cs) |
| W1〜W3 | 境界、猶予、転送の競合、予算、固定と再取得 | [Streaming](../tests/USceneGraph.Core.Tests/StreamingTests.cs)、[実区画](../tests/Unity/Assets/Fixtures/JourneySmoke.cs) |
| X1 | モーダルを開いた状態の移動、常駐音、解放後の弱参照 | [Windows Player の反復試験](../tests/Unity/Assets/Fixtures/PlayerSoak.cs) |
| E1・E2 | 編集状態の復元、再生の反復とリロード設定 | [作業セット](../tests/Unity/Assets/Tests/Editor/SceneWorksetTests.cs)、[テスト再生](../tests/Unity/Assets/Tests/Editor/GraphGestureTests.cs) |
| E3 | グラフ・カタログ・生成物とコンパイラの診断 | [グラフ](../tests/Unity/Assets/Tests/Editor/GraphDocumentTests.cs)、[生成](../tests/Unity/Assets/Tests/Editor/GenerationTests.cs)、[解析器](../verification/USceneGraph.Specs/ProductAnalyzerTests.cs) |
| E4 | ビルド対象外のシーンを追加・解除、通常ビルドからの除外 | [デバッグ追加](../tests/Unity/Assets/Tests/Editor/PreviewTests.cs)、[ビルド内のシーン検査](../tests/Unity/Assets/Fixtures/PlayerSmoke.cs) |
| E5 | 編集時の有効状態、Hold 中の起動抑制、Run で初回起動 | [Editor](../tests/Unity/Assets/Tests/Editor/AuthoringTests.cs)、[ロードの反復](../tests/Unity/Assets/Tests/PlayMode/RepeatedLoadsTests.cs) |

## RC.2 で追加した検査

- [1 万区画の回帰試験](../tests/USceneGraph.Core.Tests/WorldScaleTests.cs) は 2 人が反対方向に 388 回移動し、同じ区画で合流する。候補数、固定した区画と共有地形の世代、全世代の返却を検査する。ウォームアップ後の 1,000 回で、現在のスレッドの合計割り当てを 1 KiB 未満とする。
- [Addressables 結合試験](../tests/Unity/README.md#addressables-と-scene-list-の混在) は 64 区画を個別にパックする。`Addressables-PlayMode.xml` と `verification.txt` に、各経路の検査結果が残る。ローカル Bundle のシーンと共通依存の返却を検査し、終了時の追加シーン数・追加 Bundle 数がともに 0 であることを要求する。
- 検証用コンテンツはローカル配信である。リモートカタログ更新、CDN 障害、端末の永続キャッシュはこの検査に含まない。

## 対象端末で別途測定すること

Windows の小規模な検証用シーンでの結果を、大規模なゲームのフレーム予算や常駐メモリの保証には使わない。特に `-nographics` の時間には GPU 描画を含まない。弱参照で確認するのは最初の 10 周で作成した画面・コンテキスト・所有スコープ。ネイティブメモリやゲーム独自の購読を全数追跡する機能はない。対象端末で実際のモデル、テクスチャ、物理、音声を導入した状態で測定し、見積もり容量、ロード枠、先読み範囲、転送時のピーク予算を調整する。
