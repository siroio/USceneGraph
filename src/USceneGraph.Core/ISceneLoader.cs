using System;
using System.Threading;
using System.Threading.Tasks;

namespace USceneGraph
{
    /// <summary>所有者がシーンに要求する状態。複数の要求がある間は最も強いモードを満たす。</summary>
    public enum SceneMode
    {
        /// <summary>要求がない状態。取得時の引数には指定できない。</summary>
        None,

        /// <summary>物理シーンをメモリに残す。他に Run がなければコンテンツを停止する。</summary>
        Hold,

        /// <summary>シーンとその必須依存を起動し、公開されたオブジェクトを使用可能にする。</summary>
        Run
    }

    /// <summary>物理シーンの現在の処理段階。要求されたモードとの間に差が生じることがある。</summary>
    public enum ScenePhase
    {
        /// <summary>対応する物理シーンを保持していない。</summary>
        Absent,

        /// <summary>ローダーによる読み込みとインスタンスの検証が進行中。</summary>
        Loading,

        /// <summary>読み込み済みで、起動処理が走っていない状態。</summary>
        Held,

        /// <summary>公開物を準備しながら起動している。Run の取得はまだ完了していない。</summary>
        Starting,

        /// <summary>起動済みで Run の利用者に公開物を提供できる。</summary>
        Active,

        /// <summary>今回の起動を終了し、停止状態に戻している。</summary>
        Stopping,

        /// <summary>物理シーンを取り除き、解放の完了を待っている。</summary>
        Unloading,

        /// <summary>処理の失敗や期限超過を検出し、安全が確認できるまで新たな取得を止めている。</summary>
        Quarantined
    }

    /// <summary>ランタイム、シーンキー、ロード世代の組。外部でシーンを失った際は元の ID を報告すること。</summary>
    public readonly struct SceneInstanceId : IEquatable<SceneInstanceId>
    {
        /// <summary>この物理シーンを管理するランタイムの識別子。</summary>
        public Guid RuntimeId { get; }

        /// <summary>読み込みに使用したカタログのキー。</summary>
        public SceneKey Key { get; }

        /// <summary>同じキーの再ロードを区別する世代。停止して再起動するだけでは変わらない。</summary>
        public long Generation { get; }

        /// <summary>ランタイム、キー、物理ロード世代の組を記録する。</summary>
        internal SceneInstanceId(Guid runtime, SceneKey key, long generation)
        {
            RuntimeId = runtime;
            Key = key;
            Generation = generation;
        }

        /// <summary>ランタイム、キー、世代がすべて一致するか調べる。</summary>
        /// <param name="other">比較する実体 ID。</param>
        /// <returns>同じ実体を識別する場合に true。</returns>
        public bool Equals(SceneInstanceId other) =>
            RuntimeId == other.RuntimeId && Key == other.Key && Generation == other.Generation;

        /// <summary>二つの ID が同じ物理シーンの世代を指すか調べる。</summary>
        /// <param name="a">比較する左辺の値。</param>
        /// <param name="b">比較する右辺の値。</param>
        /// <returns>ランタイム、シーンキー、世代がすべて同じ場合に true。</returns>
        public static bool operator ==(SceneInstanceId a, SceneInstanceId b) => a.Equals(b);

        /// <summary>ランタイム、キー、世代のいずれかが異なるか調べる。</summary>
        /// <param name="a">比較する左辺の値。</param>
        /// <param name="b">比較する右辺の値。</param>
        /// <returns>同じ物理シーンの世代を指さない場合に true。</returns>
        public static bool operator !=(SceneInstanceId a, SceneInstanceId b) => !a.Equals(b);

        /// <summary>比較対象が同じ世代を指すシーン ID か調べる。</summary>
        /// <param name="obj">比較するオブジェクト。</param>
        /// <returns>同じ実体 ID なら true。</returns>
        public override bool Equals(object? obj) => obj is SceneInstanceId other && Equals(other);

        /// <summary>ランタイム、キー、世代から辞書用のハッシュ値を作る。</summary>
        /// <returns>同じ世代の ID で一致するハッシュ値。</returns>
        public override int GetHashCode() => HashCode.Combine(RuntimeId, Key, Generation);

        /// <summary>ランタイム ID、キー、世代を診断ログ用の文字列にまとめる。</summary>
        /// <returns>実行環境とロード世代を区別できる診断用表記。</returns>
        public override string ToString() => $"{RuntimeId:N}/{Key}@{Generation}";
    }

