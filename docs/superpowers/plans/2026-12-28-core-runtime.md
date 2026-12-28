# USceneGraph Core Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal**　共通シーンを安全に共有でき、Unity を導入せずに動くライブラリを実装する。

**Architecture**　`SceneRuntime` がイベントを直列に処理し、直接の依存元だけを数える。ローダーは世代ごとの実体を返す。ライフサイクル処理や購読者を状態更新の外で呼び出す。

**Tech Stack**　ライブラリは .NET Standard 2.1 / C# 9。試験は .NET 9 / NUnit 3。既存の設計検証モデルは独立して残す。

**Spec**　[Core の所有権](../specs/2026-12-28-core-ownership-design.md)、[全体設計の第 3・4 節](../specs/2026-12-28-uscenegraph-design.md)、[依存検証の第 5 節](../specs/2026-12-28-navigation-validation-design.md)。

## Global Constraints

- Unity 型、外部パッケージ、特定の DI コンテナを Core に持ち込まない。公開する非同期処理には Task と CancellationToken、返却には IAsyncDisposable を使う。
- キーの比較は序数順。1 実行環境、1 キー、最大 1 実体。利用権と実体の世代を共有しない。必須依存だけが寿命を延長する。
- コードは `src/USceneGraph.Core/`、試験は `tests/USceneGraph.Core.Tests/`。以下のファイル名は各ディレクトリに対する相対パス。各段階の全件確認は `dotnet test USceneGraph.sln -c Release --no-restore --nologo`。既存の検証モデルを含め失敗 0 を合格条件とする。

## Review Focus

- 深い依存列と複数の強連結成分。長い正常な列でもスタックを消費せず、実在する閉路を報告する。
- 取得取消と成功が入れ替わっても、他の要求に影響せず取り残されたロードを回収する。
- 返却と再取得が重なる場合、古い返却が次世代の解放を待たない。
- 停止・解放に失敗した依存の回収責任を保持し、再試行中に新規取得を認めない。
- 参照失効、購読者の例外・再入、遅れて届いた外部消失が別世代へ影響しない。

---

### Task 1: カタログと依存検証

**Files**　`USceneGraph.sln`、`.gitignore`、両 csproj、`SceneKey.cs`、`SceneCatalog.cs`、`OperationWaitGraph.cs`、`CatalogTests.cs`。

**Interfaces**　`new SceneDefinition(SceneKey key, params SceneKey[] requires)`、`new SceneCatalog(IEnumerable<SceneDefinition> definitions)`、`IReadOnlyList<SceneKey> LoadOrder`、`IDisposable OperationWaitGraph.Enter(string from, string to)`。

- [x] `CatalogTests` を追加。`DeepChain` は 10000 頂点で `Assert.AreEqual(10000, catalog.LoadOrder.Count)`。`Cycles` は USG001 の実経路、自己辺・未定義・重複は 002・003・009、逆向きの待機は 008 を検査する。
- [x] `dotnet test tests/USceneGraph.Core.Tests -c Release --filter FullyQualifiedName~CatalogTests` を実行し、未実装の検査が失敗することを確認する。
- [x] 入力の防御コピー、反復版 Kosaraju 法、実在する閉路、操作単位の待機辺と個別解除を実装する。
- [x] 全件確認後に `feat: validate immutable scene catalogs and operation waits` でコミットする。

### Task 2: 非同期取得、所有者、保持と稼働

**Files**　`ISceneLoader.cs`、`SceneRuntime.cs`、`SceneRuntime.Ownership.cs`、`SceneRuntime.Operations.cs`、`SceneScope.cs`、`SceneLease.cs`、`SceneDiagnostics.cs`、`TestLoader.cs`、`OwnershipTests.cs`。

**Interfaces**　Task 1 のカタログから `new SceneRuntime(SceneCatalog catalog, ISceneLoader loader, SceneRuntimeOptions? options = null)` を作る。`SceneScope Root`、`SceneScope CreateChild(string name)`、`Task<SceneLease> AcquireAsync(SceneKey key, SceneMode mode, string reason, CancellationToken token = default)`、`ValueTask DisposeAsync()`、`SceneSnapshot Explain(SceneKey key)` を提供する。`ISceneLoader.LoadAsync(SceneLoadRequest request, CancellationToken token)` は `Task<ISceneInstance>` を返す。

