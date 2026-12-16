using System;
using System.Collections.Generic;

namespace CombatEditor
{
    public static class CombatAnimationValidation
    {
        public static void ValidateAction(CombatAction action,List<string> errors,string prefix)
            => ValidateAction(action, errors, prefix, out _);

        internal static void ValidateAction(CombatAction action, List<string> errors, string prefix, out int motionEnd, CombatValidationLocations locations = null)
        {
            CombatMotion.Validate(action,errors,prefix);
            motionEnd = errors.Count;
            if(action.syncMarkers==null){errors.Add(prefix+"同步标记列表不能为空");return;}
            var ids=new HashSet<string>();
            foreach(var marker in action.syncMarkers)
            {
                if(marker==null){errors.Add(prefix+"存在空同步标记");continue;}
                int first = errors.Count;
                if(string.IsNullOrWhiteSpace(marker.id)||!ids.Add(marker.id))errors.Add(prefix+"同步标记标识缺失或重复");
                if(string.IsNullOrWhiteSpace(marker.displayName))errors.Add(prefix+"同步标记名称不能为空");
                locations?.Bind(first, errors.Count, action, marker, nameof(marker.displayName));
                int timing = errors.Count;
                if(!CombatValidation.Finite(marker.time)||marker.time<0||marker.time>action.duration)errors.Add(prefix+"同步标记时间越界");
                locations?.Bind(timing, errors.Count, action, marker, nameof(marker.time));
                if(!string.IsNullOrWhiteSpace(marker.displayName)&&
                    !CombatTransitionTiming.TryMarker(action,marker.displayName,out _,out string reason))errors.Add(prefix+reason);
                locations?.Bind(first, errors.Count, action, marker, nameof(marker.displayName));
            }
        }
        public static void ValidateTransition(ActionTransition edge,CombatAction source,CombatAction target,List<string> errors,string prefix)
        {
            if(edge==null)return;
            if(!CombatBlend.IsValid(edge.blendCurve,out string reason))errors.Add(prefix+reason);
            if(!Enum.IsDefined(typeof(CombatTransitionSyncMode),edge.syncMode)){errors.Add(prefix+"起播同步方式无效");return;}
            if(edge.syncMode!=CombatTransitionSyncMode.Marker)return;
            if(source==null){errors.Add(prefix+"待机入口不能使用来源动作的同步标记");return;}
            if(string.IsNullOrWhiteSpace(edge.syncMarker)){errors.Add(prefix+"请指定同步标记名称或别名");return;}
            if(!CombatTransitionTiming.TryMarker(source,edge.syncMarker,out _,out reason))errors.Add(prefix+reason);
            if(target!=null&&!CombatTransitionTiming.TryMarker(target,edge.syncMarker,out _,out reason))errors.Add(prefix+reason);
        }
    }
}