    /// <summary>物理ロード 1 回分の指示。同じシーンへの複数の取得をまとめて処理できる。</summary>
    public sealed class SceneLoadRequest
    {
        /// <summary>物理ロードの要求に、シーン定義、世代、操作番号を紐付ける。</summary>
        internal SceneLoadRequest(SceneDefinition definition, SceneInstanceId id, long operationId)
        {
            Definition = definition;
            InstanceId = id;
            OperationId = operationId;
        }

        /// <summary>アセットの場所と依存関係を含むロード対象の定義。</summary>
        public SceneDefinition Definition { get; }

        /// <summary>この試行に対応する ID。ローダー側でも物理インスタンスと一緒に保存する。</summary>
        public SceneInstanceId InstanceId { get; }

        /// <summary>要求を発行したランタイムの操作履歴と照合する番号。</summary>
        public long OperationId { get; }
    }

    /// <summary>エンジン固有の非同期ロードをランタイムに接続する境界。</summary>
    public interface ISceneLoader
    {
        /// <summary>未起動の新しい物理インスタンスを読み込む。</summary>
        /// <param name="request">アセットの識別情報と今回のロード世代。</param>
        /// <param name="token">共有ロードに対する中止要求。個々の利用者の待機とは独立している。</param>
        /// <returns>検証と起動を行うインスタンス。</returns>
        /// <remarks>例外を返す場合は部分的にロードした資源もローダー側で回収し、物理インスタンスが残らないようにする。</remarks>
        Task<ISceneInstance> LoadAsync(SceneLoadRequest request, CancellationToken token);
    }

    /// <summary>ロードから解放までの一世代を管理する。保持中は同じインスタンスを複数回起動できる。</summary>
    public interface ISceneInstance
    {
        /// <summary>ローカルの構成が正しいか確認する。Hold の付与前にも呼ばれ、失敗後も UnloadAsync が呼ばれる。</summary>
        void Validate();

        /// <summary>コンテンツの使用を開始し、必要な公開物を登録する。</summary>
        /// <param name="activation">今回の起動専用の公開先と必須依存の参照元。</param>
        /// <param name="lifetime">起動処理の完了後も有効で、この起動を停止する際に取り消される。</param>
        /// <returns>公開物を利用できる状態になると完了するタスク。</returns>
        Task ActivateAsync(SceneActivation activation, CancellationToken lifetime);

        /// <summary>コンテンツを停止する。起動が途中で失敗した場合も安全に停止できる必要がある。</summary>
        /// <param name="cleanup">停止処理に対する中止要求。</param>
        /// <returns>コンテンツが停止し、保持または解放に移れる時点で完了するタスク。</returns>
        Task DeactivateAsync(CancellationToken cleanup);

        /// <summary>この世代だけを解放し、物理インスタンスが消えたことを確認して完了する。</summary>
        /// <param name="cleanup">解放処理に対する中止要求。</param>
        /// <returns>この世代の物理的な解放が終わると完了するタスク。</returns>
        Task UnloadAsync(CancellationToken cleanup);
    }

    /// <summary>ランタイム作成時の実行制限、通知先、診断情報の記録範囲を指定する。</summary>
    public sealed class SceneRuntimeOptions
    {
        /// <summary>同時に実行できる物理ロードの上限。1 以上を指定し、既定値は 1。</summary>
        public int MaxConcurrentLoads { get; set; } = 1;

        /// <summary>起動ごとに成功した必須依存の読み取りを記録し、診断スナップショットに含める。</summary>
        public bool TrackDependencyReads { get; set; }

        /// <summary>保存する直近のイベント数。既定値は 128、0 で履歴を無効にする。</summary>
        public int HistoryCapacity { get; set; } = 128;

        /// <summary>各操作の開始から中止を要求するまでの時間。既定値は 1 分で、Timeout.InfiniteTimeSpan なら期限を設けない。</summary>
        public TimeSpan OperationTimeout { get; set; } = TimeSpan.FromMinutes(1);

        /// <summary>中止要求から隔離までに完了を待つ猶予時間。既定値は 5 秒。</summary>
        public TimeSpan CancellationGracePeriod { get; set; } = TimeSpan.FromSeconds(5);

        /// <summary>物理操作と通知を実行する同期コンテキスト。Unity ではメインスレッドのものを使う。</summary>
        public SynchronizationContext? SynchronizationContext { get; set; }
    }
}
