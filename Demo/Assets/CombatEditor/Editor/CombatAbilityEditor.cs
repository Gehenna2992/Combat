using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public enum CombatAbilityCategory { Attribute, Effect, Ability, StateRule }

    /// <summary>One selected definition at a time; changes use Unity's serialized Undo history.</summary>
    public sealed class CombatAbilityEditor : EditorWindow
    {
        [SerializeField] CombatActionSet set;
        [SerializeField] CombatAbilityLibrary library;
        [SerializeField] CombatAbilityCategory category;
        [SerializeField] string selectedId = "", search = "";
        ScrollView list;
        IMGUIContainer inspector;
        CombatDiagnosticsPanel diagnostics;
        readonly List<ToolbarToggle> tabs = new List<ToolbarToggle>();
        readonly CombatFieldHighlight highlight = new CombatFieldHighlight();
        object diagnosticItem;
        Vector2 scroll;
        string result = "";
        CombatDiagnosticSeverity resultSeverity;
        bool referencesExpanded;
        List<CombatReferenceLocation> referenceLocations;
        public string SelectedId => selectedId;
        public CombatAbilityCategory Category => category;
        public CombatAbilityLibrary Library => library;

        [MenuItem("战斗编辑器/技能与 Buff 配置")]
        public static void OpenMenu()
        {
            if (Selection.activeObject is CombatAbilityLibrary value) OpenLibrary(value);
            else Open(Selection.activeObject as CombatActionSet);
        }
        public static void Open(CombatActionSet value)
        {
            var window = GetWindow<CombatAbilityEditor>();
            window.titleContent = new GUIContent("技能与 Buff");
            window.minSize = new Vector2(760, 480);
            window.ApplyActionSet(value); window.Show();
        }
        public static void OpenLibrary(CombatAbilityLibrary value)
        {
            var window = GetWindow<CombatAbilityEditor>();
            window.titleContent = new GUIContent("技能与 Buff");
            window.minSize = new Vector2(760, 480);
            window.set = null; window.ApplyLibrary(value, false); window.Show();
        }
        void OnEnable()
        {
            Undo.undoRedoPerformed += Changed;
            ChineseInspector.ReferenceChanged += ReferenceChanged;
        }
        void OnDisable()
        {
            Undo.undoRedoPerformed -= Changed;
            ChineseInspector.ReferenceChanged -= ReferenceChanged;
        }
        void ReferenceChanged(UnityEngine.Object value)
        {
            referenceLocations = null;
            if (value != library && value != set) return;
            EditorApplication.delayCall += () => { if (this) Changed(); };
        }
        public void CreateGUI()
        {
            rootVisualElement.Clear(); rootVisualElement.style.flexDirection = FlexDirection.Column;
            tabs.Clear();
            var toolbar = new Toolbar { name = "技能配置工具栏" };
            toolbar.style.flexWrap = Wrap.Wrap; toolbar.style.height = StyleKeyword.Auto;
            rootVisualElement.Add(toolbar);
            var assembly = new ObjectField("动作集") { name = "技能装配动作集", objectType = typeof(CombatActionSet), allowSceneObjects = false, value = set };
            assembly.style.width = 255; assembly.labelElement.style.minWidth = 43;
            assembly.RegisterValueChangedCallback(evt => ApplyActionSet(evt.newValue as CombatActionSet)); toolbar.Add(assembly);
            var asset = new ObjectField("技能库") { name = "技能库引用", objectType = typeof(CombatAbilityLibrary), allowSceneObjects = false, value = library };
            asset.style.width = 285; asset.labelElement.style.minWidth = 43;
            asset.RegisterValueChangedCallback(evt => ApplyLibrary(evt.newValue as CombatAbilityLibrary, true)); toolbar.Add(asset);
            toolbar.Add(new ToolbarButton(CreateLibrary) { text = "新建库", tooltip = "创建技能与 Buff 资产；选择动作集后自动装配" });
            toolbar.Add(new ToolbarButton(() => CombatAttributeImportWindow.Open(this)) { text = "导入属性", name = "导入共享属性", tooltip = "从其他技能库复制属性，保留稳定标识；已有同标识属性跳过且不覆盖" });
            toolbar.Add(new ToolbarButton(() => { AssetDatabase.SaveAssets(); PublishDiagnostics(); }) { text = "保存与校验" });
            var footer = CombatWorkbench.Split("技能诊断分隔", 1, 26, TwoPaneSplitViewOrientation.Vertical); rootVisualElement.Add(footer);
            var body = new VisualElement(); body.style.minHeight = 250; footer.Add(body);
            var split = CombatWorkbench.Split("技能列表详情分隔", 0, 235, TwoPaneSplitViewOrientation.Horizontal); body.Add(split);
            var left = new VisualElement { name = "技能分类与列表" }; left.style.minWidth = 180; split.Add(left);
            var categories = new Toolbar(); categories.style.flexWrap = Wrap.Wrap; categories.style.height = StyleKeyword.Auto; left.Add(categories);
            foreach (CombatAbilityCategory type in Enum.GetValues(typeof(CombatAbilityCategory)))
            {
                var tab = new ToolbarToggle { text = CategoryName(type), name = "技能分类" + type, value = category == type };
                tab.RegisterValueChangedCallback(evt => { if (evt.newValue) SelectCategory(type); else tab.SetValueWithoutNotify(category == type); });
                categories.Add(tab); tabs.Add(tab);
            }
            var filter = new TextField("搜索") { name = "技能搜索", value = search, tooltip = "支持中文名称、英文别名、稳定标识与动作名称；多个词全部匹配" };
            filter.labelElement.style.minWidth = 36; filter.labelElement.style.width = 36;
            filter.RegisterValueChangedCallback(evt => { search = evt.newValue; RefreshList(); }); left.Add(filter);
            list = new ScrollView { name = "技能定义列表" }; list.style.flexGrow = 1; left.Add(list);
            list.AddManipulator(new ContextualMenuManipulator(evt =>
            {
                foreach (CombatAbilityCategory type in Enum.GetValues(typeof(CombatAbilityCategory)))
                    evt.menu.AppendAction("新建" + CategoryName(type), _ => AddItem(type), library ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                evt.menu.AppendSeparator();
                evt.menu.AppendAction("复制所选", _ => DuplicateSelected(), HasSelection() ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                evt.menu.AppendAction("删除所选", _ => RequestDeleteSelected(), HasSelection() ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            }));
            var buttons = new VisualElement(); buttons.style.flexDirection = FlexDirection.Row; left.Add(buttons);
            buttons.Add(new Button(() => AddItem(category)) { text = "＋ 新建", name = "新建技能配置" });
            buttons.Add(new Button(DuplicateSelected) { text = "复制", name = "复制技能配置" });
            buttons.Add(new Button(RequestDeleteSelected) { text = "删除", name = "删除技能配置" });
            inspector = new IMGUIContainer(DrawInspector) { name = "所选技能配置" }; inspector.style.flexGrow = 1; inspector.style.minWidth = 360; split.Add(inspector);
            diagnostics = new CombatDiagnosticsPanel { name = "技能诊断面板" }; footer.Add(diagnostics);
            float expandedHeight = 170; diagnostics.style.maxHeight = 26;
            diagnostics.ExpandedChanged += expanded =>
            {
                if (!expanded && diagnostics.resolvedStyle.height >= 126) expandedHeight = diagnostics.resolvedStyle.height;
                if(expanded)diagnostics.style.maxHeight=StyleKeyword.None;else diagnostics.style.maxHeight=26;
                footer.fixedPaneInitialDimension = expanded ? expandedHeight : 26;
            };
            Changed();
        }
        public void ApplyActionSet(CombatActionSet value)
        {
            set = value; rootVisualElement.Q<ObjectField>("技能装配动作集")?.SetValueWithoutNotify(value);
            ApplyLibrary(value ? value.abilityLibrary : null, false);
        }
        public void ApplyLibrary(CombatAbilityLibrary value, bool attach)
        {
            if (attach && set && set.abilityLibrary != value)
            {
                Undo.RecordObject(set, "装配技能与 Buff 库"); set.abilityLibrary = value; EditorUtility.SetDirty(set); ChineseInspector.NotifyReferenceChanged(set);
            }
            diagnosticItem = null; highlight.Clear();
            library = value; selectedId = ""; result = ""; scroll = Vector2.zero;
            rootVisualElement.Q<ObjectField>("技能库引用")?.SetValueWithoutNotify(value); Changed();
        }
        void CreateLibrary()
        {
            string path = EditorUtility.SaveFilePanelInProject("创建技能与 Buff 库", "新技能与Buff库", "asset", "选择资产保存位置");
            if (string.IsNullOrEmpty(path)) return;
            var value = CreateInstance<CombatAbilityLibrary>();
            value.displayName = "新技能与 Buff 库";
            AssetDatabase.CreateAsset(value, path); Undo.RegisterCreatedObjectUndo(value, "创建技能与 Buff 库");
            ApplyLibrary(value, true); AssetDatabase.SaveAssets(); Selection.activeObject = value;
        }
        static string CategoryName(CombatAbilityCategory type) => type == CombatAbilityCategory.Attribute ? "属性" : type == CombatAbilityCategory.Effect ? "Buff" : type == CombatAbilityCategory.Ability ? "技能" : "状态规则";
        static string ArrayName(CombatAbilityCategory type) => type == CombatAbilityCategory.Attribute ? "attributes" : type == CombatAbilityCategory.Effect ? "effects" : type == CombatAbilityCategory.Ability ? "abilities" : "stateRules";
        void SelectCategory(CombatAbilityCategory value)
        {
            diagnosticItem = null; highlight.Clear();
            category = value; selectedId = ""; scroll = Vector2.zero; result = ""; Changed();
        }
        public void SelectItem(CombatAbilityCategory value, string id)
        {
            diagnosticItem = null; highlight.Clear();
            category = value; selectedId = id ?? ""; scroll = Vector2.zero; result = ""; Changed();
        }
        public IEnumerable<string> VisibleIds()
        {
            if (!library) yield break;
            var serialized = new SerializedObject(library); var array = serialized.FindProperty(ArrayName(category));
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                if (ChineseInspector.MatchesReferenceSearch(SearchText(item), search)) yield return item.FindPropertyRelative("id").stringValue;
            }
            foreach (var attribute in VisibleBuiltInAttributes()) yield return attribute.id;
        }
        bool CurrentPoiseSelected => category == CombatAbilityCategory.Attribute && selectedId == CombatAttributeKeys.CurrentPoise;
        IEnumerable<CombatAttributeDefinition> VisibleBuiltInAttributes()
        {
            if (category != CombatAbilityCategory.Attribute) yield break;
            foreach (var attribute in library.AttributeDefinitions)
                if (!HasAuthoredAttribute(library, attribute.id) &&
                    ChineseInspector.MatchesReferenceSearch(attribute.displayName + " " + attribute.aliases + " " + attribute.id, search))
                    yield return attribute;
        }
        internal static bool HasAuthoredAttribute(CombatAbilityLibrary owner, string id) =>
            owner && owner.attributes?.Exists(attribute => attribute != null && attribute.id == id) == true;
        string SearchText(SerializedProperty item)
        {
            string value = item.FindPropertyRelative("displayName").stringValue + " " + item.FindPropertyRelative("aliases").stringValue + " " + item.FindPropertyRelative("id").stringValue;
            string actionId = item.FindPropertyRelative("actionId")?.stringValue;
            var action = set ? CombatConfigurationValidation.CollectActions(set, new List<string>()).Find(candidate => candidate.id == actionId) : null;
            return value + " " + actionId + " " + action?.displayName + " " + action?.aliases;
        }
        SerializedProperty FindSelection(SerializedObject serialized)
        {
            var array = serialized.FindProperty(ArrayName(category));
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i);
                if (item.FindPropertyRelative("id").stringValue == selectedId) return item;
            }
            return null;
        }
        bool HasSelection() => library && !CurrentPoiseSelected && FindSelection(new SerializedObject(library)) != null;
        void Changed()
        {
            referenceLocations = null;
            if (set && set.abilityLibrary != library)
            {
                library = set.abilityLibrary; rootVisualElement.Q<ObjectField>("技能库引用")?.SetValueWithoutNotify(library); selectedId = "";
            }
            RefreshList(); inspector?.MarkDirtyRepaint(); PublishDiagnostics(); Repaint();
        }
        void RefreshList()
        {
            for (int i = 0; i < tabs.Count; i++) tabs[i].SetValueWithoutNotify((int)category == i);
            if (list == null) return; list.Clear();
            if (!library) { list.Add(new Label("选择或新建技能库。")); return; }
            var serialized = new SerializedObject(library); var array = serialized.FindProperty(ArrayName(category)); int visible = 0;
            for (int i = 0; i < array.arraySize; i++)
            {
                var item = array.GetArrayElementAtIndex(i); if (!ChineseInspector.MatchesReferenceSearch(SearchText(item), search)) continue;
                AddRow(item.FindPropertyRelative("id").stringValue, item.FindPropertyRelative("displayName").stringValue, SearchText(item));
            }
            foreach (var attribute in VisibleBuiltInAttributes()) AddRow(attribute.id, attribute.displayName, attribute.displayName);
            if (visible == 0) list.Add(new Label(string.IsNullOrEmpty(search) ? "尚无" + CategoryName(category) + "，点击下方新建。" : "没有匹配项，可用中文名称或英文别名搜索。"));

            void AddRow(string id, string name, string tooltip)
            {
                var row = new Button(() => SelectItem(category, id)) { text = name, tooltip = tooltip, name = "技能定义行-" + id };
                row.style.height = 34; row.style.unityTextAlign = TextAnchor.MiddleLeft;
                if (id == selectedId) { row.style.borderLeftWidth = 3; row.style.borderLeftColor = new Color(.35f, .65f, .95f); row.style.unityFontStyleAndWeight = FontStyle.Bold; }
                list.Add(row); visible++;
            }
        }
        public void AddItem(CombatAbilityCategory type)
        {
            if (!library) { SetResult("请先选择或新建技能与 Buff 库。", CombatDiagnosticSeverity.Warning); return; }
            Undo.RecordObject(library, "新建" + CategoryName(type)); category = type;
            if (type == CombatAbilityCategory.Attribute)
            {
                var value = new CombatAttributeDefinition { displayName = "新属性", aliases = "attribute" };
                if (library.attributes == null) library.attributes = new List<CombatAttributeDefinition>(); library.attributes.Add(value); selectedId = value.id;
            }
            else if (type == CombatAbilityCategory.Effect)
            {
                var value = new CombatEffectDefinition { displayName = "新 Buff", aliases = "buff effect" };
                if (library.effects == null) library.effects = new List<CombatEffectDefinition>(); library.effects.Add(value); selectedId = value.id;
            }
            else if (type == CombatAbilityCategory.Ability)
            {
                var value = new CombatAbilityDefinition { displayName = "新技能", aliases = "ability skill" };
                if (library.abilities == null) library.abilities = new List<CombatAbilityDefinition>(); library.abilities.Add(value); selectedId = value.id;
            }
            else
            {
                var value = new CombatStateRule { displayName = "新状态规则", aliases = "state rule threshold" };
                if (library.stateRules == null) library.stateRules = new List<CombatStateRule>(); library.stateRules.Add(value); selectedId = value.id;
            }
            ClearSearch(); EditorUtility.SetDirty(library); ChineseInspector.NotifyReferenceChanged(library); result = ""; scroll = Vector2.zero; Changed();
        }
        public void DuplicateSelected()
        {
            if (!HasSelection()) return;
            Undo.RecordObject(library, "复制" + CategoryName(category)); string id = Guid.NewGuid().ToString("N");
            if (category == CombatAbilityCategory.Attribute)
            {
                var value = JsonUtility.FromJson<CombatAttributeDefinition>(JsonUtility.ToJson(library.FindAttribute(selectedId)));
                value.id = id; value.displayName += " 副本"; library.attributes.Add(value);
            }
            else if (category == CombatAbilityCategory.Effect)
            {
                var value = JsonUtility.FromJson<CombatEffectDefinition>(JsonUtility.ToJson(library.FindEffect(selectedId)));
                value.id = id; value.displayName += " 副本"; library.effects.Add(value);
            }
            else if (category == CombatAbilityCategory.Ability)
            {
                var value = JsonUtility.FromJson<CombatAbilityDefinition>(JsonUtility.ToJson(library.FindAbility(selectedId)));
                value.id = id; value.displayName += " 副本"; library.abilities.Add(value);
                // One action has one entry ability. A copy starts unbound until the designer chooses its own action.
                value.actionId = "";
            }
            else
            {
                var value = JsonUtility.FromJson<CombatStateRule>(JsonUtility.ToJson(library.stateRules.Find(item => item != null && item.id == selectedId)));
                foreach(var opportunity in value.opportunities ?? new List<CombatActionOpportunity>())
                    if(opportunity!=null)
                    {
                        opportunity.id=Guid.NewGuid().ToString("N");
                        foreach(var choice in opportunity.choices ?? new List<CombatOpportunityChoice>())
                            if(choice!=null)choice.id=Guid.NewGuid().ToString("N");
                    }
                value.id = id; value.displayName += " 副本"; library.stateRules.Add(value);
            }
            selectedId = id; ClearSearch(); EditorUtility.SetDirty(library); ChineseInspector.NotifyReferenceChanged(library); result = ""; Changed();
        }
        public int ImportAttributes(CombatAbilityLibrary source, IEnumerable<string> selectedIds = null)
        {
            if (!library) { SetResult("请先选择或新建要接收属性的技能库。", CombatDiagnosticSeverity.Warning); return 0; }
            if (!source) { SetResult("请先选择来源技能库。", CombatDiagnosticSeverity.Warning); return 0; }
            if (source == library) { SetResult("来源与当前技能库相同，请选择其他技能库。", CombatDiagnosticSeverity.Warning); return 0; }
            var chosen = selectedIds == null ? null : new HashSet<string>(selectedIds, StringComparer.Ordinal);
            var existing = new HashSet<string>((library.attributes ?? new List<CombatAttributeDefinition>()).Where(item => item != null).Select(item => item.id), StringComparer.Ordinal);
            var copies = new List<CombatAttributeDefinition>(); var skipped = new List<string>(); int invalid = 0;
            foreach (var item in source.attributes ?? new List<CombatAttributeDefinition>())
            {
                if (item == null) { if (chosen == null) invalid++; continue; }
                if (chosen != null && !chosen.Contains(item.id)) continue;
                if (string.IsNullOrWhiteSpace(item.id)) { invalid++; continue; }
                if (!existing.Add(item.id)) { skipped.Add(item.displayName); continue; }
                copies.Add(item.Copy());
            }
            string duplicateMessage = skipped.Count == 0 ? "" : "已有同标识属性，已跳过并保留当前配置：" + string.Join("、", skipped) + "。";
            string invalidMessage = invalid == 0 ? "" : "已跳过 " + invalid + " 个空定义或无有效标识的属性。";
            if (copies.Count == 0)
            {
                SetResult("未导入新属性。" + (duplicateMessage.Length + invalidMessage.Length == 0 ? "请在来源库中勾选需要的属性。" : duplicateMessage + invalidMessage),
                    invalid > 0 || skipped.Count == 0 ? CombatDiagnosticSeverity.Warning : CombatDiagnosticSeverity.Information);
                return 0;
            }
            Undo.RecordObject(library, "导入共享属性");
            if (library.attributes == null) library.attributes = new List<CombatAttributeDefinition>();
            library.attributes.AddRange(copies); category = CombatAbilityCategory.Attribute; selectedId = copies[0].id; scroll = Vector2.zero; ClearSearch();
            EditorUtility.SetDirty(library); ChineseInspector.NotifyReferenceChanged(library);
            SetResult("已导入 " + copies.Count + " 项属性并保留来源标识：" + string.Join("、", copies.Select(item => item.displayName)) + "。" + duplicateMessage + invalidMessage,
                invalid > 0 ? CombatDiagnosticSeverity.Warning : CombatDiagnosticSeverity.Information);
            Changed(); return copies.Count;
        }
        public void DeleteSelected()
        {
            if (!HasSelection()) return;
            DeleteDefinition(library, category, selectedId);
        }
        void RequestDeleteSelected()
        {
            if (!HasSelection()) return;
            var owner = library; var type = category; string id = selectedId; var context = set;
            string title = FindSelection(new SerializedObject(owner)).FindPropertyRelative("displayName").stringValue;
            var references = CombatReferenceImpact.FindDefinitionReferences(owner, type, id, context);
            if (references.Count == 0) { DeleteDefinition(owner, type, id); return; }
            CombatReferenceImpactWindow.Open(owner, "删除" + CategoryName(type) + " · " + title, references,
                () => CombatReferenceImpact.FindDefinitionReferences(owner, type, id, context),
                () => this && DefinitionExists(owner, type, id), () => DeleteDefinition(owner, type, id));
        }
        static bool DefinitionExists(CombatAbilityLibrary owner, CombatAbilityCategory type, string id) => owner &&
            (type == CombatAbilityCategory.Attribute ? owner.FindAttribute(id) != null : type == CombatAbilityCategory.Effect ? owner.FindEffect(id) != null : type == CombatAbilityCategory.Ability ? owner.FindAbility(id) != null : owner.stateRules?.Exists(item => item != null && item.id == id) == true);
        void DeleteDefinition(CombatAbilityLibrary owner, CombatAbilityCategory type, string id)
        {
            if (!DefinitionExists(owner, type, id)) return;
            Undo.RecordObject(owner, "删除" + CategoryName(type));
            if (type == CombatAbilityCategory.Attribute) owner.attributes.RemoveAll(value => value != null && value.id == id);
            else if (type == CombatAbilityCategory.Effect) owner.effects.RemoveAll(value => value != null && value.id == id);
            else if (type == CombatAbilityCategory.Ability) owner.abilities.RemoveAll(value => value != null && value.id == id);
            else owner.stateRules.RemoveAll(value => value != null && value.id == id);
            if (library == owner && category == type && selectedId == id) selectedId = "";
            EditorUtility.SetDirty(owner); ChineseInspector.NotifyReferenceChanged(owner);
            SetResult("已删除，可用撤销恢复；引用该配置的地方会在校验中报告。", CombatDiagnosticSeverity.Information);
            Changed();
        }
        void ClearSearch() { search = ""; rootVisualElement.Q<TextField>("技能搜索")?.SetValueWithoutNotify(""); }
        void DrawInspector()
        {
            scroll = EditorGUILayout.BeginScrollView(scroll); float labelWidth = EditorGUIUtility.labelWidth; EditorGUIUtility.labelWidth = 150;
            try
            {
                if (!library) { EditorGUILayout.LabelField("选择技能库，开始配置属性、Buff 与技能。", EditorStyles.wordWrappedLabel); return; }
                var serialized = new SerializedObject(library); serialized.Update(); var item = FindSelection(serialized);
                bool defaultMaximumPoise = item == null && category == CombatAbilityCategory.Attribute && selectedId == CombatAttributeKeys.MaximumPoise;
                if (CurrentPoiseSelected)
                {
                    EditorGUILayout.LabelField("当前韧性", EditorStyles.boldLabel);
                    EditorGUILayout.LabelField("角色初始时按韧性上限填满。普通命中削韧、Buff 和属性修改共用这项余额。选用瞬时 Buff，在“立即属性变化”中对当前韧性填入负的增减值即可削韧。归零后按角色受击响应中的破韧恢复时间回满。", EditorStyles.wordWrappedLabel);
                }
                else if (defaultMaximumPoise)
                {
                    EditorGUILayout.LabelField("韧性上限", EditorStyles.boldLabel);
                    EditorGUILayout.LabelField("基础韧性在角色受击响应中配置。Buff 可增减有效上限，已承受的削韧会保留。", EditorStyles.wordWrappedLabel);
                }
                else if (item == null)
                {
                    EditorGUILayout.LabelField("技能与 Buff 库", EditorStyles.boldLabel);
                    ChineseInspector.Draw(serialized.FindProperty("displayName")); ChineseInspector.Draw(serialized.FindProperty("aliases"));
                    EditorGUILayout.Space(8);
                    EditorGUILayout.LabelField("此处维护属性、Buff、技能身份，以及角色共享的状态规则。单次攻击的消耗、条件、强化和命中结果仍在动作时间轴编辑。", EditorStyles.wordWrappedLabel);
                    EditorGUILayout.Space(6);
                    EditorGUILayout.LabelField($"{library.AttributeDefinitions.Count()} 项属性 · {library.effects?.Count ?? 0} 个 Buff · {library.abilities?.Count ?? 0} 个技能 · {library.stateRules?.Count ?? 0} 条状态规则", EditorStyles.wordWrappedMiniLabel);
                    EditorGUILayout.LabelField("点击左侧配置即在这里编辑；列表右键支持新建、复制和删除。", EditorStyles.wordWrappedMiniLabel);
                }
                else
                {
                    void DrawHighlight(string name) => highlight.Draw(inspector, diagnosticItem, name, ref scroll);
                    EditorGUILayout.LabelField(CategoryName(category) + "配置", EditorStyles.boldLabel);
                    DrawHighlight("heading");
                    CombatAbilityGUI.DrawIdentity(item);
                    if (category == CombatAbilityCategory.Attribute) CombatAbilityGUI.DrawAttribute(item, DrawHighlight);
                    else if (category == CombatAbilityCategory.Effect) CombatAbilityGUI.DrawEffect(item, library, set, DrawHighlight);
                    else if (category == CombatAbilityCategory.Ability) CombatAbilityGUI.DrawAbility(item, library, set, DrawHighlight);
                    else CombatAbilityGUI.DrawStateRule(item, library, set, DrawHighlight);
                }
                DrawReferenceLocations(item != null || CurrentPoiseSelected || defaultMaximumPoise);
                if (serialized.ApplyModifiedProperties())
                {
                    referenceLocations = null;
                    EditorUtility.SetDirty(library);ChineseInspector.NotifyReferenceChanged(library);RefreshList();PublishDiagnostics();
                }
            }
            finally { EditorGUIUtility.labelWidth = labelWidth; EditorGUILayout.EndScrollView(); }
        }
        void DrawReferenceLocations(bool definitionSelected)
        {
            EditorGUILayout.Space(8);
            referencesExpanded = EditorGUILayout.Foldout(referencesExpanded, "引用位置与影响范围", true);
            if (!referencesExpanded) return;
            if (referenceLocations == null) referenceLocations = definitionSelected ?
                CombatReferenceImpact.FindDefinitionReferences(library, category, selectedId, set) : CombatReferenceImpact.FindAssetReferences(library);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(referenceLocations.Count + " 处引用", EditorStyles.miniLabel);
                if (GUILayout.Button("刷新", GUILayout.Width(48))) referenceLocations = null;
            }
            EditorGUILayout.LabelField("修改当前共享配置会影响这些引用方；点击条目可定位。外部代码按标识查找不在审计范围内。", EditorStyles.wordWrappedMiniLabel);
            var referenceStyle = new GUIStyle(EditorStyles.linkLabel) { wordWrap = true };
            foreach (var location in referenceLocations ?? new List<CombatReferenceLocation>())
                if (GUILayout.Button(new GUIContent(location.Label, location.Label + "\n" + AssetDatabase.GetAssetPath(location.Asset)), referenceStyle)) location.Locate();
            if (referenceLocations?.Count == 0) EditorGUILayout.LabelField("未找到引用。", EditorStyles.miniLabel);
        }
        void SetResult(string text, CombatDiagnosticSeverity severity) { result = text; resultSeverity = severity; PublishDiagnostics(); }
        void PublishDiagnostics()
        {
            if (diagnostics == null) return;
            var entries = new List<CombatDiagnosticEntry>();
            if (!library) entries.Add(CombatDiagnosticEntry.Info("empty", "技能配置", "选择或新建技能与 Buff 库；选择动作集后可绑定技能入口。"));
            else
            {
                var locations = new CombatValidationLocations();
                var errors = set && set.abilityLibrary == library ? CombatAbilityValidation.Validate(set, locations) : CombatAbilityValidation.Validate(library, locations);
                for (int i = 0; i < errors.Count; i++)
                {
                    string message=errors[i];
                    Action locate = null;
                    if (locations.TryGet(i, out var target))
                        locate = target.Action == null ? () => LocateDiagnostic(target) : CombatWorkbench.ValidationLocator(set, target);
                    entries.Add(CombatDiagnosticEntry.Error("validation-" + i, "技能与 Buff 校验", message, library, locate));
                }
                if (errors.Count == 0) entries.Add(CombatDiagnosticEntry.Info("valid", "技能与 Buff 校验", "配置有效。", library));
                if (!set && library.abilities?.Count > 0) entries.Add(CombatDiagnosticEntry.Warning("assembly", "技能装配", "当前只编辑技能库；选择动作集后会检查技能入口动作与时间轴 Buff 引用。", library));
            }
            diagnostics.SetGroup("ability.validation", entries);
            diagnostics.SetGroup("ability.operation", string.IsNullOrEmpty(result) ? Array.Empty<CombatDiagnosticEntry>() : new[] { new CombatDiagnosticEntry("result", resultSeverity, "编辑操作", result, library) });
        }
        internal static void OpenDiagnostic(CombatActionSet owner, CombatValidationTarget target)
        {
            if (!owner || !owner.abilityLibrary) return;
            Open(owner);
            var editor = GetWindow<CombatAbilityEditor>();
            if (editor.inspector == null) editor.CreateGUI();
            editor.LocateDiagnostic(target);
            editor.Focus();
        }

        void LocateDiagnostic(CombatValidationTarget target)
        {
            if (!library) return;
            void Reveal<T>(List<T> definitions, T item, CombatAbilityCategory type, Func<T, string> getId) where T : class
            {
                if (definitions?.Contains(item) != true)
                {
                    ShowNotification(new GUIContent("配置已变化，请重新校验。"));
                    return;
                }
                string id = getId(item);
                if (string.IsNullOrWhiteSpace(id) || definitions.Count(entry => entry != null && getId(entry) == id) != 1)
                {
                    ShowNotification(new GUIContent("配置标识缺失或重复，无法唯一定位。"));
                    return;
                }
                ClearSearch();
                SelectItem(type, id);
                diagnosticItem = item;
                highlight.Begin(inspector, item, target.Field ?? "heading");
                var row = list?.Q<Button>("技能定义行-" + id);
                row?.schedule.Execute(() => { if (list.Contains(row)) list.ScrollTo(row); });
            }
            switch (target.Item)
            {
                case CombatAttributeDefinition attribute: Reveal(library.attributes, attribute, CombatAbilityCategory.Attribute, x => x.id); break;
                case CombatEffectDefinition effect: Reveal(library.effects, effect, CombatAbilityCategory.Effect, x => x.id); break;
                case CombatAbilityDefinition skill: Reveal(library.abilities, skill, CombatAbilityCategory.Ability, x => x.id); break;
                case CombatStateRule rule: Reveal(library.stateRules, rule, CombatAbilityCategory.StateRule, x => x.id); break;
            }
        }
    }

    public sealed class CombatAttributeImportWindow : EditorWindow
    {
        CombatAbilityEditor owner;
        CombatAbilityLibrary targetLibrary, source;
        readonly HashSet<string> selected = new HashSet<string>(StringComparer.Ordinal);
        Vector2 scroll;
        public static void Open(CombatAbilityEditor editor)
        {
            var window = CreateInstance<CombatAttributeImportWindow>(); window.owner = editor; window.targetLibrary = editor.Library;
            window.titleContent = new GUIContent("导入共享属性"); window.minSize = new Vector2(380, 300);
            window.position = new Rect(editor.position.x + 70, editor.position.y + 70, 470, 500); window.ShowUtility();
        }
        void OnGUI()
        {
            EditorGUILayout.LabelField("从其他技能库导入属性", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("复制属性定义并保留稳定标识，使不同角色能使用同一属性。来源库不会改变；当前库已有同标识属性时跳过。", EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUI.DisabledScope(true)) EditorGUILayout.ObjectField("导入到", targetLibrary, typeof(CombatAbilityLibrary), false);
            EditorGUI.BeginChangeCheck();
            var next = (CombatAbilityLibrary)EditorGUILayout.ObjectField("来源技能库", source, typeof(CombatAbilityLibrary), false);
            if (EditorGUI.EndChangeCheck())
            {
                source = next; selected.Clear(); scroll = Vector2.zero;
                foreach (var item in source ? source.attributes ?? new List<CombatAttributeDefinition>() : new List<CombatAttributeDefinition>())
                    if (item != null && !string.IsNullOrWhiteSpace(item.id) && targetLibrary && !CombatAbilityEditor.HasAuthoredAttribute(targetLibrary, item.id)) selected.Add(item.id);
            }
            bool validTarget = owner && targetLibrary && owner.Library == targetLibrary;
            if (!validTarget) EditorGUILayout.HelpBox("请先在技能配置窗口选择目标技能库；目标库切换后需重新打开导入窗口。", MessageType.Warning);
            else if (source == targetLibrary) EditorGUILayout.HelpBox("来源与目标技能库相同，请选择其他技能库。", MessageType.Warning);
            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (!source) EditorGUILayout.LabelField("选择来源技能库后，勾选需要共享的属性。", EditorStyles.wordWrappedLabel);
            else
            {
                int count = 0;
                foreach (var item in source.attributes ?? new List<CombatAttributeDefinition>())
                {
                    if (item == null) continue; count++;
                    bool existing = CombatAbilityEditor.HasAuthoredAttribute(targetLibrary, item.id);
                    bool invalid = string.IsNullOrWhiteSpace(item.id);
                    string label = item.displayName + (existing ? "（已有，保留当前配置）" : invalid ? "（标识无效）" : "");
                    using (new EditorGUI.DisabledScope(existing || invalid || !validTarget || source == targetLibrary))
                    {
                        bool nextSelected = EditorGUILayout.ToggleLeft(new GUIContent(label, "稳定标识：" + item.id + "\n默认值 " + item.defaultValue + "，范围 " + item.minimum + "～" + item.maximum), !existing && selected.Contains(item.id));
                        if (nextSelected) selected.Add(item.id); else selected.Remove(item.id);
                    }
                }
                if (count == 0) EditorGUILayout.LabelField("来源库没有可导入的属性。", EditorStyles.wordWrappedLabel);
            }
            EditorGUILayout.EndScrollView();
            using (new EditorGUI.DisabledScope(!validTarget || !source || source == targetLibrary || selected.Count == 0))
                if (GUILayout.Button("导入勾选属性（" + selected.Count + "）")) { owner.ImportAttributes(source, selected); Close(); }
        }
    }

    [CustomEditor(typeof(CombatAbilityLibrary))]
    public sealed class CombatAbilityLibraryInspector : Editor
    {
        public override void OnInspectorGUI()
        {
            if (GUILayout.Button("打开技能与 Buff 配置")) CombatAbilityEditor.OpenLibrary((CombatAbilityLibrary)target);
            serializedObject.Update();
            ChineseInspector.Draw(serializedObject.FindProperty("displayName")); ChineseInspector.Draw(serializedObject.FindProperty("aliases"));
            if(serializedObject.ApplyModifiedProperties())ChineseInspector.NotifyReferenceChanged(target);
            var library = (CombatAbilityLibrary)target;
            EditorGUILayout.LabelField($"{library.AttributeDefinitions.Count()} 项属性 · {library.effects?.Count ?? 0} 个 Buff · {library.abilities?.Count ?? 0} 个技能 · {library.stateRules?.Count ?? 0} 条状态规则", EditorStyles.wordWrappedMiniLabel);
            EditorGUILayout.LabelField("在专用窗口中点选编辑，并查看底部提示与校验结果。", EditorStyles.wordWrappedMiniLabel);
        }
    }
}
