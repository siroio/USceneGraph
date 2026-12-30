using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using USceneGraph.Navigation;
using Object = UnityEngine.Object;
using Spec = USceneGraph.Unity.NavigationCatalogAsset.ScreenSpec;
using Link = USceneGraph.Unity.NavigationCatalogAsset.Link;

namespace USceneGraph.Unity.Editor
{
    /// <summary>ナビゲーショングラフの変更を複製上で検証してから、Unity の Undo に記録して反映する。</summary>
    public sealed class NavigationGraphAuthoring
    {
        /// <summary>検証に成功した編集を反映する元のカタログ。</summary>
        private readonly NavigationCatalogAsset _asset;

        /// <summary>グラフの編集対象を指定する。</summary>
        /// <param name="asset">変更するナビゲーションカタログ。</param>
        public NavigationGraphAuthoring(NavigationCatalogAsset asset) =>
            _asset = asset ? asset : throw new ArgumentNullException(nameof(asset));

        /// <summary>再生中や書き込み不可のアセットへの編集を開始前に拒否する。</summary>
        private void Check()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode ||
                (EditorUtility.IsPersistent(_asset) && !AssetDatabase.IsOpenForEdit(_asset)))
                throw new InvalidOperationException("読み取り専用のため変更できません。");
        }

        /// <summary>複製上で変更と経路の検証を済ませ、成功したときだけ元のアセットへ一件の Undo として反映する。</summary>
        internal void Change(string title, Action<NavigationCatalogAsset> edit)
        {
            Check();
            var copy = Object.Instantiate(_asset);
            try
            {
                edit(copy);
                copy.ValidateTopology(draft: true);
                Undo.RecordObject(_asset, "Navigation " + title);
                copy.name = _asset.name;
                EditorUtility.CopySerializedIfDifferent(copy, _asset);
                EditorUtility.SetDirty(_asset);
            }
            finally { Object.DestroyImmediate(copy); }
        }

        /// <summary>通常画面またはモーダルを追加する。</summary>
        /// <param name="id">新しい画面の一意の ID。</param>
        /// <param name="from">通常画面の出発点。省略するとルート画面になる。</param>
        /// <param name="modal">真偽値を回答するモーダルとして作成するか。</param>
        /// <param name="session">所属先のセッション ID。</param>
        public void Add(string id, string from = null, bool modal = false, string session = "")
        {
            Change("Add", data =>
            {
                var screen = new Spec { id = id, session = session, root = !modal && string.IsNullOrEmpty(from),
                    result = modal ? "System.Boolean" : "" };
                data.screens = data.screens.Append(screen).ToArray();
                if (!modal && !string.IsNullOrEmpty(from))
                    data.routes = data.routes.Append(new Link { from = from, to = id }).ToArray();
            });
        }

        /// <summary>通常画面の間に一方向の経路を追加する。ツリーの親が一意のときは既存の親を維持する。</summary>
        /// <param name="from">出発画面 ID。</param>
        /// <param name="to">到着画面 ID。</param>
        public void Connect(string from, string to) =>
            Change("Connect", data =>
            {
                if (data.router == RouterMode.Tree)
                {
                    var page = data.screens.FirstOrDefault(s => s.id == to);
                    var original = data.routes.Where(r => r.to == to).ToArray();
                    if (page != null && !page.root && string.IsNullOrEmpty(page.treeParent) && original.Length == 1)
                        page.treeParent = original[0].from;
                }
                data.routes = data.routes.Append(new Link { from = from, to = to }).ToArray();
            });

        /// <summary>履歴と移動の方式を変更してグラフを再検証する。</summary>
        /// <param name="mode">適用する方式。</param>
        public void SetRouter(RouterMode mode) => Change("Router", data => data.router = mode);

        /// <summary>新しいセッションを作り、選択した画面を所属させる。</summary>
        /// <param name="id">新しいセッション ID。</param>
        /// <param name="parent">親セッション ID。空欄は最上位。</param>
        /// <param name="members">同時に移す画面の ID 一覧。</param>
        public void AddSession(string id, string parent = "", IEnumerable<string> members = null)
        {
            Change("Create session", data =>
            {
                data.sessions = data.sessions.Append(new NavigationCatalogAsset.SessionSpec { id = id, parent = parent }).ToArray();
                if (members == null) return;
                var ids = new HashSet<string>(members);
                foreach (var screen in data.screens.Where(s => ids.Contains(s.id))) screen.session = id;
            });
        }

        /// <summary>セッションの親を変更し、循環がないかを検証する。</summary>
        /// <param name="id">移動するセッション。</param>
        /// <param name="parent">新しい親の ID。空欄で最上位へ移す。</param>
        public void SetSessionParent(string id, string parent) =>
            Change("Session parent", data => data.sessions.Single(s => s.id == id).parent = parent);

        /// <summary>セッションを取り除き、直下の画面と子セッションを元の親へ移す。</summary>
        /// <param name="id">取り除くセッション ID。</param>
        public void RemoveSession(string id)
        {
            Change("Remove session", data =>
            {
                var section = data.sessions.Single(s => s.id == id);
                foreach (var screen in data.screens.Where(s => s.session == id)) screen.session = section.parent;
                foreach (var child in data.sessions.Where(s => s.parent == id)) child.parent = section.parent;
                data.sessions = data.sessions.Where(s => s != section).ToArray();
            });
        }

        /// <summary>画面に紐付けるビューのスクリプトを検査して登録する。</summary>
        /// <param name="id">画面 ID。</param>
        /// <param name="script">割り当てるスクリプト。null で解除する。</param>
        public void SetView(string id, MonoScript script) =>
            EditScreen(id, screen =>
            {
                if (script) SceneBindingSource.ViewType(screen, script);
                screen.viewScript = script;
            });

        /// <summary>戻り先とツリーでの移動条件を変更する。</summary>
        /// <param name="id">設定する画面 ID。</param>
        /// <param name="backTarget">戻り先に含めるか。</param>
        /// <param name="parent">ツリーの親画面 ID。</param>
        /// <param name="shortcut">近道の許可範囲。</param>
        /// <param name="scope">Scoped で許可する部分木の起点。</param>
        public void SetRouting(string id, bool backTarget, string parent, Shortcut shortcut, string scope)
        {
            Change("Screen routing", data =>
            {
                var screen = data.screens.Single(s => s.id == id && !s.Modal);
                screen.skipBack = !backTarget;
                screen.treeParent = parent;
                screen.shortcut = shortcut;
                screen.shortcutScope = shortcut == Shortcut.Scoped ? scope : "";
            });
        }

        /// <summary>画面 ID で複製中の定義を特定し、指定された変更を検証する。</summary>
        internal void EditScreen(string id, Action<Spec> edit) =>
            Change("Screen", data => edit(data.screens.Single(s => s.id == id)));

        /// <summary>セッション ID で複製中の定義を特定し、指定された変更を検証する。</summary>
        internal void EditSession(string id, Action<NavigationCatalogAsset.SessionSpec> edit) =>
            Change("Session", data => edit(data.sessions.Single(s => s.id == id)));

        /// <summary>遷移元と遷移先の組で経路を特定し、指定された変更を検証する。</summary>
        internal void EditRoute(string from, string to, Action<Link> edit) =>
            Change("Route", data => edit(data.routes.Single(r => r.from == from && r.to == to)));

        /// <summary>選択した画面と経路を取り除き、削除された画面につながる経路も除く。</summary>
        /// <param name="screens">取り除く画面 ID。</param>
        /// <param name="links">取り除く経路の出発画面と到着画面の組。</param>
        public void Remove(IEnumerable<string> screens, IEnumerable<(string From, string To)> links)
        {
            var ids = new HashSet<string>(screens);
            var edges = new HashSet<(string, string)>(links);
            Change("Remove", data =>
            {
                data.screens = data.screens.Where(s => !ids.Contains(s.id)).ToArray();
                data.routes = data.routes.Where(r => !ids.Contains(r.from) && !ids.Contains(r.to) &&
                    !edges.Contains((r.from, r.to))).ToArray();
                foreach (var page in data.screens)
                    if (ids.Contains(page.treeParent) || edges.Contains((page.treeParent, page.id))) page.treeParent = "";
            });
        }

        /// <summary>一つの経路の先読み候補と優先度を更新する。</summary>
        /// <param name="from">出発画面 ID。</param>
        /// <param name="to">到着画面 ID。</param>
        /// <param name="enabled">先読み対象に含めるか。</param>
        /// <param name="priority">同じ深さで大きい値を優先する順位。</param>
        public void SetPreload(string from, string to, bool enabled, int priority)
        {
            Change("Preload", data =>
            {
                var edge = data.routes.Single(r => r.from == from && r.to == to);
                edge.preload = enabled;
                edge.priority = priority;
            });
        }

        /// <summary>画面の開始条件と終了条件を設定する。</summary>
        /// <param name="id">画面 ID。</param>
        /// <param name="root">ルートとして開始できるか。</param>
        /// <param name="single">同時に作る実体を一つに制限するか。</param>
        /// <param name="dismiss">モーダルを戻る操作で閉じられるか。</param>
        public void SetOptions(string id, bool root, bool single, bool dismiss)
        {
            Change("Screen options", data =>
            {
                var spec = data.screens.Single(s => s.id == id);
                spec.root = root;
                if (root) spec.treeParent = "";
                spec.singleInstance = single;
                spec.dismissOnBack = dismiss;
            });
        }

        /// <summary>選択した画面をまとめて同じセッションに移す。</summary>
        /// <param name="screens">対象の画面 ID。</param>
        /// <param name="session">所属先の ID。空欄で所属を解除する。</param>
        public void AssignSession(IEnumerable<string> screens, string session) =>
            Reparent(screens, Array.Empty<string>(), session);

        /// <summary>選択した画面と子セッションの所属を一度に変更する。</summary>
        /// <param name="screens">対象の画面 ID。</param>
        /// <param name="sessions">対象のセッション ID。</param>
        /// <param name="parent">新しい親セッションの ID。空欄で最上位へ移す。</param>
        public void Reparent(IEnumerable<string> screens, IEnumerable<string> sessions, string parent)
        {
            var pages = new HashSet<string>(screens, StringComparer.Ordinal);
            var sections = new HashSet<string>(sessions, StringComparer.Ordinal);
            Change("Session", data =>
            {
                if (!string.IsNullOrEmpty(parent) && !data.sessions.Any(s => s.id == parent))
                    throw new ArgumentException("Unknown session " + parent);
                foreach (var page in data.screens)
                    if (pages.Remove(page.id)) page.session = parent;
                foreach (var section in data.sessions)
                    if (sections.Remove(section.id)) section.parent = parent;
                if (pages.Count != 0 || sections.Count != 0) throw new ArgumentException("Unknown selection.");
            });
        }

        /// <summary>セッションと経路を使って画面の配置を計算し直す。</summary>
        public void AutoLayout() => Move(NavigationLayout.Positions(_asset));

        /// <summary>指定した画面の位置をグラフに記録する。</summary>
        /// <param name="positions">画面 ID とグラフ座標の対応。</param>
        public void Move(IReadOnlyDictionary<string, Vector2> positions)
        {
            Check();
            Undo.RecordObject(_asset, "Navigation Move");
            foreach (var screen in _asset.screens)
                if (positions.TryGetValue(screen.id, out var position))
                {
                    screen.position = position;
                    screen.positioned = true;
                }
            EditorUtility.SetDirty(_asset);
        }

        /// <summary>完全なグラフとして検証し、編集対象のアセットを保存する。</summary>
        public void Save()
        {
            Check();
            _asset.ValidateTopology();
            AssetDatabase.SaveAssetIfDirty(_asset);
        }
    }
}
