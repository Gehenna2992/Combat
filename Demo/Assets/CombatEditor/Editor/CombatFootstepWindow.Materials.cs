using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatFootstepWindow
    {
        [SerializeField] CombatFootstepSet footstepSet;
        bool FootstepMode => materialPickerMode;

        ObjectField FootstepSetField(string label, CombatFootstepSet value) => new ObjectField(label)
        {
            objectType = typeof(CombatFootstepSet), allowSceneObjects = false, value = value
        };

        void SelectFootstepSet(CombatFootstepSet set, CombatFootstepProfile entry = null)
        {
            PauseWorkspacePlayback(); ClearTimelineSelections(); ClearWorkspaceDiagnostics();
            footstepSet = set;
            standalone = set && set.Contains(entry) ? entry : set?.entries?.FirstOrDefault(item => item);
            materialPickerMode = true;
            selectedTransitionId = null;
            sourceCut = 0;
            RefreshAll();
        }

        void RefreshFootstepList()
        {
            if (!footstepSet)
            {
                stateList.Add(Note("请选择脚步集，或从“工具”新建脚步集。"));
                return;
            }

            int visible = 0;
            foreach (var entry in footstepSet.entries ?? Enumerable.Empty<CombatFootstepProfile>())
            {
                if (!entry || !ChineseInspector.MatchesReferenceSearch($"{entry.displayName} {entry.aliases} {entry.clip?.name}", filter)) continue;
                var row = new Button(() => SelectFootstepSet(footstepSet, entry))
                {
                    text = FootstepName(entry), tooltip = entry.clip ? entry.clip.name : "未指定动画片段",
                    style = { unityTextAlign = TextAnchor.MiddleLeft, whiteSpace = WhiteSpace.Normal, minHeight = 29 }
                };
                if (entry == standalone) row.style.backgroundColor = new Color(.23f, .29f, .34f);
                stateList.Add(row); visible++;
            }
            if (visible == 0)
                stateList.Add(Note(string.IsNullOrWhiteSpace(filter)
                    ? "点击“＋ 素材”，或把动画片段拖到列表。"
                    : "没有匹配的脚步素材。"));
        }

        internal static string FootstepName(CombatFootstepProfile entry) =>
            entry ? (string.IsNullOrWhiteSpace(entry.displayName) ? entry.name : entry.displayName) : "未绑定";

        void RegisterFootstepDrop()
        {
            stateList.RegisterCallback<DragUpdatedEvent>(evt =>
            {
                if (!FootstepMode || !footstepSet || !DragAndDrop.objectReferences.Any(IsFootstepAsset)) return;
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                evt.StopPropagation();
            });
            stateList.RegisterCallback<DragPerformEvent>(evt =>
            {
                if (!FootstepMode || !footstepSet) return;
                var assets = DragAndDrop.objectReferences.Where(IsFootstepAsset).ToArray();
                if (assets.Length == 0) return;
                DragAndDrop.AcceptDrag();
                AddFootstepAssets(assets);
                evt.StopPropagation();
            });
        }

        static bool IsFootstepAsset(Object asset) => asset is AnimationClip clip && clip;

        void AddFootstepAssets(Object[] assets)
        {
            if (!footstepSet || assets.Length == 0) return;
            const string undo = "添加脚步素材";
            Undo.RegisterCompleteObjectUndo(footstepSet, undo);
            CombatFootstepProfile selected = null;
            foreach (var asset in assets)
            {
                if (asset is AnimationClip clip && clip)
                {
                    var entry = FindFootstep(footstepSet, clip);
                    if (!entry)
                    {
                        entry = CreateFootstepMaterial(footstepSet, clip.name, clip, undo);
                        IncludeFootstep(footstepSet, entry);
                    }
                    selected ??= entry;
                }
            }
            filter = "";
            SelectFootstepSet(footstepSet, selected);
        }

        void AddBlankFootstep()
        {
            if (!footstepSet) return;
            const string undo = "新建脚步素材";
            Undo.RegisterCompleteObjectUndo(footstepSet, undo);
            var entry = CreateFootstepMaterial(footstepSet, "新脚步素材", null, undo);
            IncludeFootstep(footstepSet, entry);
            filter = "";
            SelectFootstepSet(footstepSet, entry);
        }

        void RemoveFootstep(CombatFootstepProfile entry)
        {
            if (!footstepSet || !footstepSet.Contains(entry)) return;
            var profiles = AssetDatabase.FindAssets("t:CombatLocomotionProfile")
                .Select(guid => AssetDatabase.LoadAssetAtPath<CombatLocomotionProfile>(AssetDatabase.GUIDToAssetPath(guid)))
                .Append(profile);
            var owner = profiles.FirstOrDefault(item => item && item.footstepSet == footstepSet &&
                item.states?.Any(state => state?.footstepProfile == entry) == true);
            if (owner)
            {
                EditorUtility.DisplayDialog("素材仍在使用", $"请先在「{owner.displayName}」中更换或清除引用此素材的状态绑定。", "确定");
                return;
            }
            Mutate(footstepSet, "从脚步集移除素材", () => footstepSet.entries.RemoveAll(item => item == entry));
        }

        static CombatFootstepProfile FindFootstep(CombatFootstepSet set, AnimationClip clip) =>
            set && clip ? set.entries?.Find(item => item && item.clip == clip) : null;

        static void IncludeFootstep(CombatFootstepSet set, CombatFootstepProfile entry)
        {
            if (!set || !entry) return;
            set.entries ??= new List<CombatFootstepProfile>();
            if (set.entries.Contains(entry)) return;
            set.entries.Add(entry);
            EditorUtility.SetDirty(set);
        }

        static CombatFootstepProfile CreateFootstepMaterial(CombatFootstepSet owner, string name, AnimationClip clip, string undo)
        {
            var entry = CreateInstance<CombatFootstepProfile>();
            entry.name = entry.displayName = name;
            entry.clip = clip;
            entry.looping = clip && clip.isLooping;
            if (AssetDatabase.Contains(owner))
            {
                // Undo the list or state reference, keeping the subasset and its local file ID available for redo.
                AssetDatabase.AddObjectToAsset(entry, owner);
            }
            else Undo.RegisterCreatedObjectUndo(entry, undo);
            EditorUtility.SetDirty(entry);
            return entry;
        }

        static CombatFootstepSet CreateFootstepSetAsset()
        {
            string path = EditorUtility.SaveFilePanelInProject("创建脚步集", "新脚步集", "asset", "选择脚步集的保存位置。");
            if (string.IsNullOrEmpty(path)) return null;
            var set = CreateInstance<CombatFootstepSet>();
            AssetDatabase.CreateAsset(set, path);
            return set;
        }

        void CreateFootstepSet()
        {
            var set = CreateFootstepSetAsset();
            if (!set) return;
            filter = "";
            SelectFootstepSet(set);
        }

        void AddBindingFootstepField(CombatLocomotionStateBinding binding)
        {
            var set = profile.footstepSet;
            var current = binding.footstepProfile;
            inspector.Add(LocomotionFootstepSetField());
            var entries = FootstepBindingChoices(set);
            var choice = new PopupField<CombatFootstepProfile>("脚步素材", entries,
                Mathf.Max(0, entries.IndexOf(current)), item => item || set ? FootstepName(item) : "请先选择脚步集",
                item => item ? $"{entries.IndexOf(item)}. {FootstepName(item)}" : "未绑定");
            choice.name = set ? nameof(binding.footstepProfile) : null;
            choice.SetEnabled(set && entries.Count > 1);
            choice.RegisterValueChangedCallback(evt => Mutate(profile, "绑定脚步素材", () => binding.footstepProfile = evt.newValue));
            inspector.Add(choice);

            if (!set || !set.Contains(current))
                inspector.Add(new Button(() => CreateBindingFootstep(binding))
                    { text = set ? "按状态动画添加或匹配素材" : "新建脚步集并添加素材" });
            else
                inspector.Add(new Button(() => { filter = ""; SelectFootstepSet(set, current); })
                    { text = "编辑此脚步素材" });
        }

        internal static List<CombatFootstepProfile> FootstepBindingChoices(CombatFootstepSet set)
        {
            var entries = new List<CombatFootstepProfile> { null };
            if (set && set.entries != null) entries.AddRange(set.entries.Where(item => item).Distinct());
            return entries;
        }

        void CreateBindingFootstep(CombatLocomotionStateBinding binding)
        {
            var set = profile.footstepSet;
            if (!set) set = CreateFootstepSetAsset();
            if (!set) return;
            const string undo = "绑定脚步素材";
            Undo.RegisterCompleteObjectUndo(new Object[] { profile, set }, undo);
            var clip = CombatLocomotionControllerValidation.FindStateClip(profile, binding);
            var entry = FindFootstep(set, clip);
            if (!entry) entry = CreateFootstepMaterial(set, binding.displayName + "脚步", clip, undo);
            IncludeFootstep(set, entry);
            AssignFootstepSet(profile, set);
            binding.footstepProfile = entry;
            EditorUtility.SetDirty(profile);
            RefreshAll();
        }

        ObjectField LocomotionFootstepSetField()
        {
            var field = FootstepSetField("关联脚步集", profile.footstepSet);
            field.name = nameof(profile.footstepSet);
            field.tooltip = "此绑定资产中的所有状态共用这个脚步集。";
            field.RegisterValueChangedCallback(evt => Mutate(profile, "关联脚步集", () => AssignFootstepSet(profile, evt.newValue as CombatFootstepSet)));
            return field;
        }

        internal static void AssignFootstepSet(CombatLocomotionProfile profile, CombatFootstepSet set)
        {
            if (profile.footstepSet == set) return;
            profile.footstepSet = set;
            if (profile.states == null) return;
            foreach (var state in profile.states)
            {
                if (state == null || !state.footstepProfile || set && set.Contains(state.footstepProfile)) continue;
                state.footstepProfile = null;
                state.validation = null;
            }
        }

        void AddLocomotionFootstepSetField()
        {
            inspector.Add(LocomotionFootstepSetField());
            if (profile.footstepSet)
                inspector.Add(new Button(() => { filter = ""; SelectFootstepSet(profile.footstepSet); }) { text = "打开关联脚步集" });
        }
    }
}
