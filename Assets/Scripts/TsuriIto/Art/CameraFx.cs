using UnityEngine;

namespace TsuriIto
{
    /// <summary>
    /// カメラの演出：水の中でゆったり漂う揺れ ＋ 大物を捕まえたときの画面ゆれ ＋ ズームのパンチ。
    /// 照準はカメラの向き（rotation）から決まるので、ゆらすのは位置と画角だけにする。
    /// </summary>
    public class CameraFx : MonoBehaviour
    {
        Camera cam;
        Vector3 basePos;
        float baseFov;
        float shake, punch;

        void Start()
        {
            cam = GetComponent<Camera>();
            basePos = transform.localPosition;
            baseFov = cam.fieldOfView;
        }

        /// <summary>画面をゆらす（0.2 = 小、1 = 大）</summary>
        public void Shake(float amount) => shake = Mathf.Max(shake, amount);
        /// <summary>一瞬ズームする（+ でズームイン）</summary>
        public void Punch(float amount) => punch = amount;
        /// <summary>ゆれ・ズームを止める</summary>
        public void ResetFx() { shake = 0; punch = 0; Rumble = 0; }
        /// <summary>ずっと続く小さなゆれ（イワシの大群のあいだ）。0 = なし</summary>
        public float Rumble;   // カメラは傾けない（照準の計算がカメラの向きを使うため）

        void LateUpdate()
        {
            float t = Time.time;
            var bob = new Vector3(Mathf.Sin(t * 0.35f) * 0.06f, Mathf.Sin(t * 0.5f) * 0.05f, 0);
            float sh = Mathf.Max(shake, Rumble);
            var jitter = sh > 0 ? new Vector3(Mathf.PerlinNoise(t * 30f, 0) - 0.5f, Mathf.PerlinNoise(0, t * 30f) - 0.5f, 0) * sh * 0.5f : Vector3.zero;
            transform.localPosition = basePos + bob + jitter;

            shake = Mathf.MoveTowards(shake, 0, Time.deltaTime * 1.8f);
            punch = Mathf.MoveTowards(punch, 0, Time.deltaTime * 8f);
            cam.fieldOfView = baseFov - punch * 6f;
        }
    }
}
