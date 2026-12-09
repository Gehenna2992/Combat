using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace CombatEditor
{
    /// <summary>Shared neutral lighting for the pose viewport and the temporary Play stage.</summary>
    public static class CombatStageLighting
    {
        public const float MaximumIntensity = 8;
        public const float MainIntensity = 1.2f, FillIntensity = .8f;
        public static readonly Color Background = new Color(.08f, .095f, .12f);
        public static readonly Color Ambient = new Color(.4f, .4f, .4f);
        public static readonly Color Floor = new Color(.15f, .18f, .22f);
        public static readonly Color Player = new Color(.25f, .55f, .9f);
        public static readonly Color Target = new Color(.9f, .45f, .25f);
        public static readonly Quaternion MainRotation = Quaternion.Euler(40, 40, 0);
        public static readonly Quaternion FillRotation = Quaternion.Euler(340, 218, 177);
        const string HdrpAssembly = "Unity.RenderPipelines.HighDefinition.Runtime";
        const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        public static bool IsHdrp => GraphicsSettings.currentRenderPipeline &&
            GraphicsSettings.currentRenderPipeline.GetType().Name.Contains("HDRenderPipeline");
        public static float Normalize(float value)
            => CombatValidation.Finite(value) ? Mathf.Clamp(value, 0, MaximumIntensity) : 1;

        public static void Apply(Light main, Light fill, float intensity)
        {
            intensity = Normalize(intensity);
            ApplyStageLight(main, MainRotation, MainIntensity * intensity);
            ApplyStageLight(fill, FillRotation, FillIntensity * intensity);
        }

        static void ApplyStageLight(Light light, Quaternion rotation, float intensity)
        {
            if (!light) return;
            light.type = LightType.Directional;
            light.transform.rotation = rotation;
            light.color = Color.white;
            light.useColorTemperature = false;
            ConfigureLight(light, intensity);
        }

        public static void ConfigureLight(Light light, float intensity)
        {
            if (!light) return;
            if (IsHdrp)
            {
                var type = HdrpType("HDAdditionalLightData");
                // HDRP may otherwise add this while rendering and replace intensity with daylight lux.
                if (type != null && !light.GetComponent(type)) light.gameObject.AddComponent(type);
            }
            light.intensity = intensity;
            light.shadows = LightShadows.None;
        }

        public static void ConfigureCamera(Camera camera)
        {
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Background;
            if (!IsHdrp) return;
            // HDRP's special Preview camera injects its own HDRI and ambient probe. Keep the
            // preview scene isolated, but render both viewports through the same camera path.
            camera.cameraType = CameraType.Game;
            var type = HdrpType("HDAdditionalCameraData");
            if (type == null) return;
            var data = camera.GetComponent(type) ?? camera.gameObject.AddComponent(type);
            var clear = type.GetField("clearColorMode");
            clear?.SetValue(data, Enum.Parse(clear.FieldType, "Color"));
            type.GetField("backgroundColorHDR")?.SetValue(data, Background);
            type.GetField("volumeLayerMask")?.SetValue(data, (LayerMask)(1 << 31));

            // The public FrameSettings accessor returns by ref and cannot be invoked via
            // reflection. Write its serialized backing struct, then its override mask.
            var settingsField = type.GetField("m_RenderingPathCustomFrameSettings", InstanceMembers);
            var overrideField = type.GetField("renderingPathCustomFrameSettingsOverrideMask");
            var enumType = HdrpType("FrameSettingsField");
            if (settingsField == null || overrideField == null || enumType == null) return;
            object settings = settingsField.GetValue(data), overrides = overrideField.GetValue(data);
            var setEnabled = settingsField.FieldType.GetMethod("SetEnabled");
            var maskField = overrideField.FieldType.GetField("mask");
            object mask = maskField?.GetValue(overrides);
            var bit = mask?.GetType().GetProperty("Item", new[] { typeof(uint) });
            if (setEnabled == null || maskField == null || bit == null) return;
            foreach (string name in new[] { "ExposureControl", "Postprocess", "CustomPostProcess", "CustomPass",
                "ShadowMaps", "Shadowmask", "ContactShadows", "ScreenSpaceShadows", "SSAO", "SSR", "SSGI",
                "AtmosphericScattering", "Volumetrics", "VolumetricClouds", "SkyReflection",
                "ReflectionProbe", "PlanarProbe", "AdaptiveProbeVolume" })
            {
                if (!Enum.IsDefined(enumType, name)) continue;
                object field = Enum.Parse(enumType, name);
                setEnabled.Invoke(settings, new[] { field, (object)false });
                bit.SetValue(mask, true, new object[] { Convert.ToUInt32(field) });
            }
            maskField.SetValue(overrides, mask);
            settingsField.SetValue(data, settings);
            overrideField.SetValue(data, overrides);
            type.GetField("customRenderingSettings")?.SetValue(data, true);
        }

        public static Environment CreateEnvironment(Transform parent = null, bool immediateCleanup = false)
        {
            if (!IsHdrp) return null;
            var volumeType = Type.GetType("UnityEngine.Rendering.Volume, Unity.RenderPipelines.Core.Runtime");
            var profileType = Type.GetType("UnityEngine.Rendering.VolumeProfile, Unity.RenderPipelines.Core.Runtime");
            if (volumeType == null || profileType == null) return null;
            var environment = new Environment(immediateCleanup);
            environment.Root = new GameObject("战斗临时照明环境") { layer = 31 };
            if (parent) environment.Root.transform.SetParent(parent, false);
            var volume = environment.Root.AddComponent(volumeType);
            environment.Profile = ScriptableObject.CreateInstance(profileType);
            volumeType.GetProperty("isGlobal")?.SetValue(volume, true);
            volumeType.GetField("priority")?.SetValue(volume, float.MaxValue);
            volumeType.GetField("sharedProfile")?.SetValue(volume, environment.Profile);
            var add = profileType.GetMethod("Add", new[] { typeof(Type), typeof(bool) });
            object Add(string name)
            {
                var componentType = HdrpType(name);
                var component = componentType == null ? null : add?.Invoke(environment.Profile, new object[] { componentType, true });
                if (component is ScriptableObject owned) environment.Components.Add(owned);
                return component;
            }
            // A zero layer mask still reads the project's default Volume Profile. Explicit
            // local overrides prevent that profile from changing the stage's lighting.
            var visual = Add("VisualEnvironment");
            SetParameter(visual, "skyType", 0); SetParameter(visual, "cloudType", 0);
            SetParameter(visual, "skyAmbientMode", "Dynamic");
            var indirect = Add("IndirectLightingController");
            SetParameter(indirect, "indirectDiffuseLightingMultiplier", 0f);
            SetParameter(indirect, "reflectionLightingMultiplier", 0f);
            SetParameter(indirect, "reflectionProbeIntensityMultiplier", 0f);
            return environment;
        }

        static Type HdrpType(string name) => Type.GetType("UnityEngine.Rendering.HighDefinition." + name + ", " + HdrpAssembly);
        static void SetParameter(object component, string name, object value)
        {
            object parameter = component?.GetType().GetField(name)?.GetValue(component);
            var property = parameter?.GetType().GetProperty("value");
            if (property == null) return;
            if (property.PropertyType.IsEnum) value = Enum.Parse(property.PropertyType, (string)value);
            property.SetValue(parameter, value);
            parameter.GetType().GetProperty("overrideState")?.SetValue(parameter, true);
        }

        public sealed class Environment : IDisposable
        {
            public GameObject Root { get; internal set; }
            internal ScriptableObject Profile;
            internal readonly List<ScriptableObject> Components = new List<ScriptableObject>();
            readonly bool immediate;
            internal Environment(bool immediate) { this.immediate = immediate; }
            public void Dispose()
            {
                if (Root) { Root.SetActive(false); Release(Root); Root = null; }
                foreach (var component in Components) if (component) Release(component);
                Components.Clear();
                if (Profile) { Release(Profile); Profile = null; }
            }
            void Release(UnityEngine.Object value)
            {
                if (immediate || !Application.isPlaying) UnityEngine.Object.DestroyImmediate(value);
                else UnityEngine.Object.Destroy(value);
            }
        }
    }
}
