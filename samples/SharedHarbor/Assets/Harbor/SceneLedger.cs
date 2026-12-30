using System.Collections.Generic;
using System.Linq;
using UnityEngine.UIElements;
using USceneGraph;

namespace SharedHarbor
{
    /// <summary>Scene Graph と同じ診断情報から直接の保持元を表示する。表示自体はシーンを保持しない。</summary>
    internal sealed class SceneLedger
    {
        /// <summary>シーンごとの表示部品。更新時に UXML を検索し直さずに済む。</summary>
        private readonly Dictionary<string, Row> _rows = new();

        /// <summary>選択行の保持元を、一つの取得につき一行で表示する欄。</summary>
        private readonly Label _owners;

        /// <summary>前回の診断結果。リビジョンが同じなら再利用する。</summary>
        private SceneRuntimeSnapshot _snapshot;

        /// <summary>詳細に表示するシーンのキー。</summary>
        private string _selected = "Terrain";

        /// <summary>デモで使う四つのシーンを表示順に登録する。</summary>
        internal SceneLedger(VisualElement root)
        {
            _owners = root.Q<Label>("owners");
            var list = root.Q("scenes");
            AddRow(list, "East", "東港　East");
            AddRow(list, "West", "西港　West");
            AddRow(list, "Terrain", "地形　Terrain");
            AddRow(list, "Audio", "音声　Audio");
            Draw();
        }

        /// <summary>行のクリックを選択変更に結び付ける。</summary>
        private void AddRow(VisualElement list, string key, string name)
        {
            var row = new Row(key, name);
            row.clicked += () =>
            {
                _selected = key;
                Draw();
            };
            list.Add(row);
            _rows.Add(key, row);
        }

        /// <summary>診断情報が変わったときだけ再描画する。セッション終了時は空の状態に戻す。</summary>
        internal void Refresh(SceneRuntime runtime)
        {
            var next = runtime?.CaptureDiagnostics(_snapshot);
            if (ReferenceEquals(_snapshot, next)) return;

            _snapshot = next;
            Draw();
        }

        /// <summary>一覧と選択行の詳細を同じ時点の診断結果から描画する。</summary>
        private void Draw()
        {
            foreach (var (key, row) in _rows)
                row.Show(_snapshot?.Scenes[key], key == _selected);

            var claims = _snapshot?.Scenes[_selected].Owners;
            var description = claims == null || claims.Count == 0
                ? "なし"
                : string.Join("\n", claims.Select(FormatOwner));
            _owners.text = _selected + " の保持元\n" + description;
        }

        /// <summary>必須依存なら親シーン名、直接取得ならスコープのパスをモードと並べる。</summary>
        private static string FormatOwner(SceneDemand demand) =>
            (demand.Parent?.Key.Value ?? demand.OwnerPath) + "  ·  " + demand.Mode;

        /// <summary>シーン名、状態、保持数をまとめて選択できる一行。</summary>
        private sealed class Row : Button
        {
            /// <summary>実際のロード状態を表す欄。</summary>
            private readonly Label _phase;

            /// <summary>待機中の要求を除いた取得件数。</summary>
            private readonly Label _count;

            /// <summary>シーン名を固定し、変化する二つの欄を保持する。</summary>
            internal Row(string key, string title)
            {
                name = "scene-" + key;
                AddToClassList("scene");
                AddColumn("scene-name").text = title;
                _phase = AddColumn("phase");
                _count = AddColumn("count");
            }

            /// <summary>文字の上を押しても行全体でクリックを受け取れるラベルを作る。</summary>
            private Label AddColumn(string field)
            {
                var label = new Label { name = field, pickingMode = PickingMode.Ignore };
                label.AddToClassList(field);
                Add(label);
                return label;
            }

            /// <summary>状態の色は Run と Hold だけを区別し、途中の状態も文字で明示する。</summary>
            internal void Show(SceneSnapshot state, bool selected)
            {
                var phase = state?.Phase ?? ScenePhase.Absent;
                _phase.text = phase switch
                {
                    ScenePhase.Absent => "未ロード",
                    ScenePhase.Active => "Run",
                    ScenePhase.Held => "Hold",
                    ScenePhase.Quarantined => "隔離中",
                    ScenePhase.Unloading or ScenePhase.Stopping => "解放中",
                    _ => "準備中"
                };
                _phase.EnableInClassList("run", phase == ScenePhase.Active);
                _phase.EnableInClassList("hold", phase == ScenePhase.Held);
                _count.text = (state?.Owners.Count ?? 0).ToString();
                EnableInClassList("selected", selected);
            }
        }
    }
}
