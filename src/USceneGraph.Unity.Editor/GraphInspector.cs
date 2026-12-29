using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static USceneGraph.Unity.Editor.SceneNavigation;

namespace USceneGraph.Unity.Editor
{
    internal sealed class GraphInspector : VisualElement
    {
        internal Action<VisualElement, GraphNode> PreviewControls;
        internal Action<VisualElement, VisualElement, GraphNode> EditControls;
        internal Action ToggleTrace;
        internal Action<VisualElement, GraphNode> Breadcrumbs;
        internal bool Tracing;
        internal RetentionReason ActiveRoute;
        internal Action<RetentionReason> TraceReason;
        private readonly Action<string> _select;
        private readonly HashSet<string> _collapsed = new()
            { "直近の履歴", "利用元", "利用先", "保存参照", "公開中", "公開定義", "公開定義 / 現在は非公開", "グラフ全体の問題" };
        private readonly VisualElement _header;
        private readonly ScrollView _scroll;
        private readonly VisualElement _warnings, _fields, _body;
        private string _selection;
        private Label _clock;
        private SceneSnapshot _state;
        private Action _afterCapture;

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

        internal void Show(GraphDocument doc, GraphNode node)
        {
            // A rescan or live sample may arrive between pointer down and up. Detaching
            // the captured control would discard the click. Only the last update matters.
            if (node != null && node.Id == _selection &&
                panel?.GetCapturingElement(PointerId.mousePointerId) is VisualElement control && Contains(control))
            {
                _afterCapture = () => Show(doc, node);
                return;
            }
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

            Breadcrumbs?.Invoke(_header, node);
            var heading = _header.Part("row");
            heading.Line(node.Key, "heading").name = "selection";
            if (_state != null)
                heading.Line(GraphElements.Status(_state), "status").name = "phase";
            _header.Line(node.IsScope ? $"Scope #{node.ScopeId}   {node.Path}" : node.Path, "asset-path");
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

            if (!node.IsScope && !node.Missing)
            {
                var actions = _header.Part("row");
                PreviewControls?.Invoke(actions, node);
                if (doc.Sample == null)
                {
                    actions.Action("追加で開く", () => Open(node.Path), "現在のシーンを残して開きます");
                    var more = actions.Append(new ToolbarMenu { name = "related", text = "関連操作" });
                    if (node.Outgoing.Any(e => e.Kind == Relation.Dependency))
                        more.menu.AppendAction("必須依存も開く", _ => OpenRequired(node));
                    if (!string.IsNullOrWhiteSpace(node.Layout.group))
                        more.menu.AppendAction($"グループを開く ({node.Layout.group})", _ => OpenGroup(doc, node.Layout.group));
                    if (SceneDelivery.Lookup != null)
                        more.menu.AppendAction("Addressables Groups を開く", _ => SceneDelivery.OpenGroups());
                    more.menu.AppendAction("Project で選択", _ => Ping(node.Path));
                    EditControls?.Invoke(_fields, _body, node);
                }
                else
                {
                    actions.Action(ActiveRoute != null ? "全経路を表示" : Tracing ? "絞り込み解除" : "保持経路を表示", () => ToggleTrace?.Invoke(),
                        "このシーンを実際に保持する経路だけに絞り込みます。").name = "show-holders";
                }
            }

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
                _body.Line($"保持 {leases}   予約 {requests}   監視 {node.Outgoing.Count(e => e.IsReference)}");
                if (leases == 0 && requests == 0) _body.Line("監視のみ。解放を妨げません。");
            }

            Relations(node, true);
            Relations(node, false);
            Exports(node);
            if (doc.Sample != null) History(doc, node);
            Issues(doc);
        }

        private Foldout Section(string title, int count)
        {
            var foldout = _body.Append(new Foldout { text = $"{title} ({count})", value = !_collapsed.Contains(title) });
            foldout.RegisterValueChangedCallback(e =>
            {
                if (e.target != foldout) return;
                if (e.newValue) _collapsed.Remove(title);
                else _collapsed.Add(title);
            });
            return foldout;
        }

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

