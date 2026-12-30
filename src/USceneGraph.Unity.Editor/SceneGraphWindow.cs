using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace USceneGraph.Unity.Editor
{
    /// <summary>シーン間の依存や参照を編集し、再生中は実体を保持する所有者と経路を追うウィンドウ。</summary>
    public sealed class SceneGraphWindow : EditorWindow
    {
        /// <summary>編集用のシーングラフに表示するカタログアセット。</summary>
        [SerializeField] private SceneCatalogAsset catalog;

        /// <summary>ウィンドウごとに維持する作業セットの選択と未保存の候補。</summary>
        [SerializeField] private WorksetDraft workset = new();

        /// <summary>次回の再生開始時だけ実行するテスト対象のシーンキー。</summary>
        [SerializeField] private string testOnPlay;

        /// <summary>再生終了や再構築の後にカタログの編集モードを復元するか。</summary>
        [SerializeField] private bool editRequested;

        /// <summary>編集時の選択へ戻るために保持するノード ID。</summary>
        [SerializeField] private string editSelection;

        /// <summary>予約されたテストを開始できる再生モードに入ったか。</summary>
        private bool _enteredPlay;

        /// <summary>検査済みのシーンパスと宣言の対応。グラフの定義を変更しても再利用できる。</summary>
        private readonly Dictionary<string, IndexedScene> _index = new(StringComparer.Ordinal);

        /// <summary>今回の検査でまだ読み取っていないシーンのパス。</summary>
        private readonly Queue<string> _paths = new();

        /// <summary>シーンの保存状態と既存の索引を確認して検査を行う読み取り元。</summary>
        private readonly SceneIndex _reader = new();

        /// <summary>再生時の診断結果を読み取るモニター。</summary>
        private LiveGraph _live;

        /// <summary>再生中にユーザーが選んだランタイムの ID。</summary>
        private Guid _preferred;

        /// <summary>グラフ、一覧、詳細、作業セットを表示するウィンドウのルート。</summary>
        private GraphPanel _panel;

        /// <summary>ウィンドウが現在再生用の表示に切り替わっているか。</summary>
        private bool _play;

        /// <summary>キャッシュがあっても次の取得で強制的に検査し直すか。</summary>
        private bool _force;

        /// <summary>次の更新で表示データの再構築が必要か。</summary>
        private bool _dirty;

        /// <summary>索引作成のために開いたシーンの通知で再検査が始まるのを防ぐ状態。</summary>
        private bool _reading;

        /// <summary>カタログやモードの変更後に選択と配置の初期化が必要か。</summary>
        private bool _reset;

        /// <summary>次に表示内容を更新する Editor 起動後の時刻。</summary>
        private double _next;

        /// <summary>前回索引の更新を開始したときのカタログの変更回数。</summary>
        private int _catalogRevision;

        /// <summary>検査の進捗を表示するための開始時のシーン数。</summary>
        private int _total;

        /// <summary>選択中のシーンカタログを使ってシーングラフを開く。</summary>
        [MenuItem("Window/USceneGraph/Scene Graph")]
        public static void Open() => ShowCatalog(Selection.activeObject as SceneCatalogAsset);

        /// <summary>シーンカタログまたは作業セットのアセットを開く操作を受け取り、対応するグラフを表示する。</summary>
        [UnityEditor.Callbacks.OnOpenAsset]
        private static bool OpenCatalog(EntityId id, int line)
        {
            var item = EditorUtility.EntityIdToObject(id);
            if (item is SceneWorkset set && set.catalog && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                ShowCatalog(set.catalog).UseWorkset(set);
                return true;
            }
            if (item is not SceneCatalogAsset asset) return false;
            ShowCatalog(asset);
            return true;
        }

        /// <summary>既存のウィンドウを再利用し、指定されたシーンカタログのグラフを表示する。</summary>
        internal static SceneGraphWindow ShowCatalog(SceneCatalogAsset asset)
        {
            bool first = !HasOpenInstances<SceneGraphWindow>();
            var window = GetWindow<SceneGraphWindow>("Scene Graph");
            if (first && !window.docked)
            {
                var main = EditorGUIUtility.GetMainWindowPosition();
                var size = Vector2.Max(window.minSize, Vector2.Min(main.size * .9f, new Vector2(1460, 850)));
                window.position = new Rect(main.center - size / 2, size);
            }
            if (asset) window.UseCatalog(asset);
            if (first || asset)
            {
                window.editRequested = true;
                if (!EditorApplication.isPlayingOrWillChangePlaymode) window._panel?.Edit(true);
            }
            window.Show();
            return window;
        }

        /// <summary>別の診断画面から指定したカタログとシーンキーを選択する。</summary>
        internal static void Reveal(SceneCatalogAsset asset, string key)
        {
            var window = ShowCatalog(asset);
            window.editSelection = "scene/" + key;
            window._panel?.Select(window.editSelection);
            window._reset = true;
            window.Invalidate();
        }

        /// <summary>ワールドの選択範囲をこのウィンドウの一時的な作業セットへ追加し、保存済みアセットを直接変更しない。</summary>
        internal static void ShowAreas(SceneCatalogAsset source, SceneAsset[] scenes)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || scenes.Length == 0) return;
            var window = ShowCatalog(source);
            window.workset.UseCatalog(source);
            window.workset.Load(null);
            window.workset.Set(window.workset.Scenes.Concat(scenes), scenes[0]);
            window.workset.visible = true;
            window._panel?.ShowWorkset();
            window._panel?.RefreshWorkset();
        }

        /// <summary>指定された作業セットに対応するカタログを選び、内容をタブで表示する。</summary>
        internal void UseWorkset(SceneWorkset set)
        {
            UseCatalog(set.catalog);
            workset.UseCatalog(set.catalog);
            workset.Load(set);
            workset.visible = true;
            _panel?.ShowWorkset(set);
        }

        /// <summary>カタログを切り替え、旧カタログの選択を外して再検査を予約する。</summary>
        internal void UseCatalog(SceneCatalogAsset asset)
        {
            if (asset == catalog) return;
            catalog = asset;
            editSelection = null;
            editRequested = asset;
            if (!_play)
            {
                _panel?.Mode(false, asset);
                _panel?.Display(null, true);
            }
            _reset = true;
            Invalidate();
        }

        /// <summary>次回の再生開始時に一度だけ使うテスト対象を登録する。</summary>
        internal void QueueTest(string key)
        {
            if (!catalog || !catalog.Build().Contains(key))
                throw new InvalidOperationException("カタログにないシーンです。");
            if (catalog.testStartScene && catalog.scenes.Any(entry =>
                entry.assetPath == AssetDatabase.GetAssetPath(catalog.testStartScene)))
                throw new InvalidOperationException("テスト起点は管理対象外の Bootstrap を選んでください。");
            TestStartScene.Apply(catalog.testStartScene);
            testOnPlay = key;
        }

        /// <summary>テスト起点と現在のシーン構成を確認し、選択したシーンの再生を要求する。</summary>
        private void StartTest(string key)
        {
            if (!catalog || EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            try { QueueTest(key); }
            catch (Exception error)
            {
                ShowNotification(new GUIContent(error.Message));
                return;
            }
            EditorApplication.EnterPlaymode();
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                if (this) testOnPlay = null;
                TestStartScene.RestoreIfCancelled();
            };
        }

        /// <summary>シーン変更、再生モード、Undo、定期更新の通知を登録する。</summary>
        private void OnEnable()
        {
            titleContent = new GUIContent("Scene Graph");
            minSize = new Vector2(840, 440);
            if (!EditorApplication.isPlayingOrWillChangePlaymode) testOnPlay = null;
            EditorApplication.update += Sample;
            EditorApplication.playModeStateChanged += ChangeMode;
            EditorApplication.projectChanged += Invalidate;
            EditorBuildSettings.sceneListChanged += Invalidate;
            EditorSceneManager.sceneOpened += Opened;
            EditorSceneManager.activeSceneChangedInEditMode += ActiveChanged;
            EditorSceneManager.sceneClosed += Changed;
            EditorSceneManager.sceneSaved += Changed;
            Undo.postprocessModifications += Edited;
            EditorSceneManager.sceneDirtied += Changed;
            Undo.undoRedoPerformed += Invalidate;
        }

        /// <summary>再生や画面の再構築に備え、編集用グラフの選択とモードを記録する。</summary>
        private void RememberEditSelection()
        {
            if (_play || _panel?.Document == null) return;
            editRequested = _panel.Editing;
            editSelection = _panel.SelectionId;
        }

        /// <summary>変更通知を解除し、このウィンドウが開始したテストを終了する。</summary>
        private void OnDisable()
        {
            RememberEditSelection();
            EditorApplication.update -= Sample;
            EditorApplication.playModeStateChanged -= ChangeMode;
            EditorApplication.projectChanged -= Invalidate;
            EditorBuildSettings.sceneListChanged -= Invalidate;
            EditorSceneManager.sceneOpened -= Opened;
            EditorSceneManager.activeSceneChangedInEditMode -= ActiveChanged;
            EditorSceneManager.sceneClosed -= Changed;
            EditorSceneManager.sceneSaved -= Changed;
            Undo.postprocessModifications -= Edited;
            EditorSceneManager.sceneDirtied -= Changed;
            Undo.undoRedoPerformed -= Invalidate;
            _live = null;
            _panel?.EndTest();
            _panel = null;
        }

        /// <summary>Unity のウィンドウ生成時にグラフ、検索、詳細ペイン、作業セットを初期化する。</summary>
        public void CreateGUI()
        {
            _panel?.EndTest();
            rootVisualElement.Clear();
            _panel = new GraphPanel(UseCatalog, id =>
            {
                _preferred = id;
                _next = 0;
            }, Refresh, workset);
            _panel.StartTest = StartTest;
            rootVisualElement.Add(_panel);
            Begin(EditorApplication.isPlaying);
        }

        /// <summary>Unity の再生開始または終了が確定した時点で表示を切り替える。</summary>
        private void ChangeMode(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode) RememberEditSelection();
            if (state == PlayModeStateChange.ExitingPlayMode) _panel?.EndTest();
            if (state != PlayModeStateChange.EnteredPlayMode && state != PlayModeStateChange.EnteredEditMode) return;
            _enteredPlay = state == PlayModeStateChange.EnteredPlayMode;
            if (!_enteredPlay) testOnPlay = null;
            Begin(_enteredPlay);
        }

        /// <summary>前のモードの取得結果と検査待ち一覧を空にして次の表示を準備する。</summary>
        private void Begin(bool play)
        {
            _play = play;
            _live = play ? new LiveGraph() : null;
            _preferred = default;
            _paths.Clear();
            _index.Clear();
            _dirty = _reset = true;
            _force = false;
            _next = 0;
            _panel?.Mode(play, catalog);
            _panel?.Progress("");
            _panel?.Display(null, true);
        }

        /// <summary>シーンを開いた通知を編集用索引の変更判定に渡す。</summary>
        private void Opened(Scene scene, OpenSceneMode mode) => Changed(scene);

        /// <summary>ユーザーが編集先を切り替えたときに作業セットのプレビューを更新する。</summary>
        private void ActiveChanged(Scene previous, Scene next)
        {
            if (!_reading && !_play) _panel?.RefreshWorkset();
        }

        /// <summary>プレビューや索引作成中の通知を除き、対象シーンの変更に再検査を予約する。</summary>
        private void Changed(Scene scene)
        {
            if (!_reading && (!scene.IsValid() || !EditorSceneManager.IsPreviewScene(scene))) Invalidate();
        }

        /// <summary>Undo に記録された変更を調べて、索引の更新が必要な編集を検出する。</summary>
        private UndoPropertyModification[] Edited(UndoPropertyModification[] changes)
        {
            if (_play || _reading) return changes;
            foreach (var change in changes)
            {
                var target = change.currentValue?.target;
                if (target == catalog || (workset.File && target == workset.File))
                {
                    _catalogRevision = int.MinValue;
                    _next = 0;
                }
                else if (target is Component component && component && component.gameObject.scene.IsValid())
                {
                    Invalidate();
                    break;
                }
            }
            return changes;
        }

        /// <summary>編集モードで次回の更新時にグラフを作り直すよう予約する。</summary>
        private void Invalidate()
        {
            if (_play) return;
            _dirty = true;
            _next = 0;
        }

        /// <summary>キャッシュの再利用をやめ、最新の状態を取得し直す。</summary>
        private void Refresh()
        {
            _force = _dirty = true;
            _next = 0;
        }

        /// <summary>コンパイル中とモード移行中を避け、編集時のシーン検査と再生時の状態取得を振り分ける。</summary>
        private void Sample()
        {
            if (_panel == null || EditorApplication.isCompiling || EditorApplication.isUpdating ||
                EditorApplication.isPlayingOrWillChangePlaymode != EditorApplication.isPlaying) return;
            if (_play != EditorApplication.isPlaying) Begin(EditorApplication.isPlaying);
            double now = EditorApplication.timeSinceStartup;
            if (_paths.Count == 0 && now < _next) return;
            _next = now + .2;

            if (_play)
            {
                SampleRuntime(now);
                return;
            }

            if (_dirty || _catalogRevision != (catalog ? EditorUtility.GetDirtyCount(catalog) : -1))
                PrepareIndex();
            if (_paths.Count > 0) ReadNextScene();
        }

        /// <summary>予約したテストの開始後、表示を固定していなければランタイムと各タブの状態を取得する。</summary>
        private void SampleRuntime(double now)
        {
            if (_enteredPlay && !string.IsNullOrWhiteSpace(testOnPlay))
            {
                string key = testOnPlay;
                testOnPlay = null;
                _panel.BeginTest(catalog, key);
            }
            if (_panel.Frozen) return;
            bool changed = _live.Poll(_preferred, _force);
            if (changed || _dirty)
            {
                var doc = _live.Document;
                var id = doc?.Sample.RuntimeId ?? default;
                _panel.Hosts(_live.RuntimeIds, id);
                _panel.Display(doc, _reset || id != _panel.Document?.Sample.RuntimeId);
                _preferred = id;
                _dirty = _force = _reset = false;
            }
            _panel.ShowActivities(_live.Navigation, _live.World);
            _panel.Tick(now - _live.CapturedAt);
        }

        /// <summary>検査の対象を選ぶ。位置、接続、見積もりだけが変わった場合は既存のシーン検査結果を再利用する。</summary>
        private void PrepareIndex()
        {
            bool rescan = _dirty || _force || _reset;
            _dirty = false;
            if (!catalog)
            {
                catalog = AssetDatabase.FindAssets("t:SceneCatalogAsset")
                    .Select(AssetDatabase.GUIDToAssetPath).OrderBy(s => s, StringComparer.Ordinal)
                    .Select(AssetDatabase.LoadAssetAtPath<SceneCatalogAsset>).FirstOrDefault();
                _reset = true;
            }
            _catalogRevision = catalog ? EditorUtility.GetDirtyCount(catalog) : -1;
            _panel.Mode(false, catalog);
            if (_reset && catalog && editRequested && !_panel.Editing) _panel.Edit(true);
            _paths.Clear();
            if (rescan) _index.Clear();
            if (catalog && catalog.scenes != null)
            {
                var paths = catalog.scenes.Select(entry => entry?.assetPath)
                    .Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.Ordinal);
                foreach (var path in paths)
                {
                    if (!_index.ContainsKey(path)) _paths.Enqueue(path);
                }
            }

            _total = _paths.Count;
            if (_total == 0) FinishIndex();
        }

        /// <summary>一回の更新につき一つだけシーンを検査し、次の検査まで Editor の操作を受け付ける。</summary>
        private void ReadNextScene()
        {
            string next = _paths.Dequeue();
            _reading = true;
            try
            {
                _index[next] = _reader.Read(next, _force);
            }
            catch (Exception error)
            {
                _index[next] = new IndexedScene { Path = next, Errors = { "検査失敗  " + error.Message } };
            }
            finally
            {
                _reading = false;
            }
            _panel.Progress($"検査 {_total - _paths.Count}/{_total}");
            if (_paths.Count == 0) FinishIndex();
        }

        /// <summary>検査結果を編集用グラフに反映し、以前の選択を復元して進捗表示を閉じる。</summary>
        private void FinishIndex()
        {
            _panel.Display(catalog ? GraphDocument.Authoring(catalog, _index) : null, _reset, editSelection);
            _panel.Progress("");
            _force = _reset = false;
        }
    }
}
