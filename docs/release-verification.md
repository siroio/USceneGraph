# 1.0.0-rc.6 の検証範囲

## CI とローカル検証

[Verification](../.github/workflows/verify.yml) は push と pull request で `./tools/VerifyPackage.ps1` を実行する。.NET の全テスト、UPM と Roslyn のバージョンと MIT 表記、アーカイブ内のファイルを検査し、結果を Artifacts に残す。ローカルでも PowerShell 7.2 以上、.NET 9、npm と tar があれば同じスクリプトを使える。

[単体サンプルの作成](../tools/PackSharedHarbor.ps1) も同時に行う。`artifacts/ci/SharedHarbor-Unity.zip` を展開して Unity Hub で `SharedHarbor` を開くと、同梱したパッケージが使われる。作業中のプロジェクトのマニフェストやロックファイルは変更しない。

Unity のジョブは既定ブランチに対する手動実行で **unity** を選んだ場合だけ有効になる。ランナーは `self-hosted`、`Windows`、`X64`、`uscenegraph-unity` のラベルを付け、次の実行環境とライセンスを用意する。外部の pull request はこのランナーでは実行しない。

## 配布するファイルを使って検査する

Windows、PowerShell 7.2 以上、Git、.NET 9 ランタイムと対応 SDK、npm、tar、Unity CLI、Unity 6000.3.21f1 と Windows ビルドサポートを用意する。リポジトリのルートで次を実行する。初回の依存復元にネットワークが必要な場合がある。

```powershell
./tools/VerifyRelease.ps1 -UnityCli unity -Multiplayer
```

`-Il2Cpp` は Mono の検証後に Windows x64 の IL2CPP 版をビルドして起動する。Windows Build Support (IL2CPP)、MSVC と Windows SDK が必要。別の同一バージョンの Editor を使う場合は `-Il2CppEditor` にその Unity.exe のパスを渡す。どちらの引数も省くと Mono のみ検査する。

[検証スクリプト](../tools/VerifyRelease.ps1) は作業ツリーがクリーンなときに限り HEAD をソース ZIP にし、新しい `artifacts/rc-xxxxxxxx` に展開する。これ以降の操作はそのコピーの中で行う。元の Unity プロジェクトや、作業中の Editor は操作しない。