        private void Preload(ScenePreload info)
        {
            var row = _body.Part("row");
            row.Line($"先読み元  {info.Distance} 段");
            row.Action(info.Source.Value, () => _select("scene/" + info.Source.Value));
            row.Line(GraphElements.PreloadState(info));
        }

        // Reverse search only for the inspected candidate. Multiple Runs may explain
        // a single automatic Hold. Never count these routes as extra owners.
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
            var section = Section("このシーンからの先読み", plan.Count);
            long total = plan.Where(c => c.State == ScenePreloadState.Selected).Sum(c => c.AdditionalMiB);
            section.Line($"追加見積もり {total} / {limits.BudgetMiB} MiB   深さ {limits.Depth}   上限 {limits.MaxScenes} 件");
            Rows(section, plan, candidate =>
            {
                var row = section.Part("row");
                row.Action(candidate.Key.Value, () => _select("scene/" + candidate.Key.Value));
                var cost = candidate.State is ScenePreloadState.Selected or ScenePreloadState.OverBudget
                    ? $"   +{candidate.AdditionalMiB} MiB" : "";
                row.Line($"{candidate.Distance} 段   {GraphElements.PreloadState(candidate)}{cost}");
            });
        }

        private void Ownership(GraphNode node)
        {
            var direct = node.Incoming.Where(e => e.Demand != null && !e.Pending)
                .Select(e => e.From).Distinct().ToList();
            if (direct.Count > 0)
            {
                var owners = _body.Part("row");
                owners.Line($"直接の保持元 ({direct.Count})");
                foreach (var owner in direct.Take(6))
                    owners.Action(owner.Key, () => _select(owner.Id), owner.Path);
                if (direct.Count > 6) owners.Line($"ほか {direct.Count - 6}");
            }
            if (_state.Pending.Count > 0 || _state.ObserverCount > 0)
                _body.Line($"予約 {_state.Pending.Count}    監視 {_state.ObserverCount}");

            if (_state.OperationId.HasValue)
            {
                _clock = _body.Line("");
                Tick(0);
            }
            var reasons = ActiveRoute == null ? node.Reasons : new[] { ActiveRoute };
            var section = Section(ActiveRoute == null ? "保持の理由" : "選択中の保持経路", reasons.Count);
            if (reasons.Count == 0)
                section.Line(_state.Phase == ScenePhase.Absent ? "保持なし。現在は未ロードです。" :
                    "有効な保持経路はありません。");
            Rows(section, reasons, reason =>
            {
                var row = section.Part("row");
                row.Line(reason.Path, "reason-path");
                row.Action("起点", () => _select(reason.Origin.Id), reason.Origin.Path).name = "reason-origin";
                if (ActiveRoute == null && TraceReason != null && reason.Links.Count > 0)
                    row.Action("経路", () => TraceReason(reason), "この要求から選択中のシーンまでを表示します。")
                        .name = "reason-route";
                section.Line(reason.Text, "detail");
                if (ActiveRoute != null && reason.RequestId.HasValue)
                {
                    var changed = reason.Links.FirstOrDefault(e => e.Demand.Mode != reason.Mode);
                    if (changed != null)
                        section.Line($"{changed.From.Key} → {changed.To.Key} の {changed.Demand.Mode} は、" +
                            $"{changed.From.Key} 全体の要求です。", "detail").name = "aggregate-demand";
                }
            });
            if (_state.ObserverCount > 0) section.Line("監視は保持数に含まれません。");
            var details = _body.Part("row");
            details.Line($"世代 {_state.InstanceId.Generation}    起動 #{_state.ActivationId}", "instance");
            details.Action("Project で選択", () => Ping(node.Path));
        }

        internal void Tick(double secondsSinceSample)
        {
            if (_clock == null) return;
            var elapsed = (_state.OperationElapsed?.TotalSeconds ?? 0) + Math.Max(0, secondsSinceSample);
            _clock.text = $"{GraphElements.Phase(_state.Phase)}  #{_state.OperationId}    {elapsed:F1} 秒";
        }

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

        private void Issues(GraphDocument doc)
        {
            if (doc == null || doc.Issues.Count == 0) return;
            var section = Section("グラフ全体の問題", doc.Issues.Count);
            Rows(section, doc.Issues, issue => section.Line(issue));
        }
    }
}
