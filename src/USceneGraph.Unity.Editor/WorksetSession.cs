using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    // Only the last successful change has a return point. Keep it across assembly
    // reloads and Play Mode, never in a shared catalog or a running SceneRuntime.
    internal sealed class WorksetSession
    {
        [Serializable]
        private sealed class Snapshot
        {
            [Serializable]
            public struct Entry
            {
                public string guid, path;
                public bool active, loaded;
            }
            public Entry[] entries;
        }

        private readonly string _storage;
        private readonly Func<Scene[], bool> _confirm;
        private readonly Func<string, OpenSceneMode, Scene> _open;
        private static bool _switching;
        internal bool CanRestore => !string.IsNullOrEmpty(SessionState.GetString(_storage, ""));

        internal WorksetSession(string storage = "USceneGraph.PreviousSetup",
            Func<Scene[], bool> confirm = null, Func<string, OpenSceneMode, Scene> open = null)
        {
            _storage = storage;
            _confirm = confirm ?? EditorSceneManager.SaveModifiedScenesIfUserWantsTo;
            _open = open ?? EditorSceneManager.OpenScene;
        }

        private static string Encode(SceneSetup[] setup) => JsonUtility.ToJson(new Snapshot
        {
            entries = setup.Select(s => new Snapshot.Entry { guid = AssetDatabase.AssetPathToGUID(s.path),
                path = s.path, active = s.isActive, loaded = s.isLoaded }).ToArray()
        });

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

        internal bool Restore(out string message) =>
            Restore(EditorSceneManager.GetSceneManagerSetup(), Previous(), out message);

        internal bool Restore(SceneSetup[] before, SceneSetup[] preview, out string message)
        {
            if (!Same(preview, Previous()))
            {
                message = "復帰先が変わりました。もう一度確認してください。";
                return false;
            }
            return Change(before, preview, true, out message);
        }

        internal bool Apply(WorksetPlan plan, bool additive, out string message)
        {
            if (plan.Errors.Count > 0)
            {
                message = plan.Errors[0];
                return false;
            }
            return Change(plan.Before, plan.Target(additive), false, out message, plan);
        }

        internal static bool Same(SceneSetup[] left, SceneSetup[] right) => left.Length == right.Length &&
            left.Select(s => (s.path, s.isLoaded, s.isActive))
                .SequenceEqual(right.Select(s => (s.path, s.isLoaded, s.isActive)));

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

        internal static SceneSetup[] Closing(SceneSetup[] source, SceneSetup[] target)
        {
            var keep = new HashSet<string>(target.Select(s => s.path), StringComparer.Ordinal);
            var loaded = new HashSet<string>(target.Where(s => s.isLoaded).Select(s => s.path), StringComparer.Ordinal);
            return source.Where(s => !keep.Contains(s.path) || (s.isLoaded && !loaded.Contains(s.path))).ToArray();
        }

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
                void CheckSetup()
                {
                    if (plan != null && !plan.Current)
                        throw new InvalidOperationException("カタログが変更されました。差分を再確認してください。");
                    if (Blocker() != null || !Same(before, EditorSceneManager.GetSceneManagerSetup()))
                        throw new InvalidOperationException("開いているシーンが変わりました。差分を再確認してください。");
                }
                CheckSetup();
                if (Same(before, target))
                {
                    if (restore) SessionState.EraseString(_storage);
                    message = "すでに同じシーン構成です。";
                    return true;
                }

                var dirty = Closing(before, target).Select(s => SceneManager.GetSceneByPath(s.path))
                    .Where(s => s.isLoaded && s.isDirty).ToArray();
                // Unity returns true both for Save and for Don't Save. This consent is
                // valid only for these scenes, not for other edits made by an open callback.
                if (dirty.Length != 0 && !_confirm(dirty))
                {
                    message = "切り替えを中止しました。";
                    return false;
                }
                CheckSetup();
                var snapshot = Encode(before);
                try
                {
                    // Saving does not authorize discarding edits made by subsequent scene callbacks.
                    var discarded = new HashSet<Scene>(dirty.Where(scene => scene.isDirty));
                    Reconcile(target, before, discarded);
                }
                catch (Exception failure)
                {
                    try
                    {
                        Reconcile(before, target, new HashSet<Scene>());
                        message = failure.Message + "\n元のシーン構成に戻しました。";
                    }
                    catch (Exception rollback)
                    {
                        SessionState.SetString(_storage, snapshot);
                        message = failure.Message + "\n復元できませんでした。 " + rollback.Message;
                    }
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
            finally { _switching = false; }
        }

        private void Reconcile(SceneSetup[] target, SceneSetup[] source, HashSet<Scene> confirmed)
        {
            // RestoreSceneManagerSetup reloads even shared dirty scenes in Unity 6000.3.
            // Open missing scenes first and retain existing handles, including on rollback.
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

            // Check the whole diff before closing anything. A close callback may dirty the
            // next scene, so check each remaining scene again immediately before closing.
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
