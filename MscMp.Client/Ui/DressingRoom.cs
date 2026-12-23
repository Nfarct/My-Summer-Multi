using UnityEngine;
using MscMp.Client.Game;

namespace MscMp.Client.Ui
{
    internal sealed class DressingRoom : MonoBehaviour
    {
        private RenderTexture _texture;
        private GameObject _model;
        private Camera _view;
        private int _key = -1;
        private const int Layer = 31;

        internal void Draw(byte model, byte outfit, byte tint, int id)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (_view == null)
            {
                transform.position = new Vector3(0, 4000, 0);
                _texture = new RenderTexture(300, 480, 16);
                _view = gameObject.AddComponent<Camera>();
                _view.enabled = false;
                _view.clearFlags = CameraClearFlags.SolidColor;
                _view.backgroundColor = new Color(.12f, .14f, .17f);
                _view.orthographic = true;
                _view.orthographicSize = 1.05f;
                _view.farClipPlane = 7;
                _view.cullingMask = 1 << Layer;
                _view.targetTexture = _texture;
                var lamp = gameObject.AddComponent<Light>();
                lamp.type = LightType.Point;
                lamp.range = 6; lamp.intensity = 1.4f; lamp.cullingMask = 1 << Layer;
            }
            int key = model | (outfit << 8) | (tint << 16);
            if (_model == null || key != _key)
            {
                if (_model != null) { _model.SetActive(false); Destroy(_model); }
                _model = RemotePlayerManager.Preview(model, outfit, tint, id);
                _model.transform.SetParent(transform, false);
                _model.transform.localPosition = new Vector3(0, -.63f, 2.4f);
                _model.transform.localRotation = Quaternion.Euler(0, 165, 0);
                foreach (var t in _model.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = Layer;
                _key = key;
                _view.Render();
            }
            GUI.DrawTexture(new Rect(395, 20, 225, 360), _texture);
        }

        internal void Close() { gameObject.SetActive(false); Destroy(gameObject); }
        private void OnDestroy()
        {
            if (_view != null) _view.targetTexture = null;
            if (_texture != null) { _texture.Release(); Destroy(_texture); }
        }
    }
}
