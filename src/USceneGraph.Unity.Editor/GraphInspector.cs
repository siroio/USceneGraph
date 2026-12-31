using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static USceneGraph.Unity.Editor.SceneNavigation;

namespace USceneGraph.Unity.Editor
{
    /// <summary>選択したシーンや保持元の依存先、保持理由、診断履歴を同じ取得時点の情報から表示する詳細欄。</summary>
    internal sealed class GraphInspector : VisualElement
    {
        /// <summary>選択したシーンのテスト操作を追加する処理。</summary>
        internal Action<VisualElement, GraphNode> PreviewControls;

        /// <summary>カタログの編集可能な項目と接続一覧を作る処理。</summary>
        internal Action<VisualElement, VisualElement, GraphNode> EditControls;

        /// <summary>選択ノードの依存先または保持元をたどる表示へ切り替える操作。</summary>
        internal Action ToggleTrace;

        /// <summary>これまでに調べたノードへ戻る操作の表示先。</summary>
        internal Action<VisualElement, GraphNode> Breadcrumbs;

        /// <summary>現在、関係をたどる表示に絞り込んでいるか。</summary>
        internal bool Tracing;

        /// <summary>複数の保持理由の中から詳しく追っている一経路。</summary>
        internal RetentionReason ActiveRoute;

        /// <summary>選択された保持理由の接続だけをグラフに表示する操作。</summary>
        internal Action<RetentionReason> TraceReason;

        /// <summary>接続相手を指定してグラフの選択を移す操作。</summary>
        private readonly Action<string> _select;

        /// <summary>表示を作り直しても閉じたままにする項目の集合。</summary>
        private readonly HashSet<string> _collapsed = new()
            { "シーン設定", "先読みの見積もり", "実行情報", "直近の履歴", "利用元", "利用先", "保存参照", "公開中", "公開定義", "公開定義 / 現在は非公開", "グラフ全体の問題" };

        /// <summary>選択中の対象と操作を表示する上部の領域。</summary>
        private readonly VisualElement _header;

        /// <summary>個別の情報を縦にたどるスクロール領域。</summary>
        private readonly ScrollView _scroll;

        /// <summary>選択対象やグラフ全体に関する警告の表示先。</summary>
        private readonly VisualElement _warnings;

        /// <summary>選択が変わるまで編集途中の内容を保持する入力欄。</summary>
        private readonly VisualElement _fields;

        /// <summary>診断結果に合わせて更新する詳細の表示先。</summary>
        private readonly VisualElement _body;

        /// <summary>現在の入力欄とスクロール位置に対応するノード ID。</summary>
        private string _selection;

        /// <summary>処理中のシーンの経過時間を更新するラベル。</summary>
        private Label _clock;

        /// <summary>経過時間の基準になる直近のシーン状態。</summary>
        private SceneSnapshot _state;

        /// <summary>クリックを中断しないようポインターの解放後まで保留した表示更新。</summary>
        private Action _afterCapture;

        /// <summary>選択変更の通知先と、再利用する詳細欄の領域を準備する。</summary>
        internal GraphInspector(Action<string> select)
        {
            _select = select;
            AddToClassList("inspector");
            _header = this.Part("inspector-header");
            _scroll = this.Append(new ScrollView(ScrollViewMode.Vertical)
                { horizontalScrollerVisibility = ScrollerVisibility.Hidden });
            _warnings = _scroll.Part("warnings");
            _fields = _scroll.Part("fields");
            _body = _scroll.Part("description");
            RegisterCallback<PointerCaptureOutEvent>(_ =>
            {
                if (_afterCapture != null) schedule.Execute(() => _afterCapture?.Invoke());
            }, TrickleDown.TrickleDown);
        }

        /// <summary>選択対象の状態、操作、保持理由、接続、履歴を更新する。クリック中は要素の作り直しを待つ。</summary>
        internal void Show(GraphDocument doc, GraphNode node)
        {
            if (DeferDuringClick(doc, node)) return;
            _afterCapture = null;
            bool editing = EditControls != null && doc?.Sample == null && node != null && !node.IsScope && !node.Missing;
            if (node?.Id != _selection || !editing) _fields.Clear();
            if (node?.Id != _selection) _scroll.scrollOffset = Vector2.zero;
            _fields.style.display = editing ? DisplayStyle.Flex : DisplayStyle.None;
            _warnings.Clear();
            _selection = node?.Id;
            _clock = null;
            _state = node?.State;
            _header.Clear();
            _body.Clear();
            if (node == null)
            {
                _header.Line(doc?.Scenes.Count == 0 && EditControls != null ? "シーンを追加してください。" :
                    "シーンを選択してください。");
                Issues(doc);
                return;
            }

            ShowHeader(node);
            if (!node.IsScope && !node.Missing) ShowActions(doc, node, editing);
            ShowRetention(doc, node);
            Relations(node, true);
            Relations(node, false);
            Exports(node);
            if (doc.Sample != null) History(doc, node);
            Issues(doc);
        }

