using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace USceneGraph
{
    /// <summary>シーンのライフサイクル内での待機を Roslyn で検査する対象メソッドに付ける。</summary>
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class SceneLifecycleAttribute : Attribute { }

    /// <summary>一つの物理シーンの起動 1 回を表す。必須依存を参照し、この起動に限って有効なオブジェクトを公開する。</summary>
    public sealed class SceneActivation : ISceneHandleOwner
    {
        /// <summary>依存先の参照は、この起動の停止処理が完了するまで利用できる。</summary>
        bool ISceneHandleOwner.IsValid => !Ended;

        /// <summary>この起動の依存先と公開物を管理するランタイム。</summary>
        internal readonly SceneRuntime Runtime;

        /// <summary>公開 ID から今回の起動が提供する値を引くための索引。</summary>
        internal readonly Dictionary<string, SceneExport> Exports = new(StringComparer.Ordinal);

        /// <summary>診断の記録が有効なときに、実際に読み取った依存先と契約型を保持する。</summary>
        internal HashSet<(SceneKey Key, string Id, Type Contract)>? Reads;

        /// <summary>公開前の登録を受け付けているか。</summary>
        internal bool Staging = true;

        /// <summary>起動が終了し、この起動で公開したハンドルが失効したか。</summary>
        internal volatile bool Ended;

        /// <summary>起動中または稼働中に依存を失ったときの原因。</summary>
        private volatile SceneOperationException? _loss;

        /// <summary>一つの物理ロード世代に属する新しい Run を識別する。</summary>
        internal SceneActivation(SceneRuntime runtime, SceneInstanceId instance, long id)
        {
            Runtime = runtime;
            InstanceId = instance;
            ActivationId = id;
        }

        /// <summary>起動対象の物理インスタンスとロード世代。</summary>
        public SceneInstanceId InstanceId { get; }

        /// <summary>同一世代内で停止を挟んだ再起動を区別する番号。</summary>
        public long ActivationId { get; }

        /// <summary>自身または必須依存を失効させた最初の障害。停止通知より前に設定される。</summary>
        /// <remarks>影響を受けた起動は同じ発生源を共有する。利用者からの経路は SceneLease.Loss で確認できる。</remarks>
        public SceneOperationException? Loss
        {
            get => _loss;
            internal set => _loss = value;
        }

        /// <summary>起動が成功したときに公開するオブジェクトを登録する。</summary>
        /// <typeparam name="T">呼び出し側が使用する契約型。</typeparam>
        /// <param name="id">この起動内で一意な公開 ID。</param>
        /// <param name="value">公開するインスタンス。</param>
        /// <param name="required">true の場合、この公開物を失うとシーンとその依存元が失効する。</param>
        /// <param name="isAlive">Unity オブジェクトの破棄など、参照の有無だけでは判断できない生存条件。</param>
        /// <exception cref="InvalidOperationException">登録期間を過ぎているか、ID が重複する場合。</exception>
        public void Publish<T>(string id, T value, bool required = false, Func<T, bool>? isAlive = null)
            where T : class
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("Missing export ID.", nameof(id));
            if (value == null) throw new ArgumentNullException(nameof(value));
            Runtime.Stage(this, new SceneExport<T>(this, id, value, required, isAlive));
        }

        /// <summary>ホスト側で破棄を検出した公開物を取り下げる。</summary>
        /// <param name="id">登録時の公開 ID。</param>
        /// <returns>この起動から取り下げた場合は true。</returns>
        public Task<bool> WithdrawAsync(string id) => Runtime.WithdrawAsync(this, id);

        /// <summary>直接の必須依存から指定した契約の公開物を参照する。</summary>
        /// <typeparam name="T">公開時の契約型。</typeparam>
        /// <param name="reference">依存先のキーと公開 ID。</param>
        /// <returns>今回の起動が有効な間に検査できるハンドル。</returns>
        public SceneHandle<T> Require<T>(SceneRef<T> reference) where T : class =>
            Require<T>(reference.Key, reference.ExportId);

        /// <summary>直接の必須依存をシーンキーと公開 ID で参照する。</summary>
        /// <typeparam name="T">公開時の契約型。</typeparam>
        /// <param name="key">カタログに登録した直接の依存先。</param>
        /// <param name="id">依存先の公開 ID。</param>
        /// <returns>今回の起動中に依存先の公開物を参照できるハンドル。</returns>
        /// <exception cref="InvalidOperationException">起動が失効しているか、直接の必須依存ではない場合。</exception>
        /// <exception cref="KeyNotFoundException">一致する公開物がない場合。</exception>
        public SceneHandle<T> Require<T>(SceneKey key, string id) where T : class =>
            Runtime.Dependency<T>(this, key, id);
    }
}
