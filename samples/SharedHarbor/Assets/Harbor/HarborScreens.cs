using System;
using System.Threading.Tasks;
using UnityEngine.UIElements;
using USceneGraph.Navigation;
using USceneGraph.Unity;

namespace SharedHarbor
{
    /// <summary>ホーム、編成、確認、出撃をカタログに接続し、履歴と先読みを NavigationHost に委ねる。</summary>
    public sealed class HarborScreens
    {
        /// <summary>ワールド操作と共有するセッション。確認画面の所有者もここから取得する。</summary>
        private readonly HarborSession _game;

        /// <summary>履歴ごとの UI を取り付ける親要素。</summary>
        private readonly VisualElement _pages;

        /// <summary>遷移失敗を表示するための通知先。</summary>
        private readonly Action<string> _report;

        /// <summary>画面 ID と引数型、ビュー生成処理の対応を検証した結果。</summary>
        private readonly NavigationProgram _program;

        /// <summary>現在のプレイで履歴と入力先を管理するホスト。</summary>
        private NavigationHost Navigation => _game.Host.Navigation;

        /// <summary>カタログの各画面に生成処理を登録し、戻る操作を受け付ける。</summary>
        /// <param name="game">起動済みの港のセッション。</param>
        /// <param name="catalog">セッションに対応する画面定義を持つカタログ。</param>
        /// <param name="pages">画面を追加する親要素。</param>
        /// <param name="report">表示可能なエラーメッセージの通知先。</param>
        public HarborScreens(HarborSession game, SceneCatalogAsset catalog,
            VisualElement pages, Action<string> report)
        {
            _game = game;
            _pages = pages;
            _report = report;
            var bindings = new NavigationBindings()
                .Screen<int>("Home", Home)
                .Screen<int>("Party", Party)
                .Dialog<int, bool>("Confirm", Confirm)
                .Screen<int>("Battle", Battle);
            _program = catalog.navigation.Bind(bindings, game.Catalog);
            game.Host.StartNavigation(_program, pages);
        }

        /// <summary>履歴を初期化してホームを表示する。</summary>
        /// <returns>ホーム画面の初回遷移を待つタスク。</returns>
        /// <exception cref="InvalidOperationException">ホームへの遷移が成立しなかった場合。</exception>
        public async Task StartAsync() =>
            Check(await Navigation.ResetAsync(_program.Screen<int>("Home"), 0));

        /// <summary>先読みを試す手順と編成への入口を作る。</summary>
        private NavigationView Home(ScreenContext context, int unused)
        {
            var page = Page("Home", "ホーム");
            page.Add(new Label("「地図で西港を表示」をオフにすると\n編成で West の先読みを確認できます。"));
            AddButton(page, "party", "編成へ", async () =>
                Check(await Navigation.PushAsync(_program.Screen<int>("Party"), 1)));
            return new ToolkitScreen(context, _pages, page);
        }

        /// <summary>履歴から部隊番号を復元し、以降の選択変更をこの画面の履歴に保存する。</summary>
        private NavigationView Party(ScreenContext context, int initial)
        {
            var page = Page("Party", "編成");
            int selectedTeam = context.TryRestore<int>("team", out var saved) ? saved : initial;
            page.Add(CreateTeamSelector(selectedTeam, team =>
            {
                selectedTeam = team;
                context.Save("team", selectedTeam);
            }));

            var actions = Row(page);
            AddButton(actions, "ask", "出撃を確認", () => AskAsync(selectedTeam));
            AddButton(actions, "home", "戻る", GoBackAsync, primary: false);
            return new ToolkitScreen(context, _pages, page);
        }

