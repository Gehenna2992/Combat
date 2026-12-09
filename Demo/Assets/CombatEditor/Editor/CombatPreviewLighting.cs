using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace CombatEditor.Authoring
{
    internal static class CombatPreviewLighting
    {
        internal static float Normalize(float value)
            => CombatStageLighting.Normalize(value);

        internal static Slider Build(float value,string name,Action<float> changed)
        {
            var slider=new Slider("光源强度",0,CombatStageLighting.MaximumIntensity)
            {
                name=name,value=Normalize(value),showInputField=true,
                tooltip="调整预览主光与补光的亮度；与 Play 模拟使用相同标准，1 为默认值。不会修改游戏场景中的灯光。"
            };
            slider.style.width=270;
            slider.style.flexShrink=0;
            slider.labelElement.style.minWidth=65;
            slider.labelElement.style.width=65;
            slider.RegisterValueChangedCallback(evt=>
            {
                float intensity=Normalize(evt.newValue);
                slider.SetValueWithoutNotify(intensity);
                changed?.Invoke(intensity);
            });
            return slider;
        }
    }
}
