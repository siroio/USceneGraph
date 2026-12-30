using UnityEngine;
using USceneGraph.Unity;

namespace SharedHarbor
{
    /// <summary>呼び出し側が音声シーン内の AudioSource を直接保持せずに使える操作。</summary>
    public interface IHarborBell
    {
        /// <summary>港の鐘を一度鳴らす。</summary>
        void Ring();
    }

    /// <summary>Audio シーンで港の鐘を公開するサービス。</summary>
    public sealed class HarborBell : SceneController, IHarborBell
    {
        /// <summary>鐘のクリップを設定したシーン内の音源。</summary>
        [SerializeField] private AudioSource source;

        /// <summary>音声シーンの稼働中だけ使用可能な HarborBell を登録する。</summary>
        /// <param name="exports">今回の起動に紐づく公開先。</param>
        public override void RegisterExports(SceneExports exports) =>
            exports.Publish<IHarborBell>("HarborBell", this, required: true);

        /// <summary>設定されたクリップを一度再生する。</summary>
        public void Ring() => source.PlayOneShot(source.clip);
    }
}
