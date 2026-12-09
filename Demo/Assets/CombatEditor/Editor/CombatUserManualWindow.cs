using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed class CombatUserManualWindow : EditorWindow
    {
        [SerializeField] string chapterId, searchQuery = "";
        [SerializeField] int selectedBlock = -1;
        [SerializeField] float readingOffset;
        IReadOnlyList<CombatManualChapter> chapters = Array.Empty<CombatManualChapter>();
        CombatManualChapter current;
        ToolbarSearchField search;
        ScrollView navigation, reading;
        Label location, summary;
        ToolbarButton previous, next, copy;
        int readingRevision;
        IVisualElementScheduledItem readingScrollTask;
        VisualElement pendingScrollTarget;
        float pendingScrollOffset, measuredContentHeight = -1, measuredViewportHeight = -1, measuredTargetY = -1;
        int stableScrollMeasurements;
        bool scrollApplied;
        readonly Dictionary<int, VisualElement> blockElements = new Dictionary<int, VisualElement>();
        readonly List<CombatManualImageAsset> readingImages = new List<CombatManualImageAsset>();

        [MenuItem("战斗编辑器/使用手册", priority = 100)]
        public static void Open()
        {
            var window = GetWindow<CombatUserManualWindow>();
            window.titleContent = new GUIContent("战斗编辑器使用手册");
            window.Show(); CombatWindowControls.Restore(window); window.Focus();
        }

        void OnDisable()
        {
            readingScrollTask?.Pause(); readingScrollTask = null;
            if (reading != null) readingOffset = reading.scrollOffset.y;
            DisposeReadingImages();
        }

        public void CreateGUI()
        {
            readingScrollTask?.Pause(); readingScrollTask = null; readingRevision++;
            DisposeReadingImages();
            rootVisualElement.Clear(); blockElements.Clear();
            rootVisualElement.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.17f, .17f, .17f) : new Color(.94f, .94f, .94f);
            titleContent = new GUIContent("战斗编辑器使用手册"); minSize = new Vector2(720, 480);
            var toolbar = new Toolbar { name = "手册工具栏" };
            toolbar.style.height = StyleKeyword.Auto; toolbar.style.minHeight = 28; toolbar.style.flexWrap = Wrap.Wrap;
            search = new ToolbarSearchField { name = "手册全文搜索", value = searchQuery, tooltip = "全文搜索所有章节，支持中文、英文和多个关键词；Ctrl+F 聚焦搜索，清空返回目录" };
            search.style.flexGrow = 1; search.style.minWidth = 240; search.style.maxWidth = 600;
            search.RegisterValueChangedCallback(evt => { searchQuery = evt.newValue; RefreshNavigation(); }); toolbar.Add(search);
            toolbar.Add(new ToolbarButton(() => { search.value = ""; ShowChapter(chapters.FirstOrDefault(), -1); }) { text = "首页", name = "手册首页" });
            toolbar.Add(new ToolbarButton(Reload) { text = "刷新文档", name = "刷新手册", tooltip = "重新读取本地手册，保留当前章节" });
            CombatWindowControls.Add(this, toolbar);
            rootVisualElement.Add(toolbar);

            var split = new TwoPaneSplitView(0, 270, TwoPaneSplitViewOrientation.Horizontal) { name = "手册目录分隔", viewDataKey = "CombatEditor-Manual-Split" };
            split.style.flexGrow = 1; rootVisualElement.Add(split);
            var left = new VisualElement { name = "手册导航" }; left.style.minWidth = 200;
            left.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.2f, .2f, .2f) : new Color(.94f, .94f, .94f); split.Add(left);
            summary = Text("目录", 12); summary.name = "手册搜索摘要"; summary.style.marginLeft = 10; summary.style.marginTop = 10; summary.style.marginBottom = 8; left.Add(summary);
            navigation = new ScrollView(ScrollViewMode.Vertical) { name = "手册目录与结果" }; navigation.style.flexGrow = 1; navigation.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            navigation.contentContainer.style.width = Length.Percent(100); left.Add(navigation);

            var right = new VisualElement { name = "手册阅读区" }; right.style.minWidth = 350; right.style.flexGrow = 1; split.Add(right);
            var chapterTools = new Toolbar { name = "手册章节工具栏" }; chapterTools.style.height = StyleKeyword.Auto; chapterTools.style.minHeight = 28; chapterTools.style.flexWrap = Wrap.Wrap;
            location = Text("", 12); location.name = "手册当前章节"; location.style.flexGrow = 1; location.style.minWidth = 180; chapterTools.Add(location);
            previous = new ToolbarButton(() => Adjacent(-1)) { text = "上一章", name = "手册上一章" }; chapterTools.Add(previous);
            next = new ToolbarButton(() => Adjacent(1)) { text = "下一章", name = "手册下一章" }; chapterTools.Add(next);
            copy = new ToolbarButton(() => { if (current != null) EditorGUIUtility.systemCopyBuffer = current.Source; }) { text = "复制本章", name = "复制手册章节", tooltip = "复制本章 Markdown 原文；正文也可选中文字复制" }; chapterTools.Add(copy); right.Add(chapterTools);
            reading = new ScrollView(ScrollViewMode.Vertical) { name = "手册正文" };
            reading.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.17f, .17f, .17f) : new Color(.98f, .98f, .98f);
            reading.style.flexGrow = 1; reading.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            reading.contentContainer.style.paddingLeft = 24; reading.contentContainer.style.paddingRight = 24; reading.contentContainer.style.paddingBottom = 30;
            reading.contentContainer.style.paddingTop = 16; reading.contentContainer.style.width = Length.Percent(100); right.Add(reading);
            reading.verticalScroller.valueChanged += value => readingOffset = value;
            reading.contentContainer.RegisterCallback<GeometryChangedEvent>(_ => InvalidateScrollMeasurement());
            reading.contentViewport.RegisterCallback<GeometryChangedEvent>(_ => InvalidateScrollMeasurement());

            var footer = Text("正文可选中复制 · Ctrl+F 搜索 · 拖动中间分隔线调整目录宽度", 11);
            footer.style.marginLeft = 10; footer.style.marginTop = 4; footer.style.marginBottom = 4; rootVisualElement.Add(footer);
            rootVisualElement.UnregisterCallback<KeyDownEvent>(OnManualKeyDown, TrickleDown.TrickleDown);
            rootVisualElement.RegisterCallback<KeyDownEvent>(OnManualKeyDown, TrickleDown.TrickleDown);
            Reload();
        }

        void OnManualKeyDown(KeyDownEvent evt)
        {
            if ((evt.ctrlKey || evt.commandKey) && evt.keyCode == KeyCode.F)
            {
                (search.Q<TextField>() as VisualElement ?? search).Focus(); evt.StopPropagation();
            }
            else if (evt.keyCode == KeyCode.Escape && !string.IsNullOrEmpty(search.value)) { search.value = ""; evt.StopPropagation(); }
        }

        void Reload()
        {
            float offset = readingOffset;
            try
            {
                chapters = CombatManualSearch.LoadDirectory(FindDocumentationDirectory());
            }
            catch (IOException ex) { ShowReadFailure(ex.Message); return; }
            catch (UnauthorizedAccessException ex) { ShowReadFailure(ex.Message); return; }
            current = chapters.FirstOrDefault(chapter => chapter.Id == chapterId) ?? chapters.FirstOrDefault();
            if (current == null)
            {
                readingScrollTask?.Pause(); readingScrollTask = null; pendingScrollTarget = null; readingRevision++;
                DisposeReadingImages();
                chapterId = ""; navigation.Clear(); reading.Clear(); summary.text = "未找到手册"; location.text = "使用手册";
                reading.Add(Text("没有找到随编辑器安装的手册文件。请确认 Editor/Documentation 目录与 .md 文件已完整导入，再点击“刷新文档”。", 14));
                previous.SetEnabled(false); next.SetEnabled(false); copy.SetEnabled(false); return;
            }
            ShowChapter(current, selectedBlock, false); readingOffset = offset;
            RestoreScroll(offset); RefreshNavigation();
        }

        void ShowReadFailure(string message)
        {
            readingScrollTask?.Pause(); readingScrollTask = null; pendingScrollTarget = null; readingRevision++;
            DisposeReadingImages();
            chapters = Array.Empty<CombatManualChapter>(); current = null; navigation.Clear(); reading.Clear();
            summary.text = "无法读取手册"; location.text = "手册读取失败";
            reading.Add(Text("无法读取本地手册文件：" + message + "\n请检查文件权限和安装内容，再点击“刷新文档”。", 14));
            previous.SetEnabled(false); next.SetEnabled(false); copy.SetEnabled(false);
        }

        string FindDocumentationDirectory()
        {
            string script = AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(this));
            if (string.IsNullOrEmpty(script)) return null;
            var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(script);
            string physical = package == null ? Path.GetFullPath(script) : Path.Combine(package.resolvedPath, script.Substring(package.assetPath.Length).TrimStart('/', '\\'));
            return Path.Combine(Path.GetDirectoryName(physical), "Documentation");
        }

        void Adjacent(int direction)
        {
            int index = Array.IndexOf(chapters.ToArray(), current) + direction;
            if (index >= 0 && index < chapters.Count) ShowChapter(chapters[index], -1);
        }

        void RefreshNavigation()
        {
            if (navigation == null) return;
            navigation.Clear();
            if (chapters.Count == 0) return;
            if (string.IsNullOrWhiteSpace(searchQuery))
            {
                summary.text = "目录 · " + chapters.Count + " 章";
                foreach (var chapter in chapters)
                {
                    var foldout = new Foldout { text = chapter.Title, value = chapter == current, name = "手册章目录-" + chapter.Id };
                    foldout.style.marginTop = 5; foldout.Q<Toggle>().style.whiteSpace = WhiteSpace.Normal;
                    foldout.Add(NavigationButton("阅读本章", () => ShowChapter(chapter, -1), chapter == current));
                    foreach (var block in chapter.Blocks.Where(item => item.Kind == CombatManualBlockKind.Heading && item.Level > 1))
                    {
                        var button = NavigationButton(block.Text, () => ShowChapter(chapter, block.Index), chapter == current && selectedBlock == block.Index);
                        button.style.marginLeft = block.Level == 3 ? 16 : 2; foldout.Add(button);
                    }
                    navigation.Add(foldout);
                }
                return;
            }
            var matches = CombatManualSearch.Find(chapters, searchQuery);
            const int limit = 100;
            summary.text = "搜索结果 · " + matches.Count + (matches.Count > limit ? "（显示前 " + limit + " 项，请增加关键词）" : " 项");
            if (matches.Count == 0) { navigation.Add(Text("没有匹配内容。可尝试较短的关键词，如“连招”“Buff”“Selector”，或使用空格组合关键词。", 12)); return; }
            foreach (var match in matches.Take(limit))
            {
                var card = new Button(() => ShowChapter(match.Chapter, match.Block.Index)) { name = "手册搜索结果", tooltip = match.Chapter.Title + " / " + match.Block.Section };
                card.style.alignItems = Align.Stretch; card.style.height = StyleKeyword.Auto; card.style.paddingTop = 6; card.style.paddingBottom = 6; card.style.marginBottom = 5;
                card.style.unityTextAlign = TextAnchor.UpperLeft;
                var title = Text(match.Chapter.Title, 12); title.style.unityFontStyleAndWeight = FontStyle.Bold; title.pickingMode = PickingMode.Ignore; card.Add(title);
                if (match.Block.Section != match.Chapter.Title) { var section = Text(match.Block.Section, 11); section.pickingMode = PickingMode.Ignore; card.Add(section); }
                var snippet = Text(match.Excerpt, 12); snippet.pickingMode = PickingMode.Ignore; card.Add(snippet); navigation.Add(card);
            }
        }

        static Button NavigationButton(string text, Action clicked, bool selected)
        {
            var button = new Button(clicked) { text = text, tooltip = text };
            button.style.whiteSpace = WhiteSpace.Normal; button.style.height = StyleKeyword.Auto; button.style.minHeight = 25;
            button.style.unityTextAlign = TextAnchor.MiddleLeft;
            if (selected) button.style.unityFontStyleAndWeight = FontStyle.Bold;
            return button;
        }

        void ShowChapter(CombatManualChapter chapter, int block, bool refreshNavigation = true)
        {
            if (chapter == null || reading == null) return;
            current = chapter; chapterId = chapter.Id; selectedBlock = block; readingOffset = 0;
            readingScrollTask?.Pause(); readingScrollTask = null; readingRevision++;
            DisposeReadingImages();
            location.text = chapter.Title; location.tooltip = chapter.Id; reading.Clear(); blockElements.Clear();
            foreach (var item in chapter.Blocks)
            {
                VisualElement element;
                if (item.Kind == CombatManualBlockKind.Image)
                {
                    element = CreateImageBlock(chapter, item);
                }
                else if (item.Kind == CombatManualBlockKind.Code)
                {
                    var panel = new VisualElement(); panel.style.paddingLeft = 12; panel.style.paddingRight = 12; panel.style.paddingTop = 8; panel.style.paddingBottom = 10;
                    panel.style.marginTop = 4; panel.style.marginBottom = 12; panel.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.13f, .13f, .13f) : new Color(.88f, .88f, .88f);
                    var codeTools = new VisualElement(); codeTools.style.flexDirection = FlexDirection.Row; codeTools.style.justifyContent = Justify.FlexEnd;
                    codeTools.Add(new Button(() => EditorGUIUtility.systemCopyBuffer = item.Text) { text = "复制代码", name = "复制手册代码" }); panel.Add(codeTools);
                    var code = Text(item.Text, 13); code.name = "手册代码正文"; panel.Add(code); element = panel;
                }
                else
                {
                    int size = item.Kind == CombatManualBlockKind.Heading ? item.Level == 1 ? 24 : item.Level == 2 ? 19 : 16 : 14;
                    var label = Text(item.Text, size); label.style.marginBottom = item.Kind == CombatManualBlockKind.ListItem ? 5 : 12;
                    if (item.Kind == CombatManualBlockKind.Heading) { label.style.unityFontStyleAndWeight = FontStyle.Bold; label.style.marginTop = item.Level == 1 ? 0 : 18; }
                    if (item.Kind == CombatManualBlockKind.ListItem) label.style.marginLeft = 4 + item.Level * 14;
                    element = label;
                }
                element.name = "手册正文段落-" + item.Index;
                if (item.Index == selectedBlock)
                {
                    element.style.borderLeftWidth = 3; element.style.borderLeftColor = new Color(.33f, .63f, .88f);
                    element.style.paddingLeft = 10;
                    element.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.18f, .24f, .29f) : new Color(.83f, .9f, .96f);
                }
                reading.Add(element); blockElements[item.Index] = element;
            }
            int index = Array.IndexOf(chapters.ToArray(), chapter);
            previous.SetEnabled(index > 0); next.SetEnabled(index >= 0 && index < chapters.Count - 1); copy.SetEnabled(true);
            if (refreshNavigation) RefreshNavigation();
            if (blockElements.TryGetValue(block, out var target))
                QueueReadingScroll(0, target);
            else RestoreScroll(0);
        }

        VisualElement CreateImageBlock(CombatManualChapter chapter, CombatManualBlock block)
        {
            var panel = new VisualElement(); panel.style.flexShrink = 0; panel.style.marginBottom = 18;
            var asset = CombatManualImageAsset.Load(chapter.DocumentationDirectory, block.ImagePath); readingImages.Add(asset);
            if (asset.Texture)
            {
                var picture = new Image { image = asset.Texture, scaleMode = ScaleMode.ScaleToFit, name = "手册图片" };
                picture.style.width = Length.Percent(100); picture.style.flexShrink = 0;
                picture.RegisterCallback<GeometryChangedEvent>(_ =>
                {
                    if (!asset.Texture) return;
                    float width = picture.layout.width;
                    if (width <= 0 || float.IsNaN(width)) return;
                    float height = width * asset.Texture.height / asset.Texture.width;
                    if (Mathf.Abs(picture.layout.height - height) > .5f) picture.style.height = height;
                });
                panel.Add(picture);
                var controls = new VisualElement(); controls.style.flexDirection = FlexDirection.Row; controls.style.justifyContent = Justify.FlexEnd;
                string path = asset.AbsolutePath, caption = block.Text;
                controls.Add(new Button(() => CombatManualImageWindow.Open(path, caption))
                { text = "放大查看", name = "放大查看手册图片", tooltip = "在编辑器内打开图片，支持缩放与滚动" });
                panel.Add(controls);
            }
            else
            {
                var failure = Text("图片未能显示：" + asset.Error + "\n引用：" + block.ImagePath, 12);
                failure.name = "手册图片读取提示"; failure.style.paddingLeft = 10; failure.style.paddingTop = 8; failure.style.paddingBottom = 8;
                failure.style.backgroundColor = EditorGUIUtility.isProSkin ? new Color(.29f, .25f, .16f) : new Color(1, .96f, .84f);
                panel.Add(failure);
            }
            var description = Text(block.Text, 12); description.name = "手册图片图注"; description.style.marginTop = 5; panel.Add(description);
            return panel;
        }

        void DisposeReadingImages()
        {
            foreach (var asset in readingImages) asset.Dispose();
            readingImages.Clear();
        }

        void RestoreScroll(float value)
        {
            QueueReadingScroll(value, null);
        }

        void InvalidateScrollMeasurement()
        {
            stableScrollMeasurements = 0; scrollApplied = false;
        }

        void QueueReadingScroll(float value, VisualElement target)
        {
            readingScrollTask?.Pause();
            pendingScrollTarget = target; pendingScrollOffset = Mathf.Max(0, value);
            measuredContentHeight = measuredViewportHeight = measuredTargetY = -1;
            InvalidateScrollMeasurement();
            int revision = readingRevision;
            var view = reading;
            IVisualElementScheduledItem task = null;
            task = view.schedule.Execute(() =>
            {
                if (task != readingScrollTask || revision != readingRevision || view != reading ||
                    pendingScrollTarget != null && (!view.Contains(pendingScrollTarget) || pendingScrollTarget.panel != view.panel))
                { task?.Pause(); return; }
                float contentHeight = view.contentContainer.layout.height, viewportHeight = view.contentViewport.layout.height;
                float targetY = pendingScrollTarget == null ? pendingScrollOffset : pendingScrollTarget.layout.y;
                if (float.IsNaN(contentHeight) || float.IsNaN(viewportHeight) || float.IsNaN(targetY) ||
                    contentHeight <= 0 || viewportHeight <= 0 || pendingScrollTarget != null && pendingScrollTarget.layout.height <= 0) return;
                if (Mathf.Abs(measuredContentHeight - contentHeight) > .5f || Mathf.Abs(measuredViewportHeight - viewportHeight) > .5f || Mathf.Abs(measuredTargetY - targetY) > .5f)
                {
                    measuredContentHeight = contentHeight; measuredViewportHeight = viewportHeight; measuredTargetY = targetY;
                    InvalidateScrollMeasurement(); return;
                }
                // Layout and the ScrollView's scroll range settle separately. Wait for both before
                // applying navigation, then verify the offset survives the following panel update.
                if (++stableScrollMeasurements < 2 || contentHeight > viewportHeight + 1 && view.verticalScroller.highValue <= 0) return;
                float desired = Mathf.Clamp(pendingScrollTarget == null ? pendingScrollOffset : Mathf.Max(0, targetY - 10), 0, Mathf.Max(0, view.verticalScroller.highValue));
                if (scrollApplied && Mathf.Abs(view.scrollOffset.y - desired) <= 1)
                { readingOffset = view.scrollOffset.y; task?.Pause(); return; }
                view.scrollOffset = new Vector2(0, desired); readingOffset = view.scrollOffset.y; scrollApplied = true;
            }).Every(16);
            readingScrollTask = task;
        }

        static Label Text(string value, int size)
        {
            var label = new Label(value ?? "") { enableRichText = false };
            label.style.whiteSpace = WhiteSpace.Normal; label.style.fontSize = size; label.style.flexShrink = 0; label.style.minWidth = 0;
            label.style.color = EditorGUIUtility.isProSkin ? new Color(.88f, .88f, .88f) : new Color(.16f, .16f, .16f);
            label.style.unityTextAlign = TextAnchor.UpperLeft;
            label.selection.isSelectable = true; return label;
        }
    }
}
