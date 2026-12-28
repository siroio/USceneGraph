using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using static USceneGraph.Unity.Editor.SceneNavigation;

namespace USceneGraph.Unity.Editor
{
    internal sealed class GraphInspector : ScrollView
    {
        internal Action<VisualElement, GraphNode> PreviewControls;
        private readonly Action<string> _select;
        private readonly HashSet<string> _collapsed = new();
        private string _selection;
        private Label _clock;
        private SceneSnapshot _state;

        internal GraphInspector(Action<string> select) : base(ScrollViewMode.Vertical)
        {
            _select = select;
            AddToClassList("inspector");
            horizontalScrollerVisibility = ScrollerVisibility.Hidden;
        }

        internal void Show(GraphDocument doc, GraphNode node)
        {
            if (node?.Id != _selection) scrollOffset = Vector2.zero;
            _selection = node?.Id;
            _clock = null;
            _state = node?.State;
            Clear();
            if (node == null)
            {
                this.Line("ノードを選択してください。");
                Issues(doc);
                return;
            }

            this.Line(node.Key, "heading").name = "selection";
            this.Line(node.IsScope ? $"Scope #{node.ScopeId}   {node.Path}" : node.Path);
            foreach (var issue in node.Problems.Take(5))
                Add(new HelpBox(issue, HelpBoxMessageType.Warning));

            if (!node.IsScope && !node.Missing)
            {
                this.Line(node.Index == null ? "参照元は未検査" : node.Index.Instance ? "参照元は実行中のシーン" :
                    node.Index.Unsaved ? "参照元は編集中のシーン (未保存)" : "参照元は保存済みのシーン");
                var actions = this.Part("row");
                PreviewControls?.Invoke(actions, node);
                actions.Action("アセットを選択", () => Ping(node.Path));
                if (doc.Sample == null)
                {
                    actions.Action("追加で開く", () => Open(node.Path), "現在のシーンを残して開きます");
                    if (!string.IsNullOrWhiteSpace(node.Layout.group))
                        actions.Action("グループを開く", () => OpenGroup(doc, node.Layout.group),
                            node.Layout.group + " とその必須依存を追加で開きます");
                    if (node.Outgoing.Any(e => e.Kind == Relation.Dependency))
                        actions.Action("必須依存も開く", () => OpenRequired(node), "選択シーンとその必須依存を追加で開きます");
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
                this.Line($"保持 {leases}   予約 {requests}   監視 {node.Outgoing.Count(e => e.IsReference)}");
                if (leases == 0 && requests == 0) this.Line("監視のみ。解放を妨げません。");
            }

            Relations(node, true);
            Relations(node, false);
            Exports(node);
            if (doc.Sample != null) History(doc, node);
            Issues(doc);
        }

        private Foldout Section(string title, int count)
        {
            var foldout = this.Append(new Foldout { text = $"{title} ({count})", value = !_collapsed.Contains(title) });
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
            var row = this.Part("row");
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
                this.Line("先読みは無効です。編集で深さを 1 以上にしてください。");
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
            this.Line($"状態  {_state.Phase}    目標  {_state.Target}");
            this.Line($"世代 {_state.InstanceId.Generation}    起動 #{_state.ActivationId}");
            this.Line($"直接の保持 {_state.Owners.Count}    予約 {_state.Pending.Count}    監視 {_state.ObserverCount}");
            if (_state.OperationId.HasValue)
            {
                _clock = this.Line("");
                Tick(0);
            }
            var reasons = Retention.Explain(node);
            var section = Section("保持の理由", reasons.Count);
            if (reasons.Count == 0)
                section.Line(_state.Phase == ScenePhase.Absent ? "保持なし。現在は未ロードです。" :
                    "有効な保持経路はありません。");
            Rows(section, reasons, reason =>
            {
                var row = section.Part("row");
                row.Line(reason.Path, "reason-path");
                row.Action("起点", () => _select(reason.Origin.Id), reason.Origin.Path);
                section.Line(reason.Text, "detail");
            });
            if (_state.ObserverCount > 0) section.Line("監視は保持数に含まれません。");
        }

        internal void Tick(double secondsSinceSample)
        {
            if (_clock == null) return;
            var elapsed = (_state.OperationElapsed?.TotalSeconds ?? 0) + Math.Max(0, secondsSinceSample);
            _clock.text = $"{_state.Phase}  #{_state.OperationId}    {elapsed:F1} 秒";
        }

        private void Relations(GraphNode node, bool incoming)
        {
            var list = incoming ? node.Incoming : node.Outgoing;
            if (list.Count == 0) return;
            var section = Section(incoming ? "利用元" : "利用先", list.Count);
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