        /// <summary>初期選択とクリックによる変更を同じ経路で画面と履歴に反映する。</summary>
        private static VisualElement CreateTeamSelector(int initial, Action<int> onSelected)
        {
            var choices = new VisualElement { name = "teams" };

            void Select(int team)
            {
                onSelected(team);
                for (int index = 0; index < choices.childCount; index++)
                    choices[index].EnableInClassList("selected", index + 1 == team);
            }

            for (int number = 1; number <= 3; number++)
            {
                int team = number;
                choices.Add(new Button(() => Select(team))
                {
                    name = "team-" + team,
                    text = $"第 {team} 隊"
                });
            }

            Select(initial);
            return choices;
        }

        /// <summary>出撃確認を表示し、肯定の回答とクエストの生存を確認してから出撃する。</summary>
        /// <remarks>表示の完了と回答の完了を分け、回答を待つ間もワールド操作を許可する。</remarks>
        private async Task AskAsync(int team)
        {
            var confirm = _program.Dialog<int, bool>("Confirm");
            var dialog = await Navigation.PresentAsync(_game.Quest, confirm, team);
            Check(dialog.Change);

            var answer = await dialog.Ticket.Result;
            if (answer.End != ModalEnd.Answered || !answer.Value || !_game.Quest.IsOpen) return;

            Check(await Navigation.PushAsync(_program.Screen<int>("Battle"), team));
        }

        /// <summary>指定した部隊の出撃可否を呼び出し元に返すモーダルを作る。</summary>
        private NavigationView Confirm(ScreenContext context, int team)
        {
            var page = Page("Confirm", $"第 {team} 隊で西港に出撃しますか？");
            page.Add(new Label("確認中も、ワールドの移動はできます。"));
            var actions = Row(page);
            AddButton(actions, "accept", "出撃", async () => Check(await context.AnswerAsync(true)));
            AddButton(actions, "cancel", "キャンセル", async () => Check(await context.AnswerAsync(false)), primary: false);
            return new ToolkitScreen(context, _pages, page);
        }

        /// <summary>カタログが West を保持している間の出撃画面を作る。</summary>
        private NavigationView Battle(ScreenContext context, int team)
        {
            var page = Page("Battle", $"西港で出撃中　・　第 {team} 隊");
            page.Add(new Label("Battle が West を保持しています。\n東港に移動しても西港は残ります。"));
            AddButton(page, "back", "編成に戻る", GoBackAsync);
            return new ToolkitScreen(context, _pages, page);
        }

        /// <summary>全画面で共有する見出し付きのルート要素を作る。</summary>
        private static VisualElement Page(string name, string title)
        {
            var page = new VisualElement { name = name };
            page.AddToClassList("page");
            var heading = new Label(title);
            heading.AddToClassList("heading");
            page.Add(heading);
            return page;
        }

        /// <summary>二つの操作ボタンを横に並べるコンテナを追加する。</summary>
        private static VisualElement Row(VisualElement page)
        {
            var row = new VisualElement();
            row.AddToClassList("actions");
            page.Add(row);
            return row;
        }

        /// <summary>主操作と補助操作のスタイルを適用し、例外を画面に報告するボタンを置く。</summary>
        private void AddButton(VisualElement parent, string name, string label, Func<Task> command, bool primary = true)
        {
            var button = new Button { name = name, text = label };
            button.EnableInClassList("primary", primary);
            button.clicked += () => ExecuteAsync(command);
            parent.Add(button);
        }

        /// <summary>画面のイベントから遷移を実行し、プレイ中に発生した失敗を表示する。</summary>
        private async void ExecuteAsync(Func<Task> command)
        {
            try
            {
                await command();
            }
            catch (Exception error)
            {
                if (_game.Quest.IsOpen) _report(error.Message);
            }
        }

        /// <summary>入力を受けている画面から履歴を一つ戻す。</summary>
        private async Task GoBackAsync() => Check(await Navigation.BackAsync());

        /// <summary>成功しなかった遷移をサンプルのエラー表示に渡せる例外へ変換する。</summary>
        private static void Check(NavigationResult result)
        {
            if (!result.Succeeded) throw new InvalidOperationException(result.ToString());
        }
    }
}