- [x] `OwnershipTests` に S1〜S3 と親スコープ終了を追加。`SharedTerrain` では `Assert.AreEqual(2, runtime.Explain(terrain).Owners.Count)`、最後の Hold 返却後は Absent を検査。`CancelAndRejoin` と `ReacquireDuringUnload` では手動完了前後に要求を入れる。
- [x] `dotnet test tests/USceneGraph.Core.Tests -c Release --filter FullyQualifiedName~OwnershipTests` で未実装の取得を検出する。
- [x] 単一のイベント処理、ロード枠、直接依存のモード伝播、停止と解放を待つ返却、スコープ終了、ローダーの実体管理を実装。ユーザー処理の実行中にロックを保持しない。
- [x] 全件確認後に `feat: coordinate asynchronous scene leases and hierarchical ownership` でコミットする。

### Task 3: 失敗の伝播、隔離、外部消失

**Files**　`SceneRuntime.Recovery.cs`、`SceneExceptions.cs`、Task 2 の状態遷移と診断、`RecoveryTests.cs`。

**Interfaces**　Task 2 の操作と世代に対して `Task<bool> ReportUnloadedAsync(SceneInstanceId id)`、`Task RetryCleanupAsync(SceneInstanceId id)`、`SceneCleanupException` を提供する。

- [x] `RecoveryTests` で S4・S5 を再現。`NestedCleanupFailure` は A 返却の失敗経路に Terrain を含め、`Assert.AreEqual(ScenePhase.Quarantined, runtime.Explain(terrain).Phase)` を確認。再試行中、ロード中の依存消失、遅延完了、期限超過を含める。
- [x] `dotnet test tests/USceneGraph.Core.Tests -c Release --filter FullyQualifiedName~RecoveryTests` で障害が正しく伝播しないことを検出する。
- [x] 初期化失敗の補償、失敗段階別の保持、世代照合、利用不能の伝播、期限と明示的な再試行、後始末の例外集約を実装する。
- [x] 全件確認後に `feat: recover lost scenes and quarantine incomplete cleanup` でコミットする。

### Task 4: シーン公開物と有効期間

**Files**　`SceneActivation.cs`、`SceneHandle.cs`、`SceneRuntime.Exports.cs`、Task 2 の Scope と Lease、`ExportTests.cs`。

**Interfaces**　`SceneActivation.Publish<T>(string id, T value, …)`、`SceneHandle<T> SceneLease.Require<T>(string id)`、`bool SceneScope.TryResolve<T>(SceneRef<T> reference, out SceneHandle<T> handle)`、`IDisposable SceneScope.Observe<T>(SceneRef<T> reference, Action<SceneHandle<T>> available, Action lost)` を接続する。

- [x] `ExportTests` の `OldHandleDoesNotRevive` で `Assert.False(old.TryGet(out _))` を確認。監視だけでロードしないこと、失効の重複、購読解除、監視中の再入、サービスの型取り違え、フック内取得拒否を検査。
- [x] `dotnet test tests/USceneGraph.Core.Tests -c Release --filter FullyQualifiedName~ExportTests` で未実装の公開処理を検出する。
- [x] 開始完了時の一括公開、利用権・所有者・公開世代・生存確認、直接依存へのアクセス、購読者ごとの例外隔離を実装する。
- [x] 全件確認後に `feat: scope typed scene exports and invalidate stale handles` でコミットする。

### Task 5: 競合と利用例の検証

**Files**　`ScenarioTests.cs`、`ConcurrencyTests.cs`、`README.md`、`src/USceneGraph.Core/README.md`、`verification/README.md`、設計書の進捗記載。

**Interfaces**　Task 1〜4 の公開機能だけで、港町と常駐音の例を再現する。

- [x] `TownSchedules` の `Assert.AreEqual(2880, count)` と各状態の照合を実装する。`ConcurrentCallers` で一回のロードへの合流、メインスレッドへの配送、終了後の取得拒否、基準値への復帰を検査する。
- [x] `dotnet test tests/USceneGraph.Core.Tests -c Release --filter "FullyQualifiedName~ScenarioTests|FullyQualifiedName~ConcurrencyTests"` を実行する。既存の挙動を横断する確認なので、失敗時は再現条件を固定してから原因を修正する。
- [x] 利用例、ローダーの実装責任、設定、診断と未対応領域を記述し、テストしたコードに対応づける。
- [x] 全件確認後に `test: exercise core interleavings and document the host contract` でコミットする。

## Final checks

- `dotnet restore USceneGraph.sln --locked-mode` で復元成功。
- `dotnet build USceneGraph.sln -c Release --no-restore --no-incremental` で警告・エラー 0。
- `dotnet test USceneGraph.sln -c Release --no-build --nologo` で全テスト成功。
- `git diff --check 80926ae HEAD` で指摘 0。
