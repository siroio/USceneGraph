using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>Editor のシーン構成を切り替え、直前の構成を SessionState に保持する。実行時の保持やカタログには書き込まない。</summary>
    internal sealed class WorksetSession
    {
        /// <summary>再生やスクリプトの再読み込みをまたいで復元できるシーン構成の記録。</summary>
        [Serializable]
        private sealed class Snapshot
        {
            /// <summary>復元対象の一つのシーンとそのロード状態。</summary>
            [Serializable]
            public struct Entry
            {
                /// <summary>シーンの移動に追従して復元先を特定するアセット GUID。</summary>
                public string guid;

                /// <summary>GUID を取得できなかった場合に使う元のパス。</summary>
                public string path;

                /// <summary>このシーンが編集先だったか。</summary>
                public bool active;

                /// <summary>シーンを閉じずにアンロードした状態も復元するためのロード有無。</summary>
                public bool loaded;
            }

            /// <summary>Hierarchy と同じ順に保存したシーン構成。</summary>
            public Entry[] entries;
        }

        /// <summary>直前の構成を保存する SessionState のキー。</summary>
        private readonly string _storage;

        /// <summary>これから閉じる未保存シーンに対して保存または破棄の意図を確認する処理。</summary>
        private readonly Func<Scene[], bool> _confirm;

        /// <summary>構成に不足しているシーンを指定したモードで開く処理。</summary>
        private readonly Func<string, OpenSceneMode, Scene> _open;

        /// <summary>保存やシーンの通知から別の構成変更が再入するのを防ぐ状態。</summary>
        private static bool _switching;

        /// <summary>直前のシーン構成の記録があるか。</summary>
        internal bool CanRestore => !string.IsNullOrEmpty(SessionState.GetString(_storage, ""));

        /// <summary>復元情報の保存先と、保存確認およびシーンを開く処理を設定する。</summary>
        internal WorksetSession(string storage = "USceneGraph.PreviousSetup",
            Func<Scene[], bool> confirm = null, Func<string, OpenSceneMode, Scene> open = null)
        {
            _storage = storage;
            _confirm = confirm ?? EditorSceneManager.SaveModifiedScenesIfUserWantsTo;
            _open = open ?? EditorSceneManager.OpenScene;
        }

        /// <summary>現在のシーン構成を GUID とパスの両方を含む復元用の JSON に変換する。</summary>
        private static string Encode(SceneSetup[] setup) => JsonUtility.ToJson(new Snapshot
        {
            entries = setup.Select(s => new Snapshot.Entry { guid = AssetDatabase.AssetPathToGUID(s.path),
                path = s.path, active = s.isActive, loaded = s.isLoaded }).ToArray()
        });

        /// <summary>保存した並びを復元し、アセットの移動後は GUID から現在のパスを引き直す。</summary>
        internal SceneSetup[] Previous()
        {
            if (!CanRestore) return Array.Empty<SceneSetup>();
            var data = JsonUtility.FromJson<Snapshot>(SessionState.GetString(_storage, ""));
            return data.entries.Select(e => new SceneSetup
            {
                path = string.IsNullOrEmpty(e.guid) ? e.path : AssetDatabase.GUIDToAssetPath(e.guid),
                isLoaded = e.loaded, isActive = e.active
            }).ToArray();
        }

        /// <summary>現在の構成と直前の保存内容を取得して復元を試みる。</summary>
        internal bool Restore(out string message) =>
            Restore(EditorSceneManager.GetSceneManagerSetup(), Previous(), out message);

        /// <summary>ユーザーが確認した復元先が現在の保存内容と一致するときだけ切り替える。</summary>
        internal bool Restore(SceneSetup[] before, SceneSetup[] preview, out string message)
        {
            if (!Same(preview, Previous()))
            {
                message = "復帰先が変わりました。もう一度確認してください。";
                return false;
            }
            return Change(before, preview, true, out message);
        }

        /// <summary>カタログと計画の有効性を確かめ、追加または置き換えを実行する。</summary>
        internal bool Apply(WorksetPlan plan, bool additive, out string message)
        {
            if (plan.Errors.Count > 0)
            {
                message = plan.Errors[0];
                return false;
            }
            return Change(plan.Before, plan.Target(additive), false, out message, plan);
        }

        /// <summary>シーンの順番、パス、ロード状態、編集先を含めて構成を比較する。</summary>
        internal static bool Same(SceneSetup[] left, SceneSetup[] right) => left.Length == right.Length &&
            left.Select(s => (s.path, s.isLoaded, s.isActive))
                .SequenceEqual(right.Select(s => (s.path, s.isLoaded, s.isActive)));

        /// <summary>再生中や未保存の新規シーンなど、現在構成を変更できない理由を返す。</summary>
        internal static string Blocker()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                PrefabStageUtility.GetCurrentPrefabStage() != null)
                return "通常のシーン編集時に操作してください。";
            for (int i = 0; i < SceneManager.sceneCount; i++)
                if (string.IsNullOrEmpty(SceneManager.GetSceneAt(i).path))
                    return "新規シーンを保存してから操作してください。";
            return null;
        }

        /// <summary>編集先の有無、重複、パス、アセットの存在をシーン変更前に確認する。</summary>
        private static void Validate(SceneSetup[] setup)
        {
            if (setup.Count(s => s.isActive) != 1 || !setup.Any(s => s.isActive && s.isLoaded))
                throw new InvalidOperationException("保存されたシーンを開き、編集先を指定してください。");
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var state in setup)
                if (string.IsNullOrEmpty(state.path) || !paths.Add(state.path) ||
                    !AssetDatabase.LoadAssetAtPath<SceneAsset>(state.path))
                    throw new InvalidOperationException("保存先、重複、または削除されたシーンを確認してください。  " + state.path);
        }

        /// <summary>構成から外すシーンとロード済みからアンロードへ変わるシーンを列挙する。</summary>
        internal static SceneSetup[] Closing(SceneSetup[] source, SceneSetup[] target)
        {
            var keep = new HashSet<string>(target.Select(s => s.path), StringComparer.Ordinal);
            var loaded = new HashSet<string>(target.Where(s => s.isLoaded).Select(s => s.path), StringComparer.Ordinal);
            return source.Where(s => !keep.Contains(s.path) || (s.isLoaded && !loaded.Contains(s.path))).ToArray();
        }

        /// <summary>保存確認後に構成を再検査し、破棄への同意を確認したシーンに限定して変更を適用する。失敗時は直前の構成へ戻す。</summary>
        private bool Change(SceneSetup[] before, SceneSetup[] target, bool restore, out string message,
            WorksetPlan plan = null)
        {
            if (_switching)
            {
                message = "作業セットを切り替え中です。";
                return false;
            }
            _switching = true;
            try
            {
                message = Blocker();
                if (message != null) return false;
                Validate(before);
                Validate(target);
                CheckSetup(before, plan);
                if (Same(before, target))
                {
                    if (restore) SessionState.EraseString(_storage);
                    message = "すでに同じシーン構成です。";
                    return true;
                }

                var dirty = Closing(before, target).Select(s => SceneManager.GetSceneByPath(s.path))
                    .Where(s => s.isLoaded && s.isDirty).ToArray();
                if (dirty.Length != 0 && !_confirm(dirty))
                {
                    message = "切り替えを中止しました。";
                    return false;
                }
                CheckSetup(before, plan);
                var snapshot = Encode(before);
                try
                {
                    var discarded = new HashSet<Scene>(dirty.Where(scene => scene.isDirty));
                    Reconcile(target, before, discarded);
                }
                catch (Exception failure)
                {
                    message = Rollback(before, target, snapshot, failure);
                    return false;
                }
                if (restore) SessionState.EraseString(_storage);
                else SessionState.SetString(_storage, snapshot);
                message = restore ? "前の構成に戻しました。" : "シーン構成を反映しました。";
                return true;
            }
            catch (Exception error)
            {
                message = error.Message;
                return false;
            }
            finally
            {
                _switching = false;
            }
        }

        /// <summary>確認ダイアログや保存処理の前後で、差分を計算したカタログとシーン構成をもう一度照合する。</summary>
        private static void CheckSetup(SceneSetup[] before, WorksetPlan plan)
        {
            if (plan != null && !plan.Current)
                throw new InvalidOperationException("カタログが変更されました。差分を再確認してください。");
            if (Blocker() != null || !Same(before, EditorSceneManager.GetSceneManagerSetup()))
                throw new InvalidOperationException("開いているシーンが変わりました。差分を再確認してください。");
        }

        /// <summary>変更前の構成に戻す。復元中に加わった編集は破棄せず、復元できない場合は再試行用の記録を残す。</summary>
        private string Rollback(SceneSetup[] before, SceneSetup[] target, string snapshot, Exception failure)
        {
            try
            {
                Reconcile(before, target, new HashSet<Scene>());
                return failure.Message + "\n元のシーン構成に戻しました。";
            }
            catch (Exception rollback)
            {
                SessionState.SetString(_storage, snapshot);
                return failure.Message + "\n復元できませんでした。 " + rollback.Message;
            }
        }

        /// <summary>不足するシーンを先に開き、共通のシーンは再読み込みしない。通知で生じた新しい編集を守るため、閉じる直前にも各シーンを確認する。</summary>
        private void Reconcile(SceneSetup[] target, SceneSetup[] source, HashSet<Scene> confirmed)
        {
            foreach (var next in target)
            {
                var scene = SceneManager.GetSceneByPath(next.path);
                if (scene.IsValid() && (scene.isLoaded || !next.isLoaded)) continue;
                scene = _open(next.path, next.isLoaded ? OpenSceneMode.Additive : OpenSceneMode.AdditiveWithoutLoading);
                if (!scene.IsValid() || scene.path != next.path || next.isLoaded != scene.isLoaded)
                    throw new InvalidOperationException("開けませんでした  " + next.path);
            }
            var active = SceneManager.GetSceneByPath(target.Single(s => s.isActive).path);
            if (SceneManager.GetActiveScene() != active && !SceneManager.SetActiveScene(active))
                throw new InvalidOperationException("編集先を設定できませんでした。");

            var keep = new HashSet<string>(target.Select(s => s.path), StringComparer.Ordinal);
            var known = new HashSet<string>(source.Select(s => s.path), StringComparer.Ordinal);
            Scene CheckClose(SceneSetup old)
            {
                var scene = SceneManager.GetSceneByPath(old.path);
                if (!known.Contains(old.path) || !scene.IsValid() ||
                    (scene.isDirty && !confirmed.Contains(scene)))
                    throw new InvalidOperationException("新しい変更を保護するため、閉じませんでした  " + old.path);
                return scene;
            }

            var closing = Closing(EditorSceneManager.GetSceneManagerSetup(), target);
            foreach (var old in closing) CheckClose(old);
            foreach (var old in closing)
            {
                if (!EditorSceneManager.CloseScene(CheckClose(old), !keep.Contains(old.path)))
                    throw new InvalidOperationException("閉じられませんでした  " + old.path);
            }

            var current = EditorSceneManager.GetSceneManagerSetup();
            if (!current.Select(s => s.path).SequenceEqual(target.Select(s => s.path)))
                for (int i = 1; i < target.Length; i++)
                    EditorSceneManager.MoveSceneAfter(SceneManager.GetSceneByPath(target[i].path),
                        SceneManager.GetSceneByPath(target[i - 1].path));
            if (!Same(target, EditorSceneManager.GetSceneManagerSetup()))
                throw new InvalidOperationException("シーンの構成または順序が一致しません。");
        }
    }
}
