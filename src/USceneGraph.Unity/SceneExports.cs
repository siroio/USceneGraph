using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace USceneGraph.Unity
{
    /// <summary>自シーンの GameObject または Component を、インターフェースを含む指定の契約型で公開する。</summary>
    public sealed class SceneExports
    {
        /// <summary>公開物を登録し、消失時に取り下げる起動。</summary>
        private readonly SceneActivation _activation;

        /// <summary>対象が所属すべき Unity シーン。</summary>
        private readonly Scene _scene;

        /// <summary>毎フレームの生存確認を明示的な公開対象だけに限定する一覧。</summary>
        private readonly List<(string Id, Object Target)> _targets = new();

        /// <summary>公開先の起動と所属判定用のシーンを記録する。</summary>
        internal SceneExports(SceneActivation activation, Scene scene)
        {
            _activation = activation;
            _scene = scene;
        }

        /// <summary>今回の Run で利用できるオブジェクトを登録する。</summary>
        /// <typeparam name="T">利用者が解決に使う契約型。</typeparam>
        /// <param name="id">シーン内で一意の公開 ID。</param>
        /// <param name="target">このシーンに属する生存中のオブジェクト。</param>
        /// <param name="required">公開対象の消失をシーンの異常として扱うか。</param>
        /// <exception cref="ArgumentException">対象が破棄済み、別シーン所属、または Unity のオブジェクトでない場合。</exception>
        public void Publish<T>(string id, T target, bool required = false) where T : class
        {
            UnitySceneLoader.CheckThread();
            if (!(target is Object obj) || !BelongsToScene(obj))
                throw new ArgumentException("Expected a live GameObject or Component in " + _scene.path, nameof(target));

            _activation.Publish(id, target, required, value => value is Object current && BelongsToScene(current));
            _targets.Add((id, obj));
        }

        /// <summary>契約がインターフェースの場合も、背後の Unity オブジェクトの生存と所属を確認する。</summary>
        private bool BelongsToScene(Object target) => target && target switch
        {
            GameObject go => go.scene == _scene,
            Component component => component.gameObject.scene == _scene,
            _ => false
        };

        /// <summary>破棄または別シーンへの移動を検出した公開物だけを取り下げる。</summary>
        internal void CheckTargets()
        {
            for (int i = _targets.Count - 1; i >= 0; i--)
            {
                var item = _targets[i];
                if (BelongsToScene(item.Target)) continue;
                _targets.RemoveAt(i);
                _ = _activation.WithdrawAsync(item.Id);
            }
        }
    }
}
