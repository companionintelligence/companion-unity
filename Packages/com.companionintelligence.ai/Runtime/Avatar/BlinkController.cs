using UnityEngine;

namespace Companion.AI.Avatar
{
    /// <summary>
    /// Blinks the avatar's eyes (<c>eyeBlinkLeft</c> and <c>eyeBlinkRight</c>) every few seconds, at a random interval,
    /// so a still face looks alive. Does nothing on a face without the blink shapes.
    /// </summary>
    public sealed class BlinkController : MonoBehaviour
    {
        [SerializeField] private SkinnedMeshRenderer faceRenderer;
        [SerializeField] private Vector2 intervalSeconds = new Vector2(2.5f, 6f);
        [SerializeField] private float blinkSeconds = 0.16f;

        private int _left = -1, _right = -1;
        private IAvatarBlinkDriver _expressionDriver;
        private float _next;
        private float _leftScale, _rightScale;
        private float _blinkStart = -1f;

        public void Configure(SkinnedMeshRenderer face)
        {
            faceRenderer = face;
            Bind();
        }

        private void Start() => Bind();

        private void Bind()
        {
            _left = _right = -1;
            _expressionDriver = null;
            _blinkStart = -1f;
            if (faceRenderer == null || faceRenderer.sharedMesh == null) return;
            _left = FindShapeIndex(faceRenderer.sharedMesh, Visemes.BlinkLeft);
            _right = FindShapeIndex(faceRenderer.sharedMesh, Visemes.BlinkRight);
            _leftScale = AvatarLipSync.FullWeight(faceRenderer.sharedMesh, _left);
            _rightScale = AvatarLipSync.FullWeight(faceRenderer.sharedMesh, _right);
            _expressionDriver = FindExpressionDriver(faceRenderer.transform);
            _next = Time.time + Random.Range(intervalSeconds.x, intervalSeconds.y);
        }

        private static IAvatarBlinkDriver FindExpressionDriver(Transform current)
        {
            while (current != null)
            {
                foreach (var component in current.GetComponents<MonoBehaviour>())
                    if (component is IAvatarBlinkDriver driver && driver.HasBlink) return driver;
                current = current.parent;
            }
            return null;
        }

        private static int FindShapeIndex(Mesh mesh, string channel)
        {
            if (mesh == null) return -1;
            var names = new string[mesh.blendShapeCount];
            for (int i = 0; i < names.Length; i++) names[i] = mesh.GetBlendShapeName(i);
            return Visemes.FindShapeIndex(names, channel);
        }

        private void Update()
        {
            if (faceRenderer == null || (_left < 0 && _right < 0 && _expressionDriver == null)) return;
            if (_blinkStart < 0f)
            {
                if (Time.time < _next) return;
                _blinkStart = Time.time;
            }

            float t = (Time.time - _blinkStart) / Mathf.Max(0.05f, blinkSeconds);
            float weight = t < 1f ? Mathf.Sin(t * Mathf.PI) : 0f; // close, then open
            if (_expressionDriver != null) _expressionDriver.SetBlink(weight);
            else
            {
                if (_left >= 0) faceRenderer.SetBlendShapeWeight(_left, weight * _leftScale);
                if (_right >= 0) faceRenderer.SetBlendShapeWeight(_right, weight * _rightScale);
            }
            if (t >= 1f)
            {
                _blinkStart = -1f;
                _next = Time.time + Random.Range(intervalSeconds.x, intervalSeconds.y);
            }
        }
    }
}
