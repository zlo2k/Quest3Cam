using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace QuestCam.UI
{
    /// <summary>
    /// Controller ray -> world-space UGUI canvas pointer.
    /// The ray is intersected with the canvas plane, converted to screen space of the
    /// XR camera and then forwarded to the GraphicRaycaster, which is what UGUI expects.
    /// </summary>
    public class XrUiPointer : MonoBehaviour
    {
        public Canvas Canvas;
        public Camera EventCamera;
        public OVRInput.Controller Controller = OVRInput.Controller.RTouch;
        public float MaxDistance = 6f;
        public float RayWidth = 0.004f;
        public GameObject Reticle;

        private GraphicRaycaster _raycaster;
        private PointerEventData _data;
        private readonly System.Collections.Generic.List<RaycastResult> _hits = new();
        private GameObject _pressedTarget;
        private GameObject _hover;
        private bool _wasPressed;
        private LineRenderer _line;
        private Transform _anchor;

        public static XrUiPointer Create(Transform parent, string name, OVRInput.Controller controller,
            Canvas canvas, Camera eventCamera)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var pointer = go.AddComponent<XrUiPointer>();
            pointer.Controller = controller;
            pointer.Canvas = canvas;
            pointer.EventCamera = eventCamera;
            pointer.BuildVisuals();
            return pointer;
        }

        private void BuildVisuals()
        {
            _line = gameObject.AddComponent<LineRenderer>();
            _line.positionCount = 2;
            _line.startWidth = RayWidth;
            _line.endWidth = RayWidth * 0.4f;
            _line.material = new Material(Shader.Find("Sprites/Default"));
            _line.startColor = new Color(1f, 1f, 1f, 0.35f);
            _line.endColor = new Color(1f, 1f, 1f, 0.08f);
            _line.useWorldSpace = true;
            _line.enabled = false;

            Reticle = new GameObject("Reticle");
            Reticle.transform.SetParent(transform, false);
            var mesh = Reticle.AddComponent<MeshFilter>();
            mesh.sharedMesh = BuildDiscMesh(0.012f, 24);
            var mr = Reticle.AddComponent<MeshRenderer>();
            var mat = new Material(Shader.Find("Sprites/Default"));
            mat.color = new Color(1f, 1f, 1f, 0.85f);
            mr.material = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            Reticle.SetActive(false);
        }

        private static Mesh BuildDiscMesh(float radius, int segments)
        {
            var m = new Mesh { name = "ReticleDisc" };
            var verts = new Vector3[segments + 1];
            var tris = new int[segments * 3];
            verts[0] = Vector3.zero;
            for (int i = 0; i < segments; i++)
            {
                float a = (float)i / segments * Mathf.PI * 2f;
                verts[i + 1] = new Vector3(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius, 0f);
            }
            for (int i = 0; i < segments; i++)
            {
                tris[i * 3] = 0;
                tris[i * 3 + 1] = i + 1;
                tris[i * 3 + 2] = (i + 1) % segments + 1;
            }
            m.vertices = verts;
            m.triangles = tris;
            m.RecalculateNormals();
            return m;
        }

        public void SetAnchor(Transform anchor)
        {
            _anchor = anchor;
            if (anchor != null) transform.SetPositionAndRotation(anchor.position, anchor.rotation);
        }

        private void Update()
        {
            if (Canvas == null || EventCamera == null) return;
            if (Canvas.gameObject.activeInHierarchy == false)
            {
                Hide();
                return;
            }

            if (_anchor != null)
                transform.SetPositionAndRotation(_anchor.position, _anchor.rotation);

            if (_raycaster == null) _raycaster = Canvas.GetComponent<GraphicRaycaster>();
            if (_raycaster == null) return;

            Ray ray = new Ray(transform.position, transform.forward);
            var canvasRect = (RectTransform)Canvas.transform;

            // Intersect the controller ray with the canvas plane.
            var plane = new Plane(canvasRect.forward, canvasRect.position);
            if (!plane.Raycast(ray, out float enter) || enter > MaxDistance)
            {
                Hide();
                return;
            }

            Vector3 hitPoint = ray.GetPoint(enter);
            Vector3 local = canvasRect.InverseTransformPoint(hitPoint);
            var rect = canvasRect.rect;
            bool inside = local.x >= rect.xMin && local.x <= rect.xMax &&
                          local.y >= rect.yMin && local.y <= rect.yMax;

            ShowRay(hitPoint);

            if (!inside)
            {
                ClearHover();
                return;
            }

            Vector3 screen = EventCamera.WorldToScreenPoint(hitPoint);
            if (screen.z < 0f)
            {
                ClearHover();
                return;
            }

            _data ??= new PointerEventData(EventSystem.current);
            _data.position = screen;
            _data.delta = Vector2.zero;
            _data.scrollDelta = Vector2.zero;
            _data.button = PointerEventData.InputButton.Left;

            _hits.Clear();
            _raycaster.Raycast(_data, _hits);

            GameObject target = null;
            if (_hits.Count > 0)
            {
                for (int i = 0; i < _hits.Count; i++)
                {
                    if (_hits[i].gameObject.activeInHierarchy)
                    {
                        target = _hits[i].gameObject;
                        break;
                    }
                }
            }

            UpdateHover(target);
            UpdatePress(target);
        }

        private void ShowRay(Vector3 hitPoint)
        {
            if (_line == null) return;
            Vector3 start = transform.position;
            _line.enabled = true;
            _line.SetPosition(0, start);
            _line.SetPosition(1, hitPoint);

            if (Reticle != null)
            {
                Reticle.SetActive(true);
                Reticle.transform.position = hitPoint + (transform.position - hitPoint).normalized * 0.005f;
                Reticle.transform.rotation = Quaternion.LookRotation(transform.forward);
            }
        }

        private void Hide()
        {
            if (_line != null) _line.enabled = false;
            if (Reticle != null) Reticle.SetActive(false);
            ClearHover();
        }

        private void UpdateHover(GameObject target)
        {
            if (_hover == target) return;
            if (_hover != null && _data != null)
                ExecuteEvents.ExecuteHierarchy(_hover, _data, ExecuteEvents.pointerExitHandler);
            _hover = target;
            if (_hover != null && _data != null)
                ExecuteEvents.ExecuteHierarchy(_hover, _data, ExecuteEvents.pointerEnterHandler);
        }

        private void UpdatePress(GameObject target)
        {
            // Only the index trigger clicks UI: A/B/X/Y are reserved for global shortcuts,
            // otherwise one press would both click a button and fire the shortcut.
            bool pressed = OVRInput.Get(OVRInput.RawButton.RIndexTrigger, Controller) ||
                           OVRInput.Get(OVRInput.RawButton.LIndexTrigger, Controller);

            if (pressed && !_wasPressed)
            {
                if (target != null && _data != null)
                    _pressedTarget = ExecuteEvents.ExecuteHierarchy(target, _data, ExecuteEvents.pointerDownHandler);
            }
            else if (!pressed && _wasPressed)
            {
                if (_pressedTarget != null && _data != null)
                {
                    ExecuteEvents.Execute(_pressedTarget, _data, ExecuteEvents.pointerUpHandler);
                    if (target != null && ExecuteEvents.GetEventHandler<IPointerClickHandler>(target) == _pressedTarget)
                        ExecuteEvents.Execute(_pressedTarget, _data, ExecuteEvents.pointerClickHandler);
                    _pressedTarget = null;
                }
            }
            _wasPressed = pressed;
        }

        private void ClearHover()
        {
            if (_hover != null && _data != null)
                ExecuteEvents.ExecuteHierarchy(_hover, _data, ExecuteEvents.pointerExitHandler);
            _hover = null;
            if (_pressedTarget != null && _data != null)
                ExecuteEvents.Execute(_pressedTarget, _data, ExecuteEvents.pointerUpHandler);
            _pressedTarget = null;
        }
    }
}
