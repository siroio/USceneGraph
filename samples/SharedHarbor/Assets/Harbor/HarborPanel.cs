using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace SharedHarbor
{
    /// <summary>港の UI Toolkit 要素を保持し、読み込まれたセッションを画面に反映する。</summary>
    internal sealed class HarborPanel : IDisposable
    {
        /// <summary>レイアウト切り替えの基準になる UXML の最上位要素。</summary>
        private readonly VisualElement _root;

        /// <summary>ワールド操作中にまとめて無効化する入力の範囲。</summary>
        private readonly VisualElement _world;

        /// <summary>カメラの描画範囲に対応する要素。</summary>
        private readonly VisualElement _sea;

        /// <summary>海の領域に合わせて表示範囲を調整するカメラ。</summary>
        private readonly Camera _camera;

        /// <summary>画面の寿命に合わせて生成、破棄する日本語フォント。</summary>
        private readonly Font _font;

        /// <summary>操作結果やエラーを表示する欄。</summary>
        private readonly Label _message;

        /// <summary>履歴ごとの ToolkitScreen を取り付ける親要素。</summary>
        internal VisualElement Pages { get; }

        /// <summary>地図による West の Run 取得を切り替える入力。</summary>
        internal Toggle Map { get; }

        /// <summary>クエストによる East の Hold 取得を切り替える入力。</summary>
        internal Toggle Pin { get; }

        /// <summary>現在地の反対側の港に移動するボタン。</summary>
        internal Button Travel { get; }

        /// <summary>共通音声を試すボタン。</summary>
        internal Button Bell { get; }

        /// <summary>現在のプレイを終了するか、新しいセッションを開始するボタン。</summary>
        internal Button End { get; }

        /// <summary>シーンを取得せずに保持元を表示する一覧。</summary>
        internal SceneLedger Ledger { get; }

        /// <summary>既存の UXML から操作部品を取得し、画面サイズの変更を監視する。</summary>
        internal HarborPanel(VisualElement document, Camera camera)
        {
            _camera = camera;
            _root = document.Q("harbor");
            _world = _root.Q("world");
            _sea = _root.Q("sea");
            _message = _root.Q<Label>("message");
            Pages = _root.Q("pages");
            Map = _root.Q<Toggle>("map");
            Pin = _root.Q<Toggle>("pin");
            Travel = _root.Q<Button>("travel");
            Bell = _root.Q<Button>("bell");
            End = _root.Q<Button>("end");
            Ledger = new SceneLedger(_root);

            _font = Font.CreateDynamicFontFromOSFont(new[]
            {
                "Yu Gothic UI", "Hiragino Sans", "Noto Sans CJK JP", "Meiryo", "Arial"
            }, 16);
            _root.style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromFont(_font));
            _root.RegisterCallback<GeometryChangedEvent>(Resize);
            _sea.RegisterCallback<GeometryChangedEvent>(FrameWorld);
        }

        /// <summary>モーダルへの回答を妨げずに、ワールド操作と終了だけを止める。</summary>
        internal void BeginOperation()
        {
            _world.SetEnabled(false);
            End.SetEnabled(false);
            Report("");
        }

        /// <summary>値変更イベントを再発行せずにボタン、地名、保持一覧を同期する。</summary>
        /// <param name="session">反映するプレイ。解放後は null を渡す。</param>
        internal void ShowSession(HarborSession session)
        {
            bool running = session != null;
            End.SetEnabled(true);
            End.text = running ? "終了して解放" : "もう一度開始";
            _world.SetEnabled(running);
            Map.SetValueWithoutNotify(session?.ShowingWest == true);
            Pin.SetValueWithoutNotify(session?.KeepingEast == true);
            Travel.text = session?.InEast == false ? "東港へ移動" : "西港へ移動";

            _root.EnableInClassList("running", running);
            _root.Q("closed").style.display = running ? DisplayStyle.None : DisplayStyle.Flex;
            _root.Q<Label>("east").text = session?.InEast == true ? "東港　現在地" : "東港";
            _root.Q<Label>("west").text = session?.InEast == false ? "西港　現在地" : "西港";
            Ledger.Refresh(session?.Host.Runtime);
        }

        /// <summary>前の操作結果を新しいメッセージで置き換える。</summary>
        internal void Report(string message) => _message.text = message;

        /// <summary>横幅に応じてパネルの位置と保持一覧の段組みを選択する。</summary>
        private void Resize(GeometryChangedEvent change)
        {
            float width = change.newRect.width;
            _root.EnableInClassList("narrow", width < 900);
            _root.EnableInClassList("paired", width >= 660 && width < 900);
        }

        /// <summary>海の領域に両方の島が入るように正投影カメラを調整する。</summary>
        private void FrameWorld(GeometryChangedEvent change)
        {
            var area = change.newRect;
            var size = _root.worldBound.size;
            if (!(area.width > 0 && area.height > 0 && size.x > 0 && size.y > 0)) return;

            float height = area.height / size.y;
            _camera.rect = new Rect(0, 1 - height, area.width / size.x, height);
            _camera.orthographicSize = Mathf.Max(9.2f, 13.5f * area.height / area.width);
            PlaceLabel("east", (float)HarborSession.East.X);
            PlaceLabel("west", (float)HarborSession.West.X);
        }

        /// <summary>港の中央に横位置を揃え、桟橋の手前に地名を置く。</summary>
        private void PlaceLabel(string id, float x)
        {
            var port = _root.Q<Label>(id);
            var center = _camera.WorldToViewportPoint(new Vector3(x, 0, 0));
            var front = _camera.WorldToViewportPoint(new Vector3(x, -1, -7.5f));
            port.style.left = Length.Percent(center.x * 100);
            port.style.top = Length.Percent((1 - front.y) * 100);
        }

        /// <summary>サイズ監視を解除し、このパネルが生成したフォントを破棄する。</summary>
        public void Dispose()
        {
            _root.UnregisterCallback<GeometryChangedEvent>(Resize);
            _sea.UnregisterCallback<GeometryChangedEvent>(FrameWorld);
            if (_font) UnityEngine.Object.Destroy(_font);
        }
    }
}