1. ロックファイルを使って復元し、.NET の全テストを実行する。UPM 用に `src` をパックし、ファイル一覧を照合する。
2. Release 版の Analyzer DLL はビルド時に親の Git リポジトリを参照せず、[PathMap](https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-options/advanced#pathmap) でデバッグ情報のパスを統一する。パスを検査して使い方と一緒に ZIP にし、展開後に DLL のハッシュを確認する。検証用 Unity プロジェクトの依存を作成した tarball に切り替える。
3. [Unity テスト](../tests/Unity/README.md) でコンパイラ診断を再現して修正し、古い生成物によるビルド拒否を確認する。EditMode、PlayMode、GraphView の操作・描画、通常ビルド、Windows Player を実行する。Windows の Unity と Player は入力を受けない専用デスクトップのみで実行する。
4. 別の検証プロジェクトに Addressables 2.9.1 を導入する。生成、誤設定の拒否、実コンパイラでの直接ロード検査、Play Mode、ローカル Bundle を使う Windows Player の順に確認する。
5. さらに独立したプロジェクトに UniTask、VContainer、R3 を導入する。Unity で画面の雛形を生成し、二重作成の拒否、再コンパイル、モーダルの表示と返却、親子スコープと購読の寿命を検査する。
6. Windows x64 の Mono Development Build で [割り当ての回帰試験](performance.md) を実行する。`verification.txt` の `[AllocationTests]` に .NET のバイト数、`[Allocation-Player.log]` に Unity の `GC.Alloc` 発生件数を記録する。
7. 検証用の 3 プロジェクトで UPM の供給元が `LocalTarball` であることを確認する。単体サンプルは ZIP を新しい場所に展開して EditMode と PlayMode を実行し、Editor が報告した供給元が `Embedded` で、バージョンが一致することを確認する。

8. `-Multiplayer` 指定時は [通信試験](../tests/Unity/MultiplayerProbe/NETWORKING.md) 用の二つの独立したプロジェクトでも配布用 tarball を使う。通常通信と遅延・損失ありの Windows Player のログ、EOS の PlayMode 結果、両方のパッケージ解決結果を保存する。導入済みの tarball を使う場合は `-EosPackage` でファイルを指定する。

`package` 内に UPM、ソース ZIP、Roslyn ZIP、単体サンプル ZIP がそろい、`verification-1.0.0-rc.6` に SHA256SUMS、検査ログの抜粋、テスト結果、グラフの画像が残る。外部への公開は行わない。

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

## RC.5 で追加した検査

- [取得と返却](../tests/USceneGraph.Core.Tests/SceneScopeUsageTests.cs) では新旧の API で取得した利用権の共有、所有者の終了、キャンセルを検査する。[解析器](../verification/USceneGraph.Specs/ProductAnalyzerTests.cs) は新しい呼び出しも USG004 と USG006 の対象にする。
- [SceneEntry の作成](../tests/Unity/Assets/Tests/Editor/SceneEntrySetupTests.cs) では複数シーンを開いた状態での対象、親の変更、Undo と Redo、編集不可のルートの拒否を検査する。Scene Graph は 165 件からの検索、直接の保持と起点ごとの表示を確認する。
- Addressables の区画に [固有の描画データ](../tests/Unity/AddressablesProbe/CellContent.cs) を持たせ、64 区画で実体を照合する。移動後の常駐数とメモリ、解放後に残った Mesh と Texture2D の数を記録する。
- UniTask、VContainer、R3 を導入した状態で、画面と先読みが同一シーンを共有し、画面終了後に Hold に戻り、最後の返却でシーンが消えることを確認する。

## RC.4 で追加した検査

- [ルーターと遷移](../tests/USceneGraph.Core.Tests/NavigationExtensionTests.cs) では 4,096 画面のツリーで末端に移動した後、1 回の Back で起点に戻る。途中のビューが生成されないこと、履歴の保護、入力の競合、独自処理の失敗とタイムアウト、モーダルの再回答、共有した先読みの保持理由を検査する。
- [GraphView](../tests/Unity/Assets/Tests/Editor/NavigationAuthoringTests.cs) ではセッション同士のドロップ、親子の一括移動、循環拒否、Undo、ビュー割り当てを検査する。`graph-navigation-sessions.png` で親子の配置、`graph-navigation-preload.png` で要求元、優先度、共有シーンの所有者を確認できる。
- [隔離されたコード生成](../tests/Unity/IntegrationProbe/Install.cs) と [起動](../tests/Unity/IntegrationProbe/PlayMode.cs) では既存の 1 件を維持して 3 件を作り、再実行で 0 件になることを確認する。続いて 96 件を追加し、さらに 2 件で同じビュークラスを共有する。102 画面すべてを登録し、96 階層の往復と型付きのモーダル回答を検査する。
- [入力](../tests/Unity/Assets/Tests/PlayMode/JourneyTests.cs) では UI Toolkit のキャンセルと解除後のイベント伝播を検査する。[Player](../tests/Unity/Assets/Fixtures/PlayerGraph.cs) では保存したカタログを読み、生成したセッション、モーダル、複数階層の Back、ワールド移動、最終解放を同じ実行で確認する。`verification.txt` の `[Player.log]` と `[IL2CPP-Player.log]` に、それぞれ実際のバックエンド名、100 周の結果、弱参照の残存数を記録する。

## RC.3 で追加した検査

- [ルーター](../tests/USceneGraph.Core.Tests/NavigationRoutingTests.cs) は 100 回の巡回、タブごとの再訪、未訪問の親、戻り先の除外、ショートカットの範囲、親の循環を調べる。
- [遷移](../tests/USceneGraph.Core.Tests/NavigationTransitionTests.cs) は有効な順序と不正な順序、演出トークン、OutIn で旧画面を返した後のキャンセルと復元を調べる。[ライフサイクル](../tests/USceneGraph.Core.Tests/NavigationLifecycleTests.cs) は共通の親、モーダル、初期化失敗、更新中の例外、引数の継承を扱う。
- [先読み](../tests/USceneGraph.Core.Tests/NavigationPreloadTests.cs) は読み込み途中の再利用、明示的な固定、遷移距離、同時に始めた処理の循環待ち、キャンセル非協力な処理の隔離を調べる。[実シーン](../tests/Unity/Assets/Tests/PlayMode/NavigationPolicyTests.cs) で往復 10 回のインスタンス一致と予算変更後の解放、共有音声と画面データを検査する。
- [GraphView 操作](../tests/Unity/Assets/Tests/Editor/NavigationAuthoringTests.cs)、[型付き生成と Project Settings](../tests/Unity/Assets/Tests/Editor/NavigationProgramTests.cs)、[任意パッケージ](../tests/Unity/IntegrationProbe/PlayMode.cs) を個別に検査する。`graph-navigation-edit.png` と `graph-navigation.png` で編集時と再生中の配置を確認できる。
- `Integration-PlayMode.xml` は 3 種のライブラリを同時に使った構成を対象とする。標準の EditMode と PlayMode は追加パッケージなしで実行する。各ライブラリの全バージョン、全組み合わせは対象外。

## RC.2 で追加した検査

- [1 万区画の回帰試験](../tests/USceneGraph.Core.Tests/WorldScaleTests.cs) は 2 人が反対方向に 388 回移動し、同じ区画で合流する。候補数、固定した区画と共有地形の世代、全世代の返却を検査する。ウォームアップ後の 1,000 回で、現在のスレッドの合計割り当てを 1 KiB 未満とする。
- [Addressables 結合試験](../tests/Unity/README.md#addressables-と-scene-list-の混在) は 64 区画を個別にパックする。`Addressables-PlayMode.xml` と `verification.txt` に、各経路の検査結果が残る。ローカル Bundle のシーンと共通依存の返却を検査し、終了時の追加シーン数・追加 Bundle 数がともに 0 であることを要求する。
- 検証用コンテンツはローカル配信である。リモートカタログ更新、CDN 障害、端末の永続キャッシュはこの検査に含まない。

## 対象端末で別途測定すること

Windows の小規模な検証用シーンでの結果を、大規模なゲームのフレーム予算や常駐メモリの保証には使わない。特に `-nographics` の時間には GPU 描画を含まない。弱参照で確認するのは最初の 10 周で作成した画面・コンテキスト・所有スコープ。ネイティブメモリやゲーム独自の購読を全数追跡する機能はない。対象端末で実際のモデル、テクスチャ、物理、音声を導入した状態で測定し、見積もり容量、ロード枠、先読み範囲、転送時のピーク予算を調整する。
