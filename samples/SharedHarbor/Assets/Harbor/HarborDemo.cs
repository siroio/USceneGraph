using System;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UIElements;
using USceneGraph.Unity;

namespace SharedHarbor
{
    /// <summary>Bootstrap から港のセッションを開始し、ワールド操作と画面遷移を同じホストに接続する。</summary>
    /// <remarks>Bootstrap は一度だけ読み込み、各港はカタログから取得する。</remarks>
    [RequireComponent(typeof(UIDocument))]
    public sealed class HarborDemo : MonoBehaviour
    {
        /// <summary>港、共通地形、音声、画面と区画の定義をまとめたカタログ。</summary>
        [SerializeField] private SceneCatalogAsset catalog;

        /// <summary>操作パネルを除いた領域に二つの島を映すカメラ。</summary>
        [SerializeField] private Camera harborCamera;

        /// <summary>セッションを再開しても使い続ける表示と入力部品。</summary>
        private HarborPanel _panel;

        /// <summary>地図の切り替えや転送が重複するのを防ぐフラグ。画面遷移の待機には使わない。</summary>
        private bool _changingWorld;

        /// <summary>起動中またはプレイ中のセッション。終了して解放すると null に戻る。</summary>
        public HarborSession Session { get; private set; }

        /// <summary>UI のイベントを一度だけ登録し、初回のプレイを開始する。</summary>
        private void Start()
        {
            var document = GetComponent<UIDocument>();
            _panel = new HarborPanel(document.rootVisualElement, harborCamera);
            _panel.Map.RegisterValueChangedCallback(change => ChangeWorld(() => Session.SetMapAsync(change.newValue)));
            _panel.Pin.RegisterValueChangedCallback(change => ChangeWorld(() => Session.SetReturnPointAsync(change.newValue)));
            _panel.Travel.clicked += () => ChangeWorld(Session.MoveAsync);
            _panel.Bell.clicked += Ring;
            _panel.End.clicked += () => ChangeWorld(Session == null ? BeginAsync : StopAsync);
            ChangeWorld(BeginAsync);
        }

        /// <summary>先読みなど、ボタン操作の後に完了する処理も保持一覧に反映する。</summary>
        private void Update() => _panel?.Ledger.Refresh(Session?.Host.Runtime);

        /// <summary>ワールドの準備後にホームを開き、失敗時には途中まで取得したシーンを返却する。</summary>
        private async Task BeginAsync()
        {
            var session = new HarborSession(catalog);
            Session = session;
            try
            {
                await session.StartAsync();
                var screens = new HarborScreens(session, catalog, _panel.Pages, _panel.Report);
                await screens.StartAsync();

                var terrain = session.Host.Runtime.Explain("Terrain");
                Debug.Log($"Shared Harbor　Terrain の保持数 {terrain.Owners.Count}　状態 {terrain.Phase}");
            }
            catch
            {
                await StopAsync();
                throw;
            }
        }

        /// <summary>画面、ワールド、常駐音を閉じてから、再開できる状態に戻す。</summary>
        private async Task StopAsync()
        {
            await Session.DisposeAsync();
            Session = null;
        }

        /// <summary>共有サービスを呼び出し、音声シーンがまだ使えない場合はその旨を表示する。</summary>
        private void Ring()
        {
            _panel.Report(Session.Ring()
                ? "Audio の共有サービスから鐘を鳴らしました。"
                : "音声シーンの準備中です。");
        }

        /// <summary>ワールド操作だけを直列化し、成功時も失敗時も実際の取得状態から UI を復元する。</summary>
        /// <param name="action">開始、移動、取得の切り替え、または終了処理。</param>
        private async void ChangeWorld(Func<Task> action)
        {
            if (_changingWorld) return;

            _changingWorld = true;
            _panel.BeginOperation();
            try
            {
                await action();
            }
            catch (Exception error)
            {
                if (this) _panel.Report(error.Message);
                Debug.LogException(error);
            }
            finally
            {
                _changingWorld = false;
                if (this) _panel.ShowSession(Session);
            }
        }

        /// <summary>表示資源を破棄し、アプリ終了以外のシーン切り替えでもセッションを回収する。</summary>
        private async void OnDestroy()
        {
            _panel?.Dispose();
            if (Session == null || Application.exitCancellationToken.IsCancellationRequested) return;

            try
            {
                await StopAsync();
            }
            catch (Exception error)
            {
                Debug.LogException(error);
            }
        }
    }
}
