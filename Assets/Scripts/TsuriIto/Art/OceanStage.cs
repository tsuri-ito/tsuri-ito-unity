using System.Collections.Generic;
using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// 手作りの海（段ボールのジオラマ）を組み立てる。カメラは原点から +Z を見る。
    /// 奥の壁、砂の床、ゆれる海藻、岩、のぼる泡、手前の段ボールの額縁。
    /// </summary>
    public class OceanStage : MonoBehaviour
    {
        public Camera Cam { get; private set; }

        class Sway { public Transform t; public float speed, amp, phase; }
        readonly List<Sway> sways = new List<Sway>();
        readonly List<Transform> bubbles = new List<Transform>();
        readonly List<float> bubbleSpeed = new List<float>();

        public void Build()
        {
            // カメラ
            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            camGo.transform.SetParent(transform, false);
            camGo.transform.position = new Vector3(0, 0.3f, 0);
            Cam = camGo.AddComponent<Camera>();
            Cam.fieldOfView = 60f;
            Cam.nearClipPlane = 0.1f;
            Cam.farClipPlane = 100f;
            Cam.clearFlags = CameraClearFlags.SolidColor;
            Cam.backgroundColor = new Color(0.12f, 0.28f, 0.48f);
            camGo.AddComponent<AudioListener>();

            // 奥の壁
            var back = CardboardArt.Card("Backdrop", CardboardArt.OceanBackdrop(), new Vector2(90, 46), transform, 0f);
            back.transform.position = new Vector3(0, 2f, 34f);

            // 床（砂）
            var floor = CardboardArt.Card("Sand", CardboardArt.Sand(), new Vector2(90, 34), transform, 0f);
            floor.transform.position = new Vector3(0, -5.6f, 17f);
            floor.transform.rotation = Quaternion.Euler(90, 0, 0);
            floor.GetComponent<Renderer>().sharedMaterial.mainTextureScale = new Vector2(6, 3);

            var rng = new System.Random(42);
            float R(float a, float b) => a + (float)rng.NextDouble() * (b - a);

            // 岩
            Color[] rockColors = { new Color(0.45f, 0.42f, 0.48f), new Color(0.55f, 0.48f, 0.42f), new Color(0.38f, 0.40f, 0.45f) };
            for (int i = 0; i < 9; i++)
            {
                float z = R(12, 32);
                var rock = CardboardArt.Card("Rock", CardboardArt.Rock(rockColors[i % 3], i), new Vector2(R(3, 8), R(2, 4)), transform);
                rock.transform.position = new Vector3(R(-26, 26), -5.6f + rock.transform.localScale.y * 0.5f - 0.05f, z);
            }

            // 海藻・サンゴ（根元を軸にゆれる）
            Color[] weedColors = { new Color(0.25f, 0.62f, 0.32f), new Color(0.40f, 0.72f, 0.30f), new Color(0.90f, 0.45f, 0.50f), new Color(0.18f, 0.50f, 0.42f) };
            for (int i = 0; i < 26; i++)
            {
                float z = i < 6 ? R(5, 8) : R(10, 32);
                var pivot = new GameObject("WeedPivot").transform;
                pivot.SetParent(transform, false);
                pivot.position = new Vector3(z < 9 ? (i % 2 == 0 ? -1 : 1) * R(4, 7) : R(-28, 28), -5.6f, z);
                float h = R(3, z < 9 ? 5 : 9);
                var weed = CardboardArt.Card("Seaweed", CardboardArt.Seaweed(weedColors[rng.Next(weedColors.Length)], i), new Vector2(h * 0.28f, h), pivot);
                weed.transform.localPosition = new Vector3(0, h * 0.5f, 0);
                sways.Add(new Sway { t = pivot, speed = R(0.6f, 1.3f), amp = R(4, 10), phase = R(0, 6) });
            }

            // 泡
            var bubbleTex = CardboardArt.Circle(new Color(0.85f, 0.95f, 1f, 0.0f), new Color(0.95f, 1f, 1f, 1f), 0.25f);
            for (int i = 0; i < 30; i++)
            {
                var b = CardboardArt.Card("Bubble", bubbleTex, Vector2.one * R(0.15f, 0.45f), transform, 0.5f);
                b.transform.position = new Vector3(R(-25, 25), R(-6, 10), R(8, 30));
                bubbles.Add(b.transform);
                bubbleSpeed.Add(R(0.6f, 1.6f));
            }

            // 手前の額縁（ジオラマの箱のふち）
            BuildFrame(3f, CardboardArt.CardboardDark);
        }

        void BuildFrame(float z, Color color)
        {
            var tex = new Texture2D(4, 4);
            var px = new Color[16];
            for (int i = 0; i < 16; i++) px[i] = color;
            tex.SetPixels(px); tex.Apply();
            float hh = z * Mathf.Tan(Cam.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float hw = hh * 16f / 9f + 1f;
            float th = 0.12f;
            var top = CardboardArt.Card("FrameTop", tex, new Vector2(hw * 2, th), transform, 0f);
            top.transform.position = Cam.transform.position + new Vector3(0, hh - th * 0.4f, z);
            var bottom = CardboardArt.Card("FrameBottom", tex, new Vector2(hw * 2, th), transform, 0f);
            bottom.transform.position = Cam.transform.position + new Vector3(0, -hh + th * 0.4f, z);
        }

        /// <summary>深さ z での、画面の端の x（魚の出入り位置に使う）</summary>
        public static float HalfWidthAt(float z, float aspect = 16f / 9f) => z * Mathf.Tan(30f * Mathf.Deg2Rad) * aspect;

        void Update()
        {
            float t = Time.time;
            foreach (var s in sways) s.t.localRotation = Quaternion.Euler(0, 0, Mathf.Sin(t * s.speed + s.phase) * s.amp);
            for (int i = 0; i < bubbles.Count; i++)
            {
                var b = bubbles[i];
                var p = b.position;
                p.y += bubbleSpeed[i] * Time.deltaTime;
                p.x += Mathf.Sin(t * 2f + i) * 0.003f;
                if (p.y > 12f) p.y = -6f;
                b.position = p;
                if (Cam != null) b.rotation = Cam.transform.rotation;
            }
        }
    }
}
