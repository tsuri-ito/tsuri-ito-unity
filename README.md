# tsuri-ito-unity

マグロ銃（自作の銃型コントローラー）で網を撃って魚を捕る、段ボール風 3D シューティング。Unity 6000.3.28f1 / URP。
アトラクション用の流れ（タイトル → 銃合わせ → ゲーム 30 秒 → リザルト → ありがとう）。ひとり・二丁拳銃・ふたり対戦（1 台の Mac）・同じ Wi-Fi での対戦に対応。展示の API につなぐことも、サーバーなしで動かすこともできる。銃が無くてもマウスで遊べる。

| ドキュメント | 内容 |
|---|---|
| [docs/architecture.md](docs/architecture.md) | **エンジニア向け**: どこに何があって、どの処理をどこでどう動かしているか（コードの地図） |
| [docs/setup.md](docs/setup.md) | **最初に読む**: 開き方・ビルド・銃のつなぎ方・ファームの書き込み・対戦の設定・トラブル対応 |
| [docs/game-design.md](docs/game-design.md) | ゲームの企画・ルール・コードの構成 |
| [docs/hardware-reference.md](docs/hardware-reference.md) | マグロ銃とドングルのデータ形式・照準の計算 |
| [docs/server-integration.md](docs/server-integration.md) | 展示の API（ステーション）・サーバーの受け皿・送受信するデータ |

すぐ試すなら: Unity Hub でこのフォルダを開き、`Assets/Scenes/SampleScene.unity` で ▶ Play。