        /// <summary>マウス押下中の再描画でクリックが失われないよう、最後の更新だけをキャプチャー解除後に適用する。</summary>
        private bool DeferDuringClick(GraphDocument doc, GraphNode node)
        {
            if (node == null || node.Id != _selection) return false;
            if (!(panel?.GetCapturingElement(PointerId.mousePointerId) is VisualElement control) || !Contains(control))
                return false;
            _afterCapture = () => Show(doc, node);
            return true;
        }

        /// <summary>選択したシーンのパス、配信設定、警告を見出しにまとめる。</summary>
        private void ShowHeader(GraphNode node)
        {
            Breadcrumbs?.Invoke(_header, node);
            var heading = _header.Part("row");
            var title = heading.Line(node.Key, "heading");
            title.name = "selection";
            title.tooltip = node.Key;
            if (_state != null)
                heading.Line(GraphElements.Status(_state), "status").name = "phase";
            var path = node.IsScope ? $"Scope #{node.ScopeId}   {node.Path}" : node.Path;
            var assetPath = _header.Line(path, "asset-path");
            assetPath.tooltip = path;
            assetPath.style.unityTextOverflowPosition = TextOverflowPosition.Start;
            if (node.DebugOnly) _header.Line("デバッグ専用", "status");
            if (node.Addressable)
            {
                var label = string.IsNullOrEmpty(node.Delivery.Group) ? "Addressables" :
                    $"Addressables   {node.Delivery.Group}";
                _header.Line(label, "asset-path").tooltip = node.AddressableGuid;
                if (!string.IsNullOrEmpty(node.Delivery.Address)) _header.Line(node.Delivery.Address, "asset-path");
            }
            if (node.Index?.Unsaved == true) _header.Line("編集中のシーンに未保存の変更があります。");
            foreach (var issue in node.Problems.Take(5))
                _warnings.Add(new HelpBox(issue, HelpBoxMessageType.Warning));
        }

