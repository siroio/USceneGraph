using System;
using System.Linq;
using System.Collections.Generic;

namespace USceneGraph
{
    /// <summary>カタログでシーンを一意に識別するキー。文字列の大文字と小文字を区別する。</summary>
    public readonly struct SceneKey : IEquatable<SceneKey>, IComparable<SceneKey>
    {
        /// <summary>キーを構成する元の文字列。</summary>
        public string Value { get; }

        /// <summary>空白以外の文字を含むシーン名からキーを作る。</summary>
        /// <param name="value">カタログ内で一意となる値。</param>
        /// <exception cref="ArgumentException">値が null、空文字列、または空白のみの場合。</exception>
        public SceneKey(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("A scene needs an ID.", nameof(value));
            Value = value;
        }

        /// <summary>文字列にコンストラクターと同じ検証を適用し、シーンキーに変換する。</summary>
        /// <param name="value">空白以外の文字を含むシーン名。</param>
        /// <returns>渡された文字列をそのまま識別子とするキー。</returns>
        /// <exception cref="ArgumentException">値が null、空文字列、または空白のみの場合。</exception>
        public static implicit operator SceneKey(string value) => new SceneKey(value);

        /// <summary>二つのキーの文字列が完全に一致するか調べる。</summary>
        /// <param name="a">比較する左辺の値。</param>
        /// <param name="b">比較する右辺の値。</param>
        /// <returns>大文字と小文字を区別して等しい場合に true。</returns>
        public static bool operator ==(SceneKey a, SceneKey b) => a.Equals(b);

        /// <summary>二つのキーの文字列が異なるか調べる。</summary>
        /// <param name="a">比較する左辺の値。</param>
        /// <param name="b">比較する右辺の値。</param>
        /// <returns>大文字と小文字を区別して異なる場合に true。</returns>
        public static bool operator !=(SceneKey a, SceneKey b) => !a.Equals(b);

        /// <summary>キーの値を大文字と小文字を区別して比較する。</summary>
        /// <param name="other">比較するキー。</param>
        /// <returns>同じ文字列なら true。</returns>
        public bool Equals(SceneKey other) => Value == other.Value;

        /// <summary>比較対象が同じ値のシーンキーか調べる。</summary>
        /// <param name="obj">比較するオブジェクト。</param>
        /// <returns>同じ値のシーンキーなら true。</returns>
        public override bool Equals(object? obj) => obj is SceneKey key && Equals(key);

        /// <summary>キーの文字列からハッシュ値を求める。</summary>
        /// <returns>同じキーで一致するハッシュ値。未初期化なら 0。</returns>
        public override int GetHashCode() => Value?.GetHashCode() ?? 0;

        /// <summary>カルチャに依存しない文字列の序数で並び順を調べる。</summary>
        /// <param name="other">並び順を比較するキー。</param>
        /// <returns>このキーが前なら負、同じなら 0、後なら正の値。</returns>
        public int CompareTo(SceneKey other) => StringComparer.Ordinal.Compare(Value, other.Value);

        /// <summary>ログに表示するキーを返す。未初期化なら無効な値であることを示す。</summary>
        /// <returns>元のキー、または未初期化であることを表す文字列。</returns>
        public override string ToString() => Value ?? "<invalid>";
    }

    /// <summary>一つの物理シーンに対応するアセット、必須依存、任意の先読み先を定義する。</summary>
    public sealed class SceneDefinition
    {
        /// <summary>呼び出し側が取得に使う論理キー。</summary>
        public SceneKey Key { get; }

        /// <summary>アセットの同一性を判定し、診断画面に表示する識別子。Unity ではシーンのパス。</summary>
        public string AssetId { get; }

        /// <summary>アセット配信元に渡す任意のキー。設定時も同一性の判定には AssetId を使う。</summary>
        public string? LocationKey { get; }

        /// <summary>このシーンと一緒に確保する直接の必須依存。</summary>
        public IReadOnlyList<SceneKey> Requires { get; }

        /// <summary>自動先読みの候補となるシーン。必須依存の順序や起動の成否には影響しない。</summary>
        public IReadOnlyList<SceneKey> PreloadTargets { get; } = Array.Empty<SceneKey>();

        /// <summary>メモリ使用量の見積もり。0 は未計測を意味する。</summary>
        public int EstimatedMiB { get; }

