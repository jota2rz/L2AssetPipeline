using UnityEngine;

namespace L2.Rendering
{
    /// <summary>Advances URP <c>_BaseMap</c> through an AnimNext PNG ring (P6.3-01).</summary>
    [DisallowMultipleComponent]
    public sealed class L2TextureAnimPlayer : MonoBehaviour
    {
        public Texture2D[] frames;
        public float minFrameRate;
        public float maxFrameRate;

        Material _material;
        int _frameIndex;
        float _accum;

        void Awake()
        {
            var renderer = GetComponent<Renderer>();
            if (renderer != null)
                _material = renderer.material;
        }

        void OnDestroy()
        {
            if (_material != null)
                Destroy(_material);
        }

        void Update()
        {
            if (_material == null || frames == null || frames.Length == 0)
                return;

            float rate = maxFrameRate > 0.01f
                ? maxFrameRate
                : (minFrameRate > 0.01f ? minFrameRate : 15f);
            _accum += Time.deltaTime;
            float step = 1f / rate;
            while (_accum >= step)
            {
                _accum -= step;
                _frameIndex = (_frameIndex + 1) % frames.Length;
                _material.SetTexture("_BaseMap", frames[_frameIndex]);
            }
        }
    }
}
