using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    public sealed partial class CombatWorkbench
    {
        VisualElement previewLayoutArea, previewLayoutSplit, previewLayoutTracks;
        IVisualElementScheduledItem previewLayoutTask;
        bool previewLayoutPending;

        void RegisterPreviewLayout(VisualElement area, VisualElement split, VisualElement tracks)
        {
            previewLayoutTask?.Pause();previewLayoutPending=false;
            previewLayoutArea=area;previewLayoutSplit=split;previewLayoutTracks=tracks;
            foreach(var element in new[]{area,split,previewHeader.contentContainer,previewControls.contentContainer})
                element.RegisterCallback<GeometryChangedEvent>(_=>SchedulePreviewLayout());
            // Toolbars wrap independently; their row count can change without changing the scroll viewport.
            foreach(var element in previewHeader.Query().ToList())
                if(element is UnityEditor.UIElements.Toolbar)element.RegisterCallback<GeometryChangedEvent>(_=>SchedulePreviewLayout());
            foreach(var element in previewControls.Query().ToList())
                if(element is UnityEditor.UIElements.Toolbar||element==transitionMessage)
                    element.RegisterCallback<GeometryChangedEvent>(_=>SchedulePreviewLayout());
        }

        void SchedulePreviewLayout()
        {
            if(previewLayoutPending||previewLayoutArea==null)return;
            previewLayoutPending=true;
            previewLayoutTask=rootVisualElement.schedule.Execute(()=>
            {
                previewLayoutPending=false;
                if(this&&previewLayoutArea?.panel!=null)SizePreviewControls();
            });
        }

        static float PreviewContentHeight(ScrollView scroll)
        {
            float height=2;
            foreach(var child in scroll.contentContainer.Children())
            {
                if(child.style.display.value==DisplayStyle.None||child.resolvedStyle.display==DisplayStyle.None)continue;
                var style=child.resolvedStyle;
                if(float.IsNaN(style.height))continue;
                height+=style.height+style.marginTop+style.marginBottom;
            }
            return Mathf.Ceil(height);
        }

        static void SetPreviewHeight(VisualElement element,float height,bool minimum=false)
        {
            var current=minimum?element.style.minHeight:element.style.height;
            if(current.keyword!=StyleKeyword.Undefined||Mathf.Abs(current.value.value-height)>.5f)
            {
                if(minimum)element.style.minHeight=height;else element.style.height=height;
            }
        }

        void SizePreviewControls()
        {
            // Hidden pages report zero geometry; it must never reduce the preview minimum.
            if(showLocomotion||combatPage.resolvedStyle.display==DisplayStyle.None||previewLayoutSplit.contentRect.height<=1)return;
            float header=Mathf.Max(24,PreviewContentHeight(previewHeader));
            float controls=Mathf.Max(26,PreviewContentHeight(previewControls));
            float viewport=Mathf.Max(90,rootVisualElement.Q("角色预览视口").resolvedStyle.minHeight.value);
            float trackMinimum=previewLayoutTracks.resolvedStyle.minHeight.value;
            float available=Mathf.Max(170,previewLayoutSplit.contentRect.height-trackMinimum);
            SetPreviewHeight(previewLayoutArea,Mathf.Clamp(header+controls+viewport,170,available),true);
            float area=Mathf.Max(170,previewLayoutArea.contentRect.height);
            // Preserve the pose view and reserve usable controls; only unusually small panes need scrolling.
            header=Mathf.Min(header,Mathf.Max(24,area-viewport-Mathf.Min(controls,70)));
            controls=Mathf.Min(controls,Mathf.Max(26,area-viewport-header));
            SetPreviewHeight(previewHeader,header);SetPreviewHeight(previewControls,controls);
        }
    }
}
