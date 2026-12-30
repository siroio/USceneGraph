using System.Linq;
using System.Text;
using USceneGraph.Navigation;

namespace USceneGraph.Unity.Editor
{
    /// <summary>画面遷移の診断結果をツールバーと選択中の詳細欄向けに整理する。</summary>
    internal static class NavigationTracking
    {
        /// <summary>遷移中の待機先、常駐量、解放待ち、先読みの利用状況を一行にまとめる。</summary>
        internal static string Summary(NavigationSnapshot snapshot)
        {
            if (snapshot == null) return "このカタログで起動したランタイムを待っています。";
            var used = snapshot.ResidentMiB == long.MaxValue ? "見積もりなし" : snapshot.ResidentMiB + " MiB";
            var cap = snapshot.BudgetMiB == long.MaxValue ? "" : " / " + snapshot.BudgetMiB + " MiB";
            var progress = snapshot.Emergency ? "復旧待ち" : snapshot.Stage == NavigationStage.Idle
                ? "待機中" : $"{snapshot.Stage}　{snapshot.WaitingFor}　{snapshot.Elapsed.TotalMilliseconds:F0} ms";
            var pending = snapshot.Quarantined == 0 ? "" : $"　解放待ち {snapshot.Quarantined}";
            var preloads = snapshot.Preloads.Count == 0 ? "" : $"　先読み {snapshot.Preloads.Count} シーン";
            var resources = snapshot.ResourceHits == 0 && snapshot.ResourceStarts == 0 ? "" :
                $"　データ再利用 {snapshot.ResourceHits} / 読込 {snapshot.ResourceStarts}";
            return $"{snapshot.Tab}　{snapshot.Router}　{progress}　常駐見積 {used}{cap}{preloads}{resources}{pending}";
        }

        /// <summary>選択した画面の状態と保持元、識別子、直近の遷移と警告を個別の欄に分けて返す。</summary>
        internal static (string State, string Owners, string Trace, string History, string Alert)
            Describe(NavigationSnapshot snapshot, SceneRuntime runtime, object selected)
        {
            if (snapshot == null) return default;
            var state = new StringBuilder();
            var owners = new StringBuilder();
            var trace = new StringBuilder();
            if (selected is NavigationCatalogAsset.ScreenSpec page)
            {
                var entries = snapshot.Entries.Where(entry => entry.Screen == page.id).ToArray();
                AppendEntries(entries, state, trace);
                AppendPreloads(snapshot, page.id, state, trace);
                if (runtime != null)
                {
                    var keys = entries.SelectMany(entry => entry.Scenes)
                        .Concat(page.scenes.Select(key => new SceneKey(key)))
                        .Concat(snapshot.PreloadReasons.Where(hold => hold.Screen == page.id).Select(hold => hold.Key))
                        .Where(key => runtime.Catalog.Contains(key)).Distinct().ToArray();
                    AppendOwners(runtime, keys, owners, trace);
                }
            }

            var (history, alert) = RecentHistory(snapshot);
            return (state.ToString().TrimEnd(), owners.ToString().TrimEnd(), trace.ToString().TrimEnd(), history, alert);
        }

        /// <summary>同じ画面を複数回開いた場合にも、入力中の表示と履歴だけの項目を訪問ごとに区別する。</summary>
        private static void AppendEntries(ScreenInfo[] entries, StringBuilder state, StringBuilder trace)
        {
            foreach (var entry in entries)
            {
                string activity = entry.HasInput ? "入力中" : entry.ScopeId.HasValue ? "待機" : "履歴のみ";
                state.AppendLine($"{activity}　{entry.Tab}");
                if (entry.Owner != null) state.AppendLine("所有者　" + entry.Owner);
                trace.AppendLine($"{entry.Tab}　エントリー #{entry.EntryId}");
            }
        }

        /// <summary>シーンの先読み理由と画面データの再利用・固定状況を別々に表示する。</summary>
        private static void AppendPreloads(NavigationSnapshot snapshot, string screen, StringBuilder state, StringBuilder trace)
        {
            foreach (var hold in snapshot.PreloadReasons.Where(h => h.Screen == screen))
            {
                if (hold.RequestedBy != null) state.AppendLine($"要求元　{hold.RequestedBy} → {hold.Screen}");
                var reason = hold.Priority.HasValue ? "優先度 " + hold.Priority.Value :
                    hold.Consumed ? "使用後の再訪に備えて保持" : "未使用で到達可能";
                state.AppendLine($"先読み　{hold.Key}　{hold.Distance} 手先　{reason}");
                trace.AppendLine($"{hold.Key}　{snapshot.PreloadStrategy}　スコープ #{hold.ScopeId}");
            }
            foreach (var item in snapshot.Resources.Where(r => r.Screen == screen))
            {
                string hops = item.Distance < 0 ? "経路外" : item.Distance + " 手先";
                state.AppendLine($"{item.State}　{hops}　{item.EstimatedMiB} MiB");
                if (item.Pins != 0) state.AppendLine($"固定 {item.Pins}");
                if (!string.IsNullOrEmpty(item.Error)) state.AppendLine(item.Error);
                trace.AppendLine($"データ読込 {item.Duration.TotalMilliseconds:F0} ms");
            }
        }

        /// <summary>直接の必要シーンとその依存先について、ランタイムが記録した保持元を一覧にする。</summary>
        private static void AppendOwners(SceneRuntime runtime, SceneKey[] keys, StringBuilder owners, StringBuilder trace)
        {
            foreach (var key in keys.Concat(runtime.Catalog.RequiredScenes(keys)).Distinct())
            {
                var info = runtime.Explain(key);
                if (owners.Length > 0) owners.AppendLine();
                owners.AppendLine($"{key}　{GraphElements.Status(info)}");
                foreach (var owner in info.Owners)
                {
                    if (owner.OwnerPath != null)
                    {
                        owners.AppendLine($"  所有者　{owner.OwnerPath}");
                        trace.AppendLine($"{key}　スコープ #{owner.ScopeId}" +
                            (owner.LeaseId.HasValue ? $"　取得 #{owner.LeaseId}" : ""));
                    }
                    else if (owner.Parent.HasValue)
                        owners.AppendLine($"  依存元　{owner.Parent.Value.Key}");
                    else owners.AppendLine("  " + owner.Reason);
                }
            }
        }

        /// <summary>直近の終了、拒否、診断エラーを抜き出し、最新の問題を警告欄にも渡す。</summary>
        private static (string History, string Alert) RecentHistory(NavigationSnapshot snapshot)
        {
            var history = new StringBuilder();
            string alert = null;
            foreach (var change in snapshot.History.Reverse().Where(e =>
                         e.Kind == NavigationEventKind.End || e.Kind == NavigationEventKind.Rejected ||
                         e.Kind == NavigationEventKind.Diagnostic && !string.IsNullOrEmpty(e.Error)).Take(4))
            {
                if (history.Length == 0 && (change.Kind == NavigationEventKind.Rejected || !string.IsNullOrEmpty(change.Error)))
                    alert = $"{change.Action} {change.Target}　{change.Outcome} {change.Error}";
                if (change.Action == NavigationAction.Update)
                    history.AppendLine($"更新エラー　{change.Target}　{change.Error}");
                else
                    history.AppendLine($"#{change.TransitionId} {change.Action} {change.Target}　" +
                        $"{change.Outcome} {change.Elapsed.TotalMilliseconds:F0} ms {change.Error}");
            }
            return (history.ToString().TrimEnd(), alert);
        }
    }
}
