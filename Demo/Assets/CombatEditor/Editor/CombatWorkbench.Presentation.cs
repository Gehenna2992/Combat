using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        [SerializeField] bool showPreviewTrajectory=true;
        [SerializeField] bool showPreviewCameraShot;
        ToolbarButton simulationStartButton,configurationOverviewButton;
        ToolbarMenu configurationNavigation;
        Label configurationScope;

        ToolbarMenu BuildPreviewViewMenu()
        {
            var menu=new ToolbarMenu(){text="视图",name="预览视图菜单",tooltip="调整观察视角和位移轨迹；视口内按 F 聚焦角色"};
            menu.menu.AppendAction("聚焦角色",_=>{SetCameraShotPreview(false);preview?.FocusActors();});
            menu.menu.AppendAction("重置视角",_=>{SetCameraShotPreview(false);preview?.ResetView();});
            menu.menu.AppendSeparator();
            menu.menu.AppendAction("播放音效",_=>
            {
                previewSoundEnabled=!previewSoundEnabled;
                if(preview!=null)preview.SoundEnabled=previewSoundEnabled;
            },_=>previewSoundEnabled?DropdownMenuAction.Status.Checked:DropdownMenuAction.Status.Normal);
            menu.menu.AppendAction("位移轨迹",_=>
            {
                showPreviewTrajectory=!showPreviewTrajectory;
                if(preview!=null)preview.ShowTrajectory=showPreviewTrajectory;
                Repaint();
            },_=>showPreviewTrajectory?DropdownMenuAction.Status.Checked:DropdownMenuAction.Status.Normal);
            menu.menu.AppendAction("查看演出镜头",_=>SetCameraShotPreview(!showPreviewCameraShot),_=>Selected?.cameraShots?.Count>0
                ? (showPreviewCameraShot?DropdownMenuAction.Status.Checked:DropdownMenuAction.Status.Normal)
                : DropdownMenuAction.Status.Hidden);
            return menu;
        }

        void SetCameraShotPreview(bool enabled)
        {
            if(!enabled)EndCameraShotPlacement();
            if(showPreviewCameraShot==enabled)return;
            showPreviewCameraShot=enabled;
            if(preview!=null)preview.ShowCameraShot=enabled;
            Repaint();
        }

        void PreviewCameraShot(CombatCameraShot shot,CombatCameraKeyframe key)
        {
            if(shot==null||PreviewSuspended||Selected==null)return;
            SetCameraShotPreview(true);
            float time=key==null?shot.startTime:Mathf.Lerp(shot.startTime,shot.endTime,key.normalizedTime);
            Seek(Mathf.Clamp(time,0,Selected.duration));
        }

        void BuildInspectorNavigation(VisualElement parent)
        {
            var toolbar=WrappingToolbar();toolbar.name="配置导航工具栏";parent.Add(toolbar);
            configurationNavigation=new ToolbarMenu(){text="动作配置",name="配置导航",tooltip="切换动作概要、角色共享响应或敌人概要；点击时间轴片段或图节点直接编辑该项"};
            configurationNavigation.style.flexGrow=1;toolbar.Add(configurationNavigation);
            configurationNavigation.menu.AppendAction("动作概要",_=>ShowActionOverview(),
                _=>Selected==null?DropdownMenuAction.Status.Disabled:
                    !cameraProfileViewing&&!reactionProfileViewing&&!targetSelectionViewing&&!enemyOverviewViewing&&string.IsNullOrEmpty(enemyNodeId)&&timeline?.SelectionKind==CombatTimelineItem.Action?
                        DropdownMenuAction.Status.Checked:DropdownMenuAction.Status.Normal);
            configurationNavigation.menu.AppendAction("敌人概要",_=>ShowEnemyOverview(),
                _=>!EnemyMode?DropdownMenuAction.Status.Hidden:enemyOverviewViewing?DropdownMenuAction.Status.Checked:DropdownMenuAction.Status.Normal);
            configurationNavigation.menu.AppendSeparator();
            configurationNavigation.menu.AppendAction("角色受击响应",_=>ShowReactionProfile(),
                _=>!set?DropdownMenuAction.Status.Disabled:reactionProfileViewing?DropdownMenuAction.Status.Checked:DropdownMenuAction.Status.Normal);
            configurationNavigation.menu.AppendAction("选敌设置",_=>ShowTargetSelectionSettings(),
                _=>!set?DropdownMenuAction.Status.Disabled:targetSelectionViewing?DropdownMenuAction.Status.Checked:DropdownMenuAction.Status.Normal);
            configurationNavigation.menu.AppendAction("查看引用位置",_=>ShowCurrentReferenceImpact(),
                _=>set?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Disabled);
            configurationNavigation.menu.AppendAction("摄像机镜头",_=>ShowCameraSettings(),
                _=>!set?DropdownMenuAction.Status.Disabled:cameraProfileViewing?DropdownMenuAction.Status.Checked:DropdownMenuAction.Status.Normal);
            configurationOverviewButton=new ToolbarButton(ReturnToConfigurationOverview){text="返回动作概要",name="返回配置概要",tooltip="返回所选内容所属的概要，不改变配置"};
            toolbar.Add(configurationOverviewButton);
            configurationScope=new Label(){name="当前配置范围"};
            configurationScope.style.whiteSpace=WhiteSpace.Normal;configurationScope.style.fontSize=11;
            configurationScope.style.marginTop=5;configurationScope.style.marginBottom=2;parent.Add(configurationScope);
        }

        void ShowActionOverview()
        {
            ClearEnemyDetailContext();reactionProfileViewing=false;targetSelectionViewing=false;inspectorScroll=Vector2.zero;
            timeline?.ClearSelection();UpdateDetails();
        }

        void ReturnToConfigurationOverview()
        {
            if(EnemyMode&&(enemyOverviewViewing||!string.IsNullOrEmpty(enemyNodeId)))ShowEnemyOverview();
            else ShowActionOverview();
        }

        void UpdateInspectorNavigation()
        {
            if(configurationNavigation==null)return;
            bool node=EnemyMode&&!string.IsNullOrEmpty(enemyNodeId);
            bool overview=EnemyMode&&enemyOverviewViewing;
            configurationNavigation.text=cameraProfileViewing?"摄像机镜头":node?"行为节点":overview?"敌人配置":reactionProfileViewing||targetSelectionViewing?"角色配置":"动作配置";
            configurationScope.text=cameraProfileViewing?"共享镜头配置 · "+(set?.cameraProfile?set.cameraProfile.displayName:"默认第三人称镜头"):node?"共享行为树 · "+(enemy?.behaviorTree?enemy.behaviorTree.displayName:"未指定"):
                overview?"当前敌人 · "+(enemy?enemy.displayName:"未选择"):
                reactionProfileViewing||targetSelectionViewing?"角色共享配置 · "+(set?set.displayName:"未选择动作集"):
                Selected!=null?"当前动作 · "+Selected.displayName:"选择动作后开始编辑";
            configurationScope.tooltip=cameraProfileViewing?"镜头资产可由多个动作集共用；Play 模拟与正式场景读取同一配置。":node?"修改节点会影响引用此行为树的敌人。需要单独调整时，在敌人概要中创建独立副本。":
                targetSelectionViewing?"同一动作集使用统一选敌规则；攻击追踪区间与修正幅度在各动作的时间轴中配置。":
                reactionProfileViewing?"受击响应由动作集引用，同一动作集中的动作共用；引用同一响应资产的其他角色也会受到修改影响。":
                overview?"编辑敌人资产。动作集与行为树是独立引用，修改前请检查共享范围。":
                set?"动作集："+set.displayName+"\n时间轴、关系图与此配置区编辑同一份动作数据。":"请选择动作集。";
            bool back=cameraProfileViewing||node||reactionProfileViewing||targetSelectionViewing||!overview&&timeline?.SelectionKind!=CombatTimelineItem.Action;
            configurationOverviewButton.style.display=back?DisplayStyle.Flex:DisplayStyle.None;
            configurationOverviewButton.text=node?"返回敌人概要":"返回动作概要";
        }

        void AddCommonConfigurationTools(ToolbarMenu menu)
        {
            menu.menu.AppendAction("公共配置/输入与战斗模组",_=>CombatConfigurationWindow.Open(set));
            menu.menu.AppendAction("公共配置/连招组",_=>CombatComboGroupWindow.Open(set),
                _=>set?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Disabled);
            menu.menu.AppendAction("公共配置/属性、Buff 与状态规则",_=>CombatAbilityEditor.Open(set));
            menu.menu.AppendAction("公共配置/队伍配置",_=>CombatTeamEditor.OpenForActionSet(set),
                _=>set?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Disabled);
            menu.menu.AppendAction("公共配置/角色受击响应",_=>ShowReactionProfile(),
                _=>set?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Disabled);
            menu.menu.AppendAction("公共配置/选敌设置",_=>ShowTargetSelectionSettings(),
                _=>set?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Disabled);
            menu.menu.AppendAction("公共配置/摄像机镜头",_=>ShowCameraSettings(),
                _=>set?DropdownMenuAction.Status.Normal:DropdownMenuAction.Status.Disabled);
        }
    }
}