        /// <summary>先読み元からの距離が等しい候補の優先度。大きいものから選択する。</summary>
        public int PreloadPriority { get; }

        /// <summary>元の定義を変更せず、見積もりと先読み先を設定した複製を返す。</summary>
        /// <param name="estimatedMiB">メモリ見積もり。0 は未計測。</param>
        /// <param name="priority">距離が等しい場合の優先度。</param>
        /// <param name="targets">自動先読みの候補。</param>
        /// <returns>元の読み込み元と必須依存を保った新しい定義。</returns>
        public SceneDefinition WithPreload(int estimatedMiB, int priority = 0, params SceneKey[] targets) =>
            new SceneDefinition(this, estimatedMiB, priority, targets);

        /// <summary>元のロード設定と依存を保ち、先読み条件を変更した定義を作る。</summary>
        private SceneDefinition(SceneDefinition item, int estimatedMiB, int priority, SceneKey[] targets)
        {
            if (estimatedMiB < 0) throw new ArgumentOutOfRangeException(nameof(estimatedMiB));
            if (targets == null) throw new ArgumentNullException(nameof(targets));
            if (Array.IndexOf(targets, default(SceneKey)) >= 0)
                throw new ArgumentException("Invalid preload target.", nameof(targets));
            Key = item.Key;
            AssetId = item.AssetId;
            LocationKey = item.LocationKey;
            Requires = item.Requires;
            EstimatedMiB = estimatedMiB;
            PreloadPriority = priority;
            var copy = (SceneKey[])targets.Clone();
            Array.Sort(copy);
            PreloadTargets = Array.AsReadOnly(copy);
        }

        /// <summary>キーの文字列をアセット ID にも使用する定義を作る。</summary>
        /// <param name="key">対象シーンのキー。</param>
        /// <param name="requires">先に確保する直接の必須依存。</param>
        public SceneDefinition(SceneKey key, params SceneKey[] requires) : this(key, key.Value, requires) { }

        /// <summary>論理キーとアセット ID を分けて定義する。</summary>
        /// <param name="key">対象シーンのキー。</param>
        /// <param name="assetId">アセットの一意なパスまたは識別子。</param>
        /// <param name="requires">直接の必須依存。</param>
        /// <returns>フレームワークのキーとローダーが使うアセット ID を対応付けた定義。</returns>
        public static SceneDefinition ForAsset(SceneKey key, string assetId, params SceneKey[] requires) =>
            new SceneDefinition(key, assetId, requires);

        /// <summary>論理キー、アセット ID、配信元の検索キーを指定して定義する。</summary>
        /// <param name="key">対象シーンのキー。</param>
        /// <param name="assetId">重複検査と診断に使用する識別子。</param>
        /// <param name="locationKey">配信元が解決する検索キー。</param>
        /// <param name="requires">直接の必須依存。</param>
        /// <returns>配信先を識別する検索キーを含む定義。</returns>
        public static SceneDefinition ForLocation(SceneKey key, string assetId, string locationKey, params SceneKey[] requires)
        {
            if (string.IsNullOrWhiteSpace(locationKey)) throw new ArgumentException("Invalid location.", nameof(locationKey));
            return new SceneDefinition(key, assetId, requires, locationKey);
        }

        /// <summary>サービスから得た必須依存を反映し、先読み条件を維持した定義を作る。</summary>
        internal SceneDefinition WithRequires(SceneKey[] requires) =>
            new SceneDefinition(Key, AssetId, requires, LocationKey)
                .WithPreload(EstimatedMiB, PreloadPriority, PreloadTargets.ToArray());

        /// <summary>物理ロードの識別情報と依存先を確定する。</summary>
        private SceneDefinition(SceneKey key, string assetId, SceneKey[] requires, string? locationKey = null)
        {
            if (key == default) throw new ArgumentException("Invalid scene key.", nameof(key));
            if (string.IsNullOrWhiteSpace(assetId)) throw new ArgumentException("Invalid asset ID.", nameof(assetId));
            if (requires == null) throw new ArgumentNullException(nameof(requires));
            if (Array.IndexOf(requires, default(SceneKey)) >= 0)
                throw new ArgumentException("Invalid dependency key.", nameof(requires));
            Key = key;
            AssetId = assetId;
            LocationKey = locationKey;
            var copy = (SceneKey[])requires.Clone();
            Array.Sort(copy);
            Requires = Array.AsReadOnly(copy);
        }
    }
}