        /// <summary>再生中には保持経路の操作を、それ以外ではシーン編集とアセット選択を表示する。</summary>
        private void ShowActions(GraphDocument doc, GraphNode node, bool editing)
        {
            var actions = _header.Part("row");
            PreviewControls?.Invoke(actions, node);
            if (doc.Sample != null)
            {
                actions.Action(ActiveRoute != null ? "全経路を表示" : Tracing ? "絞り込み解除" : "保持経路を表示", () => ToggleTrace?.Invoke(),
                    "このシーンを実際に保持する経路だけに絞り込みます。").name = "show-holders";
                actions.Action("Project で選択", () => Ping(node.Path));
                return;
            }

            actions.Action("追加で開く", () => Open(node.Path), "現在のシーンを残して開きます");
            var more = actions.Append(new ToolbarMenu { name = "related", text = "関連操作" });
            if (node.Outgoing.Any(e => e.Kind == Relation.Dependency))
                more.menu.AppendAction("必須依存も開く", _ => OpenRequired(node));
            if (!string.IsNullOrWhiteSpace(node.Layout.group))
                more.menu.AppendAction($"グループを開く ({node.Layout.group})", _ => OpenGroup(doc, node.Layout.group));
            if (SceneDelivery.Lookup != null)
                more.menu.AppendAction("Addressables Groups を開く", _ => SceneDelivery.OpenGroups());
            more.menu.AppendAction("SceneEntry を作成（アクティブシーン）", _ => SceneEntrySetup.FromGraph(node.Path),
                _ => SceneEntrySetup.Matches(node.Path) ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            more.menu.AppendAction("Project で選択", _ => Ping(node.Path));
            if (editing)
            {
                var settings = _fields.Q<Foldout>("scene-settings") ?? Section("シーン設定", parent: _fields);
                settings.name = "scene-settings";
                settings.tooltip = "キー、シーン、デバッグ指定、メモリ見積もり、先読みの優先度";
                EditControls(settings, _body, node);
            }
        }

        /// <summary>先読み予測、実行時の保持理由、所有範囲からの要求件数を対象に応じて表示する。</summary>
        private void ShowRetention(GraphDocument doc, GraphNode node)
        {
            if (node.State?.Preload != null) Preload(node.State.Preload);
            if (_state == null && !node.IsScope && !node.Missing && node.Outgoing.Any(e => e.Kind == Relation.Preload))
                Preview(doc.Catalog, node);
            if (_state != null)
            {
                Ownership(node);
                if (_state.Preload != null && _state.Preload.State != ScenePreloadState.Consumed)
                    PreloadRoutes(node, doc.Sample.PreloadLimits.Depth);
            }
            else if (node.IsScope)
            {
                int leases = node.Outgoing.Count(e => e.Demand != null && !e.Pending);
                int requests = node.Outgoing.Count(e => e.Pending);
                int observers = node.Outgoing.Count(e => e.IsReference);
                var counts = GraphElements.Counts(leases, requests, observers);
                if (counts.Length > 0) _body.Line(counts);
                if (leases == 0 && requests == 0 && observers > 0) _body.Line("監視のみ。解放を妨げません。");
            }
        }

        /// <summary>開閉状態を復元し、必要なら件数を添えた折りたたみ項目を追加する。</summary>
        private Foldout Section(string title, int? count = null, VisualElement parent = null)
        {
            var caption = count.HasValue ? $"{title} ({count})" : title;
            var foldout = (parent ?? _body).Append(new Foldout { text = caption, value = !_collapsed.Contains(title) });
            foldout.RegisterValueChangedCallback(e =>
            {
                if (e.target != foldout) return;
                if (e.newValue) _collapsed.Remove(title);
                else _collapsed.Add(title);
            });
            return foldout;
        }

        /// <summary>詳細の項目を行ごとに描画し、件数に応じて表示を制限する。</summary>
        private static void Rows<T>(VisualElement parent, IReadOnlyList<T> items, Action<T> draw)
        {
            int start = 0;
            void More()
            {
                var end = Math.Min(items.Count, start + 30);
                while (start < end) draw(items[start++]);
                if (start >= items.Count) return;
                Button next = null;
                next = parent.Action($"さらに表示 (残り {items.Count - start} 件)", () =>
                {
                    next.RemoveFromHierarchy();
                    More();
                });
            }
            More();
        }

        /// <summary>先読みの進捗と採用された理由を表示する。</summary>
        private void Preload(ScenePreload info)
        {
            var row = _body.Part("row");
            row.Line($"先読み元  {info.Distance} 段");
            row.Action(info.Source.Value, () => _select("scene/" + info.Source.Value));
            row.Line(GraphElements.PreloadState(info));
        }

        /// <summary>調査中の候補から逆向きにたどり、同じ保持を必要とする複数の経路を示す。経路数を所有者数には加えない。</summary>
        private void PreloadRoutes(GraphNode target, int depth)
        {
            var next = new Dictionary<GraphNode, GraphNode> { [target] = null };
            var work = new Queue<(GraphNode node, int distance)>();
            var runs = new List<GraphEdge>();
            work.Enqueue((target, 0));
            while (work.Count > 0)
            {
                var (node, distance) = work.Dequeue();
                foreach (var edge in node.Incoming)
                {
                    if (edge.IsDirectRun) runs.Add(edge);
                    if (distance < depth && edge.Kind == Relation.Preload && next.TryAdd(edge.From, node))
                        work.Enqueue((edge.From, distance + 1));
                }
            }
            if (runs.Count == 0) return;
            var section = Section("先読み範囲内の Run", runs.Count);
            Rows(section, runs, run =>
            {
                var keys = new List<string> { run.From.Path };
                for (var item = run.To; item != null; item = next[item]) keys.Add(item.Key);
                var row = section.Part("row");
                row.Line(string.Join(" → ", keys), "preload-route").tooltip = run.Demand.Reason;
                row.Action("起点", () => _select(run.To.Id), $"Run #{run.Demand.LeaseId}   {run.Demand.Reason}");
            });
        }

        /// <summary>編集時のカタログから先読みの候補と予算の影響を表示する。</summary>
        private void Preview(SceneCatalog catalog, GraphNode node)
        {
            if (catalog == null) return;
            var limits = catalog.PreloadLimits;
            if (limits.Depth == 0)
            {
                _body.Line("自動先読みは無効です。「設定」で深さを 1 以上にしてください。");
                return;
            }
            var plan = catalog.PlanPreloads(new SceneKey[] { node.Key });
            long total = plan.Where(c => c.State == ScenePreloadState.Selected).Sum(c => c.AdditionalMiB);
            var section = Section("先読みの見積もり");
            section.name = "preload-estimate";
            int skipped = plan.Count(p => p.State is ScenePreloadState.OverBudget or ScenePreloadState.MissingEstimate or ScenePreloadState.Limit);
            section.text += $"　{total} / {limits.BudgetMiB} MiB" + (skipped > 0 ? $"　対象外 {skipped}" : "");
            section.Line($"候補 {plan.Count} 件　深さ {limits.Depth}　上限 {limits.MaxScenes} 件");
            Rows(section, plan, candidate =>
            {
                var row = section.Part("row");
                row.Action(candidate.Key.Value, () => _select("scene/" + candidate.Key.Value));
                var cost = candidate.State is ScenePreloadState.Selected or ScenePreloadState.OverBudget
                    ? $"   +{candidate.AdditionalMiB} MiB" : "";
                row.Line($"{candidate.Distance} 段   {GraphElements.PreloadState(candidate)}{cost}");
            });
        }

        /// <summary>保持理由と解放を妨げる条件を表示し、同名の要求は番号で区別する。</summary>
        private void Ownership(GraphNode node)
        {
            if (ActiveRoute == null && _state.Owners.Count > 0) ShowOwners(node);
            if (_state.Pending.Count > 0 || _state.ObserverCount > 0)
                _body.Line(GraphElements.Counts(0, _state.Pending.Count, _state.ObserverCount));

            if (_state.OperationId.HasValue)
            {
                _clock = _body.Line("");
                Tick(0);
            }
            var reasons = ActiveRoute == null ? node.Reasons : new[] { ActiveRoute };
            var section = Section(ActiveRoute == null ? "保持の理由と経路" : "選択中の保持経路", reasons.Count);
            section.name = "retention-routes";
            section.tooltip = "起点の要求ごとに代表経路を表示します。予約や解放待ちの処理も含みます。";
            section.Q<Toggle>().AddToClassList("description-toggle");
            if (reasons.Count == 0)
                section.Line(_state.Phase == ScenePhase.Absent ? "保持なし。現在は未ロードです。" :
                    "有効な保持経路はありません。");
            var byPath = reasons.ToLookup(r => r.Path);
            Rows(section, reasons, reason =>
            {
                var row = section.Part("row");
                row.Line(reason.Path, "reason-path");
                row.Action("起点", () => _select(reason.Origin.Id), reason.Origin.Path).name = "reason-origin";
                if (ActiveRoute == null && TraceReason != null && reason.Links.Count > 0)
                    row.Action("経路", () => TraceReason(reason), "この要求から選択中のシーンまでを表示します。")
                        .name = "reason-route";
                bool concise = ActiveRoute == null && reason.Summary != null && byPath[reason.Path].Count() == 1;
                var detail = section.Line(concise ? reason.Summary : reason.Text, "detail");
                if (concise) detail.tooltip = reason.Text;
                if (ActiveRoute != null && reason.RequestId.HasValue)
                {
                    var changed = reason.Links.FirstOrDefault(e => e.Demand.Mode != reason.Mode);
                    if (changed != null)
                        section.Line($"{changed.From.Key} → {changed.To.Key} の {changed.Demand.Mode} は、" +
                            $"{changed.From.Key} 全体の要求です。", "detail").name = "aggregate-demand";
                }
            });
            if (_state.ObserverCount > 0) section.Line("監視は保持数に含まれません。");
            Section("実行情報").Line($"世代 {_state.InstanceId.Generation}    起動 #{_state.ActivationId}");
        }

        /// <summary>直接の取得件数をノードの保持数とそろえ、起点からの要求が途中で合流するときだけ補足する。</summary>
        private void ShowOwners(GraphNode node)
        {
            var owners = _body.Part("row");
            var summary = owners.Line($"直接の保持 {_state.Owners.Count} 件", "status");
            summary.name = "direct-count";
            summary.tooltip = "このシーンに対する取得件数です。監視と予約は含みません。";
            var groups = node.Incoming.Where(e => e.Demand != null && !e.Pending).ToLookup(e => e.From);
            foreach (var group in groups.Take(6))
            {
                var owner = group.Key;
                int count = group.Count();
                string title = count > 1 ? $"{owner.Key} ×{count}" : owner.Key;
                owners.Action(title, () => _select(owner.Id), owner.Path).name = "direct-owner";
            }
            if (groups.Count > 6) owners.Line($"ほか {groups.Count - 6} 件");

            if (node.Reasons.Count <= _state.Owners.Count) return;
            var shared = node.Reasons.Where(r => !r.Pending && r.RequestId.HasValue && r.Links.Count > 1)
                .GroupBy(r => r.Links[r.Links.Count - 1].From)
                .FirstOrDefault(g => g.Count() > 1 && groups[g.Key].Count() == 1);
            if (shared != null)
                _body.Line($"{shared.Key.Key} 経由の {shared.Count()} 件を 1 件の保持にまとめています。", "ownership-note")
                    .name = "shared-owner";
        }

        /// <summary>取得後の経過秒数を足し、グラフの再構築なしに処理時間を更新する。</summary>
        internal void Tick(double secondsSinceSample)
        {
            if (_clock == null) return;
            var elapsed = (_state.OperationElapsed?.TotalSeconds ?? 0) + Math.Max(0, secondsSinceSample);
            _clock.text = $"{GraphElements.Phase(_state.Phase)}  #{_state.OperationId}    {elapsed:F1} 秒";
        }

        /// <summary>接続の方向に応じて相手と関係を表示し、選択できるようにする。</summary>
        private void Relations(GraphNode node, bool incoming)
        {
            bool editing = !incoming && EditControls != null && !node.Missing;
            var list = editing ? node.Outgoing.Where(e => e.IsReference).ToList() :
                incoming ? node.Incoming : node.Outgoing;
            if (list.Count == 0) return;
            var section = Section(editing ? "保存参照" : incoming ? "利用元" : "利用先", list.Count);
            Rows(section, list, edge =>
            {
                var other = incoming ? edge.From : edge.To;
                string label = edge.Kind switch
                {
                    Relation.Read => "Require  " + edge.ExportId,
                    Relation.Serialized => "参照  " + edge.ExportId,
                    Relation.Dependency => "必須" + (edge.Demand == null ? "" : "  " + edge.Label),
                    _ => edge.Label
                };
                var row = section.Part("row");
                row.Action(other.Key, () => _select(other.Id), other.Path);
                row.Line(label);
                if (edge.Contract != null) section.Line(edge.Contract);
                if (edge.Unverified) section.Line("公開未確認");
                if (edge.Kind == Relation.Lease) section.Line(GraphElements.Reason(edge.Demand));
                var location = edge.Location;
                if (location == null) return;
                section.Line($"{location.ObjectPath}\n{location.Component}.{location.Field}");
                section.Action(edge.From.State == null ? "参照元を開いて選択" : "参照元を選択",
                    () => SelectSource(edge), "対象コンポーネントを Inspector に表示")
                    .SetEnabled(edge.From.State == null || edge.From.IsPresent);
            });
        }

        /// <summary>このシーンが提供する公開 ID と型を表示する。</summary>
        private void Exports(GraphNode node)
        {
            if (node.Exports.Count != 0)
            {
                var section = Section("公開中", node.Exports.Count);
                Rows(section, node.Exports, e => section.Line($"{e.ExportId}    {e.Contract.Name}" + (e.Required ? "  必須" : "")));
            }
            else if (node.Index?.Exports.Count > 0)
            {
                var section = Section(node.State == null ? "公開定義" : "公開定義 / 現在は非公開", node.Index.Exports.Count);
                Rows(section, node.Index.Exports, e => section.Line($"{e.Id}    {e.Contract}" + (e.Required ? "  必須" : "")));
            }
        }

        /// <summary>選択したノードに関係する実行履歴を表示する。</summary>
        private void History(GraphDocument doc, GraphNode node)
        {
            var records = doc.Sample.History.Reverse().Where(item =>
                node.IsScope ? item.ScopeId == node.ScopeId : item.InstanceId.Key.Value == node.Key).Take(16).ToList();
            if (records.Count == 0) return;
            var section = Section("直近の履歴", records.Count);
            section.name = "history";
            foreach (var item in records)
            {
                string actor = item.OwnerPath ?? item.Phase.ToString();
                string extra = item.ErrorType ?? item.Reason ??
                    (item.Elapsed.HasValue ? $"{item.Elapsed.Value.TotalMilliseconds:F1} ms" : "");
                section.Line($"{item.Timestamp.LocalDateTime:HH:mm:ss.fff}    {item.Kind}    {actor}");
                if (extra.Length > 0) section.Line(extra, "detail");
            }
        }

        /// <summary>グラフの検査で判明した問題を一覧表示する。</summary>
        private void Issues(GraphDocument doc)
        {
            if (doc == null || doc.Issues.Count == 0) return;
            var section = Section("グラフ全体の問題", doc.Issues.Count);
            Rows(section, doc.Issues, issue => section.Line(issue));
        }
    }
}
