# 更新履歴

## 1.0.0-rc.6

- 同じプレイヤーが複数の通信経路を使っても、最後の退出までその人のシーンを保持できます。準備報告はラウンドごとに集計します。
- Netcode for GameObjects と EOS ロビーの任意連携を追加しました。ゲーム側の認証済み ID で両者を結び付けられます。
- [SceneTimeline](Documentation~/multiplayer.md) を追加しました。予測を巻き戻して再計算し、確定した tick だけを実際のシーンに反映できます。
- Roslyn の USG004 で、ライフサイクル内の確定処理や通信由来の解放待ちも検出します。

## 1.0.0-rc.5

- `SceneCatalogAsset.CreateHost()` と `UnitySceneHost.Root` から起動・先読みを呼び出せます。`SceneScope.RunAsync` と `HoldAsync` の理由を省くと、呼び出し元の名前が記録されます。
- 共有中のシーンを同期的に取得できる場合は `ValueTask<SceneLease>` を使って割り当てを減らしました。従来の `AcquireAsync` の引数と戻り値は変わりません。
- Tools メニューからアクティブシーンに `SceneEntry` を作成できます。既存のルートは `Content` の下に移し、一度の Undo で元に戻せます。
- Scene Graph で直接の保持件数と起点からの経路を区別できます。Scene Graph と Navigation Graph に検索ショートカットを追加しました。
- Navigation Graph で親セッションの見出しが消える問題と、長い ID が隣の画面や「表示」ボタンに重なる問題を修正しました。名前の全体はツールチップで確認できます。
- 新しい取得メソッドも Roslyn の USG004・USG006 で検査できます。
- パッケージに [MIT ライセンス](LICENSE.md) を同梱しました。
