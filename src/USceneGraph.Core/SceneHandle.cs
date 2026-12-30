using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace USceneGraph
{
    /// <summary>公開先をシーンキーと ID で指定する型付き参照。シーンの寿命には影響しない。</summary>
    /// <typeparam name="T">公開時に使われた契約型。</typeparam>
    public readonly struct SceneRef<T> where T : class
    {
        /// <summary>解決先を指定する。この時点ではロードも参照の解決も行わない。</summary>
        /// <param name="key">公開元シーンのキー。</param>
        /// <param name="exportId">シーン内で一意な公開 ID。</param>
        public SceneRef(SceneKey key, string exportId)
        {
            if (key == default) throw new ArgumentException("Missing scene key.", nameof(key));
            if (string.IsNullOrWhiteSpace(exportId)) throw new ArgumentException("Missing export ID.", nameof(exportId));
            Key = key;
            ExportId = exportId;
        }

        /// <summary>公開元シーンを示すキー。</summary>
        public SceneKey Key { get; }

        /// <summary>公開元の中でオブジェクトを区別する ID。</summary>
        public string ExportId { get; }
    }

    /// <summary>参照を利用できる期間を決める所有者。ハンドルは所有期間を延長しない。</summary>
    internal interface ISceneHandleOwner
    {
        /// <summary>この所有者が引き続き公開物を読めるか。</summary>
        bool IsValid { get; }
    }

    /// <summary>公開元と利用者の両方の寿命を検査できる参照。</summary>
    /// <typeparam name="T">公開されたオブジェクトの契約型。</typeparam>
    public readonly struct SceneHandle<T> where T : class
    {
        /// <summary>今回の起動で作られた公開物。再起動後の同名の値に切り替わることはない。</summary>
        private readonly SceneExport<T>? _source;

        /// <summary>値を読む前後に有効性を検査する利用者。</summary>
        private readonly ISceneHandleOwner? _owner;

        /// <summary>一つの公開物と読み取りの有効条件を組にする。</summary>
        internal SceneHandle(SceneExport<T> source, ISceneHandleOwner owner)
        {
            _source = source;
            _owner = owner;
        }

        /// <summary>所有者と公開物がどちらも有効な場合だけ参照を返す。</summary>
        /// <param name="value">成功時は利用可能なオブジェクト、失敗時は null。</param>
        /// <returns>現在の時点で参照を使える場合は true。</returns>
        /// <remarks>await をまたぐと有効性が変わるため、使用直前に改めて確認すること。</remarks>
        public bool TryGet([NotNullWhen(true)] out T? value)
        {
            value = null;
            if (_source == null || !_owner!.IsValid) return false;
            var current = _source.Read();
            if (current == null || !_owner.IsValid) return false;
            value = current;
            return true;
        }
    }

    /// <summary>契約型にかかわらず、公開物の生存確認と取り下げを扱うための基底型。</summary>
    internal abstract class SceneExport
    {
        /// <summary>登録先の起動、シーン内の公開 ID、消失時の扱いを決める。</summary>
        protected SceneExport(SceneActivation activation, string id, bool required)
        {
            Activation = activation;
            Id = id;
            Required = required;
        }

        /// <summary>この公開物を登録した起動。</summary>
        internal SceneActivation Activation { get; }

        /// <summary>このシーンで一意な公開 ID。</summary>
        internal string Id { get; }

        /// <summary>消失時に起動の失敗または依存先の喪失として扱うか。</summary>
        internal bool Required { get; }

        /// <summary>参照を解決するときに一致させる公開型。</summary>
        internal abstract Type Contract { get; }

        /// <summary>失効したハンドルが対象や生存判定関数を保持し続けないよう参照を外す。</summary>
        internal abstract void Clear();

        /// <summary>登録された値が現在も利用可能か判定する。</summary>
        internal abstract bool Alive();
    }

    /// <summary>一つの公開契約に対応する値と、ホスト固有の生存条件を保持する。</summary>
    internal sealed class SceneExport<T> : SceneExport where T : class
    {
        /// <summary>現在の公開値。失効時に参照を外す。</summary>
        private T? _value;

        /// <summary>Unity オブジェクトの破棄などを調べる任意の判定関数。</summary>
        private Func<T, bool>? _alive;

        /// <summary>起動の有効期間に限定して値と判定関数を受け取る。</summary>
        internal SceneExport(SceneActivation activation, string id, T value, bool required, Func<T, bool>? alive)
            : base(activation, id, required)
        {
            _value = value;
            _alive = alive;
        }

        /// <summary>公開時に指定した契約型。</summary>
        internal override Type Contract => typeof(T);

        /// <summary>公開値が残っており、指定された生存条件を満たすか確認する。</summary>
        internal override bool Alive()
        {
            var value = Volatile.Read(ref _value);
            var alive = Volatile.Read(ref _alive);
            if (value == null) return false;
            try { return alive == null || alive(value); }
            catch (Exception error)
            {
                Activation.Runtime.LivenessFailed(Activation.InstanceId, error);
                return false;
            }
        }

        /// <summary>有効な間だけ値を返し、無効な公開物への参照を解放する。</summary>
        internal T? Read()
        {
            if (Volatile.Read(ref _value) == null) return null;
            Activation.Runtime.CheckAccess();
            if (Alive()) return Volatile.Read(ref _value);
            Clear();
            _ = Activation.WithdrawAsync(Id);
            return null;
        }

        /// <summary>公開値と生存条件の両方を破棄する。</summary>
        internal override void Clear()
        {
            Volatile.Write(ref _value, null);
            Volatile.Write(ref _alive, null);
        }
    }
}
