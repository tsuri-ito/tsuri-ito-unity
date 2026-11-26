using TsuriIto.Net;
using UnityEngine;

namespace TsuriIto
{
    public enum SessionMode { Title, Solo, Host, Client }

    /// <summary>
    /// ゲーム全体の進行役。モード（ひとり／ホスト／ゲスト）に応じて、
    /// GameSimulation を自分で動かすか、ホストからのスナップショットを表示するかを切り替える。
    /// </summary>
    public class GameSession : MonoBehaviour
    {
        public SessionMode Mode { get; private set; } = SessionMode.Title;
        public OceanStage Stage { get; private set; }
        public GameView View { get; private set; }
        public AimInput Aim { get; private set; }
        public GameSimulation Sim { get; private set; }
        public LanHost Host { get; private set; }
        public LanClient Client { get; private set; }
        public GameHud Hud { get; private set; }

        public string PlayerName = "";

        /// <summary>今表示している状態（ホスト・ひとり = 自分の計算結果、ゲスト = 受け取ったもの）</summary>
        public WorldState State => Mode == SessionMode.Client ? Client?.State : Sim?.State;
        public int LocalPlayerId => Mode == SessionMode.Client ? (Client?.PlayerId ?? -1) : 0;

        WorldState showing;   // 前のフレームで表示した状態（切り替わったら表示を作り直す）

        void Show(WorldState s, bool interpolate)
        {
            if (s != showing) { View.Clear(); showing = s; }
            View.Apply(s, interpolate);
        }

        // タイトル画面の背景で魚を泳がせるための計算（誰も撃たない）
        GameSimulation attract;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (FindAnyObjectByType<GameSession>() != null) return;
            // サンプルシーンのカメラ・ライトはこちらで用意するので消す
            foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
            new GameObject("TsuriIto").AddComponent<GameSession>();
        }

        void Awake()
        {
            Application.targetFrameRate = 120;
            PlayerName = PlayerPrefs.GetString("playerName", System.Environment.UserName);

            Stage = new GameObject("Ocean").AddComponent<OceanStage>();
            Stage.transform.SetParent(transform, false);
            Stage.Build();

            View = new GameObject("View").AddComponent<GameView>();
            View.transform.SetParent(transform, false);
            View.Cam = Stage.Cam;
            View.EventReceived += OnGameEvent;

            Aim = gameObject.AddComponent<AimInput>();
            Aim.Cam = Stage.Cam;
            Hud = gameObject.AddComponent<GameHud>();
            Hud.Session = this;
            gameObject.AddComponent<DevTools>().Session = this;

            attract = new GameSimulation();
            attract.Origin = Stage.Cam.transform.position;
        }

        // ---------------------------------------------------------------- モード切り替え
        public void StartSolo()
        {
            Cleanup();
            Mode = SessionMode.Solo;
            Sim = NewSim();
            Sim.AddPlayer(0, PlayerName);
            Sim.StartRound();
        }

        public void CreateRoom()
        {
            Cleanup();
            try
            {
                Sim = NewSim();
                Sim.AddPlayer(0, PlayerName);
                Host = new LanHost(Sim, $"{PlayerName}の海");
                Mode = SessionMode.Host;
            }
            catch (System.Exception e)
            {
                Hud.Toast("ルームを作れません: " + e.Message);
                Cleanup();
            }
        }

        public void SearchRooms()
        {
            Cleanup();
            Client = new LanClient();
            Mode = SessionMode.Client;
        }

        public void JoinRoom(RoomInfo room, string code) => Client?.Join(room, PlayerName, code);

        /// <summary>ホストがラウンドを始める（ロビー・リザルトから）</summary>
        public void HostStartRound() { if (Sim != null && Mode != SessionMode.Client) Sim.StartRound(); }

        public void BackToTitle()
        {
            Cleanup();
            Mode = SessionMode.Title;
        }

        GameSimulation NewSim() => new GameSimulation { Origin = Stage.Cam.transform.position };

        void Cleanup()
        {
            Host?.Dispose(); Host = null;
            Client?.Dispose(); Client = null;
            Sim = null;
            showing = null;
            PlayerPrefs.SetString("playerName", PlayerName);
        }

        void OnDestroy() => Cleanup();
        void OnApplicationQuit() => Cleanup();

        // ---------------------------------------------------------------- 毎フレーム
        void Update()
        {
            float dt = Time.deltaTime;
            View.LocalAim = Aim.AimDirection;

            switch (Mode)
            {
                case SessionMode.Title:
                    attract.Tick(dt);
                    View.LocalPlayerId = -1;
                    Show(attract.State, false);
                    break;

                case SessionMode.Solo:
                case SessionMode.Host:
                    if (Aim.FireDown && !Hud.MenuOpen && !DevTools.IsOpen && Sim.Fire(0, Aim.AimDirection)) Aim.LedPulse();
                    Sim.SetAim(0, Aim.AimDirection);
                    Sim.Tick(dt);
                    Host?.Update(dt);
                    View.LocalPlayerId = 0;
                    Show(Sim.State, false);
                    break;

                case SessionMode.Client:
                    Client.SetAim(Aim.AimDirection);
                    if (Aim.FireDown && !Hud.MenuOpen && !DevTools.IsOpen && Client.PlayerId >= 0) { Client.Fire(); Aim.LedPulse(); }
                    Client.Update(dt);
                    View.LocalPlayerId = Client.PlayerId;
                    if (Client.HasSnapshot) Show(Client.State, true);
                    else Show(attract.State, false);
                    if (!Client.HasSnapshot) attract.Tick(dt);
                    break;
            }
        }

        void OnGameEvent(GameEvent e)
        {
            Hud.OnGameEvent(e);
            if (e.Type == GameEventType.Catch && e.Player == LocalPlayerId) Aim.LedBlink(e.Points >= 1000 ? 5 : 2);
        }
    }
}
