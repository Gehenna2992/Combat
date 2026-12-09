using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed class CombatManualImageWindow : EditorWindow
    {
        [SerializeField] string imagePath, caption;
        [SerializeField] float zoom = 1;
        [SerializeField] bool fit = true;
        CombatManualImageAsset imageAsset;
        Image picture;
        ScrollView scroll;
        Label zoomLabel;

        public static CombatManualImageWindow Open(string absolutePath, string description)
        {
            var window = GetWindow<CombatManualImageWindow>();
            window.imagePath = absolutePath; window.caption = description; window.fit = true;
            window.CreateGUI(); window.Show(); CombatWindowControls.Restore(window); window.Focus(); return window;
        }

        void OnDisable() { imageAsset?.Dispose(); imageAsset = null; }

        public void CreateGUI()
        {
            imageAsset?.Dispose(); imageAsset = null;
            rootVisualElement.Clear(); minSize = new Vector2(480, 320);
            titleContent = new GUIContent("手册图片查看");
            rootVisualElement.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.17f, .17f, .17f) : new Color(.98f, .98f, .98f);
            var toolbar = new Toolbar(); toolbar.style.height = StyleKeyword.Auto; toolbar.style.flexWrap = Wrap.Wrap;
            toolbar.Add(new ToolbarButton(() => { fit = true; FitToViewport(); }) { text = "适应窗口", name = "手册图片适应窗口" });
            toolbar.Add(new ToolbarButton(() => SetZoom(1)) { text = "100%", name = "手册图片原始大小" });
            toolbar.Add(new ToolbarButton(() => SetZoom(zoom / 1.25f)) { text = "－", name = "手册图片缩小", tooltip = "缩小图片" });
            zoomLabel = ReadableLabel("", 12); zoomLabel.name = "手册图片缩放比例"; toolbar.Add(zoomLabel);
            toolbar.Add(new ToolbarButton(() => SetZoom(zoom * 1.25f)) { text = "＋", name = "手册图片放大", tooltip = "放大图片" });
            CombatWindowControls.Add(this, toolbar);
            rootVisualElement.Add(toolbar);
            var title = ReadableLabel(caption, 13); title.name = "手册放大图片图注";
            title.style.marginLeft = 10; title.style.marginRight = 10; title.style.marginTop = 6; title.style.marginBottom = 6; rootVisualElement.Add(title);
            scroll = new ScrollView(ScrollViewMode.VerticalAndHorizontal) { name = "手册放大图片滚动区" };
            scroll.style.flexGrow = 1; scroll.style.minHeight = 0;
            scroll.contentContainer.style.paddingLeft = 10; scroll.contentContainer.style.paddingRight = 10;
            scroll.contentContainer.style.paddingTop = 10; scroll.contentContainer.style.paddingBottom = 10;
            rootVisualElement.Add(scroll);
            imageAsset = CombatManualImageAsset.LoadFile(imagePath);
            if (imageAsset.Texture)
            {
                picture = new Image { image = imageAsset.Texture, scaleMode = ScaleMode.ScaleToFit, name = "手册放大图片" };
                picture.style.flexShrink = 0; scroll.Add(picture);
                scroll.contentViewport.RegisterCallback<GeometryChangedEvent>(_ => { if (fit) FitToViewport(); });
                scroll.RegisterCallback<WheelEvent>(evt =>
                {
                    if (!evt.ctrlKey && !evt.commandKey) return;
                    SetZoom(zoom * (evt.delta.y < 0 ? 1.1f : 1 / 1.1f)); evt.StopImmediatePropagation();
                }, TrickleDown.TrickleDown);
                ApplyZoom();
            }
            else
            {
                picture = null; scroll.Add(ReadableLabel("图片未能显示：" + imageAsset.Error, 14));
                foreach (var tool in toolbar.Children()) if (tool.name != "窗口控制") tool.SetEnabled(false);
            }
            var hint = ReadableLabel("滚轮滚动 · Ctrl+滚轮缩放 · 使用滚动条查看放大后的细节", 11);
            hint.style.marginLeft = 10; hint.style.marginTop = 4; hint.style.marginBottom = 4; rootVisualElement.Add(hint);
        }

        void FitToViewport()
        {
            if (picture == null || imageAsset == null || !imageAsset.Texture) return;
            float width = scroll.contentViewport.layout.width - 20, height = scroll.contentViewport.layout.height - 20;
            if (width <= 0 || height <= 0 || float.IsNaN(width) || float.IsNaN(height)) return;
            zoom = Mathf.Clamp(Mathf.Min(width / imageAsset.Texture.width, height / imageAsset.Texture.height), .1f, 8);
            ApplyZoom(); scroll.scrollOffset = Vector2.zero;
        }

        void SetZoom(float value) { fit = false; zoom = Mathf.Clamp(value, .1f, 8); ApplyZoom(); }

        void ApplyZoom()
        {
            if (picture == null || imageAsset == null || !imageAsset.Texture) return;
            picture.style.width = imageAsset.Texture.width * zoom; picture.style.height = imageAsset.Texture.height * zoom;
            zoomLabel.text = Mathf.RoundToInt(zoom * 100) + "%";
        }

        static Label ReadableLabel(string value, int size)
        {
            var label = new Label(value ?? "") { enableRichText = false };
            label.style.whiteSpace = WhiteSpace.Normal; label.style.flexShrink = 0; label.style.fontSize = size;
            label.style.color = EditorGUIUtility.isProSkin ? new Color(.88f, .88f, .88f) : new Color(.16f, .16f, .16f);
            label.selection.isSelectable = true; return label;
        }
    }
}
