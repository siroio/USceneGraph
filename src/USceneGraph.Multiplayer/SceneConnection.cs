namespace USceneGraph.Multiplayer
{
    /// <summary>一回の参加を表す。再接続すると同じ接続番号でも別のインスタンスになる。</summary>
    /// <typeparam name="TPlayer">ゲーム内でプレイヤーを識別する ID。</typeparam>
    public sealed class SceneConnection<TPlayer> where TPlayer : notnull
    {
        /// <summary>準備完了の対象ラウンドを管理する対戦。</summary>
        private readonly SceneSession<TPlayer> _session;

        /// <summary>同じプレイヤーの他の接続と共有する状態。</summary>
        internal readonly SceneSession<TPlayer>.Player Owner;

        /// <summary>退出後は再接続先に影響を与えない。</summary>
        internal bool Left;

        /// <summary>最後に準備完了を受け付けた番号。未報告なら 0。</summary>
        internal ulong ReadyRound;

        /// <summary>ゲームの対応表で解決したプレイヤー ID。</summary>
        public TPlayer PlayerId { get; }

        /// <summary>同一プレイヤーの全接続で共有する所有範囲。終了は接続元に任せる。</summary>
        public SceneScope Scope => Owner.Scope;

        /// <summary>退室、切断、対戦終了を経ていない有効な接続か。</summary>
        public bool IsConnected => !Left && _session.IsOpen && Scope.IsOpen;

        /// <summary>この接続が現在のラウンドの準備を終えたか。</summary>
        public bool IsReady => IsConnected && ReadyRound != 0 && ReadyRound == _session.Round;

        /// <summary>参加時のプレイヤーと所有範囲を固定する。</summary>
        internal SceneConnection(SceneSession<TPlayer> session, TPlayer playerId, SceneSession<TPlayer>.Player owner)
        {
            _session = session;
            PlayerId = playerId;
            Owner = owner;
        }

        /// <summary>ロード完了後にサーバーが確認した準備報告を登録する。</summary>
        /// <param name="round">報告が送られた時点のラウンド番号。</param>
        /// <returns>現行の接続がこのラウンドで最初に報告した場合は true。重複、別ラウンド、退出後は false。</returns>
        public bool TryMarkReady(ulong round)
        {
            if (!IsConnected || round != _session.Round || round == ReadyRound) return false;
            ReadyRound = round;
            _session.MarkReady(Owner);
            return true;
        }
    }
}
