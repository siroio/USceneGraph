using System;
using System.Linq;
using System.Text;
using USceneGraph.Navigation;

namespace USceneGraph.Unity.Editor
{
    internal static class NavigationTracking
    {
        internal static string Summary(NavigationSnapshot snapshot)
        {
            if (snapshot == null) return "このカタログで起動したランタイムを待っています。";
            var used = snapshot.ResidentMiB == long.MaxValue ? "見積もりなし" : snapshot.ResidentMiB + " MiB";
            var cap = snapshot.BudgetMiB == long.MaxValue ? "" : " / " + snapshot.BudgetMiB + " MiB";
            var progress = snapshot.Emergency ? "復旧待ち" : snapshot.Stage == NavigationStage.Idle
                ? "待機中" : $"{snapshot.Stage}　{snapshot.WaitingFor}　{snapshot.Elapsed.TotalMilliseconds:F0} ms";
            var pending = snapshot.Quarantined == 0 ? "" : $"　解放待ち {snapshot.Quarantined}";
            return $"{snapshot.Tab}　{snapshot.Router}　{progress}　常駐見積 {used}{cap}　先読み {snapshot.Preloads.Count} シーン　" +
                $"データ再利用 {snapshot.ResourceHits} / 読込 {snapshot.ResourceStarts}{pending}";
        }

        internal static string Describe(NavigationSnapshot snapshot, SceneRuntime runtime, object selected)
        {
            if (snapshot == null) return "";
            var text = new StringBuilder();
            if (selected is NavigationCatalogAsset.ScreenSpec page)
            {
                text.AppendLine(page.id);
                var entries = snapshot.Entries.Where(e => e.Screen == page.id).ToList();
                foreach (var entry in entries)
                {
                    string state = entry.HasInput ? "入力中" : entry.ScopeId.HasValue ? "待機" : "履歴のみ";
                    text.AppendLine($"{entry.Tab}  #{entry.EntryId}　{state}");
                    if (entry.Owner != null) text.AppendLine("所有者　" + entry.Owner);
                }
                foreach (var hold in snapshot.PreloadReasons.Where(h => h.Screen == page.id))
                {
                    if (hold.RequestedBy != null) text.AppendLine($"要求元　{hold.RequestedBy} → {hold.Screen}");
                    var reason = hold.Priority.HasValue ? "優先度 " + hold.Priority.Value :
                        hold.Consumed ? "使用後の再訪に備えて保持" : "未使用で到達可能";
                    text.AppendLine($"先読み　{hold.Key}　{hold.Distance} 手先　{reason}");
                    text.AppendLine($"  {snapshot.PreloadStrategy}　スコープ #{hold.ScopeId}");
                }
                foreach (var item in snapshot.Resources.Where(r => r.Screen == page.id))
                {
                    string hops = item.Distance < 0 ? "経路外" : item.Distance + " 手先";
                    text.AppendLine($"{item.State}　{hops}　{item.EstimatedMiB} MiB");
                    text.AppendLine($"読込 {item.Duration.TotalMilliseconds:F0} ms　固定 {item.Pins}　{item.Error}");
                }
                if (runtime != null)
                {
                    var keys = entries.SelectMany(e => e.Scenes).Concat(page.scenes.Select(k => new SceneKey(k)))
                        .Concat(snapshot.PreloadReasons.Where(h => h.Screen == page.id).Select(h => h.Key))
                        .Where(key => runtime.Catalog.Contains(key));
                    foreach (var key in runtime.Catalog.RequiredScenes(keys))
                    {
                        var info = runtime.Explain(key);
                        text.AppendLine($"{key}　{info.Phase}");
                        foreach (var owner in info.Owners)
                        {
                            if (owner.OwnerPath != null)
                            {
                                text.AppendLine($"  所有者　{owner.OwnerPath}");
                                text.AppendLine($"  スコープ #{owner.ScopeId}" +
                                    (owner.LeaseId.HasValue ? $"　取得 #{owner.LeaseId}" : ""));
                            }
                            else if (owner.Parent.HasValue)
                                text.AppendLine($"  依存元　{owner.Parent.Value.Key}");
                            else text.AppendLine("  " + owner.Reason);
                        }
                    }
                }
            }
            text.AppendLine("直近の遷移");
            foreach (var change in snapshot.History.Reverse().Where(e =>
                         e.Kind == NavigationEventKind.End || e.Kind == NavigationEventKind.Rejected ||
                         e.Kind == NavigationEventKind.Diagnostic && !string.IsNullOrEmpty(e.Error)).Take(4))
            {
                if (change.Action == NavigationAction.Update)
                    text.AppendLine($"更新エラー　{change.Target}　{change.Error}");
                else
                    text.AppendLine($"#{change.TransitionId} {change.Action} {change.Target}　" +
                        $"{change.Outcome} {change.Elapsed.TotalMilliseconds:F0} ms {change.Error}");
            }
            return text.ToString().TrimEnd();
        }
    }
}
